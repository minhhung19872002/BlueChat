using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using BlueChat.Media.Rtp;

namespace BlueChat.Media.Recording;

/// <summary>One recorded stream in the manifest: whose, what kind, which file, and where it sits on the recording's timeline.</summary>
public sealed record RecordedStream(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("participant")] string Participant,
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("offsetMs")] long OffsetMs,
    [property: JsonPropertyName("durationMs")] long DurationMs,
    [property: JsonPropertyName("frames")] long Frames);

/// <summary>
/// Something that happened in the call, on the recording's timeline: <c>speaker</c> (the most prominent voice changed to
/// <see cref="Participant"/>), <c>screens</c> (<see cref="Participants"/> are sharing their screen now; empty: nobody) or <c>stage</c> (whose cameras a
/// town hall's audience has, in what is kept for rewinding).
/// </summary>
public sealed record RecordedEvent(
    [property: JsonPropertyName("atMs")] long AtMs,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("participant"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Participant = null,
    [property: JsonPropertyName("participants"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Participants = null);

/// <summary>What the player loads first (T-175): every stream file of the recording, its place in time, and the call's
/// events (who spoke, who shared a screen, when) so the player lays the streams out as the call went.</summary>
public sealed record RecordingManifest(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("startedAt")] DateTimeOffset StartedAt,
    [property: JsonPropertyName("durationMs")] long DurationMs,
    [property: JsonPropertyName("streams")] IReadOnlyList<RecordedStream> Streams,
    [property: JsonPropertyName("events")] IReadOnlyList<RecordedEvent> Events);

/// <summary>
/// A call being recorded (spec §6.7): takes the media node's tap messages (docs/00 D41), assembles each person's audio,
/// camera and shared screen into frames and writes each into its own WebM file. Times come from the node's clock: each
/// stream maps its RTP time onto it with the smallest arrival delay seen (network jitter only delays packets, never makes
/// them early), so streams line up within the jitter. Each file starts at 0; the manifest gives its offset on the
/// recording's timeline. Packets are put back in order first (<see cref="ReorderBuffer"/>); a video stream that lost a
/// packet waits for a key frame and asks for one through <see cref="KeyFrameNeeded"/>, as a browser's PLI would. No I/O:
/// files are opened through <paramref name="open"/>.
/// </summary>
public sealed class RecordingSession(Func<string, Stream> open, DateTimeOffset startedAt)
{
    public const string ManifestFile = "manifest.json";
    private static readonly JsonSerializerOptions ManifestJson = new() { WriteIndented = true };
    private readonly Dictionary<string, Track> _tracks = new(StringComparer.Ordinal);
    private readonly List<(long Micros, string Type, string? Participant, IReadOnlyList<string>? Participants)> _events = [];
    private long _startMicros = -1;
    private byte _opusPt = 111;
    private byte _redPt = 63;

    /// <summary>Minimum time between two key frame requests for one stream (µs on the node's clock).</summary>
    public const long KeyFrameAskInterval = 500_000;

    /// <summary>A video stream (kind, participant) waits for a key frame: the recorder asks the node for one.</summary>
    public Action<string, string>? KeyFrameNeeded { get; set; }

    /// <summary>Audio only (T-885): camera and screen packets are dropped, no video file is written.</summary>
    public bool AudioOnly { get; init; }

    /// <summary>
    /// A text tap message: <c>hello</c> (the call's payload types for Opus and RED), <c>speaker</c> {participant, at},
    /// <c>screens</c> or <c>stage</c> {participants, at} (at: µs on the node's clock, like the packets'). Other types are ignored.
    /// </summary>
    public void Text(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        switch (root.TryGetProperty("type", out var type) ? type.GetString() : null)
        {
            case "hello":
                if (root.TryGetProperty("opus", out var opus))
                {
                    _opusPt = opus.GetByte();
                }

                if (root.TryGetProperty("red", out var red))
                {
                    _redPt = red.GetByte();
                }

                break;
            case "speaker" when root.TryGetProperty("at", out var at) && root.TryGetProperty("participant", out var who):
                Event(at.GetInt64(), "speaker", who.GetString(), null);
                break;
            case "screens" or "stage" when root.TryGetProperty("at", out var at) && root.TryGetProperty("participants", out var list):
                Event(at.GetInt64(), type.GetString()!, null, list.EnumerateArray().Select(p => p.GetString() ?? "").ToList());
                break;
        }
    }

    private void Event(long micros, string type, string? participant, IReadOnlyList<string>? participants)
    {
        if (_startMicros < 0)
        {
            _startMicros = micros;
        }

        _events.Add((micros, type, participant, participants));
    }

    /// <summary>One binary tap message: [1][kind][participant 16][arrival µs 8][RTP].</summary>
    public void Push(ReadOnlySpan<byte> message)
    {
        if (message.Length < 26 + RtpHeader.FixedLength || message[0] != 1 || message[1] > 2 || (AudioOnly && message[1] != 0))
        {
            return;
        }

        var kind = message[1] switch { 0 => "audio", 1 => "camera", _ => "screen" };
        var participant = new Guid(message.Slice(2, 16), bigEndian: true).ToString("N");
        var arrival = BinaryPrimitives.ReadInt64BigEndian(message[18..]);
        if (_startMicros < 0)
        {
            _startMicros = arrival;
        }

        var packet = message[26..];
        var key = $"{kind}-{participant}";
        if (!_tracks.TryGetValue(key, out var track))
        {
            track = new Track(key, kind, participant, kind == "audio" ? new OpusAssembler() : new Vp8Assembler(), kind == "audio" ? 48_000 : 90_000);
            _tracks[key] = track;
        }

        if (kind == "audio" && !OpusPacket(packet, out packet))
        {
            return;
        }

        foreach (var (rtp, at) in track.Reorder.Add(packet, arrival))
        {
            Process(track, rtp, at);
        }
    }

    private void Process(Track track, byte[] packet, long arrival)
    {
        var kind = track.Kind;
        var header = RtpHeader.Parse(packet);
        track.SeeArrival(header.Timestamp, arrival);
        var frame = track.Assembler.Push(packet);
        if (track.Assembler is Vp8Assembler { WaitingForKeyFrame: true } && arrival - track.AskedAt >= KeyFrameAskInterval)
        {
            track.AskedAt = arrival;
            KeyFrameNeeded?.Invoke(kind, track.Participant);
        }

        if (frame is null)
        {
            return;
        }

        var at = track.ToNodeMicros(frame.RtpTime);
        if (track.Writer is null)
        {
            if (kind != "audio" && frame.Width == 0)
            {
                return; // video starts at a key frame with its size
            }

            track.Stream = open($"{track.Key}.webm");
            track.Writer = new WebmWriter(track.Stream, kind == "audio" ? new OpusTrack() : new Vp8Track(frame.Width, frame.Height));
            track.FirstMicros = at;
        }

        track.LastMicros = Math.Max(track.LastMicros, at);
        track.Frames++;
        track.Writer.Write((at - track.FirstMicros) / 1000, frame.KeyFrame, frame.Data);
    }

    /// <summary>Opus as the recorder writes it: the packet itself, or for RED (RFC 2198) the primary block, the payload type made Opus.</summary>
    private bool OpusPacket(ReadOnlySpan<byte> packet, out ReadOnlySpan<byte> opus)
    {
        opus = packet;
        var header = RtpHeader.Parse(packet);
        if (header.PayloadType == _opusPt)
        {
            return true;
        }

        if (header.PayloadType != _redPt)
        {
            return false;
        }

        var payload = packet.Slice(header.PayloadOffset, header.PayloadLength);
        var at = 0;
        var redundant = 0;
        // Block headers: F=1 → 4 octets (PT, timestamp offset, length); F=0 → 1 octet, the primary's PT.
        while (at < payload.Length && (payload[at] & 0x80) != 0)
        {
            if (at + 4 > payload.Length)
            {
                return false;
            }

            redundant += (payload[at + 2] & 0x03) << 8 | payload[at + 3];
            at += 4;
        }

        at += 1;
        var primary = at + redundant;
        if (primary > payload.Length)
        {
            return false;
        }

        var rebuilt = new byte[header.PayloadOffset + payload.Length - primary];
        packet[..header.PayloadOffset].CopyTo(rebuilt);
        rebuilt[1] = (byte)((rebuilt[1] & 0x80) | _opusPt);
        payload[primary..].CopyTo(rebuilt.AsSpan(header.PayloadOffset));
        rebuilt[0] &= 0xDF; // no padding
        opus = rebuilt;
        return true;
    }

    /// <summary>Closes every file and returns the manifest (also written as manifest.json).</summary>
    public RecordingManifest Finish()
    {
        foreach (var track in _tracks.Values)
        {
            foreach (var (rtp, at) in track.Reorder.Flush())
            {
                Process(track, rtp, at);
            }
        }

        var streams = new List<RecordedStream>();
        long end = 0;
        foreach (var track in _tracks.Values.Where(t => t.Writer is not null))
        {
            var frameMs = track.Kind == "audio" ? 20 : 33;
            track.Writer!.Finish(frameMs);
            track.Stream!.Dispose();
            var offset = (track.FirstMicros - _startMicros) / 1000;
            var duration = (track.LastMicros - track.FirstMicros) / 1000 + frameMs;
            end = Math.Max(end, offset + duration);
            streams.Add(new RecordedStream(track.Key, track.Kind, track.Participant, $"{track.Key}.webm", offset, duration, track.Frames));
        }

        var events = _events.OrderBy(e => e.Micros)
            .Select(e => new RecordedEvent(Math.Max(0, (e.Micros - _startMicros) / 1000), e.Type, e.Participant, e.Participants)).ToList();
        var manifest = new RecordingManifest(1, startedAt, end, streams.OrderBy(s => s.OffsetMs).ThenBy(s => s.Id, StringComparer.Ordinal).ToList(), events);
        using var file = open(ManifestFile);
        JsonSerializer.Serialize(file, manifest, ManifestJson);
        return manifest;
    }

    private sealed class Track(string key, string kind, string participant, FrameAssembler assembler, int clockRate)
    {
        private long _offset = long.MaxValue;
        private long _timeBase = -1;
        private uint _last;

        public string Key { get; } = key;
        public string Kind { get; } = kind;
        public string Participant { get; } = participant;
        public FrameAssembler Assembler { get; } = assembler;
        public ReorderBuffer Reorder { get; } = new();
        public long AskedAt { get; set; } = long.MinValue / 2;
        public Stream? Stream { get; set; }
        public WebmWriter? Writer { get; set; }
        public long FirstMicros { get; set; }
        public long LastMicros { get; set; }
        public long Frames { get; set; }

        /// <summary>The smallest (arrival − RTP time) seen: the packet that met the least delay anchors the stream on the node's clock.</summary>
        public void SeeArrival(uint timestamp, long arrivalMicros)
        {
            var rtp = Unwrap(timestamp);
            _offset = Math.Min(_offset, arrivalMicros - rtp * 1_000_000 / clockRate);
        }

        public long ToNodeMicros(long rtpTime) => rtpTime * 1_000_000 / clockRate + _offset;

        /// <summary>The same unwrapping as the assembler's (both start from the first packet's timestamp).</summary>
        private long Unwrap(uint timestamp)
        {
            if (_timeBase < 0)
            {
                _timeBase = timestamp;
                _last = timestamp;
                return timestamp;
            }

            _timeBase += (int)(timestamp - _last);
            _last = timestamp;
            return _timeBase;
        }
    }
}
