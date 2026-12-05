// TEST ONLY: dotnet run --project tools/WebmMux -- <frames.json> <out.webm>
// frames.json: { "kind": "video" | "audio", "width": 640, "height": 360, "frames": [{ "t": ms, "key": bool, "data": base64 }] }
using System.Text.Json;
using BlueChat.Media.Recording;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: WebmMux <frames.json> <out.webm>");
    return 2;
}

using var json = JsonDocument.Parse(File.ReadAllText(args[0]));
var root = json.RootElement;
WebmTrack track = root.GetProperty("kind").GetString() == "video"
    ? new Vp8Track(root.GetProperty("width").GetInt32(), root.GetProperty("height").GetInt32())
    : new OpusTrack();
using var output = File.Create(args[1]);
var writer = new WebmWriter(output, track);
var frames = root.GetProperty("frames").EnumerateArray().ToList();
foreach (var frame in frames)
{
    writer.Write(frame.GetProperty("t").GetInt64(), frame.GetProperty("key").GetBoolean(), Convert.FromBase64String(frame.GetProperty("data").GetString()!));
}

writer.Finish(track is Vp8Track ? 33 : 20);
Console.WriteLine($"{frames.Count} frames → {output.Length} bytes");
return 0;
