using System.Buffers.Binary;
using System.Text;

namespace BlueChat.Media.Recording;

/// <summary>
/// EBML (RFC 8794) encoding: element IDs as written in the Matroska/WebM specifications (their marker bits included),
/// sizes as variable-length integers (VINT), and the element payload types WebM uses.
/// </summary>
public static class Ebml
{
    /// <summary>The largest value a VINT of 8 octets holds; all ones is reserved for "unknown size" (RFC 8794 §6.2).</summary>
    public const ulong MaxSize = (1UL << 56) - 2;

    /// <summary>The smallest VINT for a size (RFC 8794 §4): 1 octet up to 126, … 8 octets.</summary>
    public static byte[] Size(ulong value)
    {
        for (var length = 1; length <= 8; length++)
        {
            if (value < (1UL << (7 * length)) - 1)
            {
                return Size(value, length);
            }
        }

        throw new ArgumentOutOfRangeException(nameof(value), "EBML sizes stop at 2^56 - 2.");
    }

    /// <summary>A VINT of a fixed length (sizes patched later keep their room).</summary>
    public static byte[] Size(ulong value, int length)
    {
        if (length is < 1 or > 8 || value >= (1UL << (7 * length)) - 1)
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }

        var bytes = new byte[length];
        for (var i = length - 1; i >= 0; i--)
        {
            bytes[i] = (byte)value;
            value >>= 8;
        }

        bytes[0] |= (byte)(0x80 >> (length - 1));
        return bytes;
    }

    /// <summary>An element ID as its bytes (1–4 octets, marker included).</summary>
    public static byte[] Id(uint id) => id switch
    {
        <= 0xFF => [(byte)id],
        <= 0xFFFF => [(byte)(id >> 8), (byte)id],
        <= 0xFFFFFF => [(byte)(id >> 16), (byte)(id >> 8), (byte)id],
        _ => [(byte)(id >> 24), (byte)(id >> 16), (byte)(id >> 8), (byte)id],
    };

    public static void Element(Stream output, uint id, ReadOnlySpan<byte> payload)
    {
        output.Write(Id(id));
        output.Write(Size((ulong)payload.Length));
        output.Write(payload);
    }

    /// <summary>Unsigned integer in the fewest octets (at least one).</summary>
    public static void Number(Stream output, uint id, ulong value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        var skip = 0;
        while (skip < 7 && bytes[skip] == 0)
        {
            skip++;
        }

        Element(output, id, bytes[skip..]);
    }

    /// <summary>An unsigned integer in exactly 8 octets (a position patched later).</summary>
    public static long NumberFixed(Stream output, uint id, ulong value)
    {
        output.Write(Id(id));
        output.Write(Size(8));
        var at = output.Position;
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        output.Write(bytes);
        return at;
    }

    public static long Real(Stream output, uint id, double value)
    {
        output.Write(Id(id));
        output.Write(Size(8));
        var at = output.Position;
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(bytes, value);
        output.Write(bytes);
        return at;
    }

    public static void Text(Stream output, uint id, string value) => Element(output, id, Encoding.UTF8.GetBytes(value));

    /// <summary>A master element built in memory, then written with its exact size.</summary>
    public static void Master(Stream output, uint id, Action<Stream> children)
    {
        using var body = new MemoryStream();
        children(body);
        Element(output, id, body.ToArray());
    }
}

/// <summary>The Matroska/WebM element IDs BlueChat writes (matroska.org/technical/elements, webmproject.org/docs/container).</summary>
public static class MatroskaIds
{
    public const uint Ebml = 0x1A45DFA3;
    public const uint EbmlVersion = 0x4286;
    public const uint EbmlReadVersion = 0x42F7;
    public const uint EbmlMaxIdLength = 0x42F2;
    public const uint EbmlMaxSizeLength = 0x42F3;
    public const uint DocType = 0x4282;
    public const uint DocTypeVersion = 0x4287;
    public const uint DocTypeReadVersion = 0x4285;
    public const uint Segment = 0x18538067;
    public const uint SeekHead = 0x114D9B74;
    public const uint Seek = 0x4DBB;
    public const uint SeekId = 0x53AB;
    public const uint SeekPosition = 0x53AC;
    public const uint Info = 0x1549A966;
    public const uint TimestampScale = 0x2AD7B1;
    public const uint Duration = 0x4489;
    public const uint MuxingApp = 0x4D80;
    public const uint WritingApp = 0x5741;
    public const uint Tracks = 0x1654AE6B;
    public const uint TrackEntry = 0xAE;
    public const uint TrackNumber = 0xD7;
    public const uint TrackUid = 0x73C5;
    public const uint TrackType = 0x83;
    public const uint CodecId = 0x86;
    public const uint CodecPrivate = 0x63A2;
    public const uint CodecDelay = 0x56AA;
    public const uint SeekPreRoll = 0x56BB;
    public const uint Video = 0xE0;
    public const uint PixelWidth = 0xB0;
    public const uint PixelHeight = 0xBA;
    public const uint Audio = 0xE1;
    public const uint SamplingFrequency = 0xB5;
    public const uint Channels = 0x9F;
    public const uint Cluster = 0x1F43B675;
    public const uint Timestamp = 0xE7;
    public const uint SimpleBlock = 0xA3;
    public const uint Cues = 0x1C53BB6B;
    public const uint CuePoint = 0xBB;
    public const uint CueTime = 0xB3;
    public const uint CueTrackPositions = 0xB7;
    public const uint CueTrack = 0xF7;
    public const uint CueClusterPosition = 0xF1;
    public const uint Void = 0xEC;
}
