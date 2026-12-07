using System.IO.Compression;
using System.Text;
using System.Xml;

namespace BlueChat.Infrastructure.Compliance;

/// <summary>
/// The text of an Office Open XML file (Word .docx, Excel .xlsx, PowerPoint .pptx; ECMA-376) for DLP (T-254). Such a file is a ZIP
/// of XML parts: Word keeps text in <c>w:t</c>, PowerPoint in <c>a:t</c>, Excel in shared strings (<c>t</c>) and cell values
/// (<c>v</c>, except indexes into the shared strings). Only the parts holding text are read, each through a byte counter that
/// does not trust the sizes the ZIP declares (a "ZIP bomb" stops at the limit), and DTDs are refused.
/// </summary>
public static class OfficeText
{
    /// <summary>Bytes of XML read from all parts of one file at most.</summary>
    public const long MaxXmlBytes = 32L * 1024 * 1024;

    public static bool IsOffice(string name, string contentType)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var type = contentType.Split(';')[0].Trim().ToLowerInvariant();
        return extension is ".docx" or ".docm" or ".xlsx" or ".xlsm" or ".pptx" or ".pptm"
            || type.StartsWith("application/vnd.openxmlformats-officedocument.", StringComparison.Ordinal);
    }

    /// <summary>Up to <paramref name="maxChars"/> characters of the file's text; null when it is not a readable Office file.</summary>
    public static string? Extract(Stream file, int maxChars)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        using (zip)
        {
            var text = new StringBuilder();
            long budget = MaxXmlBytes;
            foreach (var entry in zip.Entries.Where(e => Kind(e.FullName) is not null).OrderBy(e => e.FullName, StringComparer.Ordinal))
            {
                if (text.Length >= maxChars || budget <= 0)
                {
                    break;
                }

                try
                {
                    using var raw = entry.Open();
                    using var limited = new LimitedStream(raw, budget);
                    try
                    {
                        Read(limited, Kind(entry.FullName)!.Value, text, maxChars);
                    }
                    finally
                    {
                        budget -= limited.Consumed;
                    }
                }
                catch (LimitReachedException)
                {
                    // Over the limit (a "ZIP bomb" among them): keep what was read, open nothing more.
                    budget = 0;
                }
                catch (Exception e) when (e is XmlException or InvalidDataException)
                {
                    // A damaged part: keep what was read and go on with the others.
                }
            }

            return text.Length > maxChars ? text.ToString(0, maxChars) : text.ToString();
        }
    }

    private enum PartKind
    {
        Word,
        Slide,
        SharedStrings,
        Sheet,
    }

    private static PartKind? Kind(string path) => path switch
    {
        _ when path.StartsWith("word/", StringComparison.Ordinal) && path.EndsWith(".xml", StringComparison.Ordinal)
            && (path == "word/document.xml" || path.StartsWith("word/header", StringComparison.Ordinal) || path.StartsWith("word/footer", StringComparison.Ordinal)
                || path is "word/footnotes.xml" or "word/endnotes.xml" or "word/comments.xml") => PartKind.Word,
        _ when (path.StartsWith("ppt/slides/slide", StringComparison.Ordinal) || path.StartsWith("ppt/notesSlides/", StringComparison.Ordinal))
            && path.EndsWith(".xml", StringComparison.Ordinal) => PartKind.Slide,
        "xl/sharedStrings.xml" => PartKind.SharedStrings,
        _ when path.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal) && path.EndsWith(".xml", StringComparison.Ordinal) => PartKind.Sheet,
        _ => null,
    };

    private static void Read(Stream xml, PartKind kind, StringBuilder text, int maxChars)
    {
        using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true });
        var sharedStringCell = false;
        // Reading an element's content already moves to the node after it, which must not be skipped.
        var advanced = false;
        while ((advanced || reader.Read()) && text.Length < maxChars)
        {
            advanced = false;
            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (kind, reader.LocalName)
                {
                    case (PartKind.Sheet, "c"):
                        // t="s": the value is an index into the shared strings, not the cell's text.
                        sharedStringCell = reader.GetAttribute("t") == "s";
                        break;
                    case (PartKind.Word or PartKind.Slide or PartKind.SharedStrings, "t"):
                    case (PartKind.Sheet, "t"):
                    case (PartKind.Sheet, "v") when !sharedStringCell:
                        if (!reader.IsEmptyElement)
                        {
                            text.Append(reader.ReadElementContentAsString());
                            advanced = true;
                            if (kind == PartKind.Sheet)
                            {
                                text.Append('\n');
                            }
                        }

                        break;
                    case (PartKind.Word or PartKind.Slide, "tab"):
                        text.Append(' ');
                        break;
                    case (PartKind.Word or PartKind.Slide, "br"):
                        text.Append('\n');
                        break;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && (reader.LocalName == "p" || (kind == PartKind.SharedStrings && reader.LocalName == "si")))
            {
                // Paragraphs (and shared strings) end a line, so words of two of them never run together.
                text.Append('\n');
            }
        }
    }

    private sealed class LimitReachedException : Exception;

    /// <summary>Reads at most <c>limit</c> bytes, then fails: the ZIP's declared sizes are not trusted.</summary>
    private sealed class LimitedStream(Stream inner, long limit) : Stream
    {
        public long Consumed { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, (int)Math.Min(count, limit - Consumed + 1));
            Consumed += n;
            return Consumed > limit ? throw new LimitReachedException() : n;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => Consumed; set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
