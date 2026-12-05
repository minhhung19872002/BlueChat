// TEST ONLY: dotnet run --project tools/RecordLab -- <ws url of /media/record> <ticket> <output dir> <seconds>
// Records a call for the given time through the media node's recorder socket and writes one WebM per stream plus manifest.json.
using System.Net.WebSockets;
using System.Text;
using BlueChat.Media.Recording;

if (args.Length != 4)
{
    Console.Error.WriteLine("usage: RecordLab <record ws url> <ticket> <dir> <seconds>");
    return 2;
}

Directory.CreateDirectory(args[2]);
var session = new RecordingSession(name => File.Create(Path.Combine(args[2], name)), DateTimeOffset.UtcNow);
using var socket = new ClientWebSocket();
await socket.ConnectAsync(new Uri($"{args[0]}?ticket={Uri.EscapeDataString(args[1])}"), CancellationToken.None);
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture)));
var buffer = new byte[256 * 1024];
long messages = 0;
// TRACE=1: per stream and second, packets, sequence gaps and VP8 key frames (to tell a stalled sender from a stalled path).
var trace = Environment.GetEnvironmentVariable("TRACE") == "1";
var seen = new Dictionary<string, (long Second, int Packets, int Gaps, int Keys, ushort Last)>();
var assemblers = new Dictionary<string, (Vp8Assembler Assembler, int Frames, long LastTime)>();
var asks = new List<string>();
session.KeyFrameNeeded = (kind, participant) => asks.Add(RecorderProtocol.KeyFrameRequest(kind, participant));
try
{
    while (socket.State == WebSocketState.Open)
    {
        var length = 0;
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), stop.Token);
            length += result.Count;
        }
        while (!result.EndOfMessage);

        if (result.MessageType == WebSocketMessageType.Close)
        {
            break;
        }

        if (result.MessageType == WebSocketMessageType.Text)
        {
            session.Text(Encoding.UTF8.GetString(buffer, 0, length));
        }
        else
        {
            session.Push(buffer.AsSpan(0, length));
            messages++;
            foreach (var ask in asks)
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes(ask), WebSocketMessageType.Text, true, CancellationToken.None);
                if (trace)
                {
                    Console.WriteLine($"  asked: {ask}");
                }
            }

            asks.Clear();
            if (trace && length > 26 + 12)
            {
                var key = $"{buffer[1]}-{new Guid(buffer.AsSpan(2, 16), bigEndian: true).ToString("N")[..6]}";
                var second = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(buffer.AsSpan(18)) / 1_000_000;
                var rtp = buffer.AsSpan(26, length - 26);
                var sequence = System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(rtp[2..]);
                var payload = 12 + 4 * (rtp[0] & 0x0F) + ((rtp[0] & 0x10) != 0 ? 4 + 4 * System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(rtp[(14 + 4 * (rtp[0] & 0x0F))..]) : 0);
                var keyFrame = buffer[1] != 0 && payload + 4 < rtp.Length && (rtp[payload] & 0x10) != 0 && IsVp8Key(rtp[payload..]);
                (long Second, int Packets, int Gaps, int Keys, ushort Last) state = seen.TryGetValue(key, out var s0) ? s0 : (second, 0, 0, 0, (ushort)(sequence - 1));
                if (state.Second != second)
                {
                    var a0 = assemblers.GetValueOrDefault(key);
                    Console.WriteLine($"  t={state.Second}s {key}: {state.Packets} packets, {state.Gaps} gaps, {state.Keys} key frames, {a0.Frames} frames, last rtp time {a0.LastTime}");
                    if (a0.Assembler is not null)
                    {
                        assemblers[key] = (a0.Assembler, 0, a0.LastTime);
                    }
                    state = (second, 0, 0, 0, state.Last);
                }

                state = (state.Second, state.Packets + 1, state.Gaps + ((ushort)(sequence - state.Last) != 1 ? 1 : 0), state.Keys + (keyFrame ? 1 : 0), sequence);
                seen[key] = state;
                if (buffer[1] != 0)
                {
                    var a = assemblers.TryGetValue(key, out var a1) ? a1 : (new Vp8Assembler(), 0, 0L);
                    if (a.Item1.Push(rtp) is { } frame)
                    {
                        a = (a.Item1, a.Item2 + 1, frame.RtpTime);
                    }

                    assemblers[key] = a;
                }
            }
        }
    }
}
catch (OperationCanceledException)
{
    // Time is up.
}

var manifest = session.Finish();
Console.WriteLine($"{messages} packets, {manifest.Streams.Count} streams, {manifest.DurationMs} ms");
foreach (var s in manifest.Streams)
{
    Console.WriteLine($"  {s.Kind} {s.Participant} offset {s.OffsetMs} ms, {s.DurationMs} ms, {s.Frames} frames");
}

if (socket.State == WebSocketState.Open)
{
    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
}

return 0;

// RFC 7741 descriptor, then the VP8 payload header's P bit (0: key frame).
static bool IsVp8Key(ReadOnlySpan<byte> vp8)
{
    var at = 1;
    if ((vp8[0] & 0x80) != 0)
    {
        var x = vp8[1];
        at = 2 + ((x & 0x80) != 0 ? ((vp8[2] & 0x80) != 0 ? 2 : 1) : 0) + ((x & 0x40) != 0 ? 1 : 0) + ((x & 0x30) != 0 ? 1 : 0);
    }

    return at < vp8.Length && (vp8[at] & 0x01) == 0;
}
