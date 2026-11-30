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
}
