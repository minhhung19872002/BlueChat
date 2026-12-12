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

    /// <summary>Same field names as the API's <c>MediaNodeInfo</c> record.</summary>
    private sealed record NodeInfo(string Id, string SignalUrl, int Participants, int Capacity, DateTimeOffset ReportedAt, string? InternalUrl);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        do
        {
            try
            {
                await ReportAsync();
            }
            catch (Exception error) when (error is RedisException or TimeoutException)
            {
                log.LogWarning(error, "Could not register the media node in Valkey");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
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
            // Per node: a cascaded call is on several (docs/00 D62).
            await db.StringSetAsync($"bc:media:call:{room.CallId:N}:{settings.NodeId}", room.Count.ToString(CultureInfo.InvariantCulture), Expiry);
            await db.StringSetAsync($"bc:media:people:{room.CallId:N}:{settings.NodeId}", string.Join(',', room.ParticipantIds), Expiry);
            await db.StringSetAsync($"bc:media:screens:{room.CallId:N}:{settings.NodeId}", string.Join(',', room.Room.Sharing()), Expiry);
            // Each person's audio as it arrived here over the last minute (T-242): the API adds it to their quality reports.
            var uplink = room.Sessions.Select(s => (s.Participant.Id, Audio: s.UplinkAudio())).Where(s => s.Audio is not null)
                .ToDictionary(s => s.Id, s => new[] { s.Audio!.LossAvg, s.Audio.JitterMsAvg, s.Audio.Seconds });
            await db.StringSetAsync($"bc:media:uplink:{room.CallId:N}:{settings.NodeId}", JsonSerializer.Serialize(uplink), Expiry);
        }
    }
}
