// TEST ONLY. Phase 6 browser test: dotnet run --project tools/CallLab -- [--http 5298] [--udp 50010] [--tcp 50011] [--ip <advertised>] [--listen 0.0.0.0]
// GET /?call=<guid>&name=<name> opens a bare call page; GET /ticket?call=&name= signs a test ticket for this node.
// Then: cd tests/phase0 && node call-browsers.mjs
using System.Globalization;
using System.Security.Cryptography;
using BlueChat.Media;
using BlueChat.MediaNode;

var opts = args.Select((v, i) => (v, i)).Where(x => x.v.StartsWith("--", StringComparison.Ordinal))
    .ToDictionary(x => x.v[2..], x => x.i + 1 < args.Length ? args[x.i + 1] : "");
string Opt(string key, string fallback) => opts.TryGetValue(key, out var v) && v.Length > 0 ? v : fallback;

var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
const string KeyId = "call-lab";
const string NodeId = "call-lab-node";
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
app.MapGet("/ticket", (Guid call, string name, string? perm) =>
{
    var user = Guid.NewGuid();
    var permissions = perm == "listen" ? CallPermissions.None : CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare;
    var now = DateTimeOffset.UtcNow;
    var ticket = CallTicket.Sign(new CallTicketClaims(call, Guid.Empty, user, name, permissions, NodeId, now.ToUnixTimeSeconds(),
        now.Add(CallTicket.Lifetime).ToUnixTimeSeconds(), Guid.NewGuid().ToString("N")), key, KeyId);
    return Results.Json(new { ticket, participant = user.ToString("N") });
});
app.MapGet("/status", (MediaNodeHost host) => Results.Json(host.Rooms.Select(r => new
{
    call = r.CallId,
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
        layerCap = s.Downlink.Cap,
        capLowered = s.Downlink.Lowered,
        capRaised = s.Downlink.Raised,
    }),
})));
Console.WriteLine($"call lab on http://127.0.0.1:{http}/ (node udp {Opt("udp", "50010")} tcp {Opt("tcp", "50011")})");
await app.RunAsync();

internal sealed class StaticKeys(IReadOnlyDictionary<string, ECDsa> keys) : ITicketKeys
{
    public Task<IReadOnlyDictionary<string, ECDsa>> GetAsync(bool refresh, CancellationToken ct) => Task.FromResult(keys);
}
