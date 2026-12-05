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
            session.Hello(Encoding.UTF8.GetString(buffer, 0, length));
        }
        else
        {
            session.Push(buffer.AsSpan(0, length));
            messages++;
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
