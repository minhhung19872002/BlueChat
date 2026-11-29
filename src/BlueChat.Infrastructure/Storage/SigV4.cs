using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BlueChat.Infrastructure.Storage;

/// <summary>AWS Signature Version 4 (header form), written on the .NET cryptography of the BCL. Used to talk to the S3
/// API of Garage (docs/00 Z5) without an SDK.</summary>
public static class SigV4
{
    public const string Algorithm = "AWS4-HMAC-SHA256";
    public const string EmptyPayloadHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    /// <summary>Returns the Authorization header value. <paramref name="headers"/> are the headers to sign, by name; they
    /// must include <c>host</c> and <c>x-amz-date</c>.</summary>
    public static string Authorization(string method, Uri uri, IReadOnlyDictionary<string, string> headers, string payloadHash,
        DateTimeOffset now, string region, string service, string accessKey, string secretKey)
    {
        var date = now.UtcDateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var scope = $"{date}/{region}/{service}/aws4_request";
        var signed = headers.Keys.Select(name => name.ToLowerInvariant()).Order(StringComparer.Ordinal).ToArray();
        var canonicalHeaders = string.Concat(signed.Select(name =>
            $"{name}:{Collapse(headers.First(header => string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)).Value)}\n"));
        var canonical = string.Join('\n', method, CanonicalPath(uri), CanonicalQuery(uri), canonicalHeaders, string.Join(';', signed), payloadHash);
        var stringToSign = string.Join('\n', Algorithm, now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture), scope,
            Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
        var key = Hmac(Hmac(Hmac(Hmac(Encoding.UTF8.GetBytes("AWS4" + secretKey), date), region), service), "aws4_request");
        var signature = Hex(Hmac(key, stringToSign));
        return $"{Algorithm} Credential={accessKey}/{scope}, SignedHeaders={string.Join(';', signed)}, Signature={signature}";
    }

    public static string AmzDate(DateTimeOffset now) => now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    public static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(bytes);

    /// <summary>RFC 3986 unreserved characters stay, everything else is percent-encoded in upper-case hex.</summary>
    public static string Encode(string value, bool keepSlash)
    {
        var builder = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_' or '.' or '~' || (keepSlash && c == '/'))
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    // The URI already carries the encoded path; S3 signs it as sent (no double encoding, no dot-segment removal).
    private static string CanonicalPath(Uri uri) => string.IsNullOrEmpty(uri.AbsolutePath) ? "/" : uri.AbsolutePath;

    private static string CanonicalQuery(Uri uri)
    {
        var query = uri.Query.TrimStart('?');
        if (query.Length == 0)
        {
            return string.Empty;
        }

        return string.Join('&', query.Split('&').Select(pair =>
            {
                var parts = pair.Split('=', 2);
                return (Name: Encode(Uri.UnescapeDataString(parts[0]), false), Value: Encode(Uri.UnescapeDataString(parts.Length > 1 ? parts[1] : ""), false));
            })
            .OrderBy(pair => pair.Name, StringComparer.Ordinal).ThenBy(pair => pair.Value, StringComparer.Ordinal)
            .Select(pair => $"{pair.Name}={pair.Value}"));
    }

    private static string Collapse(string value) => string.Join(' ', value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));
}
