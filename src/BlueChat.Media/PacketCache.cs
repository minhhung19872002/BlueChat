using System.Buffers.Binary;
using BlueChat.Media.Rtp;

namespace BlueChat.Media;

/// <summary>
/// The last packets sent on one slot, by their outgoing sequence number, to answer NACKs (RFC 4585 §6.2.1) with RTX
/// (RFC 4588). Fixed-size ring of preallocated buffers: storing and looking up never allocates. Not thread-safe (one
/// slot, one loop).
/// </summary>
public sealed class PacketCache
{
    public const int MaxPacket = 1500;

    private readonly byte[][] _buffers;
    private readonly int[] _lengths;
    private readonly ushort[] _seqs;
    private readonly long[] _sentAt;

    public PacketCache(int capacity = 512)
    {
        if (capacity <= 0 || (capacity & (capacity - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "a power of two");
        }

        _buffers = new byte[capacity][];
        for (var i = 0; i < capacity; i++)
        {
            _buffers[i] = new byte[MaxPacket];
        }

        _lengths = new int[capacity];
        _seqs = new ushort[capacity];
        _sentAt = new long[capacity];
    }

    public int Capacity => _buffers.Length;

    /// <summary>Keeps a copy of a packet as it was sent (already rewritten for the slot).</summary>
    public void Store(ReadOnlySpan<byte> packet, ushort sequenceNumber, long sentAtTicks)
    {
        if (packet.Length > MaxPacket)
        {
            return;
        }

        var i = sequenceNumber & (Capacity - 1);
        packet.CopyTo(_buffers[i]);
        _lengths[i] = packet.Length;
        _seqs[i] = sequenceNumber;
        _sentAt[i] = sentAtTicks;
    }

    /// <summary>The stored packet with this outgoing sequence number, or empty when it is gone or never was.</summary>
    public ReadOnlySpan<byte> Find(ushort sequenceNumber, out long sentAtTicks)
    {
        var i = sequenceNumber & (Capacity - 1);
        sentAtTicks = _sentAt[i];
        return _lengths[i] > 0 && _seqs[i] == sequenceNumber ? _buffers[i].AsSpan(0, _lengths[i]) : [];
    }
}

/// <summary>RTX packets (RFC 4588 §4): the original header with the RTX SSRC, payload type and sequence, then the
/// original sequence number (OSN) before the original payload.</summary>
public static class Rtx
{
    /// <summary>Writes the retransmission of <paramref name="original"/> into <paramref name="destination"/>; returns its length (0: too big).</summary>
    public static int Wrap(ReadOnlySpan<byte> original, Span<byte> destination, uint rtxSsrc, byte rtxPayloadType, ushort rtxSequence)
    {
        var header = RtpHeader.Parse(original);
        var headerLength = header.PayloadOffset;
        var length = headerLength + 2 + header.PayloadLength;
        if (destination.Length < length)
        {
            return 0;
        }

        original[..headerLength].CopyTo(destination);
        // No padding in the retransmission (RFC 4588 §4: padding is not part of the payload).
        destination[0] &= 0xDF;
        BinaryPrimitives.WriteUInt16BigEndian(destination[headerLength..], header.SequenceNumber);
        original.Slice(header.PayloadOffset, header.PayloadLength).CopyTo(destination[(headerLength + 2)..]);
        RtpHeader.WriteSsrc(destination, rtxSsrc);
        RtpHeader.WritePayloadType(destination, rtxPayloadType);
        RtpHeader.WriteSequenceNumber(destination, rtxSequence);
        return length;
    }
}

/// <summary>
/// Key frame requests to one sender (PLI, RFC 4585 §6.3.1), merged: at most one per <see cref="MinInterval"/> however many
/// receivers and slots ask (spec §6.5 "gộp và hạn chế tần suất PLI/FIR").
/// </summary>
public sealed class KeyFrameRequests(TimeProvider clock)
{
    public static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(500);

    private long _last = long.MinValue;

    /// <summary>True when a PLI should go out now.</summary>
    public bool Due()
    {
        var now = clock.GetTimestamp();
        if (_last != long.MinValue && clock.GetElapsedTime(_last, now) < MinInterval)
        {
            return false;
        }

        _last = now;
        return true;
    }
}
