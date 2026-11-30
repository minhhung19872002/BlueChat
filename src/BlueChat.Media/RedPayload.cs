using System.Buffers.Binary;

namespace BlueChat.Media;

/// <summary>
/// RTP payload for redundant audio (RFC 2198 §3), as browsers send it for Opus ("red/48000/2", fmtp "111/111"): block
/// headers (F=1: 1 byte F|PT, 14-bit timestamp offset, 10-bit length; the last one F=0: 1 byte F|PT), then the redundant
/// blocks oldest first and the primary block last. The SFU rewrites the blocks' payload types per receiver, or takes the
/// primary block out for a receiver that did not negotiate RED.
/// </summary>
public static class RedPayload
{
    public const int MaxBlocks = 8;

    /// <summary>Where the primary (newest) block is; false when the payload is not well formed.</summary>
    public static bool TryPrimary(ReadOnlySpan<byte> payload, out int offset, out int length)
    {
        offset = length = 0;
        var pos = 0;
        var redundant = 0;
        for (var blocks = 0; ; blocks++)
        {
            if (pos >= payload.Length || blocks >= MaxBlocks)
            {
                return false;
            }

            if ((payload[pos] & 0x80) == 0)
            {
                pos += 1;
                break;
            }

            if (pos + 4 > payload.Length)
            {
                return false;
            }

            redundant += BinaryPrimitives.ReadUInt16BigEndian(payload[(pos + 2)..]) & 0x3FF;
            pos += 4;
        }

        offset = pos + redundant;
        length = payload.Length - offset;
        return length >= 0;
    }

    /// <summary>Sets every block's payload type (all blocks carry the same codec in browsers' RED); false when malformed.</summary>
    public static bool RewriteBlockTypes(Span<byte> payload, byte payloadType)
    {
        var pos = 0;
        for (var blocks = 0; blocks < MaxBlocks && pos < payload.Length; blocks++)
        {
            var more = (payload[pos] & 0x80) != 0;
            payload[pos] = (byte)((payload[pos] & 0x80) | (payloadType & 0x7F));
            if (!more)
            {
                return true;
            }

            pos += 4;
        }

        return false;
    }

    /// <summary>
    /// The blocks of a RED payload, oldest first, the primary last (timestamp offset 0): each block's offset back from the
    /// packet's timestamp, and where its data is. Returns the count, or −1 when the payload is not well formed.
    /// </summary>
    public static int ReadBlocks(ReadOnlySpan<byte> payload, Span<(uint TimestampOffset, int Offset, int Length)> blocks)
    {
        var pos = 0;
        var count = 0;
        while (true)
        {
            if (pos >= payload.Length || count >= blocks.Length || count >= MaxBlocks)
            {
                return -1;
            }

            if ((payload[pos] & 0x80) == 0)
            {
                pos += 1;
                break;
            }

            if (pos + 4 > payload.Length)
            {
                return -1;
            }

            var word = BinaryPrimitives.ReadUInt32BigEndian(payload[pos..]);
            blocks[count++] = ((word >> 10) & 0x3FFF, 0, (int)(word & 0x3FF));
            pos += 4;
        }

        var data = pos;
        for (var i = 0; i < count; i++)
        {
            blocks[i].Offset = data;
            data += blocks[i].Length;
        }

        if (data > payload.Length)
        {
            return -1;
        }

        blocks[count] = (0, data, payload.Length - data);
        return count + 1;
    }

    /// <summary>
    /// Writes a RED payload (RFC 2198 §3): the given redundant blocks (oldest first, each with its timestamp offset back from
    /// the primary, under 2^14, and a length under 2^10), then the primary. Returns the length, or −1 when it does not fit.
    /// </summary>
    public static int Write(Span<byte> dest, byte payloadType, ReadOnlySpan<(uint TimestampOffset, byte[] Data, int Length)> redundant,
        ReadOnlySpan<byte> primary)
    {
        var size = redundant.Length * 4 + 1 + primary.Length;
        foreach (var block in redundant)
        {
            size += block.Length;
        }

        if (size > dest.Length)
        {
            return -1;
        }

        var pos = 0;
        foreach (var block in redundant)
        {
            if (block.TimestampOffset > 0x3FFF || block.Length > 0x3FF)
            {
                return -1;
            }

            BinaryPrimitives.WriteUInt32BigEndian(dest[pos..], 0x8000_0000u | (uint)(payloadType & 0x7F) << 24 | block.TimestampOffset << 10 | (uint)block.Length);
            pos += 4;
        }

        dest[pos++] = (byte)(payloadType & 0x7F);
        foreach (var block in redundant)
        {
            block.Data.AsSpan(0, block.Length).CopyTo(dest[pos..]);
            pos += block.Length;
        }

        primary.CopyTo(dest[pos..]);
        return pos + primary.Length;
    }
}

/// <summary>
/// The last audio frames one downstream slot carried, by RTP timestamp (in the slot's own timestamp space), so the node can
/// send each receiver more redundancy than the sender put in (docs/00 D35: two frames back instead of the browser's one).
/// Frames the sender's own RED recovered on the way up count too. Not thread-safe (the session's send lock guards it).
/// </summary>
public sealed class RedHistory
{
    /// <summary>Frames kept, and how far back the redundancy reaches.</summary>
    public const int Depth = 2;

    private const int MaxFrame = 0x3FF;
    private readonly (uint Timestamp, byte[] Data, int Length)[] _frames =
        [(0, new byte[MaxFrame], -1), (0, new byte[MaxFrame], -1), (0, new byte[MaxFrame], -1)];

    /// <summary>Forgets everything (the slot switched to another source: its timestamps start again).</summary>
    public void Clear()
    {
        for (var i = 0; i < _frames.Length; i++)
        {
            _frames[i].Length = -1;
        }
    }

    /// <summary>Keeps a frame; the oldest goes when full. Frames too large for a RED block are not kept.</summary>
    public void Add(uint timestamp, ReadOnlySpan<byte> frame)
    {
        if (frame.Length > MaxFrame)
        {
            return;
        }

        // An empty place if there is one, else the oldest frame's.
        var slot = -1;
        for (var i = 0; i < _frames.Length; i++)
        {
            if (_frames[i].Length >= 0 && _frames[i].Timestamp == timestamp)
            {
                return;
            }

            if (slot >= 0 && _frames[slot].Length < 0)
            {
                continue;
            }

            if (slot < 0 || _frames[i].Length < 0 || Before(_frames[i].Timestamp, _frames[slot].Timestamp))
            {
                slot = i;
            }
        }

        frame.CopyTo(_frames[slot].Data);
        _frames[slot].Timestamp = timestamp;
        _frames[slot].Length = frame.Length;
    }

    /// <summary>Up to <see cref="Depth"/> frames before <paramref name="timestamp"/> that a RED block can point back to, oldest first.</summary>
    public int Before(uint timestamp, Span<(uint TimestampOffset, byte[] Data, int Length)> into)
    {
        var count = 0;
        Span<int> order = stackalloc int[_frames.Length];
        for (var i = 0; i < _frames.Length; i++)
        {
            var back = timestamp - _frames[i].Timestamp;
            if (_frames[i].Length >= 0 && back is > 0 and <= 0x3FFF)
            {
                order[count++] = i;
            }
        }

        // Newest first, keep Depth, then write oldest first.
        order[..count].Sort((a, b) => (timestamp - _frames[a].Timestamp).CompareTo(timestamp - _frames[b].Timestamp));
        count = Math.Min(count, Math.Min(Depth, into.Length));
        for (var i = 0; i < count; i++)
        {
            var f = _frames[order[count - 1 - i]];
            into[i] = (timestamp - f.Timestamp, f.Data, f.Length);
        }

        return count;
    }

    private static bool Before(uint a, uint b) => (int)(a - b) < 0;
}
