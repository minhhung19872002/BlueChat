using System.Buffers.Binary;

namespace BlueChat.Media.Recording;

/// <summary>What one recorded stream is: VP8 video (its first key frame's size) or Opus audio.</summary>
public abstract record WebmTrack(string CodecId);

public sealed record Vp8Track(int Width, int Height) : WebmTrack("V_VP8");

/// <summary>Opus as WebRTC sends it: 48 kHz, two channels in the decoder (RFC 7587 §7).</summary>
public sealed record OpusTrack() : WebmTrack("A_OPUS")
{
    /// <summary>Samples the decoder drops at the start (the encoder's look-ahead), as in OpusHead.</summary>
    public const int PreSkip = 312;
}

/// <summary>
/// Writes one stream into a WebM file (spec §6.7: "ghi riêng từng luồng"), as it arrives: a SeekHead, Info, the one
/// track, Clusters of SimpleBlocks (a new Cluster at each video key frame, or before a block's time would leave the 16-bit
/// offset, or after 5 s of audio) and Cues at the end for seeking. Times are milliseconds (TimestampScale 1 ms). The stream
/// must be seekable: <see cref="Finish"/> writes Cues and goes back to fill in the Duration, the Cues' place and the
/// Segment's size, so a player gets a seekable file with its length. A file left unfinished (a crash) is still playable from
/// the start: its sizes say "unknown" until then.
/// </summary>
public sealed class WebmWriter
{
    private const int MaxClusterMs = 30_000;
    private const int AudioClusterMs = 5_000;

    private readonly Stream _out;
    private readonly WebmTrack _track;
    private readonly long _segmentSizeAt;
    private readonly long _segmentDataAt;
    private readonly long _durationAt;
    private readonly long _cuesSeekAt;
    private readonly List<(long Time, long Position)> _cues = [];
    private long _clusterStart = -1;
    private long _clusterTime;
    private long _clusterSizeAt;
    private long _lastTime = -1;
    private long _firstTime = -1;

    public WebmWriter(Stream output, WebmTrack track)
    {
        if (!output.CanSeek)
        {
            throw new ArgumentException("A WebM recording is written to a seekable stream.", nameof(output));
        }

        _out = output;
        _track = track;
        Ebml.Master(_out, MatroskaIds.Ebml, s =>
        {
            Ebml.Number(s, MatroskaIds.EbmlVersion, 1);
            Ebml.Number(s, MatroskaIds.EbmlReadVersion, 1);
            Ebml.Number(s, MatroskaIds.EbmlMaxIdLength, 4);
            Ebml.Number(s, MatroskaIds.EbmlMaxSizeLength, 8);
            Ebml.Text(s, MatroskaIds.DocType, "webm");
            Ebml.Number(s, MatroskaIds.DocTypeVersion, 4);
            Ebml.Number(s, MatroskaIds.DocTypeReadVersion, 2);
        });

        // Segment of unknown size (all ones) until Finish puts the real one in the same 8 octets.
        _out.Write(Ebml.Id(MatroskaIds.Segment));
        _segmentSizeAt = _out.Position;
        _out.Write([0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]);
        _segmentDataAt = _out.Position;

        // SeekHead: Info and Tracks follow at known places; the Cues' place is filled in at the end.
        _out.Write(Ebml.Id(MatroskaIds.SeekHead));
        var seekHeadSizeAt = _out.Position;
        _out.Write(Ebml.Size(0, 8));
        var seekBodyAt = _out.Position;
        long infoSeekAt = Seek(MatroskaIds.Info);
        long tracksSeekAt = Seek(MatroskaIds.Tracks);
        _cuesSeekAt = Seek(MatroskaIds.Cues);
        Patch(seekHeadSizeAt, Ebml.Size((ulong)(_out.Position - seekBodyAt), 8));

        PatchPosition(infoSeekAt, _out.Position - _segmentDataAt);
        _out.Write(Ebml.Id(MatroskaIds.Info));
        var infoSizeAt = _out.Position;
        _out.Write(Ebml.Size(0, 8));
        var infoBodyAt = _out.Position;
        Ebml.Number(_out, MatroskaIds.TimestampScale, 1_000_000);
        _durationAt = Ebml.Real(_out, MatroskaIds.Duration, 0);
        Ebml.Text(_out, MatroskaIds.MuxingApp, "BlueChat");
        Ebml.Text(_out, MatroskaIds.WritingApp, "BlueChat Recorder");
        Patch(infoSizeAt, Ebml.Size((ulong)(_out.Position - infoBodyAt), 8));

        PatchPosition(tracksSeekAt, _out.Position - _segmentDataAt);
        Ebml.Master(_out, MatroskaIds.Tracks, s => Ebml.Master(s, MatroskaIds.TrackEntry, t => TrackEntry(t, track)));
    }

    private static void TrackEntry(Stream t, WebmTrack track)
    {
        Ebml.Number(t, MatroskaIds.TrackNumber, 1);
        Ebml.Number(t, MatroskaIds.TrackUid, 1);
        Ebml.Text(t, MatroskaIds.CodecId, track.CodecId);
        switch (track)
        {
            case Vp8Track video:
                Ebml.Number(t, MatroskaIds.TrackType, 1);
                Ebml.Master(t, MatroskaIds.Video, v =>
                {
                    Ebml.Number(v, MatroskaIds.PixelWidth, (ulong)video.Width);
                    Ebml.Number(v, MatroskaIds.PixelHeight, (ulong)video.Height);
                });
                break;
            case OpusTrack:
                Ebml.Number(t, MatroskaIds.TrackType, 2);
                Ebml.Element(t, MatroskaIds.CodecPrivate, OpusHead());
                // Matroska's Opus mapping: the pre-skip in nanoseconds, and 80 ms of decoding before a seek point.
                Ebml.Number(t, MatroskaIds.CodecDelay, (ulong)(OpusTrack.PreSkip * 1_000_000_000L / 48_000));
                Ebml.Number(t, MatroskaIds.SeekPreRoll, 80_000_000);
                Ebml.Master(t, MatroskaIds.Audio, a =>
                {
                    Ebml.Real(a, MatroskaIds.SamplingFrequency, 48_000);
                    Ebml.Number(a, MatroskaIds.Channels, 2);
                });
                break;
        }
    }

    /// <summary>The "OpusHead" identification header (RFC 7845 §5.1): version 1, 2 channels, pre-skip, 48 kHz, gain 0, family 0.</summary>
    public static byte[] OpusHead()
    {
        var head = new byte[19];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1;
        head[9] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(10), OpusTrack.PreSkip);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), 48_000);
        return head;
    }

    /// <summary>Adds one frame at its time (milliseconds from the start, not going back).</summary>
    public void Write(long timeMs, bool keyFrame, ReadOnlySpan<byte> frame)
    {
        if (timeMs < _lastTime)
        {
            timeMs = _lastTime; // a late frame keeps the order players need
        }

        if (_firstTime < 0)
        {
            _firstTime = timeMs;
        }

        var video = _track is Vp8Track;
        var newCluster = _clusterStart < 0 || timeMs - _clusterTime > MaxClusterMs
            || (video ? keyFrame && timeMs > _clusterTime : timeMs - _clusterTime >= AudioClusterMs);
        if (newCluster)
        {
            CloseCluster();
            _clusterStart = _out.Position;
            _clusterTime = timeMs;
            _out.Write(Ebml.Id(MatroskaIds.Cluster));
            _clusterSizeAt = _out.Position;
            _out.Write([0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]); // unknown until the next cluster starts
            Ebml.Number(_out, MatroskaIds.Timestamp, (ulong)timeMs);
            if (keyFrame || !video)
            {
                _cues.Add((timeMs, _clusterStart - _segmentDataAt));
            }
        }

        // SimpleBlock: track 1, 16-bit offset from the cluster's time, flags (0x80 key frame), the frame.
        _out.Write(Ebml.Id(MatroskaIds.SimpleBlock));
        _out.Write(Ebml.Size((ulong)(frame.Length + 4)));
        Span<byte> head = stackalloc byte[4];
        head[0] = 0x81;
        BinaryPrimitives.WriteInt16BigEndian(head[1..], checked((short)(timeMs - _clusterTime)));
        head[3] = (byte)(keyFrame || !video ? 0x80 : 0x00);
        _out.Write(head);
        _out.Write(frame);
        _lastTime = timeMs;
    }

    /// <summary>Writes the Cues and the sizes and duration only known now. The file stays open for the caller to close.</summary>
    public void Finish(long lastFrameDurationMs)
    {
        CloseCluster();
        var cuesAt = _out.Position;
        Ebml.Master(_out, MatroskaIds.Cues, c =>
        {
            foreach (var (time, position) in _cues)
            {
                Ebml.Master(c, MatroskaIds.CuePoint, p =>
                {
                    Ebml.Number(p, MatroskaIds.CueTime, (ulong)time);
                    Ebml.Master(p, MatroskaIds.CueTrackPositions, t =>
                    {
                        Ebml.Number(t, MatroskaIds.CueTrack, 1);
                        Ebml.Number(t, MatroskaIds.CueClusterPosition, (ulong)position);
                    });
                });
            }
        });
        var end = _out.Position;
        PatchPosition(_cuesSeekAt, cuesAt - _segmentDataAt);
        var duration = _lastTime < 0 ? 0 : _lastTime + Math.Max(0, lastFrameDurationMs);
        var bytes = new byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(bytes, duration);
        Patch(_durationAt, bytes);
        Patch(_segmentSizeAt, Ebml.Size((ulong)(end - _segmentDataAt), 8));
        _out.Position = end;
        _out.Flush();
    }

    private void CloseCluster()
    {
        if (_clusterStart < 0)
        {
            return;
        }

        var end = _out.Position;
        Patch(_clusterSizeAt, Ebml.Size((ulong)(end - _clusterSizeAt - 8), 8));
        _out.Position = end;
    }

    /// <summary>A Seek entry whose SeekPosition (8 octets) is written later; returns where those octets are.</summary>
    private long Seek(uint id)
    {
        var target = Ebml.Id(id);
        var seekId = Ebml.Id(MatroskaIds.SeekId);
        var seekPosition = Ebml.Id(MatroskaIds.SeekPosition);
        var body = seekId.Length + 1 + target.Length + seekPosition.Length + 1 + 8;
        _out.Write(Ebml.Id(MatroskaIds.Seek));
        _out.Write(Ebml.Size((ulong)body));
        _out.Write(seekId);
        _out.Write(Ebml.Size((ulong)target.Length));
        _out.Write(target);
        _out.Write(seekPosition);
        _out.Write(Ebml.Size(8));
        var at = _out.Position;
        _out.Write(new byte[8]);
        return at;
    }

    private void PatchPosition(long at, long value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, (ulong)value);
        Patch(at, bytes);
    }

    private void Patch(long at, ReadOnlySpan<byte> bytes)
    {
        var back = _out.Position;
        _out.Position = at;
        _out.Write(bytes);
        _out.Position = back;
    }
}
