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

    /// <summary>Largest preview image kept; a bigger one is not shown rather than cut off.</summary>
    public int MaxImageBytes { get; set; } = 2 * 1024 * 1024;
}

public sealed record FetchedPreview(string? Title, string? Description, string? SiteName, string? ImageUrl);

/// <summary>A preview image whose bytes are one of the plain raster formats (never SVG or other markup).</summary>
public sealed record FetchedImage(byte[] Content, string ContentType);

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
    public Task<FetchedPreview?> FetchAsync(Uri url, CancellationToken ct) => WithDeadlineAsync(token => FetchPageAsync(url, token), ct);

    private async Task<FetchedPreview?> FetchPageAsync(Uri url, CancellationToken ct)
    {
        var fetched = await GetAsync(url, ct);
        if (fetched is not var (response, finalUrl))
        {
            return null;
        }

        using (response)
        {
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType is not ("text/html" or "application/xhtml+xml"))
            {
                return null;
            }

            var (bytes, total, _) = await ReadLimitedAsync(response, _options.MaxBytes, ct);
            return Parse(Decode(response, bytes, total), finalUrl);
        }
    }

    /// <summary>The page's preview image, under the same address rules as the page. Null when refused, too large, or not
    /// PNG, JPEG, GIF or WebP by its bytes (the declared type is not trusted).</summary>
    public Task<FetchedImage?> FetchImageAsync(Uri url, CancellationToken ct) => WithDeadlineAsync(token => FetchImageBytesAsync(url, token), ct);

    /// <summary><see cref="LinkPreviewOptions.Timeout"/> covers the whole fetch, body included, so a server that sends one
    /// byte a second cannot hold a reader's request open. Running out of time is reported like a failed fetch.</summary>
    private async Task<T?> WithDeadlineAsync<T>(Func<CancellationToken, Task<T?>> fetch, CancellationToken ct) where T : class
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_options.Timeout);
        try
        {
            return await fetch(deadline.Token);
        }
        catch (OperationCanceledException error) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException("The page took too long.", error);
        }
    }

    private async Task<FetchedImage?> FetchImageBytesAsync(Uri url, CancellationToken ct)
    {
        var fetched = await GetAsync(url, ct);
        if (fetched is not var (response, _))
        {
            return null;
        }

        using (response)
        {
            if (response.Content.Headers.ContentLength > _options.MaxImageBytes)
            {
                return null;
            }

            var (bytes, total, complete) = await ReadLimitedAsync(response, _options.MaxImageBytes, ct);
            if (!complete)
            {
                return null;
            }

            var type = BlueChat.Infrastructure.Files.FileInspector.Inspect(bytes.AsSpan(0, Math.Min(total, BlueChat.Infrastructure.Files.FileInspector.HeadLength)), "image").ContentType;
            return type is "image/png" or "image/jpeg" or "image/gif" or "image/webp" ? new FetchedImage(bytes[..total], type) : null;
        }
    }

    /// <summary>GET following at most <see cref="LinkPreviewOptions.MaxRedirects"/> redirects, each checked again. Null when
    /// any hop is refused; throws for a failed status.</summary>
    private async Task<(HttpResponseMessage Response, Uri Url)?> GetAsync(Uri url, CancellationToken ct)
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

            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                response.Dispose();
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                response.Dispose();
                throw new HttpRequestException($"Status {(int)response.StatusCode}", null, response.StatusCode);
            }

            return (response, current);
        }

        return null;
    }

    /// <summary>The time a whole preview (page and image) may take.</summary>
    public TimeSpan Timeout => _options.Timeout;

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

    /// <summary>Reads at most <paramref name="limit"/> bytes; <c>Complete</c> is false when the body was longer.</summary>
    private static async Task<(byte[] Bytes, int Total, bool Complete)> ReadLimitedAsync(HttpResponseMessage response, int limit, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[limit];
        var total = 0;
        int read;
        while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), ct)) > 0)
        {
            total += read;
        }

        var complete = total < buffer.Length || await stream.ReadAsync(new byte[1], ct) == 0;
        return (buffer, total, complete);
    }

    private static string Decode(HttpResponseMessage response, byte[] buffer, int total)
    {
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
