using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using BlueChat.Media;
using Microsoft.AspNetCore.DataProtection;
using StackExchange.Redis;

namespace BlueChat.Infrastructure.Calls;

/// <summary>
/// The API's ES256 key for call tickets (docs/00 D34): one P-256 key for every API node, created by the first node that
/// needs it, kept in Valkey encrypted with the shared Data Protection key ring. The public half is published as a JWK.
/// </summary>
public sealed class CallTicketKeys(IConnectionMultiplexer valkey, IDataProtectionProvider protection) : IDisposable
{
    private const string Key = "bc:calls:ticket-key";
    private readonly IDataProtector _protector = protection.CreateProtector("BlueChat.CallTickets.v1");
    private readonly SemaphoreSlim _lock = new(1, 1);
    private (string Id, ECDsa Key)? _current;

    public async Task<(string Id, ECDsa Key)> CurrentAsync()
    {
        if (_current is { } cached)
        {
            return cached;
        }

        await _lock.WaitAsync();
        try
        {
            if (_current is { } again)
            {
                return again;
            }

            var db = valkey.GetDatabase();
            var stored = await db.StringGetAsync(Key);
            if (stored.IsNullOrEmpty)
            {
                using var fresh = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var record = JsonSerializer.Serialize(new StoredKey(Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant(),
                    Convert.ToBase64String(fresh.ExportPkcs8PrivateKey())));
                // Two nodes starting at once: the first write wins, both read it back.
                await db.StringSetAsync(Key, _protector.Protect(record), when: When.NotExists);
                stored = await db.StringGetAsync(Key);
            }

            var key = JsonSerializer.Deserialize<StoredKey>(_protector.Unprotect(stored.ToString()))!;
            var ecdsa = ECDsa.Create();
            ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(key.Pkcs8), out _);
            _current = (key.Id, ecdsa);
            return _current.Value;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>JWKS (RFC 7517) with the public key only.</summary>
    public async Task<object> JwksAsync()
    {
        var (id, key) = await CurrentAsync();
        var p = key.ExportParameters(includePrivateParameters: false);
        return new
        {
            keys = new[]
            {
                new
                {
                    kty = "EC", crv = "P-256", use = "sig", alg = "ES256", kid = id,
                    x = System.Buffers.Text.Base64Url.EncodeToString(p.Q.X), y = System.Buffers.Text.Base64Url.EncodeToString(p.Q.Y),
                },
            },
        };
    }

    public async Task<string> SignAsync(CallTicketClaims claims)
    {
        var (id, key) = await CurrentAsync();
        return CallTicket.Sign(claims, key, id);
    }

    public void Dispose()
    {
        _lock.Dispose();
        _current?.Key.Dispose();
    }

    private sealed record StoredKey(string Id, string Pkcs8);
}

/// <summary>A media node as it registers itself (docs/00 D34): signalling URL for browsers, load, last report.</summary>
/// <param name="InternalUrl">The node's address inside the deployment (the recorder connects there), when it has one.</param>
public sealed record MediaNodeInfo(string Id, string SignalUrl, int Participants, int Capacity, DateTimeOffset ReportedAt, string? InternalUrl = null)
{
    /// <summary>Where a recorder reaches the node's recorder socket (docs/00 D41): inside the deployment when known.</summary>
    public string RecordUrl => InternalUrl is { Length: > 0 } inside ? inside.TrimEnd('/') + "/media/record" : SignalUrl.Replace("/media/ws", "/media/record", StringComparison.Ordinal);

    /// <summary>Where another node reaches this one's relay socket (cascading, docs/00 D62): inside the deployment when known.</summary>
    public string RelayUrl => InternalUrl is { Length: > 0 } inside ? inside.TrimEnd('/') + "/media/relay" : SignalUrl.Replace("/media/ws", "/media/relay", StringComparison.Ordinal);
}

/// <summary>
/// Media nodes in Valkey: each node writes <c>bc:media:node:{id}</c> every few seconds with a 15 s expiry, and the number of
/// people in each of its calls under <c>bc:media:call:{callId}:{node}</c> (a cascaded call is on several nodes, docs/00 D62).
/// The API picks the live node with the most room.
/// </summary>
public sealed class MediaNodes(IConnectionMultiplexer valkey)
{
    public const string NodePrefix = "bc:media:node:";
    public const string CallPrefix = "bc:media:call:";
    public const string PeoplePrefix = "bc:media:people:";
    public const string ScreensPrefix = "bc:media:screens:";
    public static readonly TimeSpan Expiry = TimeSpan.FromSeconds(15);

    public async Task<IReadOnlyList<MediaNodeInfo>> LiveAsync()
    {
        var db = valkey.GetDatabase();
        var ids = await db.SetMembersAsync("bc:media:nodes");
        var nodes = new List<MediaNodeInfo>();
        foreach (var id in ids)
        {
            var value = await db.StringGetAsync(NodePrefix + id);
            if (value.IsNullOrEmpty)
            {
                continue;
            }

            try
            {
                if (JsonSerializer.Deserialize<MediaNodeInfo>(value.ToString()) is { } info)
                {
                    nodes.Add(info);
                }
            }
            catch (JsonException)
            {
                // A node writing something else: not usable.
            }
        }

        return nodes;
    }

    /// <summary>The live node with the lowest load relative to its capacity, or null when none is up.</summary>
    public async Task<MediaNodeInfo?> PickAsync() =>
        (await LiveAsync()).Where(n => n.Participants < n.Capacity)
            .OrderBy(n => (double)n.Participants / Math.Max(1, n.Capacity)).ThenBy(n => n.Id, StringComparer.Ordinal).FirstOrDefault();

    public async Task<MediaNodeInfo?> FindAsync(string id) => (await LiveAsync()).FirstOrDefault(n => n.Id == id);

    public static string CallKey(Guid callId, string nodeId) => $"{CallPrefix}{callId:N}:{nodeId}";

    public static string PeopleKey(Guid callId, string nodeId) => $"{PeoplePrefix}{callId:N}:{nodeId}";

    public static string ScreensKey(Guid callId, string nodeId) => $"{ScreensPrefix}{callId:N}:{nodeId}";

    /// <summary>How many people the live nodes report in a call right now, all together (0 when none reports any).</summary>
    public async Task<int> OccupancyAsync(Guid callId)
    {
        var db = valkey.GetDatabase();
        var total = 0;
        foreach (var node in await LiveAsync())
        {
            var value = await db.StringGetAsync(CallKey(callId, node.Id));
            total += value.IsNullOrEmpty ? 0 : int.Parse(value.ToString(), CultureInfo.InvariantCulture);
        }

        return total;
    }

    /// <summary>
    /// One person's audio over the last minute as their node received it (T-242): <c>bc:media:uplink:{callId}:{node}</c> holds, per
    /// participant (N format), loss fraction, jitter in ms and the seconds with audio. Null when no live node has any.
    /// </summary>
    public async Task<(double LossAvg, double JitterMsAvg)?> UplinkAudioAsync(Guid callId, Guid userId)
    {
        var db = valkey.GetDatabase();
        foreach (var node in await LiveAsync())
        {
            var value = await db.StringGetAsync($"bc:media:uplink:{callId:N}:{node.Id}");
            if (value.IsNullOrEmpty)
            {
                continue;
            }

            try
            {
                if (JsonSerializer.Deserialize<Dictionary<string, double[]>>(value.ToString()) is { } all
                    && all.TryGetValue(userId.ToString("N"), out var audio) && audio.Length >= 3 && audio[2] > 0)
                {
                    return (audio[0], audio[1]);
                }
            }
            catch (JsonException)
            {
                // A node writing something else: nothing to add.
            }
        }

        return null;
    }

    /// <summary>Who the live nodes report in a call right now (none when nothing is reported).</summary>
    public Task<IReadOnlySet<Guid>> PeopleAsync(Guid callId) => IdsAsync(callId, PeopleKey);

    /// <summary>Whose shared screen the live nodes see flowing in a call right now (T-101).</summary>
    public Task<IReadOnlySet<Guid>> ScreensAsync(Guid callId) => IdsAsync(callId, ScreensKey);

    private async Task<IReadOnlySet<Guid>> IdsAsync(Guid callId, Func<Guid, string, string> key)
    {
        var db = valkey.GetDatabase();
        var ids = new HashSet<Guid>();
        foreach (var node in await LiveAsync())
        {
            var value = await db.StringGetAsync(key(callId, node.Id));
            if (!value.IsNullOrEmpty)
            {
                ids.UnionWith(value.ToString().Split(',').Select(id => Guid.TryParseExact(id, "N", out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty));
            }
        }

        return ids;
    }

    /// <summary>Tells the node hosting a call what to do (docs/00 D38); a node that is down has nobody left to act on.</summary>
    public Task SendAsync(string nodeId, NodeCommand command) =>
        valkey.GetSubscriber().PublishAsync(RedisChannel.Literal(NodeCommand.ChannelFor(nodeId)), command.Write());

    /// <summary>
    /// A command for everyone in a call wherever they are: its node and every other live node, since a cascaded call's audience
    /// is on edges (docs/00 D62). Nodes without that call or person ignore it.
    /// </summary>
    public async Task SendToCallAsync(string originId, NodeCommand command)
    {
        var targets = (await LiveAsync()).Select(n => n.Id).Append(originId).Distinct(StringComparer.Ordinal);
        foreach (var node in targets)
        {
            await SendAsync(node, command);
        }
    }

    /// <summary>What a node writes (here so the API and its tests share the format).</summary>
    public static async Task ReportAsync(IDatabase db, MediaNodeInfo node, IReadOnlyDictionary<Guid, int> calls)
    {
        await db.SetAddAsync("bc:media:nodes", node.Id);
        await db.StringSetAsync(NodePrefix + node.Id, JsonSerializer.Serialize(node), Expiry);
        foreach (var (call, count) in calls)
        {
            await db.StringSetAsync(CallKey(call, node.Id), count.ToString(CultureInfo.InvariantCulture), Expiry);
        }
    }

    /// <summary>Who a node reports in a call (here so the API's tests write what the node writes).</summary>
    public static async Task ReportPeopleAsync(IDatabase db, string nodeId, Guid call, IEnumerable<Guid> people, IEnumerable<Guid>? sharingScreen = null)
    {
        var ids = people.Select(p => p.ToString("N")).ToList();
        await db.StringSetAsync(CallKey(call, nodeId), ids.Count.ToString(CultureInfo.InvariantCulture), Expiry);
        await db.StringSetAsync(PeopleKey(call, nodeId), string.Join(',', ids), Expiry);
        await db.StringSetAsync(ScreensKey(call, nodeId), string.Join(',', (sharingScreen ?? []).Select(p => p.ToString("N"))), Expiry);
    }
}
