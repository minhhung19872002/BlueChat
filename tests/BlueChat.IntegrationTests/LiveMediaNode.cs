using BlueChat.Infrastructure.Calls;
using StackExchange.Redis;

namespace BlueChat.IntegrationTests;

/// <summary>
/// A media node that stays reported for the whole test, as a running node does with its heartbeat. One report lives only
/// <see cref="MediaNodes.Expiry"/> (15 s), which a busy machine can outlast between the report and the call (BUG-081).
/// </summary>
internal sealed class LiveMediaNode : IAsyncDisposable
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Beating = new();

    private readonly ConnectionMultiplexer valkey;
    private readonly MediaNodeInfo info;
    private readonly CancellationTokenSource stop = new();
    private readonly Task beat;

    private LiveMediaNode(ConnectionMultiplexer valkey, MediaNodeInfo info)
    {
        this.valkey = valkey;
        this.info = info;
        beat = BeatAsync();
    }

    /// <summary>What the node received of each person's audio over the last minute (T-242), as a real node writes it.</summary>
    public Task ReportUplinkAsync(Guid callId, Guid userId, double loss, double jitterMs, int seconds) =>
        valkey.GetDatabase().StringSetAsync($"bc:media:uplink:{callId:N}:{info.Id}",
            System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, double[]> { [userId.ToString("N")] = [loss, jitterMs, seconds] }), TimeSpan.FromMinutes(1));

    public static async Task<LiveMediaNode> StartAsync(string valkeyConnection, string id, int capacity = 300)
    {
        var valkey = await ConnectionMultiplexer.ConnectAsync(valkeyConnection);
        // Nodes an earlier test reported once are still picked for some seconds, then vanish under this test's calls (503).
        foreach (var left in await valkey.GetDatabase().SetMembersAsync("bc:media:nodes"))
        {
            if (!Beating.ContainsKey(left.ToString()))
            {
                await valkey.GetDatabase().KeyDeleteAsync(MediaNodes.NodePrefix + left);
            }
        }

        Beating[id] = 0;
        var info = new MediaNodeInfo(id, $"wss://{id}.media.test/media/ws", 0, capacity, DateTimeOffset.UtcNow);
        await MediaNodes.ReportAsync(valkey.GetDatabase(), info, new Dictionary<Guid, int>());
        return new LiveMediaNode(valkey, info);
    }

    private async Task BeatAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                try
                {
                    await MediaNodes.ReportAsync(valkey.GetDatabase(), info with { ReportedAt = DateTimeOffset.UtcNow }, new Dictionary<Guid, int>());
                }
                catch (RedisTimeoutException)
                {
                    // One late beat on a busy machine: the next one is 5 seconds away, well inside the expiry.
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        await beat;
        stop.Dispose();
        Beating.TryRemove(info.Id, out _);
        await valkey.GetDatabase().KeyDeleteAsync(MediaNodes.NodePrefix + info.Id);
        await valkey.DisposeAsync();
    }
}
