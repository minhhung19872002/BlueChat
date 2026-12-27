using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using BlueChat.Infrastructure.Storage;
using BlueChat.Media;
using BlueChat.Media.Recording;
using BlueChat.Recorder;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BlueChat.MediaNode.Tests;

/// <summary>
/// The recorder's job against a real media node in-process (docs/00 D44): it records until the call ends or it is told to
/// stop, puts the manifest (and every stream file) in the bucket under the recording, and reports ready.
/// </summary>
public sealed class RecorderJobTests : IAsyncLifetime
{
    private const string NodeId = "node-rec-test";
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private WebApplication _app = null!;

    public async Task InitializeAsync()
    {
        _app = MediaNodeApp.Build([], builder =>
        {
            builder.WebHost.UseTestServer();
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BC_MEDIA_NODE_ID"] = NodeId, ["BC_MEDIA_PUBLIC_IP"] = "127.0.0.1", ["BC_MEDIA_UDP_PORT"] = "0", ["BC_MEDIA_TCP_PORT"] = "0",
                ["BC_MEDIA_TICKET_KEYS_URL"] = "http://unused.invalid/", ["BC_MEDIA_SIGNAL_URL"] = "ws://localhost/media/ws",
            });
            builder.Services.AddSingleton(new TicketKeysOverride(new Keys(new Dictionary<string, ECDsa> { ["k1"] = _key })));
        });
        await _app.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _key.Dispose();
    }

    private sealed class Keys(IReadOnlyDictionary<string, ECDsa> keys) : ITicketKeys
    {
        public Task<IReadOnlyDictionary<string, ECDsa>> GetAsync(bool refresh, CancellationToken ct) => Task.FromResult(keys);
    }

    /// <summary>The bucket, in memory (the S3 client itself is tested against Garage in the integration tests).</summary>
    private sealed class MemoryStore : IObjectStore
    {
        public ConcurrentDictionary<string, byte[]> Objects { get; } = new();

        /// <summary>How many times storing fails before the store is back.</summary>
        public int AwayFor;

        public Task PutAsync(string bucket, string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken ct)
        {
            if (Interlocked.Decrement(ref AwayFor) >= 0)
            {
                throw new HttpRequestException("S3 answered 503");
            }

            Objects[$"{bucket}/{key}"] = content.ToArray();
            return Task.CompletedTask;
        }

        public Task<StoredObject?> GetAsync(string bucket, string key, CancellationToken ct) => throw new NotSupportedException();

        public Task<StoredRange?> GetRangeAsync(string bucket, string key, long from, long? to, CancellationToken ct) => throw new NotSupportedException();

        public Task DeleteAsync(string bucket, string key, CancellationToken ct)
        {
            Objects.TryRemove($"{bucket}/{key}", out _);
            return Task.CompletedTask;
        }

        public Task<string> StartMultipartAsync(string bucket, string key, string contentType, CancellationToken ct) => throw new NotSupportedException();

        public Task<UploadedPart> UploadPartAsync(string bucket, string key, string uploadId, int number, ReadOnlyMemory<byte> content, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task CompleteMultipartAsync(string bucket, string key, string uploadId, IReadOnlyList<UploadedPart> parts, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task AbortMultipartAsync(string bucket, string key, string uploadId, CancellationToken ct) => throw new NotSupportedException();
    }

    private string Ticket(Guid call, Guid user, CallPermissions permissions)
    {
        var now = DateTimeOffset.UtcNow;
        return CallTicket.Sign(new CallTicketClaims(call, Guid.NewGuid(), user, "x", permissions, NodeId, now.ToUnixTimeSeconds(),
            now.Add(CallTicket.Lifetime).ToUnixTimeSeconds(), Guid.NewGuid().ToString("N")), _key, "k1");
    }

    private async Task<WebSocket> JoinAsync(Guid call)
    {
        var socket = await _app.GetTestServer().CreateWebSocketClient()
            .ConnectAsync(new Uri($"ws://localhost{MediaNodeHost.SignalPath}?ticket={Uri.EscapeDataString(Ticket(call, Guid.NewGuid(), CallPermissions.Microphone))}"),
                CancellationToken.None);
        var sdp = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Corpus", "chromium-audio-video.sdp"));
        await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { v = 1, type = "offer", sdp }), WebSocketMessageType.Text, true, CancellationToken.None);
        return socket;
    }

    /// <summary>Reads what the person in the call is sent until it says the call is being recorded.</summary>
    private static async Task ToldOfRecordingAsync(WebSocket socket)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var buffer = new byte[256 * 1024];
        while (true)
        {
            var length = 0;
            WebSocketReceiveResult part;
            do
            {
                part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), timeout.Token);
                length += part.Count;
            }
            while (!part.EndOfMessage);

            using var message = JsonDocument.Parse(buffer.AsMemory(0, length));
            if (message.RootElement.GetProperty("type").GetString() == "recording")
            {
                return;
            }
        }
    }

    private (RecordingJob Job, MemoryStore Store, List<RecorderEvent> Reports, RecorderCommand Command) Job(Guid call, RecordingLimits? limits = null)
    {
        var command = new RecorderCommand(1, RecorderAction.Start, Guid.NewGuid(), Guid.NewGuid(), call, $"ws://localhost{MediaNodeHost.RecordPath}",
            Ticket(call, Guid.NewGuid(), CallPermissions.Record));
        var store = new MemoryStore();
        var reports = new List<RecorderEvent>();
        var settings = new RecorderSettings("rec-test", 4, Path.Combine(Path.GetTempPath(), "bc-recorder-test-" + Guid.NewGuid().ToString("N")), "bc-recordings");
        // The test server refuses a handshake with InvalidOperationException; a real ClientWebSocket with WebSocketException.
        async Task<WebSocket> ConnectAsync(Uri uri, CancellationToken ct)
        {
            try
            {
                return await _app.GetTestServer().CreateWebSocketClient().ConnectAsync(uri, ct);
            }
            catch (InvalidOperationException refused)
            {
                throw new WebSocketException(refused.Message);
            }
        }

        var job = new RecordingJob(command, settings, store, ConnectAsync, e => { reports.Add(e); return Task.CompletedTask; }, TimeProvider.System,
            NullLogger.Instance, TimeSpan.FromSeconds(3), limits) { UploadAgainAfter = [TimeSpan.Zero, TimeSpan.Zero] };
        return (job, store, reports, command);
    }

    [Fact]
    public async Task A_recording_ends_with_its_call_its_manifest_goes_into_the_bucket_and_it_is_reported_ready()
    {
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call);
        await Task.Delay(200);
        var (job, store, reports, command) = Job(call);
        var running = job.RunAsync(CancellationToken.None);
        await Task.Delay(300);
        await lan.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await running.WaitAsync(TimeSpan.FromSeconds(10));

        reports.Should().ContainSingle().Which.Outcome.Should().Be(RecordingOutcome.Ready);
        var key = $"bc-recordings/{RecorderProtocol.ObjectKey(command.TenantId, command.RecordingId, RecordingSession.ManifestFile)}";
        store.Objects.Should().ContainKey(key);
        JsonDocument.Parse(store.Objects[key]).RootElement.GetProperty("version").GetInt32().Should().Be(1);
        var manifest = JsonDocument.Parse(reports[0].Manifest!).RootElement;
        manifest.GetProperty("streams").GetArrayLength().Should().Be(0, "nobody sent media in this test");
        var first = manifest.GetProperty("events")[0];
        (first.GetProperty("type").GetString(), first.GetProperty("participants").GetArrayLength()).Should().Be(("screens", 0),
            "the node says where the call stands when recording starts: nobody is sharing");
    }

    [Fact]
    public async Task A_stop_finishes_the_recording_while_the_call_goes_on()
    {
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call);
        await Task.Delay(200);
        var (job, _, reports, _) = Job(call);
        using var stop = new CancellationTokenSource();
        var running = job.RunAsync(stop.Token);
        // Stopped once it records: people in the call are told so.
        await ToldOfRecordingAsync(lan);
        await Task.Delay(300);
        await stop.CancelAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(10));
        reports.Should().ContainSingle().Which.Should().Match<RecorderEvent>(e => e.Outcome == RecordingOutcome.Ready && !e.Continues);
        lan.State.Should().Be(WebSocketState.Open, "the call goes on");
    }

    [Theory]
    [InlineData(500, 1_500_000_000)]
    [InlineData(60_000, 1)]
    public async Task A_recording_at_its_length_or_size_limit_ends_and_says_a_new_one_takes_over(int maxMs, long maxBytes)
    {
        // T-662: "Four hours or 1.5 GB. When this limit is reached, the recording ends and automatically restarts."
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call);
        await Task.Delay(200);
        var (job, _, reports, _) = Job(call, new RecordingLimits(TimeSpan.FromMilliseconds(maxMs), maxBytes));
        await job.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        reports.Should().ContainSingle().Which.Should().Match<RecorderEvent>(e => e.Outcome == RecordingOutcome.Ready && e.Continues);
        lan.State.Should().Be(WebSocketState.Open, "the call goes on");
    }

    [Fact]
    public async Task A_recorder_that_shuts_down_finishes_its_recording_and_another_takes_over()
    {
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call);
        await Task.Delay(200);
        var (job, _, reports, _) = Job(call);
        using var stop = new CancellationTokenSource();
        var running = job.RunAsync(stop.Token);
        await ToldOfRecordingAsync(lan);
        job.Interrupted = true;
        await stop.CancelAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(10));
        reports.Should().ContainSingle().Which.Should().Match<RecorderEvent>(e => e.Outcome == RecordingOutcome.Ready && e.Continues);
    }

    [Theory]
    [InlineData(300, false)]
    [InlineData(11_000, true)]
    public async Task A_connection_that_breaks_keeps_what_was_recorded_and_a_new_recording_takes_over(int afterMs, bool continues)
    {
        // BUG-232: the node restarting or the network dropping threw away everything recorded so far.
        var call = Guid.NewGuid();
        var (_, store, reports, command) = Job(call);
        var clock = new FakeClock();
        var settings = new RecorderSettings("rec-test", 4, Path.Combine(Path.GetTempPath(), "bc-recorder-test-" + Guid.NewGuid().ToString("N")), "bc-recordings");
        var socket = new BreakingSocket(() => clock.Now += TimeSpan.FromMilliseconds(afterMs));
        var job = new RecordingJob(command, settings, store, (_, _) => Task.FromResult<WebSocket>(socket), e => { reports.Add(e); return Task.CompletedTask; }, clock,
            NullLogger.Instance);
        await job.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        reports.Should().ContainSingle().Which.Should().Match<RecorderEvent>(e => e.Outcome == RecordingOutcome.Ready && e.Continues == continues);
        store.Objects.Should().ContainKey($"bc-recordings/{RecorderProtocol.ObjectKey(command.TenantId, command.RecordingId, RecordingSession.ManifestFile)}");
    }

    [Theory]
    [InlineData(2, RecordingOutcome.Ready)]
    [InlineData(3, RecordingOutcome.Failed)]
    public async Task A_store_that_is_away_for_a_moment_does_not_cost_the_recording(int away, RecordingOutcome outcome)
    {
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call);
        await Task.Delay(200);
        var (job, store, reports, _) = Job(call, new RecordingLimits(TimeSpan.FromMilliseconds(300), 1_500_000_000));
        store.AwayFor = away;
        await job.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        reports.Should().ContainSingle().Which.Outcome.Should().Be(outcome);
        lan.State.Should().Be(WebSocketState.Open);
    }

    [Fact]
    public async Task A_town_hall_kept_for_rewinding_can_be_read_part_by_part_while_it_goes_on_and_is_gone_once_it_ends()
    {
        // T-1020: "Rewind to previous moments during a town hall or watch from the beginning if you join after it starts."
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call);
        await Task.Delay(200);
        var (_, store, reports, command) = Job(call);
        command = command with { PartSeconds = 1, Ticket = Ticket(call, Guid.NewGuid(), CallPermissions.Record | CallPermissions.AsAudience) };
        var settings = new RecorderSettings("rec-test", 4, Path.Combine(Path.GetTempPath(), "bc-recorder-test-" + Guid.NewGuid().ToString("N")), "bc-recordings");
        var job = new RecordingJob(command, settings, store, async (uri, ct) => await _app.GetTestServer().CreateWebSocketClient().ConnectAsync(uri, ct),
            e => { reports.Add(e); return Task.CompletedTask; }, TimeProvider.System, NullLogger.Instance);
        using var stop = new CancellationTokenSource();
        var running = job.RunAsync(stop.Token);

        // She talks for as long as it takes.
        var room = _app.Services.GetRequiredService<MediaNodeHost>().Rooms.Single(r => r.CallId == call);
        var her = room.Sessions.Single().Participant.Id;
        const uint ssrc = 3396592526; // the corpus offer's microphone, once its offer was taken
        for (var waited = 0; waited < 100 && !room.Room.Forwardable(her, ssrc); waited++)
        {
            await Task.Delay(100);
        }

        room.Room.Forwardable(her, ssrc).Should().BeTrue();
        string Key(string file) => $"bc-recordings/{RecorderProtocol.ObjectKey(command.TenantId, command.RecordingId, file)}";
        RewindIndex? Index() => store.Objects.TryGetValue(Key(RewindIndex.File), out var json) ? JsonSerializer.Deserialize<RewindIndex>(json, RecorderProtocol.Json) : null;
        for (ushort n = 1; n < 400 && (Index()?.Parts.Count ?? 0) < 3 && !running.IsCompleted; n++)
        {
            var packet = new byte[15];
            (packet[0], packet[1], packet[12], packet[13], packet[14]) = (0x80, 111, 0xfc, 0xff, 0xfe);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), n);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), n * 960u);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), ssrc);
            room.Ingress(her, ssrc, packet, keyFrame: false, video: false, 20);
            await Task.Delay(20);
        }

        if (running.IsCompleted)
        {
            await running; // why it ended by itself
        }

        Index().Should().NotBeNull($"{room.Room.Speakers.Dominant} speaks, {store.Objects.Count} objects are stored");
        var parts = Index()!.Parts;
        parts.Select(p => p.Number).Should().Equal(0, 1, 2);
        parts[0].StartMs.Should().Be(0);
        parts.Zip(parts.Skip(1)).Should().OnlyContain(pair => Math.Abs(pair.First.StartMs + pair.First.DurationMs - pair.Second.StartMs) < 200, "one goes on where the other ends");
        var second = JsonDocument.Parse(store.Objects[Key("part-1/manifest.json")]).RootElement;
        var stream = second.GetProperty("streams").EnumerateArray().Single();
        (stream.GetProperty("kind").GetString(), stream.GetProperty("participant").GetString()).Should().Be(("audio", her));
        store.Objects.Should().ContainKey(Key("part-1/" + stream.GetProperty("file").GetString()));
        var stage = second.GetProperty("events").EnumerateArray().First(e => e.GetProperty("type").GetString() == "stage");
        (stage.GetProperty("atMs").GetInt64(), stage.GetProperty("participants")[0].GetString()).Should().Be((0, her), "each part says where things stand as it begins");

        await stop.CancelAsync();
        await running.WaitAsync(TimeSpan.FromSeconds(10));
        store.Objects.Should().BeEmpty("nothing is kept once it is over");
        Directory.Exists(settings.WorkFolder).Should().BeTrue();
        Directory.EnumerateFileSystemEntries(settings.WorkFolder).Should().BeEmpty();
        reports.Should().BeEmpty("it is no recording anyone gets");
        lan.State.Should().Be(WebSocketState.Open, "the call goes on");
    }

    [Fact]
    public async Task A_recording_stopped_before_it_reached_the_call_is_reported_too()
    {
        var (job, _, reports, _) = Job(Guid.NewGuid()); // nobody is in this call, so the recorder keeps trying
        using var stop = new CancellationTokenSource(300);
        await job.RunAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(10));
        reports.Should().ContainSingle().Which.Outcome.Should().Be(RecordingOutcome.Failed);
    }

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Now.UtcTicks;
    }

    /// <summary>Says who is sharing, as the node does first, then breaks as a ClientWebSocket does when its peer is gone.</summary>
    private sealed class BreakingSocket(Action beforeBreaking) : WebSocket
    {
        private int _reads;
        private WebSocketState _state = WebSocketState.Open;

        public override WebSocketCloseStatus? CloseStatus => null;

        public override string? CloseStatusDescription => null;

        public override WebSocketState State => _state;

        public override string? SubProtocol => null;

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            if (_reads++ > 0)
            {
                beforeBreaking();
                _state = WebSocketState.Aborted;
                throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely);
            }

            var first = JsonSerializer.SerializeToUtf8Bytes(new { v = 1, type = "screens", participants = Array.Empty<string>() });
            first.CopyTo(buffer.AsSpan());
            return Task.FromResult(new WebSocketReceiveResult(first.Length, WebSocketMessageType.Text, true));
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) => Task.CompletedTask;

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;

        public override void Abort() => _state = WebSocketState.Aborted;

        public override void Dispose()
        {
        }
    }

    [Fact]
    public async Task A_recorder_started_a_moment_before_the_room_opens_waits_for_it()
    {
        var call = Guid.NewGuid();
        var (job, _, reports, _) = Job(call);
        var running = job.RunAsync(CancellationToken.None);
        await Task.Delay(1200); // "Record automatically": the organiser's ticket comes before their socket
        var lan = await JoinAsync(call);
        await Task.Delay(1500);
        await lan.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await running.WaitAsync(TimeSpan.FromSeconds(10));
        reports.Should().ContainSingle().Which.Outcome.Should().Be(RecordingOutcome.Ready);
    }

    [Fact]
    public async Task A_recorder_that_cannot_reach_the_call_reports_failed()
    {
        var (job, _, reports, _) = Job(Guid.NewGuid()); // nobody is in this call on the node
        await job.RunAsync(CancellationToken.None);
        reports.Should().ContainSingle().Which.Outcome.Should().Be(RecordingOutcome.Failed);
    }
}

/// <summary>The recorder's key frame requests as the node reads them (docs/00 D45).</summary>
public sealed class RecorderKeyFrameRequestTests
{
    [Fact]
    public void The_node_reads_a_cameras_or_screens_key_frame_request_and_nothing_else()
    {
        var request = System.Text.Encoding.UTF8.GetBytes(RecorderProtocol.KeyFrameRequest("screen", "abc"));
        MediaNodeHost.RecorderKeyFrame(request).Should().Be((true, "abc"));
        MediaNodeHost.RecorderKeyFrame(System.Text.Encoding.UTF8.GetBytes(RecorderProtocol.KeyFrameRequest("camera", "abc"))).Should().Be((false, "abc"));
        foreach (var other in new[] { """{"v":2,"type":"keyframe","kind":"camera","participant":"abc"}""", """{"v":1,"type":"keyframe","kind":"audio","participant":"abc"}""",
                     """{"v":1,"type":"hello"}""", "not json", """{"v":"1"}""" })
        {
            MediaNodeHost.RecorderKeyFrame(System.Text.Encoding.UTF8.GetBytes(other)).Should().BeNull(other);
        }
    }
}
