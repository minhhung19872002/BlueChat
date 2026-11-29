using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using AngleSharp.Html.Parser;
using BlueChat.Turn;

namespace BlueChat.Infrastructure.Chat;

/// <summary>Which addresses link previews may reach. Production uses <see cref="PeerAddressPolicy.DenyPrivate"/>: only
/// public unicast addresses, the same rules as the TURN relay. Tests may allow a loopback server explicitly.</summary>
public sealed class LinkPreviewOptions
{
    public PeerAddressPolicy Addresses { get; set; } = PeerAddressPolicy.DenyPrivate();

    /// <summary>Ports a preview may connect to; web pages only.</summary>
    public IReadOnlySet<int> Ports { get; set; } = new HashSet<int> { 80, 443 };

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    public int MaxBytes { get; set; } = 512 * 1024;

    public int MaxRedirects { get; set; } = 3;
}

public sealed record FetchedPreview(string? Title, string? Description, string? SiteName, string? ImageUrl);

/// <summary>Reads the title, description and site name of a public web page (spec §8.1: proxy fetch, SSRF blocked, size
/// limited). The server resolves the host itself and checks the address it actually connects to, so a DNS answer that
/// changes between check and connect (rebinding) cannot reach an internal address. Redirects are followed by hand and
/// each hop is checked again.</summary>
public sealed class LinkPreviewFetcher : IDisposable
{
    private readonly LinkPreviewOptions _options;
    private readonly HttpClient _http;

    public LinkPreviewFetcher(LinkPreviewOptions options)
    {
        _options = options;
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            ConnectTimeout = options.Timeout,
            ConnectCallback = ConnectAsync,
        };
        _http = new HttpClient(handler) { Timeout = options.Timeout };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("BlueChat-LinkPreview", "1.0"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
    }

    /// <summary>Null when the address is refused (not public, wrong scheme or port) or the page is not HTML; throws
    /// <see cref="HttpRequestException"/> or <see cref="TaskCanceledException"/> when the fetch itself fails.</summary>
    public async Task<FetchedPreview?> FetchAsync(Uri url, CancellationToken ct)
    {
        var current = url;
        for (var hop = 0; hop <= _options.MaxRedirects; hop++)
        {
            if (!IsAllowedUrl(current))
            {
                return null;
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (HttpRequestException error) when (error.InnerException is RefusedAddressException)
            {
                return null;
            }

            using (response)
            {
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    current = location.IsAbsoluteUri ? location : new Uri(current, location);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new HttpRequestException($"Status {(int)response.StatusCode}", null, response.StatusCode);
                }

                var mediaType = response.Content.Headers.ContentType?.MediaType;
                if (mediaType is not ("text/html" or "application/xhtml+xml"))
                {
                    return null;
                }

                var html = await ReadLimitedAsync(response, ct);
                return Parse(html, current);
            }
        }

        return null;
    }

    public bool IsAllowedUrl(Uri url) =>
        url.IsAbsoluteUri && url.Scheme is "http" or "https" && string.IsNullOrEmpty(url.UserInfo) && _options.Ports.Contains(url.Port);

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = IPAddress.TryParse(context.DnsEndPoint.Host, out var literal) ? [literal]
            : await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        var allowed = addresses.Where(_options.Addresses.IsAllowed).ToArray();
        if (allowed.Length == 0 || allowed.Length != addresses.Length)
        {
            // A name that resolves to any internal address is refused as a whole.
            throw new RefusedAddressException();
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct);
            if (socket.RemoteEndPoint is not IPEndPoint remote || !_options.Addresses.IsAllowed(remote.Address))
            {
                throw new RefusedAddressException();
            }

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task<string> ReadLimitedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[_options.MaxBytes];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), ct)) > 0)
        {
            total += read;
        }

        var charset = response.Content.Headers.ContentType?.CharSet;
        Encoding encoding;
        try
        {
            encoding = charset is null ? Encoding.UTF8 : Encoding.GetEncoding(charset.Trim('"'));
        }
        catch (ArgumentException)
        {
            encoding = Encoding.UTF8;
        }

        return encoding.GetString(buffer, 0, total);
    }

    internal static FetchedPreview Parse(string html, Uri pageUrl)
    {
        using var document = new HtmlParser().ParseDocument(html);
        string? Meta(string key) => document.QuerySelector($"meta[property='{key}'], meta[name='{key}']")?.GetAttribute("content")?.Trim();
        var title = Meta("og:title") ?? document.Title?.Trim();
        var description = Meta("og:description") ?? Meta("description");
        var site = Meta("og:site_name") ?? pageUrl.Host;
        var image = Meta("og:image");
        var imageUrl = image is not null && Uri.TryCreate(pageUrl, image, out var absolute) && absolute.Scheme is "http" or "https"
            && absolute.AbsoluteUri.Length <= 2048 ? absolute.AbsoluteUri : null;
        return new FetchedPreview(Clip(title, 300), Clip(description, 1000), Clip(site, 200), imageUrl);
    }

    private static string? Clip(string? value, int length)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        value = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return value.Length <= length ? value : value[..(length - 1)] + "…";
    }

    public void Dispose() => _http.Dispose();

    private sealed class RefusedAddressException : Exception;
}
