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

    /// <summary>This recorder's own folder: what is in it when it starts was left by a crash.</summary>
    public string WorkFolder => Path.Combine(WorkDirectory, RecorderId);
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

    /// <summary>A recording whose connection broke sooner than this is not followed by a new one.</summary>
    public static readonly TimeSpan WorthContinuing = TimeSpan.FromSeconds(10);

    /// <summary>How long to wait before each new try to store a file.</summary>
    public IReadOnlyList<TimeSpan> UploadAgainAfter { get; init; } = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    /// <summary>The recorder itself is going away, nobody asked for the recording to end: another one takes over.</summary>
    public bool Interrupted { get; set; }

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
        if (command.PartSeconds > 0)
        {
            await new RewindJob(command, settings, store, ConnectAsync, clock, log).RunAsync(stop);
            return;
        }

        var folder = Path.Combine(settings.WorkFolder, command.RecordingId.ToString("N"));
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
                await UploadPatientlyAsync(file);
            }

            await report(new RecorderEvent(RecorderProtocol.Version, RecordingOutcome.Ready, command.RecordingId, command.TenantId, manifest.DurationMs,
                JsonSerializer.Serialize(manifest), Continues: continues));
        }
        catch (Exception error) when (error is WebSocketException or IOException or HttpRequestException or InvalidOperationException or OperationCanceledException)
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
    /// takes over); a stop or the limit closes the socket politely. A connection that breaks (the node restarted, the network dropped) ends
    /// the recording with what there is, and a new one takes over if the call goes on (BUG-232).</summary>
    private async Task<bool> ReceiveAsync(WebSocket socket, RecordingSession session, CancellationToken stop)
    {
        using var tooLong = new CancellationTokenSource(_limits.MaxLength, clock);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, tooLong.Token);
        var received = 0L;
        var full = false;
        var began = clock.GetTimestamp();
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

                    result = await OverSocketAsync(socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), either.Token));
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
        catch (WebSocketException error) when (received > 0)
        {
            log.LogWarning(error, "The connection of recording {Recording} broke; what was recorded is kept", command.RecordingId);
            // One that keeps breaking at once is not begun over and over.
            return !stop.IsCancellationRequested && clock.GetElapsedTime(began) >= WorthContinuing;
        }

        if ((full || stop.IsCancellationRequested) && socket.State == WebSocketState.Open)
        {
            try
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, full ? "limit" : "stopped", CancellationToken.None);
            }
            catch (Exception error) when (error is WebSocketException or IOException)
            {
                log.LogDebug(error, "The node had gone already when recording {Recording} ended", command.RecordingId);
            }
        }

        return full || (Interrupted && stop.IsCancellationRequested);
    }

    /// <summary>A stream that broke under the socket is the connection's failure; an <see cref="IOException"/> elsewhere here is the disk's.</summary>
    internal static async Task<WebSocketReceiveResult> OverSocketAsync(Task<WebSocketReceiveResult> receiving)
    {
        try
        {
            return await receiving;
        }
        catch (IOException broken)
        {
            throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely, broken);
        }
    }

    /// <summary>A store that is away for a moment does not cost the recording: tried again after each of <see cref="UploadAgainAfter"/>.</summary>
    private async Task UploadPatientlyAsync(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await UploadAsync(path, CancellationToken.None);
                return;
            }
            // HttpClient's own time limit comes as a cancellation.
            catch (Exception error) when (attempt < UploadAgainAfter.Count && (error is HttpRequestException or OperationCanceledException))
            {
                log.LogWarning(error, "A file of recording {Recording} could not be stored; trying again", command.RecordingId);
                await Task.Delay(UploadAgainAfter[attempt], clock);
            }
        }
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
