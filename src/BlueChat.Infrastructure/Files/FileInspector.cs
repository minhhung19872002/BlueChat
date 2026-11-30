using System.Text;

namespace BlueChat.Infrastructure.Files;

/// <summary>What the bytes of an upload are (spec §8.7: "kiểm chữ ký byte, chặn loại nguy hiểm"). The type comes from the
/// file's leading bytes, never from the name or what the browser claimed.</summary>
public sealed record Inspection(string ContentType, bool Blocked, bool Inline);

public static class FileInspector
{
    public const int HeadLength = 512;

    /// <summary>Programs and scripts that run when opened: refused whatever their content looks like.</summary>
    private static readonly HashSet<string> BlockedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".com", ".scr", ".msi", ".msp", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".hta", ".cpl", ".lnk", ".pif", ".reg", ".jar", ".sh", ".app", ".dmg", ".pkg", ".apk", ".appx", ".msix", ".iso", ".gadget",
    };

    /// <summary>Types a browser can show without running anything; everything else is only downloaded.</summary>
    private static readonly HashSet<string> InlineTypes = new(StringComparer.Ordinal)
    {
        "image/png", "image/jpeg", "image/gif", "image/webp", "application/pdf", "video/mp4", "video/webm", "audio/mpeg", "audio/ogg", "audio/wav",
    };

    /// <summary>A name that would make the file run when opened (renaming may not turn a document into a program).</summary>
    public static bool IsBlockedName(string fileName) => BlockedExtensions.Contains(Path.GetExtension(fileName));

    public static Inspection Inspect(ReadOnlySpan<byte> head, string fileName)
    {
        var extension = Path.GetExtension(fileName);
        var type = Detect(head, extension);
        var executable = head.StartsWith("MZ"u8) || head.StartsWith((ReadOnlySpan<byte>)[0x7F, (byte)'E', (byte)'L', (byte)'F'])
            || head.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xED, 0xFA, 0xCE]) || head.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xED, 0xFA, 0xCF])
            || head.StartsWith((ReadOnlySpan<byte>)[0xCE, 0xFA, 0xED, 0xFE]) || head.StartsWith((ReadOnlySpan<byte>)[0xCF, 0xFA, 0xED, 0xFE]);
        var blocked = executable || BlockedExtensions.Contains(extension);
        return new Inspection(type, blocked, !blocked && InlineTypes.Contains(type));
    }

    private static string Detect(ReadOnlySpan<byte> head, string extension)
    {
        if (head.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G'])) return "image/png";
        if (head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return "image/jpeg";
        if (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8)) return "image/gif";
        if (head.Length >= 12 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        if (head.Length >= 12 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WAVE"u8)) return "audio/wav";
        if (head.StartsWith("%PDF-"u8)) return "application/pdf";
        if (head.Length >= 8 && head[4..8].SequenceEqual("ftyp"u8)) return "video/mp4";
        if (head.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3])) return "video/webm";
        if (head.StartsWith("ID3"u8) || head.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFB])) return "audio/mpeg";
        if (head.StartsWith("OggS"u8)) return "audio/ogg";
        if (head.StartsWith((ReadOnlySpan<byte>)[(byte)'P', (byte)'K', 3, 4]))
        {
            return extension.ToLowerInvariant() switch
            {
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
                _ => "application/zip",
            };
        }

        // Text without NUL bytes that decodes as UTF-8. Markup (HTML, SVG) is text too, so it is never shown inline.
        if (!head.Contains((byte)0) && IsUtf8(head)) return "text/plain";
        return "application/octet-stream";
    }

    private static bool IsUtf8(ReadOnlySpan<byte> head)
    {
        // The head may end inside a multi-byte character; ignore up to three trailing bytes.
        for (var cut = 0; cut <= Math.Min(3, head.Length); cut++)
        {
            if (System.Text.Unicode.Utf8.IsValid(head[..(head.Length - cut)]))
            {
                return true;
            }
        }

        return false;
    }
}
