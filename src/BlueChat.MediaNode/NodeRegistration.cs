using System.Globalization;
using System.Text.Json;
using StackExchange.Redis;

namespace BlueChat.MediaNode;

/// <summary>
/// Every 5 s the node tells Valkey it is alive (docs/00 D34): <c>bc:media:node:{id}</c> = its signalling URL, load and
/// capacity, <c>bc:media:call:{callId}:{node}</c> = how many people are in each of its calls and <c>bc:media:people:{callId}:{node}</c> = who
/// (user ids, comma-separated; attendance, T-176) and <c>bc:media:screens:{callId}:{node}</c> = whose shared screen is flowing
/// (presence "Presenting", T-101), all expiring after 15 s. The API
/// (BlueChat.Infrastructure.Calls.MediaNodes) reads the same keys and JSON.
/// </summary>
public sealed class NodeRegistration(MediaNodeHost host, IConnectionMultiplexer valkey, TimeProvider clock, ILogger<NodeRegistration> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan Expiry = TimeSpan.FromSeconds(15);

    private static readonly string[] CallKeys = ["call", "people", "screens", "uplink"];
    // One report at a time: an older one never writes over a newer one.
    private readonly SemaphoreSlim _reporting = new(1, 1);

    /// <summary>Same field names as the API's <c>MediaNodeInfo</c> record.</summary>
    private sealed record NodeInfo(string Id, string SignalUrl, int Participants, int Capacity, DateTimeOffset ReportedAt, string? InternalUrl);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        host.PeopleChanged += ReportCall;
        try
        {
            do
            {
                await TryAsync(ReportAsync);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        finally
        {
            host.PeopleChanged -= ReportCall;
        }
    }

    private void ReportCall(Guid callId) => _ = TryAsync(() => ReportCallAsync(callId));

    private async Task TryAsync(Func<Task> report)
    {
        await _reporting.WaitAsync();
        try
        {
            await report();
        }
        catch (Exception error) when (error is RedisException or TimeoutException)
        {
            log.LogWarning(error, "Could not register the media node in Valkey");
        }
        finally
        {
            _reporting.Release();
        }
    }

    /// <summary>
    /// Who is in one call now. Without it someone who left was still "in" for up to <see cref="Expiry"/>, and joining again at once
    /// asked them about their other device (BUG-225).
    /// </summary>
    public async Task ReportCallAsync(Guid callId)
    {
        var db = valkey.GetDatabase();
        if (host.RoomOf(callId) is { Count: > 0 } room)
        {
            await ReportRoomAsync(db, room);
            return;
        }

        await db.KeyDeleteAsync([.. CallKeys.Select(key => (RedisKey)Key(key, callId))]);
    }

    public async Task ReportAsync()
    {
        var db = valkey.GetDatabase();
        var settings = host.Settings;
        var info = new NodeInfo(settings.NodeId, settings.SignalUrl, host.ParticipantCount, settings.Capacity, clock.GetUtcNow(), settings.InternalUrl);
        await db.SetAddAsync("bc:media:nodes", settings.NodeId);
        await db.StringSetAsync("bc:media:node:" + settings.NodeId, JsonSerializer.Serialize(info), Expiry);
        foreach (var room in host.Rooms)
        {
            await ReportRoomAsync(db, room);
        }
    }

    // Per node: a cascaded call is on several (docs/00 D62).
    private string Key(string what, Guid callId) => $"bc:media:{what}:{callId:N}:{host.Settings.NodeId}";

    private async Task ReportRoomAsync(IDatabase db, CallRoom room)
    {
        await db.StringSetAsync(Key("call", room.CallId), room.Count.ToString(CultureInfo.InvariantCulture), Expiry);
        await db.StringSetAsync(Key("people", room.CallId), string.Join(',', room.UserIds), Expiry);
        await db.StringSetAsync(Key("screens", room.CallId), string.Join(',', room.Room.Sharing()), Expiry);
        // Each person's audio as it arrived here over the last minute (T-242): the API adds it to their quality reports.
        var uplink = room.Sessions.Select(s => (s.Participant.Id, Audio: s.UplinkAudio())).Where(s => s.Audio is not null)
            .ToDictionary(s => s.Id, s => new[] { s.Audio!.LossAvg, s.Audio.JitterMsAvg, s.Audio.Seconds });
        await db.StringSetAsync(Key("uplink", room.CallId), JsonSerializer.Serialize(uplink), Expiry);
    }
}
