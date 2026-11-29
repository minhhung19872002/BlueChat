using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace BlueChat.Infrastructure.Storage;

public sealed class S3Options
{
    public required Uri Endpoint { get; init; }

    public required string Region { get; init; }

    public required string AccessKey { get; init; }

    public required string SecretKey { get; init; }
}

public sealed record StoredObject(Stream Content, string ContentType, long Length) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Content.DisposeAsync();
}

public sealed record UploadedPart(int Number, string ETag);

/// <summary>Object storage used by BlueChat (files, recordings, exports, backups).</summary>
public interface IObjectStore
{
    Task PutAsync(string bucket, string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken ct);

    /// <summary>Null when the object does not exist.</summary>
    Task<StoredObject?> GetAsync(string bucket, string key, CancellationToken ct);

    Task DeleteAsync(string bucket, string key, CancellationToken ct);

    Task<string> StartMultipartAsync(string bucket, string key, string contentType, CancellationToken ct);

    Task<UploadedPart> UploadPartAsync(string bucket, string key, string uploadId, int number, ReadOnlyMemory<byte> content, CancellationToken ct);

    Task CompleteMultipartAsync(string bucket, string key, string uploadId, IReadOnlyList<UploadedPart> parts, CancellationToken ct);

    Task AbortMultipartAsync(string bucket, string key, string uploadId, CancellationToken ct);
}

/// <summary>A minimal S3 client (path-style URLs, SigV4 with a signed SHA-256 of every body) for the S3-compatible store
/// of docs/00 Z5. Bodies are passed as memory: callers upload in parts of a few megabytes.</summary>
public sealed class S3ObjectStore(HttpClient http, S3Options options, TimeProvider clock) : IObjectStore
{
    public async Task PutAsync(string bucket, string key, ReadOnlyMemory<byte> content, string contentType, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Put, bucket, key, null, content, contentType, ct);
        await EnsureAsync(response, ct);
    }

    public async Task<StoredObject?> GetAsync(string bucket, string key, CancellationToken ct)
    {
        var response = await SendAsync(HttpMethod.Get, bucket, key, null, null, null, ct, HttpCompletionOption.ResponseHeadersRead);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            response.Dispose();
            return null;
        }

        await EnsureAsync(response, ct);
        return new StoredObject(await response.Content.ReadAsStreamAsync(ct), response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream",
            response.Content.Headers.ContentLength ?? -1);
    }

    public async Task DeleteAsync(string bucket, string key, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Delete, bucket, key, null, null, null, ct);
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            await EnsureAsync(response, ct);
        }
    }

    public async Task<string> StartMultipartAsync(string bucket, string key, string contentType, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, bucket, key, "uploads=", ReadOnlyMemory<byte>.Empty, contentType, ct);
        await EnsureAsync(response, ct);
        var xml = XDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return xml.Descendants().First(element => element.Name.LocalName == "UploadId").Value;
    }

    public async Task<UploadedPart> UploadPartAsync(string bucket, string key, string uploadId, int number, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Put, bucket, key, $"partNumber={number}&uploadId={SigV4.Encode(uploadId, false)}", content, null, ct);
        await EnsureAsync(response, ct);
        return new UploadedPart(number, response.Headers.ETag?.Tag ?? throw new InvalidOperationException("S3 returned no ETag for a part."));
    }

    public async Task CompleteMultipartAsync(string bucket, string key, string uploadId, IReadOnlyList<UploadedPart> parts, CancellationToken ct)
    {
        var body = new XElement("CompleteMultipartUpload", parts.OrderBy(part => part.Number).Select(part =>
            new XElement("Part", new XElement("PartNumber", part.Number), new XElement("ETag", part.ETag))));
        using var response = await SendAsync(HttpMethod.Post, bucket, key, $"uploadId={SigV4.Encode(uploadId, false)}",
            Encoding.UTF8.GetBytes(body.ToString(SaveOptions.DisableFormatting)), "application/xml", ct);
        await EnsureAsync(response, ct);
        // S3 may answer 200 with an error document when completing fails.
        var text = await response.Content.ReadAsStringAsync(ct);
        if (text.Contains("<Error>", StringComparison.Ordinal))
        {
            throw new HttpRequestException($"S3 could not complete the upload: {text}");
        }
    }

    public async Task AbortMultipartAsync(string bucket, string key, string uploadId, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Delete, bucket, key, $"uploadId={SigV4.Encode(uploadId, false)}", null, null, ct);
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            await EnsureAsync(response, ct);
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string bucket, string key, string? query, ReadOnlyMemory<byte>? body,
        string? contentType, CancellationToken ct, HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead)
    {
        var uri = new Uri(options.Endpoint, $"/{SigV4.Encode(bucket, false)}/{SigV4.Encode(key, true)}{(query is null ? "" : "?" + query)}");
        var payloadHash = body is { } bytes ? SigV4.Hex(SHA256.HashData(bytes.Span)) : SigV4.EmptyPayloadHash;
        var now = clock.GetUtcNow();
        var host = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        var headers = new Dictionary<string, string>
        {
            ["host"] = host,
            ["x-amz-content-sha256"] = payloadHash,
            ["x-amz-date"] = SigV4.AmzDate(now),
        };
        var request = new HttpRequestMessage(method, uri);
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        request.Headers.TryAddWithoutValidation("x-amz-date", headers["x-amz-date"]);
        request.Headers.TryAddWithoutValidation("Authorization",
            SigV4.Authorization(method.Method, uri, headers, payloadHash, now, options.Region, "s3", options.AccessKey, options.SecretKey));
        if (body is { } content)
        {
            request.Content = new ReadOnlyMemoryContent(content);
            if (contentType is not null)
            {
                request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            }
        }

        try
        {
            return await http.SendAsync(request, completion, ct);
        }
        finally
        {
            request.Dispose();
        }
    }

    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"S3 answered {(int)response.StatusCode}: {detail}", null, response.StatusCode);
        }
    }
}
