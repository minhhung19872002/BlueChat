using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BlueChat.Infrastructure.Push;

/// <summary>Message encryption for Web Push, RFC 8291 over the "aes128gcm" content coding of RFC 8188, from .NET's ECDH
/// P-256, HMAC-SHA-256 (HKDF) and AES-GCM only. One record, as RFC 8291 §4 requires.</summary>
public static class WebPushCrypto
{
    public const int RecordSize = 4096;

    /// <summary>Header (86 octets) + padding delimiter + tag leave this much for the payload in one 4096-octet record.</summary>
    public const int MaxPayload = RecordSize - 86 - 1 - 16;

    private static readonly byte[] KeyInfoLabel = "WebPush: info\0"u8.ToArray();
    private static readonly byte[] CekInfo = "Content-Encoding: aes128gcm\0\u0001"u8.ToArray();
    private static readonly byte[] NonceInfo = "Content-Encoding: nonce\0\u0001"u8.ToArray();

    /// <summary>Encrypts <paramref name="plaintext"/> for one subscription. <paramref name="serverKey"/> and
    /// <paramref name="salt"/> must be fresh for every message; tests pass fixed ones to check the RFC's vectors.</summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> userAgentPublic, ReadOnlySpan<byte> authSecret,
        ECDiffieHellman serverKey, ReadOnlySpan<byte> salt)
    {
        if (plaintext.Length > MaxPayload)
        {
            throw new ArgumentException("The payload does not fit one record.", nameof(plaintext));
        }

        if (userAgentPublic.Length != 65 || userAgentPublic[0] != 0x04 || authSecret.Length != 16 || salt.Length != 16)
        {
            throw new ArgumentException("The subscription keys are not valid.");
        }

        var serverPublic = PublicKey(serverKey);
        using var userAgent = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = userAgentPublic[1..33].ToArray(), Y = userAgentPublic[33..65].ToArray() },
        });
        var ecdhSecret = serverKey.DeriveRawSecretAgreement(userAgent.PublicKey);

        // RFC 8291 §3.3: IKM = HKDF(auth_secret, ecdh_secret, "WebPush: info" || 0x00 || ua_public || as_public, 32).
        var prkKey = HMACSHA256.HashData(authSecret, ecdhSecret);
        var keyInfo = new byte[KeyInfoLabel.Length + 65 + 65 + 1];
        KeyInfoLabel.CopyTo(keyInfo, 0);
        userAgentPublic.CopyTo(keyInfo.AsSpan(KeyInfoLabel.Length));
        serverPublic.CopyTo(keyInfo.AsSpan(KeyInfoLabel.Length + 65));
        keyInfo[^1] = 0x01;
        var ikm = HMACSHA256.HashData(prkKey, keyInfo);

        // RFC 8188 §2.2–2.3 with that IKM and the salt.
        var prk = HMACSHA256.HashData(salt, ikm);
        var cek = HMACSHA256.HashData(prk, CekInfo)[..16];
        var nonce = HMACSHA256.HashData(prk, NonceInfo)[..12];

        var record = new byte[plaintext.Length + 1];
        plaintext.CopyTo(record);
        record[^1] = 0x02; // The last (only) record's delimiter, no further padding.
        var output = new byte[86 + record.Length + 16];
        salt.CopyTo(output);
        BinaryPrimitives.WriteUInt32BigEndian(output.AsSpan(16), RecordSize);
        output[20] = 65;
        serverPublic.CopyTo(output.AsSpan(21));
        using var aes = new AesGcm(cek, 16);
        aes.Encrypt(nonce, record, output.AsSpan(86, record.Length), output.AsSpan(86 + record.Length, 16));
        CryptographicOperations.ZeroMemory(ecdhSecret);
        CryptographicOperations.ZeroMemory(cek);
        return output;
    }

    /// <summary>The uncompressed point 0x04 || X || Y.</summary>
    public static byte[] PublicKey(ECAlgorithm key)
    {
        var point = key.ExportParameters(false).Q;
        return [0x04, .. point.X!, .. point.Y!];
    }
}

/// <summary>Voluntary Application Server Identification, RFC 8292: an ES256 JWT for the push service's origin.</summary>
public static class Vapid
{
    /// <summary>RFC 8292 §2: the token must not be valid for more than 24 hours.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    public static string Authorization(Uri endpoint, ECDsa key, string subject, DateTimeOffset now)
    {
        var audience = endpoint.GetLeftPart(UriPartial.Authority);
        var header = Base64Url.EncodeToString("""{"typ":"JWT","alg":"ES256"}"""u8);
        var claims = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new { aud = audience, exp = (now + Lifetime).ToUnixTimeSeconds(), sub = subject }));
        var signed = $"{header}.{claims}";
        var signature = key.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"vapid t={signed}.{Base64Url.EncodeToString(signature)}, k={Base64Url.EncodeToString(WebPushCrypto.PublicKey(key))}";
    }
}
