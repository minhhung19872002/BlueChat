using BlueChat.Media.Rtp;
using BlueChat.Media.Rtp.Payload;

namespace BlueChat.Media;

public enum MediaKind
{
    Audio,
    Video,
}

/// <summary>What <see cref="SlotForwarder.Forward"/> decided for one incoming packet.</summary>
public enum ForwardResult
{
    /// <summary>Rewritten in place: send it on the slot.</summary>
    Send,

    /// <summary>Not for this slot (another source, or older than the switch point).</summary>
    Drop,

    /// <summary>From the source the slot is switching to, but not a key frame yet: ask that sender for one.</summary>
    NeedKeyFrame,
}

/// <summary>
/// One downstream slot (docs/00 D33): a stream with its own SSRC that a receiver decodes as one continuous track while
/// its source changes (another speaker, another simulcast layer). On every packet it rewrites SSRC, sequence number and
/// timestamp, and for VP8 PictureID and TL0PICIDX, so the receiver never sees a gap or a jump backwards (spec §6.5).
/// Video switches only at a key frame of the new source; audio at any packet. Not thread-safe: one slot is driven by one
/// receive loop. Allocation-free.
/// </summary>
public sealed class SlotForwarder(uint ssrc, MediaKind kind, int clockRate)
{
    private const uint NoSource = 0;

    private uint _source = NoSource;
    private uint _pending = NoSource;

    private bool _started;
    private ushort _lastOutSeq;
    private uint _lastOutTs;
    private long _lastOutAtTicks;

    // Offsets: out = in + offset (mod 2^n).
    private ushort _seqOffset;
    private uint _tsOffset;
    private int _pictureIdOffset;
    private byte _tl0Offset;
    private ushort _highestInSeq;
    private ushort _switchSeq;
    private bool _haveVp8State;
    private int _lastOutPictureId;
    private byte _lastOutTl0;

    public uint Ssrc { get; } = ssrc;

    public MediaKind Kind { get; } = kind;

    /// <summary>The source currently forwarded (0 = none yet).</summary>
    public uint Source => _source;

    /// <summary>The source the slot waits to switch to (0 = no switch pending).</summary>
    public uint PendingSource => _pending;

    public long Forwarded { get; private set; }

    /// <summary>How many times the slot changed source (another person or another layer).</summary>
    public long Switches { get; private set; }

    /// <summary>Asks the slot to carry <paramref name="source"/> from now on (0 = stop). Video waits for its key frame.</summary>
    public void SetSource(uint source)
    {
        if (source == _source)
        {
            _pending = NoSource;
            return;
        }

        if (source == NoSource)
        {
            _source = NoSource;
            _pending = NoSource;
            return;
        }

        _pending = source;
    }

    /// <summary>
    /// Decides on one decrypted RTP packet of any source and, when it is for this slot, rewrites it in place.
    /// <paramref name="isVp8"/> enables PictureID/TL0PICIDX continuity; <paramref name="nowTicks"/> is a monotonic clock
    /// (<see cref="TimeProvider.GetTimestamp"/>) used to keep the timestamp moving across a switch.
    /// </summary>
    public ForwardResult Forward(Span<byte> packet, in RtpHeader header, bool isKeyFrame, bool isVp8, long nowTicks, long ticksPerSecond)
    {
        var ssrc = header.Ssrc;
        if (ssrc == _pending && (Kind == MediaKind.Audio || isKeyFrame))
        {
            SwitchTo(header, isVp8, packet, nowTicks, ticksPerSecond);
        }
        else if (ssrc == _pending)
        {
            // Not the key frame yet: the current source (if any) keeps playing meanwhile.
            return ForwardResult.NeedKeyFrame;
        }
        else if (ssrc != _source || _source == NoSource)
        {
            return ForwardResult.Drop;
        }

        return Rewrite(packet, header, isVp8, nowTicks);
    }

    private void SwitchTo(in RtpHeader header, bool isVp8, Span<byte> packet, long nowTicks, long ticksPerSecond)
    {
        _source = _pending;
        _pending = NoSource;
        Switches++;
        if (!_started)
        {
            // The first source keeps its own numbering shifted to the slot's (random) start: offsets 0.
            _seqOffset = 0;
            _tsOffset = 0;
            _started = true;
        }
        else
        {
            _seqOffset = (ushort)(_lastOutSeq + 1 - header.SequenceNumber);
            // Advance the timestamp by the wall time since the last packet sent, at least one tick.
            var elapsed = Math.Max(1, (nowTicks - _lastOutAtTicks) * clockRate / ticksPerSecond);
            _tsOffset = (uint)(_lastOutTs + (uint)elapsed - header.Timestamp);
        }

        _switchSeq = header.SequenceNumber;
        _highestInSeq = (ushort)(header.SequenceNumber - 1);
        if (isVp8 && Kind == MediaKind.Video)
        {
            var d = Vp8.ReadDescriptor(packet[header.PayloadOffset..(header.PayloadOffset + header.PayloadLength)]);
            if (_haveVp8State)
            {
                if (d.PictureId >= 0)
                {
                    _pictureIdOffset = ((_lastOutPictureId + 1 - d.PictureId) % 0x8000 + 0x8000) % 0x8000;
                }

                if (d.Tl0PicIdx >= 0)
                {
                    _tl0Offset = (byte)(_lastOutTl0 + 1 - d.Tl0PicIdx);
                }
            }
            else
            {
                _pictureIdOffset = 0;
                _tl0Offset = 0;
            }
        }
    }

    private ForwardResult Rewrite(Span<byte> packet, in RtpHeader header, bool isVp8, long nowTicks)
    {
        // A late packet of this source from before the switch point would land on numbers already used: drop it.
        if (SequenceNumbers.Diff(header.SequenceNumber, _switchSeq) < 0)
        {
            return ForwardResult.Drop;
        }

        var outSeq = (ushort)(header.SequenceNumber + _seqOffset);
        var outTs = header.Timestamp + _tsOffset;
        RtpHeader.WriteSsrc(packet, Ssrc);
        RtpHeader.WriteSequenceNumber(packet, outSeq);
        RtpHeader.WriteTimestamp(packet, outTs);
        if (isVp8 && Kind == MediaKind.Video)
        {
            var payload = packet[header.PayloadOffset..(header.PayloadOffset + header.PayloadLength)];
            var d = Vp8.ReadDescriptor(payload);
            if (d.PictureId >= 0)
            {
                var pid = (d.PictureId + _pictureIdOffset) & (d.PictureIdBits == 15 ? 0x7FFF : 0x7F);
                Vp8.RewritePictureId(payload, pid);
                _lastOutPictureId = pid;
            }

            if (d.Tl0PicIdx >= 0)
            {
                var tl0 = (byte)(d.Tl0PicIdx + _tl0Offset);
                Vp8.RewriteTl0PicIdx(payload, tl0);
                _lastOutTl0 = tl0;
            }

            _haveVp8State = true;
        }

        if (SequenceNumbers.IsNewer(header.SequenceNumber, _highestInSeq))
        {
            _highestInSeq = header.SequenceNumber;
            _lastOutSeq = outSeq;
            _lastOutTs = outTs;
            _lastOutAtTicks = nowTicks;
        }

        Forwarded++;
        return ForwardResult.Send;
    }
}
