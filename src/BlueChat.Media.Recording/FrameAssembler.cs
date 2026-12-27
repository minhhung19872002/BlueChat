using System.Buffers;
using BlueChat.Media.Rtp;
using BlueChat.Media.Rtp.Payload;

namespace BlueChat.Media.Recording;

/// <summary>One coded frame out of RTP: its bytes, its RTP time (unwrapped to 64 bits), and for video whether it is a key frame and its size.</summary>
public sealed record CodedFrame(byte[] Data, long RtpTime, bool KeyFrame, int Width = 0, int Height = 0);

/// <summary>
/// Turns one stream's RTP packets (SRTP already removed, in arrival order) into whole frames for the recorder (spec §6.7).
/// Packets of a frame share its RTP timestamp; the marker bit ends it.
/// </summary>
public abstract class FrameAssembler
{
    private long _timeBase = -1;
    private uint _lastTimestamp;

    /// <summary>The frame finished by this packet, if any.</summary>
    public abstract CodedFrame? Push(ReadOnlySpan<byte> packet);

    /// <summary>RTP timestamps wrap at 2^32 (RFC 3550 §5.1): the unwrapped time keeps counting up.</summary>
    protected long Unwrap(uint timestamp)
    {
        if (_timeBase < 0)
        {
            _timeBase = timestamp;
            _lastTimestamp = timestamp;
            return timestamp;
        }

        var delta = (int)(timestamp - _lastTimestamp);
        _timeBase += delta;
        _lastTimestamp = timestamp;
        return _timeBase;
    }
}

/// <summary>Opus (RFC 7587): one packet, one frame.</summary>
public sealed class OpusAssembler : FrameAssembler
{
    public override CodedFrame? Push(ReadOnlySpan<byte> packet)
    {
        var header = RtpHeader.Parse(packet);
        if (header.PayloadLength == 0)
        {
            return null; // DTX keep-alive without audio
        }

        return new CodedFrame(packet.Slice(header.PayloadOffset, header.PayloadLength).ToArray(), Unwrap(header.Timestamp), true);
    }
}

/// <summary>
/// VP8 (RFC 7741): a frame starts at S=1 with partition 0 and ends at the marker bit; the payload descriptor is removed.
/// A gap in sequence numbers inside a frame drops that frame, and after any loss nothing is written until the next key
/// frame (spec §6.7: "xử lý mất gói, ghi khung khoá tiếp theo"), since frames that refer to a lost one would not decode.
/// The key frame's header gives the size (RFC 6386 §9.1), so a size change mid-stream comes through.
/// </summary>
public sealed class Vp8Assembler : FrameAssembler
{
    private readonly ArrayBufferWriter<byte> _frame = new();
    private ushort _expected;
    private bool _haveSequence;
    private bool _inFrame;
    private bool _frameBroken;
    private bool _needKeyFrame = true;
    private uint _frameTimestamp;
    private bool _frameIsKey;

    public int LostFrames { get; private set; }

    /// <summary>A packet was lost (or nothing came yet): frames are skipped until a key frame.</summary>
    public bool WaitingForKeyFrame => _needKeyFrame;

    public override CodedFrame? Push(ReadOnlySpan<byte> packet)
    {
        var header = RtpHeader.Parse(packet);
        var payload = packet.Slice(header.PayloadOffset, header.PayloadLength);
        var gap = _haveSequence && header.SequenceNumber != _expected;
        _expected = (ushort)(header.SequenceNumber + 1);
        _haveSequence = true;
        if (payload.IsEmpty)
        {
            return null; // padding-only probe
        }

        Vp8Descriptor descriptor;
        try
        {
            descriptor = Vp8.ReadDescriptor(payload);
        }
        catch (RtpParseException)
        {
            // A packet that makes no sense is a lost one: its frame goes, not the whole recording (BUG-371).
            _frameBroken = true;
            _needKeyFrame = true;
            return null;
        }

        var data = payload[descriptor.Length..];
        if (gap)
        {
            // Something in between is missing: whatever frame was being built cannot be trusted.
            if (_inFrame)
            {
                _frameBroken = true;
            }

            _needKeyFrame = true;
        }

        var starts = descriptor.StartOfPartition && descriptor.PartitionId == 0;
        if (starts)
        {
            if (_inFrame && !_frameBroken)
            {
                // The previous frame's last packet (marker) never came.
                LostFrames++;
                _needKeyFrame = true;
            }

            _frame.ResetWrittenCount();
            _inFrame = true;
            _frameBroken = false;
            _frameTimestamp = header.Timestamp;
            _frameIsKey = descriptor.IsKeyFrame;
        }
        else if (!_inFrame || header.Timestamp != _frameTimestamp)
        {
            _inFrame = false;
            return null;
        }

        _frame.Write(data);
        if (!header.Marker)
        {
            return null;
        }

        _inFrame = false;
        if (_frameBroken)
        {
            LostFrames++;
            return null;
        }

        if (_needKeyFrame && !_frameIsKey)
        {
            return null;
        }

        _needKeyFrame = false;
        var bytes = _frame.WrittenSpan.ToArray();
        var (width, height) = _frameIsKey ? KeyFrameSize(bytes) : (0, 0);
        return new CodedFrame(bytes, Unwrap(_frameTimestamp), _frameIsKey, width, height);
    }

    /// <summary>RFC 6386 §9.1: a key frame's 3-byte tag, the start code 9D 01 2A, then 14-bit width and height (little-endian).</summary>
    public static (int Width, int Height) KeyFrameSize(ReadOnlySpan<byte> frame) =>
        frame.Length >= 10 && frame[3] == 0x9D && frame[4] == 0x01 && frame[5] == 0x2A
            ? ((frame[6] | frame[7] << 8) & 0x3FFF, (frame[8] | frame[9] << 8) & 0x3FFF)
            : (0, 0);
}
