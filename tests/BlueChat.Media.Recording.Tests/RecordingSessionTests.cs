using System.Buffers.Binary;
using System.Text.Json;
using BlueChat.Media.Rtp;

namespace BlueChat.Media.Recording.Tests;

public sealed class RecordingSessionTests
{
    private static readonly Guid Lan = Guid.Parse("11111111111111111111111111111111");
    private static readonly Guid Minh = Guid.Parse("22222222222222222222222222222222");

    /// <summary>A tap message as the media node sends it (docs/00 D41).</summary>
    private static byte[] Message(byte kind, Guid participant, long arrivalMicros, byte[] rtp)
    {
        var message = new byte[26 + rtp.Length];
        message[0] = 1;
        message[1] = kind;
        participant.TryWriteBytes(message.AsSpan(2), bigEndian: true, out _);
        BinaryPrimitives.WriteInt64BigEndian(message.AsSpan(18), arrivalMicros);
        rtp.CopyTo(message, 26);
        return message;
    }

    private static byte[] Rtp(byte pt, ushort sequence, uint timestamp, bool marker, byte[] payload)
    {
        var buffer = new byte[12 + payload.Length];
        var writer = new RtpPacketWriter(buffer, new RtpHeaderFields(marker, pt, sequence, timestamp, 0x42));
        writer.WritePayload(payload);
        return buffer[..writer.Finish()];
    }

    /// <summary>RED (RFC 2198) with one redundant block (the previous frame) and the primary.</summary>
    private static byte[] Red(byte[] redundant, byte[] primary) =>
        [0x80 | 111, 0x03, (byte)(0xC0 | (redundant.Length >> 8)), (byte)redundant.Length, 111, .. redundant, .. primary];

    private static readonly byte[] KeyHeader = [0x10, 0x00, 0x00, 0x00, 0x9D, 0x01, 0x2A, 0x40, 0x01, 0xB4, 0x00];

    private static byte[] Vp8(bool start, bool key, byte[] data) =>
        start ? [0x10, .. key ? KeyHeader[1..] : [0x01, 0, 0], .. data] : [0x00, .. data];

    [Fact]
    public void An_audio_only_recording_keeps_the_voices_and_drops_cameras_and_screens()
    {
        var files = new Dictionary<string, MemoryStream>();
        var asked = new List<string>();
        var session = new RecordingSession(name => files[name] = new MemoryStream(), DateTimeOffset.Parse("2026-12-06T08:00:00Z")) { AudioOnly = true };
        session.KeyFrameNeeded = (kind, participant) => asked.Add(kind);
        session.Text("""{"v":1,"type":"hello","opus":111,"red":63}""");
        session.Push(Message(0, Lan, 1_000_000, Rtp(111, 1, 960, true, [0xFC, 1, 7])));
        session.Push(Message(1, Minh, 1_010_000, Rtp(96, 1, 90_000, true, Vp8(true, true, [1]))));
        session.Push(Message(2, Minh, 1_020_000, Rtp(96, 1, 90_000, true, Vp8(true, true, [1]))));
        session.Push(Message(0, Lan, 1_020_000, Rtp(111, 2, 1920, true, [0xFC, 1, 7])));

        var manifest = session.Finish();
        manifest.Streams.Select(st => st.Kind).Should().Equal("audio");
        files.Keys.Should().NotContain(k => k.StartsWith("camera", StringComparison.Ordinal) || k.StartsWith("screen", StringComparison.Ordinal));
        asked.Should().BeEmpty("no video is wanted");
    }

    [Fact]
    public void Who_spoke_and_who_shared_land_on_the_recordings_timeline_in_the_manifest()
    {
        var files = new Dictionary<string, MemoryStream>();
        var session = new RecordingSession(name => files[name] = new MemoryStream(), DateTimeOffset.Parse("2026-12-06T08:00:00Z"));
        session.Text("""{"v":1,"type":"hello","opus":111,"red":63}""");
        // The node's state when recording starts comes first, then the call's events, then (out of order) a speaker change.
        session.Text("""{"v":1,"type":"screens","participants":[],"at":1000000}""");
        session.Text($$"""{"v":1,"type":"speaker","participant":"{{Lan:N}}","at":1000000}""");
        session.Push(Message(0, Lan, 1_020_000, Rtp(111, 1, 960, true, [0xFC, 1, 7])));
        session.Text($$"""{"v":1,"type":"screens","participants":["{{Minh:N}}"],"at":3500000}""");
        session.Text($$"""{"v":1,"type":"speaker","participant":"{{Minh:N}}","at":2250000}""");
        session.Text("""{"v":1,"type":"something-new","at":5}""");

        var manifest = session.Finish();
        manifest.Events.Select(e => (e.AtMs, e.Type, e.Participant, e.Participants is null ? null : string.Join(",", e.Participants))).Should().Equal(
            (0L, "screens", (string?)null, ""), (0L, "speaker", Lan.ToString("N"), (string?)null), (1250L, "speaker", Minh.ToString("N"), (string?)null),
            (2500L, "screens", (string?)null, Minh.ToString("N")));
        var json = System.Text.Encoding.UTF8.GetString(files[RecordingSession.ManifestFile].ToArray());
        json.Should().Contain("\"events\"").And.NotContain("\"participants\": null");
    }

    [Fact]
    public void A_stream_waiting_for_a_key_frame_asks_for_one_at_most_every_half_second_and_reordered_packets_do_not_break_frames()
    {
        var files = new Dictionary<string, MemoryStream>();
        var asks = new List<(string Kind, string Participant)>();
        var session = new RecordingSession(name => files[name] = new MemoryStream(), DateTimeOffset.Parse("2026-12-06T08:00:00Z"))
        {
            KeyFrameNeeded = (kind, participant) => asks.Add((kind, participant)),
        };

        // Delta frames before any key frame: asked at once, again only after 500 ms.
        session.Push(Message(2, Minh, 0, Rtp(96, 1, 90_000, true, Vp8(true, false, [1]))));
        session.Push(Message(2, Minh, 100_000, Rtp(96, 2, 99_000, true, Vp8(true, false, [1]))));
        session.Push(Message(2, Minh, 600_000, Rtp(96, 3, 144_000, true, Vp8(true, false, [1]))));
        asks.Should().Equal(("screen", Minh.ToString("N")), ("screen", Minh.ToString("N")));

        // A key frame in two packets, the second arriving first (a retransmission put back in order): it is written.
        session.Push(Message(2, Minh, 700_000, Rtp(96, 5, 153_000, true, Vp8(false, true, [3]))));
        session.Push(Message(2, Minh, 720_000, Rtp(96, 4, 153_000, false, Vp8(true, true, [2]))));
        session.Push(Message(2, Minh, 1_400_000, Rtp(96, 6, 156_000, true, Vp8(true, false, [4]))));
        var manifest = session.Finish();
        asks.Should().HaveCount(2, "the key frame came");
        manifest.Streams.Should().ContainSingle().Which.Frames.Should().Be(2);
    }

    [Fact]
    public void Each_person_and_kind_becomes_its_own_file_placed_on_the_nodes_clock_with_red_unwrapped()
    {
        var files = new Dictionary<string, MemoryStream>();
        var session = new RecordingSession(name => files[name] = new MemoryStream(), DateTimeOffset.Parse("2026-12-06T08:00:00Z"));
        session.Text("""{"v":1,"type":"hello","opus":111,"red":63}""");

        // Lan speaks from t = 0: 50 Opus frames of 20 ms, every other one in RED.
        for (var i = 0; i < 50; i++)
        {
            byte[] opus = [0xFC, (byte)i, 7];
            var payload = i % 2 == 0 ? opus : Red([0xFC, (byte)(i - 1), 7], opus);
            session.Push(Message(0, Lan, i * 20_000 + 3_000, Rtp(i % 2 == 0 ? (byte)111 : (byte)63, (ushort)i, (uint)(1000 + i * 960), true, payload)));
        }

        // Minh's camera from t = 500 ms: a delta frame first (dropped), then a key frame split in two packets, then deltas.
        session.Push(Message(1, Minh, 480_000, Rtp(96, 1, 90_000, true, Vp8(true, false, [1]))));
        session.Push(Message(1, Minh, 500_000, Rtp(96, 2, 93_000, false, Vp8(true, true, [2]))));
        session.Push(Message(1, Minh, 501_000, Rtp(96, 3, 93_000, true, Vp8(false, true, [3]))));
        for (var i = 1; i <= 15; i++)
        {
            session.Push(Message(1, Minh, 500_000 + i * 33_333, Rtp(96, (ushort)(3 + i), (uint)(93_000 + i * 3000), true, Vp8(true, false, [(byte)i]))));
        }

        var manifest = session.Finish();
        manifest.Streams.Select(s => (s.Kind, s.Participant)).Should().Equal(("audio", Lan.ToString("N")), ("camera", Minh.ToString("N")));
        var audio = manifest.Streams[0];
        audio.Frames.Should().Be(50, "RED frames are written as their primary Opus frame");
        audio.OffsetMs.Should().Be(0);
        var camera = manifest.Streams[1];
        camera.Frames.Should().Be(16, "the delta frame before the first key frame is dropped");
        camera.OffsetMs.Should().BeInRange(495, 505, "the camera starts half a second into the recording");
        camera.DurationMs.Should().BeInRange(500, 540);
        files.Keys.Should().BeEquivalentTo(["audio-" + Lan.ToString("N") + ".webm", "camera-" + Minh.ToString("N") + ".webm", RecordingSession.ManifestFile]);

        // The audio file holds the primary frames only: frame 1 (RED) is [FC 01 07], not its redundant copy of frame 0.
        var audioFile = files[audio.File].ToArray();
        IndexOf(audioFile, [0xFC, 0x01, 0x07]).Should().BeGreaterThan(0);
        var json = JsonDocument.Parse(files[RecordingSession.ManifestFile].ToArray());
        json.RootElement.GetProperty("streams").GetArrayLength().Should().Be(2);
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i + needle.Length <= haystack.Length; i++)
        {
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle))
            {
                return i;
            }
        }

        return -1;
    }
}
