using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using BlueChat.Turn;
using Microsoft.AspNetCore.DataProtection;

namespace BlueChat.Infrastructure.Chat;

/// <summary>Where outgoing webhooks may call (docs/00 D50). Mutable so tests can let one reach a local service.</summary>
public sealed class OutgoingWebhookOptions
{
    /// <summary>Public addresses only, like link previews: a callback cannot reach the deployment's own network.</summary>
    public PeerAddressPolicy Addresses { get; set; } = PeerAddressPolicy.DenyPrivate();

    /// <summary>"The HTTPS endpoint that accepts JSON payloads": plain HTTP only when a test allows it.</summary>
    public bool AllowHttp { get; set; }

    /// <summary>"Your code gets five seconds to respond to the message before the connection times out."</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The answer is a message: the same 28 KB as an incoming webhook's.</summary>
    public int MaxResponseBytes { get; set; } = 28 * 1024;
}

/// <summary>The keys of outgoing webhooks: made here, shown once (Base64), kept sealed with Data Protection.</summary>
public sealed class OutgoingWebhookKeys(IDataProtectionProvider protection)
{
    private readonly IDataProtector _protector = protection.CreateProtector("BlueChat.OutgoingWebhookKeys.v1");

    public (string Base64, string Sealed) New()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        return (Convert.ToBase64String(key), _protector.Protect(Convert.ToBase64String(key)));
    }

    public byte[] Open(string sealedKey) => Convert.FromBase64String(_protector.Unprotect(sealedKey));

    /// <summary>"HMAC " + Base64(HMAC-SHA256(body, key)), as the Authorization header carries it.</summary>
    public static string Authorization(byte[] key, byte[] body) => "HMAC " + Convert.ToBase64String(HMACSHA256.HashData(key, body));
}

/// <summary>
/// Calls an outgoing webhook (docs/00 D50): POST of the activity JSON, signed, within the time limit, to a public HTTPS
/// address (the address is checked at connect time, so a name that later resolves inside the network is refused).
/// Returns the answer's body, or throws with why it failed.
/// </summary>
public sealed class OutgoingWebhookSender : IDisposable
{
    private readonly OutgoingWebhookOptions _options;
    private readonly HttpClient _http;

    public OutgoingWebhookSender(OutgoingWebhookOptions options)
    {
        _options = options;
        _http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, ConnectCallback = ConnectAsync, PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static bool IsAcceptedUrl(string url, bool allowHttp) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp))
        && string.IsNullOrEmpty(uri.UserInfo) && url.Length <= 2048;

    public Task<string> SendAsync(string url, byte[] key, byte[] body, CancellationToken ct) =>
        PostAsync(url, "application/json", body, OutgoingWebhookKeys.Authorization(key, body), _options.Timeout, ct);

    /// <summary>
    /// A POST to a public address under the same rules (change notifications, D90): the answer's body when it is a success, else
    /// <see cref="InvalidOperationException"/> with why.
    /// </summary>
    public async Task<string> PostAsync(string url, string contentType, byte[] body, string? authorization, TimeSpan timeout, CancellationToken ct)
    {
        if (!IsAcceptedUrl(url, _options.AllowHttp))
        {
            throw new InvalidOperationException("callback_url_refused");
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType) { CharSet = "utf-8" };
        if (authorization is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }

        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"callback_status_{(int)response.StatusCode}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            var buffer = new byte[_options.MaxResponseBytes + 1];
            var total = 0;
            int read;
            while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), deadline.Token)) > 0)
            {
                total += read;
            }

            return total > _options.MaxResponseBytes ? throw new InvalidOperationException("callback_answer_too_large")
                : Encoding.UTF8.GetString(buffer, 0, total);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("callback_timeout");
        }
        catch (HttpRequestException error) when (error.InnerException is RefusedCallbackAddressException)
        {
            throw new InvalidOperationException("callback_address_refused");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("callback_unreachable");
        }
    }

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = IPAddress.TryParse(context.DnsEndPoint.Host, out var literal) ? [literal]
            : await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        var allowed = addresses.Where(_options.Addresses.IsAllowed).ToArray();
        if (allowed.Length == 0 || allowed.Length != addresses.Length)
        {
            throw new RefusedCallbackAddressException(); // any internal address refuses the whole name
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public void Dispose() => _http.Dispose();

    private sealed class RefusedCallbackAddressException : Exception;
}
