// TEST ONLY. Town hall scale (T-189, docs/00 D62): N synthetic view-only attendees join a call through one or more media nodes.
//   dotnet run -c Release --project tools/ViewerLoad -- --call <guid> --edges http://127.0.0.1:5299[,http://…] --viewers 300
//     [--duration 30] [--layer 0] [--ramp 20] [--out out.json]
// Each viewer is what a browser on a view-only ticket is to the node: a WebSocket with an offer (three audio and one video
// receive-only section, BUNDLE, rtcp-mux), ICE as the controlling side (the node is ICE-lite), DTLS client, SRTP. It watches whoever
// is on stage and counts what it can decrypt: packets per kind, VP8 key frames, the longest gap between video packets (a freeze
// shows as a gap over 500 ms). Media is not decoded; a browser presenter (tests/phase0/cascade-browsers.mjs with VIEWERS=0) sends.
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BlueChat.Media.Dtls;
using BlueChat.Media.Ice;
using BlueChat.Media.Srtp;
using BlueChat.Media.Stun;

var opts = args.Select((v, i) => (v, i)).Where(x => x.v.StartsWith("--", StringComparison.Ordinal))
    .ToDictionary(x => x.v[2..], x => x.i + 1 < args.Length ? args[x.i + 1] : "");
string Opt(string key, string fallback) => opts.TryGetValue(key, out var v) && v.Length > 0 ? v : fallback;

var call = Guid.Parse(Opt("call", Guid.Empty.ToString()));
var edges = Opt("edges", "http://127.0.0.1:5299").Split(',', StringSplitOptions.RemoveEmptyEntries);
var viewers = int.Parse(Opt("viewers", "50"), CultureInfo.InvariantCulture);
var duration = TimeSpan.FromSeconds(double.Parse(Opt("duration", "30"), CultureInfo.InvariantCulture));
var layer = int.Parse(Opt("layer", "0"), CultureInfo.InvariantCulture);
var ramp = int.Parse(Opt("ramp", "20"), CultureInfo.InvariantCulture); // viewers started per second
var outFile = Opt("out", "");

using var context = new DtlsContext(DtlsCertificate.Generate(TimeProvider.System, TimeSpan.FromDays(1)));
using var http = new HttpClient();
var results = new ConcurrentBag<ViewerResult>();
var clock = Stopwatch.StartNew();
var tasks = new List<Task>();
for (var i = 0; i < viewers; i++)
{
    var edge = edges[i % edges.Length];
    var name = $"viewer-{i}";
    tasks.Add(Task.Run(async () => results.Add(await new Viewer(context, http, new Uri(edge.TrimEnd('/') + "/"), call, name, layer).RunAsync(duration))));
    if ((i + 1) % ramp == 0)
    {
        await Task.Delay(1000);
    }
}

await Task.WhenAll(tasks);
var all = results.OrderBy(r => int.Parse(r.Name[7..], CultureInfo.InvariantCulture)).ToList();
var connected = all.Where(r => r.Error is null && r.ConnectMs > 0).ToList();
var withVideo = connected.Where(r => r.VideoPackets > 0 && r.KeyFrames > 0).ToList();
var withAudio = connected.Where(r => r.AudioPackets > 0).ToList();
var frozen = withVideo.Where(r => r.LongestVideoGapMs > 500).ToList();
double Pct(IEnumerable<double> values, double p)
{
    var sorted = values.OrderBy(v => v).ToList();
    return sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];
}

var summary = new
{
    viewers, edges, seconds = duration.TotalSeconds, layer, elapsedSeconds = Math.Round(clock.Elapsed.TotalSeconds, 1),
    connected = connected.Count, withVideo = withVideo.Count, withAudio = withAudio.Count, frozen = frozen.Count,
    srtpFailures = all.Sum(r => r.SrtpFailures), srtpFailureKinds = Viewer.Failures,
    connectMs = new { p50 = Pct(connected.Select(r => r.ConnectMs), 0.5), p99 = Pct(connected.Select(r => r.ConnectMs), 0.99) },
    videoPacketsPerViewer = new { p1 = Pct(withVideo.Select(r => (double)r.VideoPackets), 0.01), p50 = Pct(withVideo.Select(r => (double)r.VideoPackets), 0.5) },
    longestGapMs = new { p50 = Pct(withVideo.Select(r => r.LongestVideoGapMs), 0.5), p99 = Pct(withVideo.Select(r => r.LongestVideoGapMs), 0.99) },
    errors = all.Where(r => r.Error is not null).GroupBy(r => r.Error).Select(g => new { error = g.Key, count = g.Count() }),
};
var json = JsonSerializer.Serialize(new { summary, viewers = all }, new JsonSerializerOptions { WriteIndented = true });
if (outFile.Length > 0)
{
    File.WriteAllText(outFile, json);
}

Console.WriteLine(JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
var pass = connected.Count == viewers && withVideo.Count == viewers && withAudio.Count == viewers && frozen.Count == 0;
Console.WriteLine(pass ? "VIEWERS: PASS" : "VIEWERS: FAIL");
return pass ? 0 : 1;

internal sealed record ViewerResult(string Name, string? Error, double ConnectMs, long AudioPackets, long VideoPackets, long KeyFrames,
    double LongestVideoGapMs, long SrtpFailures, IReadOnlyList<double> RefusedAt, IReadOnlyList<double> WatchedAt);

// The DTLS and SRTP sessions are disposed when RunAsync ends (one run per viewer).
#pragma warning disable CA1001
internal sealed partial class Viewer(DtlsContext context, HttpClient http, Uri edge, Guid call, string name, int layer)
#pragma warning restore CA1001
{
    private const int AudioSections = 3;

    /// <summary>Why packets were refused, over all viewers (a replayed retransmission is expected; anything else is not).</summary>
    public static readonly ConcurrentDictionary<string, long> Failures = new();
    private readonly object _sync = new();
    private readonly IceCredentials _local = IceCredentials.Generate();
    private readonly ulong _tieBreaker = BinaryPrimitives.ReadUInt64LittleEndian(Guid.NewGuid().ToByteArray());
    private readonly HashSet<uint> _videoSsrcs = [];
    private readonly Dictionary<long, ulong> _seen = [];
    private readonly List<double> _dupTimes = [];
    private readonly Stopwatch _life = Stopwatch.StartNew();
    private readonly List<double> _watchTimes = [];

    private static ulong HashOf(byte[] packet) => BinaryPrimitives.ReadUInt64LittleEndian(System.Security.Cryptography.SHA256.HashData(packet));
    private DtlsSession? _dtls;
    private SrtpSession? _srtp;
    private IPEndPoint? _remote;
    private string? _remoteUfrag;
    private byte[]? _remoteKey;
    private bool _iceOk;
    private long _audio, _video, _keyFrames, _srtpFailures;
    private long _lastVideoTicks;
    private double _longestGapMs;
    private string? _me;

    [GeneratedRegex(@"a=candidate:\S+ 1 udp \d+ (\S+) (\d+) typ host", RegexOptions.IgnoreCase)]
    private static partial Regex UdpCandidate();

    [GeneratedRegex(@"a=ice-ufrag:(\S+)")]
    private static partial Regex Ufrag();

    [GeneratedRegex(@"a=ice-pwd:(\S+)")]
    private static partial Regex Pwd();

    [GeneratedRegex(@"a=fingerprint:sha-256 (\S+)")]
    private static partial Regex Fingerprint();

    [GeneratedRegex(@"a=mid:(\S+)\r?\n(?:(?!m=).*\r?\n)*?a=ssrc:(\d+) ")]
    private static partial Regex SectionSsrc();

    public async Task<ViewerResult> RunAsync(TimeSpan duration)
    {
        var started = Stopwatch.StartNew();
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        using var socket = new ClientWebSocket();
        using var stop = new CancellationTokenSource();
        double connectMs = 0;
        try
        {
            var ticket = await http.GetFromJsonAsync<TicketReply>(new Uri(edge, $"ticket?call={call}&name={name}&perm=view"))
                ?? throw new InvalidOperationException("no_ticket");
            _me = ticket.participant;
            var signal = new Uri(edge.ToString().Replace("http", "ws", StringComparison.Ordinal) + $"media/ws?ticket={Uri.EscapeDataString(ticket.ticket)}");
            await socket.ConnectAsync(signal, CancellationToken.None);
            await SendAsync(socket, new { v = 1, type = "offer", sdp = Offer() });
            var signalling = ReadSignalsAsync(socket, stop.Token);
            while (_remote is null && started.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(20);
            }

            if (_remote is null)
            {
                return Result(_signalError ?? (socket.State != WebSocketState.Open ? "closed_" + socket.CloseStatusDescription : "no_answer"), 0);
            }

            var receiving = ReceiveAsync(udp, stop.Token);
            _dtls = new DtlsSession(context, DtlsRole.Client, _fingerprint!);
            var nextCheck = TimeSpan.Zero;
            while (started.Elapsed < TimeSpan.FromSeconds(20) && _srtp is null)
            {
                if (started.Elapsed >= nextCheck)
                {
                    await CheckAsync(udp);
                    nextCheck = started.Elapsed + TimeSpan.FromMilliseconds(_iceOk ? 2000 : 200);
                }

                lock (_sync)
                {
                    if (_iceOk && _dtls.State == DtlsState.New)
                    {
                        _dtls.Start();
                    }

                    _dtls.HandleTimeout();
                }

                await FlushDtlsAsync(udp);
                await Task.Delay(10);
                if (_dtls.State == DtlsState.Failed)
                {
                    return Result("dtls_" + _dtls.FailureReason, 0);
                }
            }

            if (_srtp is null)
            {
                return Result(_iceOk ? "dtls_timeout" : "ice_timeout", 0);
            }

            connectMs = started.Elapsed.TotalMilliseconds;
            var until = started.Elapsed + duration;
            while (started.Elapsed < until)
            {
                // VIEWER_REWATCH=1: the same watch again every round (what a browser does whenever the roster changes).
                if (Rewatch && _stage is { Count: > 0 } stage)
                {
                    await SendAsync(socket, new { v = 1, type = "watch", participants = stage, layers = stage.Select(_ => layer) });
                }

                // Consent (RFC 7675): a check every few seconds keeps the node sending.
                await CheckAsync(udp);
                // Video but no key frame yet (its first packets came before this side's DTLS finished): ask, as a browser does.
                if (_keyFrames == 0 && _lastVideoSsrc != 0)
                {
                    await SendPliAsync(udp, _lastVideoSsrc);
                }

                await Task.Delay(TimeSpan.FromSeconds(2));
            }

            await stop.CancelAsync();
            await Task.WhenAny(Task.WhenAll(receiving, signalling), Task.Delay(1000));
            return Result(null, connectMs);
        }
        catch (Exception error) when (error is HttpRequestException or WebSocketException or InvalidOperationException or SocketException)
        {
            return Result(error.GetType().Name + ": " + error.Message, connectMs);
        }
        finally
        {
            await stop.CancelAsync();
            if (socket.State == WebSocketState.Open)
            {
                try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch (WebSocketException) { }
            }

            _dtls?.Dispose();
            _srtp?.Dispose();
        }
    }

    private string? _fingerprint;
    private string? _signalError;
    private bool _watched;
    private List<string>? _stage;
    private uint _lastVideoSsrc;
    private readonly uint _ownSsrc = (uint)Random.Shared.Next(1, int.MaxValue);
    private static readonly bool Rewatch = Environment.GetEnvironmentVariable("VIEWER_REWATCH") == "1";

    /// <summary>VIEWER_WATCH_ONCE=1: watch only on the first roster (a browser watches again whenever the roster changes).</summary>
    private static readonly bool OnceOnly = Environment.GetEnvironmentVariable("VIEWER_WATCH_ONCE") == "1";

    private ViewerResult Result(string? error, double connectMs) =>
        new(name, error, Math.Round(connectMs, 1), _audio, _video, _keyFrames, Math.Round(_longestGapMs, 1), _srtpFailures,
            _dupTimes.Distinct().Take(40).ToList(), _watchTimes.ToList());

    private string Offer()
    {
        var sb = new StringBuilder();
        sb.Append("v=0\r\no=- ").Append(Random.Shared.NextInt64(1, long.MaxValue)).Append(" 2 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\n");
        sb.Append("a=group:BUNDLE ").AppendJoin(' ', Enumerable.Range(0, AudioSections + 1)).Append("\r\na=msid-semantic: WMS\r\n");
        void Common(int mid, string direction)
        {
            sb.Append("c=IN IP4 0.0.0.0\r\na=rtcp:9 IN IP4 0.0.0.0\r\n");
            sb.Append("a=ice-ufrag:").Append(_local.Ufrag).Append("\r\na=ice-pwd:").Append(_local.Pwd).Append("\r\n");
            sb.Append("a=fingerprint:sha-256 ").Append(context.Certificate.Fingerprint).Append("\r\na=setup:actpass\r\n");
            sb.Append("a=mid:").Append(mid).Append("\r\na=extmap:4 urn:ietf:params:rtp-hdrext:sdes:mid\r\n");
            sb.Append("a=").Append(direction).Append("\r\na=rtcp-mux\r\na=rtcp-rsize\r\n");
        }

        for (var mid = 0; mid < AudioSections; mid++)
        {
            sb.Append("m=audio 9 UDP/TLS/RTP/SAVPF 111\r\n");
            Common(mid, "recvonly");
            sb.Append("a=rtpmap:111 opus/48000/2\r\na=fmtp:111 minptime=10;useinbandfec=1\r\n");
        }

        sb.Append("m=video 9 UDP/TLS/RTP/SAVPF 96 97\r\n");
        Common(AudioSections, "recvonly");
        sb.Append("a=rtpmap:96 VP8/90000\r\na=rtcp-fb:96 ccm fir\r\na=rtcp-fb:96 nack\r\na=rtcp-fb:96 nack pli\r\n");
        sb.Append("a=rtpmap:97 rtx/90000\r\na=fmtp:97 apt=96\r\n");
        return sb.ToString();
    }

    private async Task ReadSignalsAsync(ClientWebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[256 * 1024];
        try
        {
            while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                var length = 0;
                ValueWebSocketReceiveResult received;
                do
                {
                    received = await socket.ReceiveAsync(buffer.AsMemory(length), ct);
                    length += received.Count;
                }
                while (!received.EndOfMessage);

                if (received.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                using var doc = JsonDocument.Parse(buffer.AsMemory(0, length));
                var root = doc.RootElement;
                switch (root.GetProperty("type").GetString())
                {
                    case "answer":
                        var sdp = root.GetProperty("sdp").GetString()!;
                        var candidate = UdpCandidate().Match(sdp);
                        _remoteUfrag = Ufrag().Match(sdp).Groups[1].Value;
                        _remoteKey = StunCredentials.ShortTermKey(Pwd().Match(sdp).Groups[1].Value);
                        _fingerprint = Fingerprint().Match(sdp).Groups[1].Value;
                        _remote = new IPEndPoint(IPAddress.Parse(candidate.Groups[1].Value), int.Parse(candidate.Groups[2].Value, CultureInfo.InvariantCulture));
                        break;
                    case "roster":
                        // Watch whoever is on stage (a view-only attendee sees only people who may send, and itself).
                        var stage = root.GetProperty("participants").EnumerateArray().Select(p => p.GetProperty("id").GetString()!)
                            .Where(id => id != _me).Take(1).ToList();
                        _stage = stage;
                        if (stage.Count > 0 && (!OnceOnly || !_watched))
                        {
                            _watched = true;
                            _watchTimes.Add(Math.Round(_life.Elapsed.TotalSeconds, 1));
                            await SendAsync(socket, new { v = 1, type = "watch", participants = stage, layers = stage.Select(_ => layer) });
                        }

                        break;
                    case "error":
                        _signalError = "node_" + root.GetProperty("code").GetString();
                        break;
                    case "slots":
                        lock (_sync)
                        {
                            foreach (var slot in root.GetProperty("video").EnumerateArray())
                            {
                                _videoSsrcs.Add(slot.GetProperty("ssrc").GetUInt32());
                            }
                        }

                        break;
                }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException) { }
        catch (Exception error) when (error is FormatException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            _signalError = "signal_" + error.GetType().Name;
        }
    }

    private async Task CheckAsync(UdpClient udp)
    {
        if (_remote is null || _remoteKey is null)
        {
            return;
        }

        var buffer = new byte[256];
        Span<byte> id = stackalloc byte[12];
        StunWriter.NewTransactionId(id);
        var writer = new StunWriter(buffer, StunMethod.Binding, StunClass.Request, id);
        writer.AddString(StunAttr.Username, _remoteUfrag + ":" + _local.Ufrag);
        writer.AddUInt32(StunAttr.Priority, 0x7E7F00FF);
        writer.AddUInt64(StunAttr.IceControlling, _tieBreaker);
        writer.AddFlag(StunAttr.UseCandidate);
        writer.AddMessageIntegrity(_remoteKey);
        writer.AddFingerprint();
        var length = writer.Length;
        await udp.SendAsync(buffer.AsMemory(0, length), _remote);
    }

    private async Task FlushDtlsAsync(UdpClient udp)
    {
        IReadOnlyList<byte[]> outgoing;
        lock (_sync)
        {
            outgoing = _dtls!.TakeOutgoing();
        }

        foreach (var datagram in outgoing)
        {
            await udp.SendAsync(datagram, _remote);
        }
    }

    private async Task ReceiveAsync(UdpClient udp, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var received = await udp.ReceiveAsync(ct);
                var data = received.Buffer;
                if (data.Length == 0)
                {
                    continue;
                }

                var first = data[0];
                if (first < 2)
                {
                    // STUN: a success response to our check means the path works.
                    if (StunMessage.TryParse(data, out var message) == StunParseError.None && message.Class == StunClass.SuccessResponse)
                    {
                        _iceOk = true;
                    }
                }
                else if (first is >= 20 and <= 63)
                {
                    lock (_sync)
                    {
                        _dtls?.Receive(data);
                        if (_dtls is { State: DtlsState.Connected, Keys: { } keys } && _srtp is null)
                        {
                            _srtp = new SrtpSession(keys);
                        }
                    }

                    await FlushDtlsAsync(udp);
                }
                else if (first is >= 128 and <= 191)
                {
                    Media(data);
                }
            }
        }
        catch (Exception error) when (error is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private void Media(byte[] packet)
    {
        lock (_sync)
        {
            if (_srtp is null)
            {
                return;
            }

            // RTCP (rtcp-mux, RFC 5761): payload types 192–223 in the second octet.
            if (packet.Length > 1 && packet[1] is >= 192 and <= 223)
            {
                if (_srtp.UnprotectRtcp(packet, out _) is var rtcp and not SrtpResult.Ok)
                {
                    _srtpFailures++;
                    Failures.AddOrUpdate("rtcp " + rtcp, 1, (_, n) => n + 1);
                }

                return;
            }

            var protectedHash = HashOf(packet);
            if (_srtp.UnprotectRtp(packet, out var length) is var rtp and not SrtpResult.Ok)
            {
                _srtpFailures++;
                // A refused packet seen before is a duplicate the node sent; one never seen is older than the replay window.
                var key = ((long)BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8)) << 16) | BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2));
                var same = _seen.TryGetValue(key, out var hash) && hash == HashOf(packet);
                _dupTimes.Add(Math.Round(_life.Elapsed.TotalSeconds, 1));
                Failures.AddOrUpdate($"rtp pt {packet[1] & 0x7F} {rtp} {(_seen.ContainsKey(key) ? same ? "same packet again" : "same number, other packet" : "old")}",
                    1, (_, n) => n + 1);
                return;
            }

            _seen[((long)BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8)) << 16) | BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2))] = protectedHash;
            var pt = packet[1] & 0x7F;
            if (pt == 111)
            {
                _audio++;
                return;
            }

            if (pt != 96)
            {
                return; // retransmissions
            }

            _video++;
            _lastVideoSsrc = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8));
            var now = Stopwatch.GetTimestamp();
            if (_lastVideoTicks != 0)
            {
                _longestGapMs = Math.Max(_longestGapMs, Stopwatch.GetElapsedTime(_lastVideoTicks, now).TotalMilliseconds);
            }

            _lastVideoTicks = now;
            if (IsVp8KeyFrameStart(packet.AsSpan(0, length)))
            {
                _keyFrames++;
            }
        }
    }

    /// <summary>The first packet of a VP8 key frame (RFC 7741 §4.2–4.3): S bit, partition 0, and P bit 0 in the payload header.</summary>
    private static bool IsVp8KeyFrameStart(ReadOnlySpan<byte> rtp)
    {
        var offset = 12 + 4 * (rtp[0] & 0x0F);
        if ((rtp[0] & 0x10) != 0 && rtp.Length >= offset + 4)
        {
            offset += 4 + 4 * BinaryPrimitives.ReadUInt16BigEndian(rtp[(offset + 2)..]);
        }

        var end = rtp.Length - ((rtp[0] & 0x20) != 0 ? rtp[^1] : 0);
        if (offset >= end)
        {
            return false;
        }

        var descriptor = rtp[offset];
        if ((descriptor & 0x10) == 0 || (descriptor & 0x0F) != 0)
        {
            return false;
        }

        offset++;
        if ((descriptor & 0x80) != 0 && offset < end)
        {
            var extension = rtp[offset++];
            if ((extension & 0x80) != 0 && offset < end)
            {
                offset += (rtp[offset] & 0x80) != 0 ? 2 : 1;
            }

            if ((extension & 0x40) != 0) offset++;
            if ((extension & 0x30) != 0) offset++;
        }

        return offset < end && (rtp[offset] & 0x01) == 0;
    }

    /// <summary>RTCP PLI (RFC 4585 §6.3.1) for the slot's stream, over SRTCP.</summary>
    private async Task SendPliAsync(UdpClient udp, uint mediaSsrc)
    {
        var buffer = new byte[12 + 64];
        buffer[0] = 0x81; // V=2, FMT=1
        buffer[1] = 206;
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(2), 2);
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(4), _ownSsrc);
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(8), mediaSsrc);
        int length;
        lock (_sync)
        {
            if (_srtp is null || _srtp.ProtectRtcp(buffer, 12, out length) != SrtpResult.Ok)
            {
                return;
            }
        }

        await udp.SendAsync(buffer.AsMemory(0, length), _remote);
    }

    private static Task SendAsync(ClientWebSocket socket, object message) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

    private sealed record TicketReply(string ticket, string participant);
}
