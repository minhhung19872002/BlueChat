using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace BlueChat.Infrastructure.Mail;

public enum SmtpSecurity
{
    /// <summary>Plain SMTP (only for a relay on a trusted network, or tests).</summary>
    None,
    /// <summary>RFC 3207: plain connect, then STARTTLS before anything else is sent.</summary>
    StartTls,
    /// <summary>RFC 8314: TLS from the first byte (port 465).</summary>
    Implicit,
}

/// <summary>Where mail goes (docs/00 D28). Without BC_SMTP_HOST no mail is sent.</summary>
public sealed record SmtpOptions
{
    public required string Host { get; init; }

    public int Port { get; init; } = 587;

    public SmtpSecurity Security { get; init; } = SmtpSecurity.StartTls;

    public string? User { get; init; }

    public string? Password { get; init; }

    /// <summary>The sender address, e.g. "BlueChat &lt;no-reply@example.com&gt;" is built from this and <see cref="FromName"/>.</summary>
    public required string From { get; init; }

    public string FromName { get; init; } = "BlueChat";
}

/// <summary>
/// One message: plain text and HTML alternatives, UTF-8; an iCalendar invitation adds a third alternative,
/// text/calendar with its iTIP method (iMIP, RFC 6047 §2.4), which calendar apps show with Accept/Decline.
/// </summary>
/// <param name="FromName">The sender's name in place of the configured one (T-875); the address is always the configured one.</param>
/// <param name="ReplyTo">Where answers go, when not to the sender: some calendar apps answer there rather than to the ORGANIZER (T-977).</param>
public sealed record MailMessage(string To, string Subject, string Text, string Html, string? Calendar = null, string? CalendarMethod = null,
    string? FromName = null, string? ReplyTo = null);

public sealed class SmtpException(string message) : Exception(message);

/// <summary>BlueChat's own SMTP client (spec 8.4: "máy khách SMTP tự viết"), RFC 5321 with RFC 3207 STARTTLS, RFC 8314
/// implicit TLS, RFC 4954 AUTH PLAIN, and an RFC 5322/2045–2047 message. The server's certificate is checked as usual
/// (no option turns that off).</summary>
public sealed class SmtpSender(SmtpOptions options, TimeProvider clock)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public async Task SendAsync(MailMessage message, CancellationToken ct)
    {
        RequireAddress(message.To);
        RequireAddress(options.From);
        if (message.ReplyTo is not null)
        {
            RequireAddress(message.ReplyTo);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        var token = timeout.Token;
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(options.Host, options.Port, token);
        Stream stream = tcp.GetStream();
        if (options.Security == SmtpSecurity.Implicit)
        {
            stream = await TlsAsync(stream, token);
        }

        var session = new Session(stream);
        try
        {
            await ConverseAsync(message, stream, session, next => session = next, token);
        }
        finally
        {
            session.Dispose();
        }
    }

    private async Task ConverseAsync(MailMessage message, Stream stream, Session session, Action<Session> replaced, CancellationToken token)
    {
        await session.ExpectAsync(220, token);
        var extensions = await session.EhloAsync(token);
        if (options.Security == SmtpSecurity.StartTls)
        {
            if (!extensions.Contains("STARTTLS"))
            {
                throw new SmtpException("The server does not offer STARTTLS.");
            }

            await session.CommandAsync("STARTTLS", 220, token);
            session.Dispose();
            session = new Session(await TlsAsync(stream, token));
            replaced(session);
            extensions = await session.EhloAsync(token);
        }

        if (options.User is { } user)
        {
            if (!extensions.Any(line => line.StartsWith("AUTH", StringComparison.Ordinal) && line.Contains("PLAIN", StringComparison.Ordinal)))
            {
                throw new SmtpException("The server does not offer AUTH PLAIN.");
            }

            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"\0{user}\0{options.Password}"));
            await session.CommandAsync($"AUTH PLAIN {credentials}", 235, token);
        }

        await session.CommandAsync($"MAIL FROM:<{options.From}>", 250, token);
        await session.CommandAsync($"RCPT TO:<{message.To}>", 250, token, alsoOk: 251);
        await session.CommandAsync("DATA", 354, token);
        await session.WriteDataAsync(Compose(message), token);
        await session.ExpectAsync(250, token);
        await session.CommandAsync("QUIT", 221, token);
    }

    private async Task<Stream> TlsAsync(Stream inner, CancellationToken ct)
    {
        var tls = new SslStream(inner, leaveInnerStreamOpen: false);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = options.Host }, ct);
        return tls;
    }

    /// <summary>Addresses go into commands and headers as they are: anything that could end a line or break the angle
    /// brackets is refused.</summary>
    private static void RequireAddress(string address)
    {
        if (address.Length is 0 or > 254 || address.Any(c => c is '\r' or '\n' or '<' or '>' or ' ' || char.IsControl(c)) || !address.Contains('@'))
        {
            throw new SmtpException("The address is not valid.");
        }
    }

    /// <summary>RFC 5322 headers (RFC 2047 encoded words for non-ASCII), multipart/alternative with base64 UTF-8 parts.</summary>
    public string Compose(MailMessage message)
    {
        var boundary = "bc-" + Guid.NewGuid().ToString("N");
        var domain = options.From[(options.From.IndexOf('@') + 1)..];
        var text = new StringBuilder();
        var fromName = string.IsNullOrWhiteSpace(message.FromName) ? options.FromName : message.FromName.Trim();
        text.Append("From: ").Append(NameWord(fromName)).Append(" <").Append(options.From).Append(">\r\n");
        text.Append("To: <").Append(message.To).Append(">\r\n");
        if (message.ReplyTo is { } replyTo)
        {
            text.Append("Reply-To: <").Append(replyTo).Append(">\r\n");
        }

        text.Append("Subject: ").Append(Word(message.Subject)).Append("\r\n");
        text.Append("Date: ").Append(clock.GetUtcNow().ToString("ddd, dd MMM yyyy HH:mm:ss +0000", CultureInfo.InvariantCulture)).Append("\r\n");
        text.Append("Message-ID: <").Append(Guid.NewGuid().ToString("N")).Append('@').Append(domain).Append(">\r\n");
        text.Append("MIME-Version: 1.0\r\n");
        text.Append("Auto-Submitted: auto-generated\r\n");
        text.Append("Content-Type: multipart/alternative; boundary=\"").Append(boundary).Append("\"\r\n\r\n");
        var parts = new List<(string Type, string Body)> { ("text/plain; charset=utf-8", message.Text), ("text/html; charset=utf-8", message.Html) };
        if (message.Calendar is { } calendar && message.CalendarMethod is { } method && method.All(char.IsAsciiLetterUpper))
        {
            parts.Add(($"text/calendar; charset=utf-8; method={method}", calendar));
        }

        foreach (var (type, body) in parts)
        {
            text.Append("--").Append(boundary).Append("\r\n");
            text.Append("Content-Type: ").Append(type).Append("\r\n");
            text.Append("Content-Transfer-Encoding: base64\r\n\r\n");
            var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(body));
            for (var i = 0; i < encoded.Length; i += 76)
            {
                text.Append(encoded.AsSpan(i, Math.Min(76, encoded.Length - i))).Append("\r\n");
            }
        }

        text.Append("--").Append(boundary).Append("--\r\n");
        return text.ToString();
    }

    /// <summary>RFC 2047 "B" encoded word when the text is not plain printable ASCII.</summary>
    /// <summary>A display name: an encoded word whenever it holds an RFC 5322 special, so a name can never add an address.</summary>
    private static string NameWord(string value)
    {
        var clean = value.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
        return clean.Any(c => c is < ' ' or > '~' || "\"(),.:;<>@[\\]".Contains(c))
            ? $"=?utf-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(clean))}?="
            : clean;
    }

    private static string Word(string value)
    {
        var clean = value.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
        return clean.All(c => c is >= ' ' and <= '~') ? clean : $"=?utf-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(clean))}?=";
    }

    /// <summary>The line protocol: CRLF lines, multi-line replies ("250-…" then "250 …").</summary>
    private sealed class Session(Stream stream) : IDisposable
    {
        public void Dispose() => reader.Dispose();

        private readonly StreamReader reader = new(stream, Encoding.ASCII, false, 1024, leaveOpen: true);

        public async Task<int> ReadReplyAsync(List<string>? lines, CancellationToken ct)
        {
            while (true)
            {
                var line = await reader.ReadLineAsync(ct) ?? throw new SmtpException("The server closed the connection.");
                if (line.Length < 3 || !int.TryParse(line.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var code))
                {
                    throw new SmtpException("The server sent a malformed reply.");
                }

                lines?.Add(line.Length > 4 ? line[4..] : "");
                if (line.Length == 3 || line[3] == ' ')
                {
                    return code;
                }
            }
        }

        public async Task ExpectAsync(int code, CancellationToken ct, int? alsoOk = null)
        {
            var got = await ReadReplyAsync(null, ct);
            if (got != code && got != alsoOk)
            {
                throw new SmtpException($"The server answered {got} where {code} was expected.");
            }
        }

        public async Task CommandAsync(string command, int code, CancellationToken ct, int? alsoOk = null)
        {
            await WriteAsync(command + "\r\n", ct);
            await ExpectAsync(code, ct, alsoOk);
        }

        public async Task<HashSet<string>> EhloAsync(CancellationToken ct)
        {
            await WriteAsync($"EHLO {System.Net.Dns.GetHostName()}\r\n", ct);
            var lines = new List<string>();
            if (await ReadReplyAsync(lines, ct) != 250)
            {
                throw new SmtpException("EHLO was refused.");
            }

            return lines.Skip(1).Select(line => line.ToUpperInvariant()).ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>The message, with RFC 5321 §4.5.2 dot-stuffing, then the terminating "." line.</summary>
        public Task WriteDataAsync(string data, CancellationToken ct)
        {
            var stuffed = new StringBuilder();
            foreach (var line in data.Split("\r\n"))
            {
                stuffed.Append(line.StartsWith('.') ? "." + line : line).Append("\r\n");
            }

            if (data.EndsWith("\r\n", StringComparison.Ordinal))
            {
                stuffed.Length -= 2;
            }

            stuffed.Append(".\r\n");
            return WriteAsync(stuffed.ToString(), ct);
        }

        private async Task WriteAsync(string text, CancellationToken ct)
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes(text), ct);
            await stream.FlushAsync(ct);
        }
    }
}
