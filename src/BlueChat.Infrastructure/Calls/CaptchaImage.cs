using System.IO.Compression;
using System.Security.Cryptography;

namespace BlueChat.Infrastructure.Calls;

/// <summary>
/// A CAPTCHA picture (T-758): a few characters drawn from BlueChat's own stroke font, each turned, slanted and shifted, over lines and
/// specks, as a greyscale PNG. Only BCL pieces: the strokes are rasterised here, the rows compressed with <see cref="ZLibStream"/>, the
/// chunks checked with a CRC-32 computed here.
/// </summary>
public static class CaptchaImage
{
    public const int Width = 220, Height = 80, Length = 5;

    /// <summary>Characters that cannot be mistaken for one another (no 0/O, 1/I, 5/S…).</summary>
    public const string Alphabet = "2346789ACEFHKMNPRTXY";

    // Each glyph: strokes as polylines on a 4 × 6 grid (x right, y down).
    private static readonly Dictionary<char, float[][]> Glyphs = new()
    {
        ['2'] = [[0, 1, 1, 0, 3, 0, 4, 1, 4, 2, 0, 6, 4, 6]],
        ['3'] = [[0, 0, 4, 0, 2, 2.5f, 4, 3.5f, 4, 5, 3, 6, 1, 6, 0, 5]],
        ['4'] = [[3, 6, 3, 0, 0, 4, 4, 4]],
        ['6'] = [[4, 0, 1, 0, 0, 2, 0, 5, 1, 6, 3, 6, 4, 5, 4, 4, 3, 3, 0, 3]],
        ['7'] = [[0, 0, 4, 0, 1, 6]],
        ['8'] = [[1, 3, 0, 2, 0, 1, 1, 0, 3, 0, 4, 1, 4, 2, 3, 3, 1, 3, 0, 4, 0, 5, 1, 6, 3, 6, 4, 5, 4, 4, 3, 3]],
        ['9'] = [[4, 3, 1, 3, 0, 2, 0, 1, 1, 0, 3, 0, 4, 1, 4, 4, 3, 6, 0, 6]],
        ['A'] = [[0, 6, 2, 0, 4, 6], [1, 3.5f, 3, 3.5f]],
        ['C'] = [[4, 0, 1, 0, 0, 1, 0, 5, 1, 6, 4, 6]],
        ['E'] = [[4, 0, 0, 0, 0, 6, 4, 6], [0, 3, 3, 3]],
        ['F'] = [[4, 0, 0, 0, 0, 6], [0, 3, 3, 3]],
        ['H'] = [[0, 0, 0, 6], [4, 0, 4, 6], [0, 3, 4, 3]],
        ['K'] = [[0, 0, 0, 6], [4, 0, 0, 3.5f], [1.5f, 2.5f, 4, 6]],
        ['M'] = [[0, 6, 0, 0, 2, 3, 4, 0, 4, 6]],
        ['N'] = [[0, 6, 0, 0, 4, 6, 4, 0]],
        ['P'] = [[0, 6, 0, 0, 3, 0, 4, 1, 4, 2, 3, 3, 0, 3]],
        ['R'] = [[0, 6, 0, 0, 3, 0, 4, 1, 4, 2, 3, 3, 0, 3], [2, 3, 4, 6]],
        ['T'] = [[0, 0, 4, 0], [2, 0, 2, 6]],
        ['X'] = [[0, 0, 4, 6], [4, 0, 0, 6]],
        ['Y'] = [[0, 0, 2, 3, 4, 0], [2, 3, 2, 6]],
    };

    public static string NewAnswer()
    {
        Span<char> answer = stackalloc char[Length];
        for (var i = 0; i < Length; i++)
        {
            answer[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return new string(answer);
    }

    /// <summary>What a person typed, as compared: upper case, no spaces.</summary>
    public static string Normalise(string? typed) => new string((typed ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

    public static byte[] Png(string answer)
    {
        var pixels = new byte[Width * Height];
        Array.Fill(pixels, (byte)236);
        // Specks under the text.
        for (var i = 0; i < 500; i++)
        {
            pixels[RandomNumberGenerator.GetInt32(pixels.Length)] = (byte)RandomNumberGenerator.GetInt32(120, 220);
        }

        var x = 10f + Random(0, 8);
        foreach (var c in answer)
        {
            var scale = Random(5.8f, 7f);
            var angle = Random(-0.35f, 0.35f);
            var slant = Random(-0.3f, 0.3f);
            var top = Random(6, 18);
            var ink = (byte)RandomNumberGenerator.GetInt32(20, 90);
            var (cos, sin) = (MathF.Cos(angle), MathF.Sin(angle));
            foreach (var stroke in Glyphs[c])
            {
                for (var p = 0; p + 3 < stroke.Length; p += 2)
                {
                    (float X, float Y) Place(float gx, float gy)
                    {
                        // Centre the glyph, slant, turn, scale, then place it.
                        var (cx, cy) = (gx - 2 + (slant * (3 - gy)), gy - 3);
                        return (x + (2 * scale) + (((cx * cos) - (cy * sin)) * scale), top + (3 * scale) + (((cx * sin) + (cy * cos)) * scale));
                    }

                    var from = Place(stroke[p], stroke[p + 1]);
                    var to = Place(stroke[p + 2], stroke[p + 3]);
                    Line(pixels, from.X, from.Y, to.X, to.Y, 1.7f, ink);
                }
            }

            x += (4 * scale) + Random(4, 9);
        }

        // Lines across the text.
        for (var i = 0; i < 3; i++)
        {
            Line(pixels, 0, Random(10, Height - 10), Width, Random(10, Height - 10), 0.8f, (byte)RandomNumberGenerator.GetInt32(60, 140));
        }

        return Encode(pixels);
    }

    private static float Random(float min, float max) => min + ((max - min) * RandomNumberGenerator.GetInt32(0, 10_000) / 10_000f);

    private static void Line(byte[] pixels, float x0, float y0, float x1, float y1, float radius, byte ink)
    {
        var length = MathF.Max(1, MathF.Sqrt(((x1 - x0) * (x1 - x0)) + ((y1 - y0) * (y1 - y0))));
        for (var t = 0f; t <= length; t += 0.5f)
        {
            var (px, py) = (x0 + ((x1 - x0) * t / length), y0 + ((y1 - y0) * t / length));
            for (var yy = (int)(py - radius); yy <= (int)(py + radius); yy++)
            {
                for (var xx = (int)(px - radius); xx <= (int)(px + radius); xx++)
                {
                    if (xx >= 0 && xx < Width && yy >= 0 && yy < Height && ((xx - px) * (xx - px)) + ((yy - py) * (yy - py)) <= radius * radius)
                    {
                        pixels[(yy * Width) + xx] = Math.Min(pixels[(yy * Width) + xx], ink);
                    }
                }
            }
        }
    }

    /// <summary>An 8-bit greyscale PNG (RFC 2083): IHDR, one IDAT of unfiltered rows, IEND.</summary>
    private static byte[] Encode(byte[] pixels)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header, Width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), Height);
        header[8] = 8; // bit depth
        header[9] = 0; // greyscale
        Chunk(output, "IHDR", header);
        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                for (var y = 0; y < Height; y++)
                {
                    zlib.WriteByte(0);
                    zlib.Write(pixels, y * Width, Width);
                }
            }

            Chunk(output, "IDAT", compressed.ToArray());
        }

        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void Chunk(Stream output, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        output.Write(number);
        var typed = new byte[4 + data.Length];
        System.Text.Encoding.ASCII.GetBytes(type, typed);
        data.CopyTo(typed, 4);
        output.Write(typed);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(number, Crc32(typed));
        output.Write(number);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++)
        {
            c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        }

        return c;
    }).ToArray();

    public static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }
}
