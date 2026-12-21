using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using BlueChat.Infrastructure.Storage;
using BlueChat.Media.Recording;

namespace BlueChat.Recorder;

/// <summary>Configuration of a recorder from BC_RECORDER_* (and the shared S3 / Valkey settings).</summary>
public sealed record RecorderSettings(string RecorderId, int Capacity, string WorkDirectory, string Bucket)
{
    public static RecorderSettings Load(IConfiguration config) => new(
        config["BC_RECORDER_ID"] ?? throw new InvalidOperationException("Required environment variable BC_RECORDER_ID is not set. See deploy/.env.example."),
        int.TryParse(config["BC_RECORDER_CAPACITY"], out var capacity) ? capacity : 20,
        config["BC_RECORDER_DIR"] ?? Path.Combine(Path.GetTempPath(), "bluechat-recorder"),
        config["BC_S3_BUCKET_RECORDINGS"] ?? "bc-recordings");
}

/// <summary>
/// One recording (spec §6.7, docs/00 D44): connects to the node's recorder socket with the Record ticket, writes every stream
/// with <see cref="RecordingSession"/> into a working folder until told to stop or the call ends, then puts the files and the
/// manifest into the bucket under the recording and reports ready — or failed, with why. The folder is removed either way.
/// </summary>
public sealed class RecordingJob(RecorderCommand command, RecorderSettings settings, IObjectStore store,
    Func<Uri, CancellationToken, Task<WebSocket>> connect, Func<RecorderEvent, Task> report, TimeProvider clock, ILogger log, TimeSpan? connectWindow = null,
    RecordingLimits? limits = null)
{
    private readonly RecordingLimits _limits = limits ?? RecordingLimits.Default;

    /// <summary>S3 parts of 8 MB (S3 wants at least 5 MB per part except the last).</summary>
    private const int PartSize = 8 * 1024 * 1024;

    /// <summary>
    /// A meeting that records automatically starts its recording as the first organiser or presenter gets a ticket, a moment
    /// before they reach the node: the node refuses until the room is open, so the recorder tries again for a short while.
    /// </summary>
    public static readonly TimeSpan ConnectWindow = TimeSpan.FromSeconds(20);

    private async Task<WebSocket> ConnectAsync(CancellationToken stop)
    {
        var uri = new Uri($"{command.Url}?ticket={Uri.EscapeDataString(command.Ticket ?? "")}");
        var until = clock.GetUtcNow() + (connectWindow ?? ConnectWindow);
        while (true)
        {
            try
            {
                return await connect(uri, stop);
            }
            catch (WebSocketException) when (clock.GetUtcNow() < until && !stop.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), clock, stop);
            }
        }
    }

    public async Task RunAsync(CancellationToken stop)
    {
        var folder = Path.Combine(settings.WorkDirectory, command.RecordingId.ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var session = new RecordingSession(name => File.Create(Path.Combine(folder, name)), clock.GetUtcNow()) { AudioOnly = command.AudioOnly };
            bool continues;
            using (var socket = await ConnectAsync(stop))
            {
                continues = await ReceiveAsync(socket, session, stop);
            }

            var manifest = session.Finish();
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                await UploadAsync(file, CancellationToken.None);
            }

            await report(new RecorderEvent(RecorderProtocol.Version, RecordingOutcome.Ready, command.RecordingId, command.TenantId, manifest.DurationMs,
                JsonSerializer.Serialize(manifest), Continues: continues));
        }
        catch (Exception error) when (error is WebSocketException or IOException or HttpRequestException or InvalidOperationException)
        {
            log.LogWarning(error, "Recording {Recording} failed", command.RecordingId);
            await report(new RecorderEvent(RecorderProtocol.Version, RecordingOutcome.Failed, command.RecordingId, command.TenantId, Error: error.Message));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Until the node closes (the call ended), the API says stop, or the recording reaches its limits (T-662: true, a new one
    /// takes over); a stop or the limit closes the socket politely.</summary>
    private async Task<bool> ReceiveAsync(WebSocket socket, RecordingSession session, CancellationToken stop)
    {
        using var tooLong = new CancellationTokenSource(_limits.MaxLength, clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, tooLong.Token);
        var received = 0L;
        var full = false;
        var buffer = new byte[256 * 1024];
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
                    if (length == buffer.Length)
                    {
                        Array.Resize(ref buffer, buffer.Length * 2);
                    }

                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), either.Token);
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
                }

                foreach (var ask in asks)
                {
                    await socket.SendAsync(Encoding.UTF8.GetBytes(ask), WebSocketMessageType.Text, true, either.Token);
                }

                asks.Clear();
                received += length;
                if (received >= _limits.MaxBytes)
                {
                    full = true;
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (either.IsCancellationRequested)
        {
            full = !stop.IsCancellationRequested;
        }

        if ((full || stop.IsCancellationRequested) && socket.State == WebSocketState.Open)
        {
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, full ? "limit" : "stopped", CancellationToken.None);
        }

        return full;
    }

    private async Task UploadAsync(string path, CancellationToken ct)
    {
        var name = Path.GetFileName(path);
        var key = RecorderProtocol.ObjectKey(command.TenantId, command.RecordingId, name);
        var type = name.EndsWith(".json", StringComparison.Ordinal) ? "application/json" : "video/webm";
        var length = new FileInfo(path).Length;
        await using var file = File.OpenRead(path);
        if (length <= PartSize)
        {
            var bytes = new byte[length];
            await file.ReadExactlyAsync(bytes, ct);
            await store.PutAsync(settings.Bucket, key, bytes, type, ct);
            return;
        }

        var upload = await store.StartMultipartAsync(settings.Bucket, key, type, ct);
        try
        {
            var parts = new List<UploadedPart>();
            var chunk = new byte[PartSize];
            int read;
            while ((read = await file.ReadAtLeastAsync(chunk, chunk.Length, throwOnEndOfStream: false, ct)) > 0)
            {
                parts.Add(await store.UploadPartAsync(settings.Bucket, key, upload, parts.Count + 1, chunk.AsMemory(0, read), ct));
            }

            await store.CompleteMultipartAsync(settings.Bucket, key, upload, parts, ct);
        }
        catch
        {
            await store.AbortMultipartAsync(settings.Bucket, key, upload, CancellationToken.None);
            throw;
        }
    }
}
