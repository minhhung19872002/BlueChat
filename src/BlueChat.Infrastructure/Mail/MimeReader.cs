using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace BlueChat.Infrastructure.Mail;

/// <summary>One file in a received e-mail: an attachment, or an inline image (one with a Content-ID or an inline disposition).</summary>
public sealed record MimeFile(string Name, string ContentType, byte[] Content, bool Inline);

/// <summary>What a channel post needs from a received e-mail (T-754): who sent it, its subject, its text, its files.</summary>
public sealed record MimeMessage(string? FromAddress, string? FromName, string Subject, string Text, IReadOnlyList<MimeFile> Files);

/// <summary>
/// A reader of Internet messages (RFC 5322) and MIME (RFC 2045–2047, RFC 2231 file names): unfolded headers, encoded words, multipart bodies
/// in any depth, base64 and quoted-printable. The text is the first text/plain part, else the first text/html part reduced to text.
/// Malformed input reads as far as it makes sense; it never throws for bad mail, only for a body with no header block at all.
/// </summary>
public static partial class MimeReader
{
    private const int MaxDepth = 8;

    public static MimeMessage Read(byte[] raw)
    {
        var (headers, bodyStart) = Headers(raw, 0, raw.Length);
        if (headers.Count == 0)
        {
            throw new FormatException("No message headers.");
        }

        var (fromAddress, fromName) = Address(Header(headers, "From"));
        var subject = Clean(DecodeWords(Header(headers, "Subject") ?? ""));
        var plain = new List<string>();
        var html = new List<string>();
        var files = new List<MimeFile>();
        Walk(headers, raw, bodyStart, raw.Length, 0, plain, html, files);
        var text = plain.Count > 0 ? plain[0] : html.Count > 0 ? HtmlToText(html[0]) : "";
        return new MimeMessage(fromAddress, fromName, subject, text.Replace("\r\n", "\n").Trim(), files);
    }

    private static void Walk(List<KeyValuePair<string, string>> headers, byte[] raw, int start, int end, int depth,
        List<string> plain, List<string> html, List<MimeFile> files)
    {
        var (type, parameters) = ContentType(Header(headers, "Content-Type"));
        if (type.StartsWith("multipart/", StringComparison.Ordinal) && parameters.TryGetValue("boundary", out var boundary) && depth < MaxDepth)
        {
            foreach (var (partStart, partEnd) in Parts(raw, start, end, boundary))
            {
                var (partHeaders, partBody) = Headers(raw, partStart, partEnd);
                Walk(partHeaders, raw, partBody, partEnd, depth + 1, plain, html, files);
            }

            return;
        }

        var body = Decode(raw.AsSpan(start, Math.Max(0, end - start)), Header(headers, "Content-Transfer-Encoding"));
        var (disposition, dispositionParameters) = ContentType(Header(headers, "Content-Disposition"));
        var name = FileName(dispositionParameters) ?? FileName(parameters);
        var attached = disposition == "attachment" || (name is not null && !type.StartsWith("text/", StringComparison.Ordinal))
            || (!type.StartsWith("text/", StringComparison.Ordinal) && !type.StartsWith("multipart/", StringComparison.Ordinal) && type != "message/delivery-status");
        if (!attached && type == "text/plain")
        {
            plain.Add(Charset(parameters).GetString(body));
            return;
        }

        if (!attached && type == "text/html")
        {
            html.Add(Charset(parameters).GetString(body));
            return;
        }

        var inline = disposition == "inline" || (disposition.Length == 0 && Header(headers, "Content-ID") is not null);
        files.Add(new MimeFile(name ?? (type == "message/rfc822" ? "message.eml" : "attachment"), type.Length == 0 ? "application/octet-stream" : type, body, inline));
    }

    /// <summary>The header block from <paramref name="start"/>: unfolded name/value pairs, and where the body begins.</summary>
    private static (List<KeyValuePair<string, string>> Headers, int BodyStart) Headers(byte[] raw, int start, int end)
    {
        var headers = new List<KeyValuePair<string, string>>();
        var position = start;
        StringBuilder? current = null;
        string? name = null;
        while (position < end)
        {
            var lineEnd = Array.IndexOf(raw, (byte)'\n', position, end - position);
            var next = lineEnd < 0 ? end : lineEnd + 1;
            var length = (lineEnd < 0 ? end : lineEnd) - position;
            if (length > 0 && raw[position + length - 1] == '\r')
            {
                length--;
            }

            if (length == 0)
            {
                position = next;
                break;
            }

            // Header values may carry 8-bit UTF-8 (RFC 6532).
            var line = Encoding.UTF8.GetString(raw, position, length);
            if ((line[0] == ' ' || line[0] == '\t') && current is not null)
            {
                current.Append(' ').Append(line.TrimStart());
            }
            else
            {
                if (name is not null)
                {
                    headers.Add(new(name, current!.ToString().Trim()));
                }

                var colon = line.IndexOf(':');
                name = colon > 0 ? line[..colon].Trim() : null;
                current = colon > 0 ? new StringBuilder(line[(colon + 1)..]) : null;
            }

            position = next;
        }

        if (name is not null)
        {
            headers.Add(new(name, current!.ToString().Trim()));
        }

        return (headers, position);
    }

    private static string? Header(List<KeyValuePair<string, string>> headers, string name) =>
        headers.FirstOrDefault(header => string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    /// <summary>The parts between <c>--boundary</c> lines, up to <c>--boundary--</c>.</summary>
    private static IEnumerable<(int Start, int End)> Parts(byte[] raw, int start, int end, string boundary)
    {
        var marker = Encoding.ASCII.GetBytes("--" + boundary);
        var position = start;
        int? partStart = null;
        while (position < end)
        {
            var lineEnd = Array.IndexOf(raw, (byte)'\n', position, end - position);
            var next = lineEnd < 0 ? end : lineEnd + 1;
            if (raw.AsSpan(position, Math.Min(marker.Length, end - position)).SequenceEqual(marker))
            {
                if (partStart is { } open)
                {
                    // The line break before the boundary belongs to the boundary.
                    var close = position;
                    if (close > open && raw[close - 1] == '\n')
                    {
                        close--;
                    }

                    if (close > open && raw[close - 1] == '\r')
                    {
                        close--;
                    }

                    yield return (open, close);
                }

                var after = position + marker.Length;
                if (after + 1 < end && raw[after] == '-' && raw[after + 1] == '-')
                {
                    yield break;
                }

                partStart = next;
            }

            position = next;
        }

        if (partStart is { } last && last < end)
        {
            yield return (last, end);
        }
    }

    private static byte[] Decode(ReadOnlySpan<byte> body, string? encoding)
    {
        switch (encoding?.Trim().ToLowerInvariant())
        {
            case "base64":
                var text = new StringBuilder(body.Length);
                foreach (var b in body)
                {
                    if (b is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z' or >= (byte)'0' and <= (byte)'9' or (byte)'+' or (byte)'/')
                    {
                        text.Append((char)b);
                    }
                }

                // Padding is restored; a stray trailing character is dropped.
                var clean = text.ToString();
                clean = clean.Length % 4 == 1 ? clean[..^1] : clean;
                clean = clean.PadRight(clean.Length + ((4 - (clean.Length % 4)) % 4), '=');
                try
                {
                    return Convert.FromBase64String(clean);
                }
                catch (FormatException)
                {
                    return [];
                }

            case "quoted-printable":
                return QuotedPrintable(body, underscoreIsSpace: false);
            default:
                return body.ToArray();
        }
    }

    private static byte[] QuotedPrintable(ReadOnlySpan<byte> body, bool underscoreIsSpace)
    {
        var output = new List<byte>(body.Length);
        for (var i = 0; i < body.Length; i++)
        {
            var b = body[i];
            if (b == '=' && i + 2 < body.Length && IsHex(body[i + 1]) && IsHex(body[i + 2]))
            {
                output.Add((byte)((Hex(body[i + 1]) << 4) | Hex(body[i + 2])));
                i += 2;
            }
            else if (b == '=' && i + 1 < body.Length && (body[i + 1] == '\n' || body[i + 1] == '\r'))
            {
                // A soft line break.
                i += body[i + 1] == '\r' && i + 2 < body.Length && body[i + 2] == '\n' ? 2 : 1;
            }
            else
            {
                output.Add(underscoreIsSpace && b == '_' ? (byte)' ' : b);
            }
        }

        return [.. output];
    }

    private static bool IsHex(byte b) => b is >= (byte)'0' and <= (byte)'9' or >= (byte)'A' and <= (byte)'F' or >= (byte)'a' and <= (byte)'f';

    private static int Hex(byte b) => b <= '9' ? b - '0' : (b | 0x20) - 'a' + 10;

    /// <summary>A Content-Type or Content-Disposition value: its lower-case token and its parameters (RFC 2231 continuations joined).</summary>
    private static (string Value, Dictionary<string, string> Parameters) ContentType(string? header)
    {
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(header))
        {
            return ("", parameters);
        }

        var pieces = SplitParameters(header);
        var extended = new SortedDictionary<string, SortedDictionary<int, (string Value, bool Encoded)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var piece in pieces.Skip(1))
        {
            var equals = piece.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }

            var key = piece[..equals].Trim();
            var value = piece[(equals + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                value = value[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
            }

            var encoded = key.EndsWith('*');
            var bare = encoded ? key[..^1] : key;
            var star = bare.IndexOf('*');
            if (star > 0 && int.TryParse(bare[(star + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                (extended.TryGetValue(bare[..star], out var list) ? list : extended[bare[..star]] = [])[index] = (value, encoded);
            }
            else if (encoded)
            {
                extended[bare] = new SortedDictionary<int, (string, bool)> { [0] = (value, true) };
            }
            else
            {
                parameters[key] = value;
            }
        }

        foreach (var (key, sections) in extended)
        {
            string? charset = null;
            var joined = new StringBuilder();
            foreach (var (_, (value, encoded)) in sections)
            {
                var part = value;
                if (encoded && charset is null)
                {
                    // charset'language'value
                    var first = part.IndexOf('\'');
                    var second = first >= 0 ? part.IndexOf('\'', first + 1) : -1;
                    if (second > first)
                    {
                        charset = part[..first];
                        part = part[(second + 1)..];
                    }
                }

                joined.Append(encoded ? Percent(part, charset) : part);
            }

            parameters[key] = joined.ToString();
        }

        return (pieces[0].Trim().ToLowerInvariant(), parameters);
    }

    private static List<string> SplitParameters(string header)
    {
        var pieces = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        foreach (var c in header)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }

            if (c == ';' && !quoted)
            {
                pieces.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        pieces.Add(current.ToString());
        return pieces;
    }

    private static string Percent(string value, string? charset)
    {
        var bytes = new List<byte>();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '%' && i + 2 < value.Length && IsHex((byte)value[i + 1]) && IsHex((byte)value[i + 2]))
            {
                bytes.Add((byte)((Hex((byte)value[i + 1]) << 4) | Hex((byte)value[i + 2])));
                i += 2;
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(value[i].ToString()));
            }
        }

        return EncodingOf(charset).GetString([.. bytes]);
    }

    private static string? FileName(Dictionary<string, string> parameters) =>
        (parameters.TryGetValue("filename", out var name) || parameters.TryGetValue("name", out name)) && !string.IsNullOrWhiteSpace(name)
            ? DecodeWords(name) : null;

    private static Encoding Charset(Dictionary<string, string> parameters) => EncodingOf(parameters.GetValueOrDefault("charset"));

    /// <summary>The charsets .NET has without code-page providers; anything else reads as UTF-8 (invalid bytes become U+FFFD).</summary>
    private static Encoding EncodingOf(string? charset)
    {
        switch (charset?.Trim().ToLowerInvariant())
        {
            case "us-ascii" or "ascii":
                return Encoding.ASCII;
            case "iso-8859-1" or "latin1" or "latin-1":
                return Encoding.Latin1;
            case "utf-16":
                return Encoding.Unicode;
            default:
                return Encoding.UTF8;
        }
    }

    /// <summary>RFC 2047 encoded words (<c>=?charset?B|Q?text?=</c>); the space between two of them goes.</summary>
    public static string DecodeWords(string value) =>
        EncodedWord().Replace(SpaceBetweenWords().Replace(value, "$1$2"), match =>
        {
            var encoding = EncodingOf(match.Groups["charset"].Value.Split('*')[0]);
            var text = match.Groups["text"].Value;
            try
            {
                return match.Groups["kind"].Value.Equals("B", StringComparison.OrdinalIgnoreCase)
                    ? encoding.GetString(Convert.FromBase64String(text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=')))
                    : encoding.GetString(QuotedPrintable(Encoding.ASCII.GetBytes(text), underscoreIsSpace: true));
            }
            catch (FormatException)
            {
                return match.Value;
            }
        });

    /// <summary>The first mailbox of an address header: its address (lower-case) and display name.</summary>
    private static (string? Address, string? Name) Address(string? header)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return (null, null);
        }

        var decoded = DecodeWords(header);
        var angle = AngleAddress().Match(decoded);
        if (angle.Success)
        {
            var name = decoded[..angle.Index].Trim().Trim('"').Trim();
            return (angle.Groups[1].Value.Trim().ToLowerInvariant(), name.Length == 0 ? null : Clean(name));
        }

        var bare = BareAddress().Match(decoded);
        return bare.Success ? (bare.Value.ToLowerInvariant(), null) : (null, null);
    }

    /// <summary>One line, no control characters.</summary>
    private static string Clean(string value) => new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim();

    /// <summary>The text of an HTML body: no scripts or styles, line breaks for blocks, entities decoded.</summary>
    public static string HtmlToText(string html)
    {
        var text = Hidden().Replace(html, "");
        text = BlockBreak().Replace(text, "\n");
        text = Tag().Replace(text, "");
        text = WebUtility.HtmlDecode(text).Replace('\u00a0', ' ');
        text = Spaces().Replace(text, " ");
        text = BlankLines().Replace(text.Replace("\r", ""), "\n\n");
        return string.Join('\n', text.Split('\n').Select(line => line.Trim())).Trim();
    }

    [GeneratedRegex(@"=\?(?<charset>[^?]+)\?(?<kind>[BbQq])\?(?<text>[^?]*)\?=")]
    private static partial Regex EncodedWord();

    [GeneratedRegex(@"(=\?[^?]+\?[BbQq]\?[^?]*\?=)\s+(?==\?)")]
    private static partial Regex SpaceBetweenWords();

    [GeneratedRegex(@"<([^<>@\s]+@[^<>\s]+)>")]
    private static partial Regex AngleAddress();

    [GeneratedRegex(@"[^\s<>""(),;:]+@[^\s<>""(),;:]+")]
    private static partial Regex BareAddress();

    [GeneratedRegex(@"<(script|style|head)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"<\s*(br|/p|/div|/li|/tr|/h[1-6]|/blockquote)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockBreak();

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}
