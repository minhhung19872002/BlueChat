using BlueChat.Domain;
using BlueChat.Infrastructure.Storage;

namespace BlueChat.Infrastructure.Compliance;

/// <summary>
/// The text of a file DLP can read (T-254): Microsoft's DLP for Teams covers files shared in chats and channels
/// (learn.microsoft.com/purview/dlp-microsoft-teams). BlueChat reads plain-text files (text/*, JSON, XML, CSV, by type or name), up to
/// <see cref="ScanBytes"/> each, and the text of Word, Excel and PowerPoint files (Office Open XML, up to <see cref="OfficeBytes"/>;
/// <see cref="OfficeText"/>); other formats (old binary Office, PDF, images) are not opened.
/// </summary>
public static class AttachedFileText
{
    /// <summary>How much of a text file is read; the rest of a larger one is not scanned.</summary>
    public const int ScanBytes = 1024 * 1024;

    /// <summary>The largest Word, Excel or PowerPoint file opened; a larger one is not scanned.</summary>
    public const long OfficeBytes = 25L * 1024 * 1024;

    /// <summary>The file's name and text; null when its format is not read or its bytes are gone.</summary>
    public static async Task<string?> ReadAsync(IObjectStore objects, string bucket, string objectKey, string name, string contentType, long size, CancellationToken ct)
    {
        if (IsPlainText(contentType, name))
        {
            await using var part = await objects.GetRangeAsync(bucket, objectKey, 0, ScanBytes - 1, ct);
            if (part is null)
            {
                return null;
            }

            using var reader = new StreamReader(part.Content, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return name + '\n' + await reader.ReadToEndAsync(ct);
        }

        if (!OfficeText.IsOffice(name, contentType) || size > OfficeBytes)
        {
            return null;
        }

        await using var stored = await objects.GetAsync(bucket, objectKey, ct);
        if (stored is null)
        {
            return null;
        }

        // A ZIP is read from its end: the file is held in memory (at most OfficeBytes).
        using var copy = new MemoryStream();
        await stored.Content.CopyToAsync(copy, ct);
        copy.Position = 0;
        return name + '\n' + (OfficeText.Extract(copy, ScanBytes) ?? "");
    }

    private static bool IsPlainText(string contentType, string name)
    {
        var type = contentType.Split(';')[0].Trim().ToLowerInvariant();
        var extension = Path.GetExtension(name).ToLowerInvariant();
        return type.StartsWith("text/", StringComparison.Ordinal) || type is "application/json" or "application/xml" or "application/csv"
            || extension is ".txt" or ".csv" or ".tsv" or ".md" or ".json" or ".xml" or ".log";
    }
}
