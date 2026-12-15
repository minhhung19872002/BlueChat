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
        var db = valkey.GetDatabase();
        var live = new List<RecorderInfo>();
        foreach (var id in await db.SetMembersAsync(RecorderProtocol.Registry))
        {
            var value = await db.StringGetAsync(RecorderProtocol.KeyFor(id!));
            if (!value.IsNullOrEmpty && JsonSerializer.Deserialize<RecorderInfo>(value.ToString(), RecorderProtocol.Json) is { } info)
            {
                live.Add(info);
            }
        }

        return live.Where(r => r.Recordings < r.Capacity).OrderBy(r => (double)r.Recordings / Math.Max(1, r.Capacity)).ThenBy(r => r.Id, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    public Task SendAsync(string recorderId, RecorderCommand command) =>
        valkey.GetSubscriber().PublishAsync(RedisChannel.Literal(RecorderProtocol.ControlChannelFor(recorderId)), JsonSerializer.Serialize(command, RecorderProtocol.Json));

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

    public async Task ApplyAsync(RecorderEvent e, CancellationToken ct)
    {
        var row = await db.Recordings.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(r => r.Id == e.RecordingId && r.TenantId == e.TenantId, ct);
        if (row is null || row.Status is RecordingStatus.Ready or RecordingStatus.Failed
            || await identity.ActAsAsync(row.TenantId, row.StartedBy, ct) != ResolveFailure.None)
        {
            return;
        }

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
        // At its length limit with the call going on (T-662): "the recording ends and automatically restarts", as the same person.
        if (ready && e.Continues)
        {
            foreach (var continuation in continuations)
            {
                await continuation.ContinueAsync(recording.CallId, ct);
            }
        }
    }
}

/// <summary>Starts the recording that takes over from one that reached its length limit (T-662), as its starter (the job acts as them).</summary>
public interface IRecordingContinuation
{
    Task ContinueAsync(Guid callId, CancellationToken ct);
}

/// <summary>Listens to the recorders' events channel; each event is handled in its own scope (docs/00 D43).</summary>
public sealed class RecordingEventsWorker(IConnectionMultiplexer valkey, IServiceScopeFactory scopes, ILogger<RecordingEventsWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var channel = await valkey.GetSubscriber().SubscribeAsync(RedisChannel.Literal(RecorderProtocol.EventsChannel));
        channel.OnMessage(async message =>
        {
            try
            {
                if (JsonSerializer.Deserialize<RecorderEvent>(message.Message.ToString(), RecorderProtocol.Json) is not { V: RecorderProtocol.Version } e)
                {
                    return;
                }

                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<RecordingFinisher>().ApplyAsync(e, stoppingToken);
            }
            catch (Exception error) when (error is JsonException or DbUpdateException or InvalidOperationException)
            {
                log.LogWarning(error, "A recorder event could not be applied");
            }
        });
        await Task.Delay(Timeout.Infinite, stoppingToken).ContinueWith(_ => channel.UnsubscribeAsync(), TaskScheduler.Default);
    }
}
