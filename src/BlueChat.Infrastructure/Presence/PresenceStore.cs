using System.Globalization;
using StackExchange.Redis;

namespace BlueChat.Infrastructure.Presence;

/// <summary>One open client of a person, as its last heartbeat told: whether someone is using it and when they last did.</summary>
public sealed record DevicePresence(string DeviceId, bool Active, DateTimeOffset LastActiveAt, DateTimeOffset SeenAt);

/// <summary>Live presence in Valkey (spec 8.5: "Lưu ở Valkey có TTL theo nhịp tim; không ghi vào PostgreSQL mỗi lần đổi").
/// Each person has a hash of their devices; a device that stops beating is gone after <see cref="DeviceTtl"/>. Watchers
/// (people who asked for someone's presence) are kept in a sorted set scored by when their interest ends.</summary>
public sealed class PresenceStore(IConnectionMultiplexer valkey)
{
    /// <summary>Clients beat every 30 seconds; three missed beats and the device counts as closed.</summary>
    public static readonly TimeSpan DeviceTtl = TimeSpan.FromSeconds(90);

    /// <summary>How long one request for someone's presence keeps its asker told of changes.</summary>
    public static readonly TimeSpan WatchTtl = TimeSpan.FromMinutes(2);

    private static RedisKey DevicesKey(Guid tenantId, Guid userId) => $"bc:presence:{tenantId:N}:{userId:N}";

    private static RedisKey WatchKey(Guid tenantId, Guid userId) => $"bc:presence-watch:{tenantId:N}:{userId:N}";

    public async Task BeatAsync(Guid tenantId, Guid userId, string deviceId, bool active, DateTimeOffset now)
    {
        var db = valkey.GetDatabase();
        var key = DevicesKey(tenantId, userId);
        var previous = await db.HashGetAsync(key, deviceId);
        var lastActive = active ? now : Parse(deviceId, previous)?.LastActiveAt ?? now;
        await db.HashSetAsync(key, deviceId, $"{(active ? 1 : 0)}|{lastActive.UtcTicks}|{now.UtcTicks}");
        await db.KeyExpireAsync(key, DeviceTtl);
    }

    /// <summary>The person's devices still beating; stale entries are removed on the way.</summary>
    public async Task<IReadOnlyList<DevicePresence>> DevicesAsync(Guid tenantId, Guid userId, DateTimeOffset now)
    {
        var db = valkey.GetDatabase();
        var key = DevicesKey(tenantId, userId);
        var live = new List<DevicePresence>();
        foreach (var entry in await db.HashGetAllAsync(key))
        {
            var device = Parse(entry.Name!, entry.Value);
            if (device is not null && now - device.SeenAt <= DeviceTtl)
            {
                live.Add(device);
            }
            else
            {
                await db.HashDeleteAsync(key, entry.Name);
            }
        }

        return live;
    }

    public async Task WatchAsync(Guid tenantId, Guid watcherId, IEnumerable<Guid> targets, DateTimeOffset now)
    {
        var db = valkey.GetDatabase();
        var until = (now + WatchTtl).ToUnixTimeMilliseconds();
        foreach (var target in targets)
        {
            var key = WatchKey(tenantId, target);
            await db.SortedSetAddAsync(key, watcherId.ToString("N"), until);
            await db.KeyExpireAsync(key, WatchTtl + TimeSpan.FromMinutes(1));
        }
    }

    public async Task<IReadOnlyList<Guid>> WatchersAsync(Guid tenantId, Guid userId, DateTimeOffset now)
    {
        var db = valkey.GetDatabase();
        var key = WatchKey(tenantId, userId);
        var nowMs = now.ToUnixTimeMilliseconds();
        await db.SortedSetRemoveRangeByScoreAsync(key, double.NegativeInfinity, nowMs, Exclude.Stop);
        return (await db.SortedSetRangeByScoreAsync(key, nowMs, double.PositiveInfinity))
            .Select(value => Guid.ParseExact(value.ToString(), "N")).ToList();
    }

    private static DevicePresence? Parse(string deviceId, RedisValue value)
    {
        if (value.IsNullOrEmpty)
        {
            return null;
        }

        var parts = value.ToString().Split('|');
        return parts.Length == 3 && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var active)
            && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var seen)
            ? new DevicePresence(deviceId, parts[0] == "1", new DateTimeOffset(active, TimeSpan.Zero), new DateTimeOffset(seen, TimeSpan.Zero))
            : null;
    }
}
