// TEST ONLY. Phase 6 browser test: dotnet run --project tools/CallLab -- [--http 5298] [--udp 50010] [--tcp 50011] [--ip <advertised>] [--listen 0.0.0.0] [--bwe-trace <dir>]
// GET /?call=<guid>&name=<name> opens a bare call page; GET /ticket?call=&name= signs a test ticket for this node.
// Then: cd tests/phase0 && node call-browsers.mjs
// Cascading (docs/00 D62), two labs sharing a signing key: --node <id> --key <pem file> on both; the edge also gets
// --origin ws://127.0.0.1:5298 --origin-node <origin id>, and its tickets name the origin (node cascade-browsers.mjs).
using System.Globalization;
using System.Security.Cryptography;
using BlueChat.Media;
using BlueChat.MediaNode;

var opts = args.Select((v, i) => (v, i)).Where(x => x.v.StartsWith("--", StringComparison.Ordinal))
    .ToDictionary(x => x.v[2..], x => x.i + 1 < args.Length ? args[x.i + 1] : "");
string Opt(string key, string fallback) => opts.TryGetValue(key, out var v) && v.Length > 0 ? v : fallback;

var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
if (Opt("key", "") is { Length: > 0 } keyFile)
{
    // Labs sharing one key trust each other's tickets (an edge's relay ticket is checked by the origin).
    if (File.Exists(keyFile))
    {
        key.ImportFromPem(File.ReadAllText(keyFile));
    }
    else
    {
        File.WriteAllText(keyFile, key.ExportPkcs8PrivateKeyPem());
    }
}

const string KeyId = "call-lab";
var NodeId = Opt("node", "call-lab-node");
var originUrl = Opt("origin", "");
var originNode = Opt("origin-node", "call-lab-node");
var http = int.Parse(Opt("http", "5298"), CultureInfo.InvariantCulture);
var app = MediaNodeApp.Build([], builder =>
{
    builder.WebHost.UseUrls($"http://{Opt("listen", "127.0.0.1")}:{http}");
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["BC_MEDIA_NODE_ID"] = NodeId,
        ["BC_MEDIA_PUBLIC_IP"] = Opt("ip", MediaNodeHost.PrimaryAddress().ToString()),
        ["BC_MEDIA_UDP_PORT"] = Opt("udp", "50010"),
        ["BC_MEDIA_TCP_PORT"] = Opt("tcp", "50011"),
        ["BC_MEDIA_TICKET_KEYS_URL"] = "http://unused.invalid/",
        ["BC_MEDIA_SIGNAL_URL"] = $"ws://127.0.0.1:{http}/media/ws",
    });
    builder.Services.AddSingleton(new TicketKeysOverride(new StaticKeys(new Dictionary<string, ECDsa> { [KeyId] = key })));
});

app.MapGet("/", () => Results.Content(CallLabPage.Html, "text/html; charset=utf-8"));
app.MapGet("/ticket", (HttpContext http, MediaNodeHost host, Guid call, string name, string? perm, Guid? user) =>
{
    // ?user= signs again for the same person (a client reconnecting); the web lab page fetches it cross-origin.
    http.Response.Headers.AccessControlAllowOrigin = "*";
    var who = user ?? Guid.NewGuid();
    var permissions = perm == "listen" ? CallPermissions.None : perm == "record" ? CallPermissions.Record : perm == "view" ? CallPermissions.React
        : CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare | CallPermissions.React | CallPermissions.RealTimeText | CallPermissions.Annotate | CallPermissions.Comment
        | (perm == "moderate" ? CallPermissions.Moderate : perm == "together" ? CallPermissions.ShareTogether : CallPermissions.None);
    var now = DateTimeOffset.UtcNow;
    // An edge lab: tell this node where to relay the call from, with a Relay ticket for the origin, as the API does over
    // Valkey (docs/00 D62).
    if (originUrl.Length > 0)
    {
        var relay = CallTicket.Sign(new CallTicketClaims(call, Guid.Empty, Guid.Empty, "relay:" + NodeId, CallPermissions.Relay, originNode, now.ToUnixTimeSeconds(),
            now.Add(CallTicket.RelayLifetime).ToUnixTimeSeconds(), Guid.NewGuid().ToString("N")), key, KeyId);
        host.Apply(new NodeCommand(call, NodeAction.Upstream, Upstream: originUrl.TrimEnd('/') + MediaNodeHost.RelayPath, Ticket: relay));
    }

    var ticket = CallTicket.Sign(new CallTicketClaims(call, Guid.Empty, who, name, permissions, NodeId, now.ToUnixTimeSeconds(),
        now.Add(CallTicket.Lifetime).ToUnixTimeSeconds(), Guid.NewGuid().ToString("N")), key, KeyId);
    return Results.Json(new { ticket, participant = who.ToString("N") });
});
app.MapGet("/status", (MediaNodeHost host) => Results.Json(host.Rooms.Select(r => new
{
    call = r.CallId,
    relays = r.Relays.Select(t => new { t.Id, t.Packets }),
    upstream = r.Upstream is { } u ? new { u.Url, u.Connected, u.Packets } : null,
    participants = r.Sessions.Select(s => new
    {
        id = s.Participant.Id,
        name = s.DisplayName,
        state = s.Transport.State.ToString(),
        received = s.Received,
        sent = s.Sent,
        retransmitted = s.Retransmitted,
        srtpRejected = s.Transport.SrtpRejectedCount,
        upstream = s.UpstreamStats().Select(u => new { u.Ssrc, u.Received, u.Lost, u.MissingNow }),
        videoSlotSwitches = s.Participant.VideoSlotList.Select(v => v.Switches),
        estimate = s.Bwe.Estimate,
        overuses = s.Bwe.Overuses,
        jitterIgnored = s.Bwe.JitterIgnored,
        queueMs = s.Bwe.QueueDelayMs,
        delayBitrate = s.Bwe.DelayBitrate,
        lossBitrate = s.Bwe.LossBitrate,
        acked = s.Bwe.AckedBitrate,
        desired = s.Desired,
        decreases = s.Bwe.Decreases,
        probesRaised = s.Bwe.ProbesRaised,
        probePackets = s.ProbePackets,
        allocated = s.Participant.Allocated,
        allocations = s.Downlink.History,
    }),
})));
// --bwe-trace <dir>: every packet the downstream estimator resolves, one CSV per participant, to replay in
// tests/BlueChat.Media.Tests (sequence, sent µs, arrival µs or -1, size, probe cluster).
if (Opt("bwe-trace", "") is { Length: > 0 } traceDir)
{
    Directory.CreateDirectory(traceDir);
    var traced = new HashSet<DownstreamBwe>();
    _ = Task.Run(async () =>
    {
        var host = app.Services.GetRequiredService<MediaNodeHost>();
        while (true)
        {
            foreach (var session in host.Rooms.SelectMany(r => r.Sessions))
            {
                if (traced.Add(session.Bwe))
                {
                    var writer = new StreamWriter(Path.Combine(traceDir, $"bwe-{session.DisplayName}.csv")) { AutoFlush = true };
                    session.Bwe.TracePacket = (seq, sent, arrival, size, cluster) =>
                        writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{seq},{sent},{arrival},{size},{cluster}"));
                }
            }

            await Task.Delay(200);
        }
    });
}

Console.WriteLine($"call lab on http://127.0.0.1:{http}/ (node udp {Opt("udp", "50010")} tcp {Opt("tcp", "50011")})");
await app.RunAsync();

internal sealed class StaticKeys(IReadOnlyDictionary<string, ECDsa> keys) : ITicketKeys
{
    public Task<IReadOnlyDictionary<string, ECDsa>> GetAsync(bool refresh, CancellationToken ct) => Task.FromResult(keys);
}
