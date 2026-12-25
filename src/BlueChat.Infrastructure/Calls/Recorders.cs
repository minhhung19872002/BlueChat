using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using BlueChat.Media.Recording;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace BlueChat.Infrastructure.Calls;

/// <summary>Recorders in Valkey (docs/00 D43): who is alive, picking the one with the most room, sending it a command.</summary>
public sealed class Recorders(IConnectionMultiplexer valkey)
{
    public static readonly TimeSpan Expiry = TimeSpan.FromSeconds(15);

    public async Task<RecorderInfo?> PickAsync()
    {
        return (await LiveAsync(valkey.GetDatabase())).Where(r => r.Recordings < r.Capacity).OrderBy(r => (double)r.Recordings / Math.Max(1, r.Capacity)).ThenBy(r => r.Id, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    public Task SendAsync(string recorderId, RecorderCommand command) =>
        valkey.GetSubscriber().PublishAsync(RedisChannel.Literal(RecorderProtocol.ControlChannelFor(recorderId)), JsonSerializer.Serialize(command, RecorderProtocol.Json));

    /// <summary>A recorder's word on a recording: kept until an API has dealt with it, and announced.</summary>
    public static async Task SayAsync(IConnectionMultiplexer valkey, RecorderEvent e)
    {
        var json = JsonSerializer.Serialize(e, RecorderProtocol.Json);
        await valkey.GetDatabase().HashSetAsync(RecorderProtocol.Reports, e.RecordingId.ToString("N"), json);
        await valkey.GetSubscriber().PublishAsync(RedisChannel.Literal(RecorderProtocol.EventsChannel), json);
    }

    /// <summary>The recorders that are alive.</summary>
    public static async Task<IReadOnlyList<RecorderInfo>> LiveAsync(IDatabase db)
    {
        var live = new List<RecorderInfo>();
        foreach (var id in await db.SetMembersAsync(RecorderProtocol.Registry))
        {
            var value = await db.StringGetAsync(RecorderProtocol.KeyFor(id!));
            if (!value.IsNullOrEmpty && JsonSerializer.Deserialize<RecorderInfo>(value.ToString(), RecorderProtocol.Json) is { } info)
            {
                live.Add(info);
            }
        }

        return live;
    }

    /// <summary>What a recorder writes (here so the API's tests write what the recorder writes).</summary>
    public static async Task ReportAsync(IDatabase db, RecorderInfo info)
    {
        await db.SetAddAsync(RecorderProtocol.Registry, info.Id);
        await db.StringSetAsync(RecorderProtocol.KeyFor(info.Id), JsonSerializer.Serialize(info, RecorderProtocol.Json), Expiry);
    }
}

/// <summary>
/// A recorder's word that a recording is done (docs/00 D43): the row becomes ready (with its manifest) or failed, and the
/// call's chat gets a message saying so, as the person who started it.
/// </summary>
public sealed class RecordingFinisher(BlueChatDbContext db, JobIdentity identity, IMessageStore store, IUserEventPublisher events, TimeProvider clock,
    IEnumerable<IRecordingContinuation> continuations)
{
    public const string Ready = "recording.ready";
    public const string Failed = "recording.failed";

    /// <summary>The recorder went away without a word. If its word comes after all, it counts.</summary>
    public const string Lost = "recorder_lost";

    /// <summary>For how long after a recording ended another may take over by itself.</summary>
    public static readonly TimeSpan TakeOverWithin = TimeSpan.FromMinutes(5);

    /// <returns>False: say it again later, the recording that takes over cannot start yet (no recorder or media node is up).</returns>
    public async Task<bool> ApplyAsync(RecorderEvent e, CancellationToken ct)
    {
        var row = await db.Recordings.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(r => r.Id == e.RecordingId && r.TenantId == e.TenantId, ct);
        if (row is null || await identity.ActAsAsync(row.TenantId, row.StartedBy, ct) != ResolveFailure.None)
        {
            return true;
        }

        var done = row.Status == RecordingStatus.Ready || (row.Status == RecordingStatus.Failed && !(row.Error == Lost && e.Outcome == RecordingOutcome.Ready));
        if (!done)
        {
            await SettleAsync(e, ct);
        }

        // It ended with the call going on (T-662: "the recording ends and automatically restarts"; BUG-232): another, as the same person.
        var ended = done ? row.EndedAt : clock.GetUtcNow();
        if (!e.Continues || row.Status == RecordingStatus.Stopping || ended is null || clock.GetUtcNow() - ended > TakeOverWithin)
        {
            return true;
        }

        var settled = true;
        foreach (var continuation in continuations)
        {
            settled &= await continuation.ContinueAsync(row.CallId, ct);
        }

        return settled;
    }

    private async Task SettleAsync(RecorderEvent e, CancellationToken ct)
    {
        var recording = await db.Recordings.SingleAsync(r => r.Id == e.RecordingId, ct);
        var ready = e.Outcome == RecordingOutcome.Ready;
        recording.Status = ready ? RecordingStatus.Ready : RecordingStatus.Failed;
        recording.EndedAt ??= clock.GetUtcNow();
        recording.DurationMs = e.DurationMs;
        recording.Manifest = ready && e.Manifest is { } manifest ? manifest : "{}";
        recording.Error = e.Error is { Length: > 500 } text ? text[..500] : e.Error;
        await db.SaveChangesAsync(ct);
        // The recording shows in the call's chat (spec §6.7); its id travels as the event's title.
        await store.StoreSystemAsync(recording.ConversationId, new SystemEvent(ready ? Ready : Failed, recording.StartedBy, [], recording.Id.ToString()),
            _ => Task.CompletedTask, ct);
        var members = await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == recording.ConversationId && m.LeftAt == null)
            .Select(m => m.UserId).ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { recordingId = recording.Id, callId = recording.CallId, status = recording.Status.ToString() },
            ValkeyUserEventPublisher.Json);
        var now = clock.GetUtcNow();
        await events.PublishManyAsync(members.Select(userId => new UserEvent(Guid.CreateVersion7(), recording.TenantId, userId, "recording.changed", payload, now))
            .ToList(), ct);
    }
}

/// <summary>Starts the recording that takes over from one that ended with its call going on (T-662), as its starter (the job acts as them).
/// False: nothing can record right now, ask again.</summary>
public interface IRecordingContinuation
{
    Task<bool> ContinueAsync(Guid callId, CancellationToken ct);
}

/// <summary>
/// Deals with what the recorders say, each in its own scope (docs/00 D43): at once when it is announced, and every 15 s whatever was said
/// while no API listened. Once a minute it looks for recordings no recorder has any more (it crashed) and ends them, so the meeting can be
/// recorded again (BUG-233).
/// </summary>
public sealed class RecordingEventsWorker(IConnectionMultiplexer valkey, IServiceScopeFactory scopes, TimeProvider clock, ILogger<RecordingEventsWorker> log)
    : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(15);

    /// <summary>A recording this new may not be in its recorder's list yet.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(2);

    private HashSet<Guid> _missing = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var channel = await valkey.GetSubscriber().SubscribeAsync(RedisChannel.Literal(RecorderProtocol.EventsChannel));
        channel.OnMessage(message => TryAsync(() => HandleAsync(message.Message.ToString(), stoppingToken)));
        using var timer = new PeriodicTimer(Every, clock);
        try
        {
            for (var round = 0; await timer.WaitForNextTickAsync(stoppingToken); round++)
            {
                await TryAsync(async () =>
                {
                    foreach (var entry in await valkey.GetDatabase().HashGetAllAsync(RecorderProtocol.Reports))
                    {
                        await TryAsync(() => HandleAsync(entry.Value.ToString(), stoppingToken));
                    }
                });
                if (round % 4 == 3)
                {
                    await TryAsync(() => EndLostAsync(stoppingToken));
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down
        }

        await channel.UnsubscribeAsync();
    }

    private async Task TryAsync(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception error) when (error is JsonException or DbUpdateException or InvalidOperationException or RedisException or TimeoutException
            or System.Data.Common.DbException)
        {
            log.LogWarning(error, "A recorder event could not be applied");
        }
    }

    private async Task HandleAsync(string json, CancellationToken ct)
    {
        if (JsonSerializer.Deserialize<RecorderEvent>(json, RecorderProtocol.Json) is not { V: RecorderProtocol.Version } e)
        {
            return;
        }

        // One API at a time: every one of them hears the announcement.
        var db = valkey.GetDatabase();
        var mine = Guid.NewGuid().ToString("N");
        var gate = $"{RecorderProtocol.Reports}:{e.RecordingId:N}";
        if (!await db.LockTakeAsync(gate, mine, TimeSpan.FromMinutes(1)))
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<RecordingFinisher>().ApplyAsync(e, ct))
            {
                await db.HashDeleteAsync(RecorderProtocol.Reports, e.RecordingId.ToString("N"));
            }
        }
        finally
        {
            await db.LockReleaseAsync(gate, mine);
        }
    }

    /// <summary>A recording missing twice in a row, a minute apart, from the lists of all recorders that are up, with no word waiting.</summary>
    public async Task EndLostAsync(CancellationToken ct)
    {
        var valkeyDb = valkey.GetDatabase();
        await using var scope = scopes.CreateAsyncScope();
        var before = clock.GetUtcNow() - Fresh;
        var open = await scope.ServiceProvider.GetRequiredService<BlueChatDbContext>().Recordings.IgnoreQueryFilters().AsNoTracking()
            .Where(r => (r.Status == RecordingStatus.Recording || r.Status == RecordingStatus.Stopping) && r.CreatedAt < before)
            .Select(r => new { r.Id, r.TenantId, r.RecorderId }).ToListAsync(ct);
        var live = (await Recorders.LiveAsync(valkeyDb)).ToDictionary(r => r.Id);
        var missing = new HashSet<Guid>();
        foreach (var recording in open)
        {
            // A recorder that does not say which recordings it has is taken at its word that it is alive.
            if ((live.TryGetValue(recording.RecorderId, out var recorder) && (recorder.Ids is null || recorder.Ids.Contains(recording.Id)))
                || await valkeyDb.HashExistsAsync(RecorderProtocol.Reports, recording.Id.ToString("N")))
            {
                continue;
            }

            missing.Add(recording.Id);
            if (_missing.Contains(recording.Id))
            {
                log.LogWarning("Recording {Recording} is not at its recorder {Recorder} any more", recording.Id, recording.RecorderId);
                await Recorders.SayAsync(valkey, new RecorderEvent(RecorderProtocol.Version, RecordingOutcome.Failed, recording.Id, recording.TenantId,
                    Error: RecordingFinisher.Lost, Continues: true));
            }
        }

        _missing = missing;
    }
}
