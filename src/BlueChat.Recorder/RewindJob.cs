using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using BlueChat.Infrastructure.Storage;
using BlueChat.Media.Recording;

namespace BlueChat.Recorder;

/// <summary>
/// A town hall kept while it goes on, so that its audience can rewind (T-1020, docs/00 D158): what the node sends of the audience's view, cut into parts of
/// <see cref="RecorderCommand.PartSeconds"/>. Each part is a small recording of its own (its files and manifest under <c>part-N/</c>) and is in the bucket
/// a moment after it ends; <c>index.json</c> then names it. Nothing of it stays: when the event ends or it is told to stop, every object is deleted again.
/// </summary>
public sealed class RewindJob(RecorderCommand command, RecorderSettings settings, IObjectStore store, Func<CancellationToken, Task<WebSocket>> connect,
    TimeProvider clock, ILogger log)
{
    private readonly List<string> _stored = [];
    private readonly List<RewindPart> _parts = [];

    /// <summary>What was said last of each kind: a new part begins from there.</summary>
    private readonly Dictionary<string, JsonElement> _said = new(StringComparer.Ordinal);
    private long _first = -1;
    private long _now;

    public async Task RunAsync(CancellationToken stop)
    {
        var folder = Path.Combine(settings.WorkFolder, command.RecordingId.ToString("N"));
        var startedAt = clock.GetUtcNow();
        var storing = Task.CompletedTask;
        try
        {
            using var socket = await connect(stop);
            for (var number = 0; ; number++)
            {
                var part = Directory.CreateDirectory(Path.Combine(folder, $"part-{number}")).FullName;
                var session = new RecordingSession(name => File.Create(Path.Combine(part, name)), clock.GetUtcNow());
                foreach (var said in _said.Values)
                {
                    session.Text(AtNow(said));
                }

                var from = _now;
                bool goesOn;
                try
                {
                    goesOn = await ReceiveAsync(socket, session, stop);
                }
                finally
                {
                    session.Finish(); // its files are closed, however it ended
                }

                if (!goesOn)
                {
                    break; // over: the last part is not needed any more
                }

                // Stored beside the next part being taken, one after the other. It lasts to where the next begins, whoever was silent at its end.
                var (n, before) = (number, storing);
                storing = StoreAsync(before, part, new RewindPart(n, Math.Max(0, from - _first) / 1000, (_now - Math.Max(from, _first)) / 1000), startedAt);
            }
        }
        catch (Exception error) when (error is WebSocketException or IOException or InvalidOperationException or OperationCanceledException)
        {
            log.LogWarning(error, "Keeping call {Call} for rewinding ended early", command.CallId);
        }
        finally
        {
            await storing;
            await ForgetAsync();
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    /// <summary>One part; false when the call or the event ended, or the connection broke.</summary>
    private async Task<bool> ReceiveAsync(WebSocket socket, RecordingSession session, CancellationToken stop)
    {
        var asks = new List<string>();
        session.KeyFrameNeeded = (kind, participant) => asks.Add(RecorderProtocol.KeyFrameRequest(kind, participant));
        var began = clock.GetTimestamp();
        var buffer = new byte[256 * 1024];
        while (clock.GetElapsedTime(began) < TimeSpan.FromSeconds(command.PartSeconds))
        {
            var length = 0;
            WebSocketReceiveResult result;
            do
            {
                if (length == buffer.Length)
                {
                    Array.Resize(ref buffer, buffer.Length * 2);
                }

                result = await RecordingJob.OverSocketAsync(socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), stop));
                length += result.Count;
            }
            while (!result.EndOfMessage);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return false;
            }

            if (result.MessageType == WebSocketMessageType.Text)
            {
                var text = Encoding.UTF8.GetString(buffer, 0, length);
                using var message = JsonDocument.Parse(text);
                if (message.RootElement.TryGetProperty("type", out var type))
                {
                    _said[type.GetString() ?? ""] = message.RootElement.Clone();
                }

                if (message.RootElement.TryGetProperty("at", out var at))
                {
                    Reach(at.GetInt64());
                }

                session.Text(text);
            }
            else
            {
                if (length >= 26)
                {
                    Reach(BinaryPrimitives.ReadInt64BigEndian(buffer.AsSpan(18)));
                }

                session.Push(buffer.AsSpan(0, length));
            }

            foreach (var ask in asks)
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes(ask), WebSocketMessageType.Text, true, stop);
            }

            asks.Clear();
        }

        return true;
    }

    private void Reach(long micros)
    {
        _now = Math.Max(_now, micros);
        _first = _first < 0 ? micros : _first;
    }

    /// <summary>What was said, as if said now: the new part's time starts here.</summary>
    private string AtNow(JsonElement said) => JsonSerializer.Serialize(said.EnumerateObject()
        .ToDictionary(p => p.Name, p => p.NameEquals("at") ? JsonSerializer.SerializeToElement(_now) : p.Value));

    private async Task StoreAsync(Task before, string folder, RewindPart part, DateTimeOffset startedAt)
    {
        await before;
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder))
            {
                await PutAsync($"part-{part.Number}/{Path.GetFileName(path)}", await File.ReadAllBytesAsync(path),
                    path.EndsWith(".json", StringComparison.Ordinal) ? "application/json" : "video/webm");
            }

            _parts.Add(part);
            await PutAsync(RewindIndex.File, JsonSerializer.SerializeToUtf8Bytes(new RewindIndex(1, startedAt, _parts), RecorderProtocol.Json), "application/json");
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            // A part the store did not take is missing from the index: the player goes from the one before to the one after.
            log.LogWarning(error, "Part {Part} of call {Call} could not be kept for rewinding", part.Number, command.CallId);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private async Task PutAsync(string file, byte[] content, string type)
    {
        var key = RecorderProtocol.ObjectKey(command.TenantId, command.RecordingId, file);
        if (!_stored.Contains(key))
        {
            _stored.Add(key);
        }

        await store.PutAsync(settings.Bucket, key, content, type, CancellationToken.None);
    }

    /// <summary>The index first, so nobody is sent to a part that is going.</summary>
    private async Task ForgetAsync()
    {
        foreach (var key in _stored.OrderByDescending(key => key.EndsWith(RewindIndex.File, StringComparison.Ordinal)))
        {
            try
            {
                await store.DeleteAsync(settings.Bucket, key, CancellationToken.None);
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
            {
                log.LogWarning(error, "{Key}, kept for rewinding, could not be deleted", key);
            }
        }
    }
}
