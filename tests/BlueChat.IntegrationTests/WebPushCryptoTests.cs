using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BlueChat.Infrastructure.Push;

namespace BlueChat.IntegrationTests;

/// <summary>Web Push encryption against RFC 8291 Appendix A, and VAPID tokens a verifier accepts.</summary>
public sealed class WebPushCryptoTests
{
    private static byte[] B64(string value) => Base64Url.DecodeFromChars(value);

    [Fact]
    public void Encryption_matches_the_intermediate_values_of_RFC_8291()
    {
        var plaintext = B64("V2hlbiBJIGdyb3cgdXAsIEkgd2FudCB0byBiZSBhIHdhdGVybWVsb24");
        var asPublic = B64("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        using var server = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = B64("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"),
            Q = new ECPoint { X = asPublic[1..33], Y = asPublic[33..65] },
        });
        var body = WebPushCrypto.Encrypt(plaintext, B64("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4"),
            B64("BTBZMqHH6r4Tts7J_aSIgg"), server, B64("DGv6ra1nlYgDCS1FRnbzlw"));

        body[..86].Should().Equal(B64("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8"));
        body[86..].Should().Equal(B64("8pfeW0KbunFT06SuDKoJH9Ql87S1QUrdirN6GcG7sFz1y1sqLgVi1VhjVkHsUoEsbI_0LpXMuGvnzQ"));
    }

    [Fact]
    public void A_payload_too_large_for_one_record_is_refused()
    {
        using var server = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        using var agent = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var act = () => WebPushCrypto.Encrypt(new byte[WebPushCrypto.MaxPayload + 1], WebPushCrypto.PublicKey(agent), new byte[16], server, new byte[16]);
        act.Should().Throw<ArgumentException>();
        WebPushCrypto.Encrypt(new byte[WebPushCrypto.MaxPayload], WebPushCrypto.PublicKey(agent), new byte[16], server, new byte[16])
            .Length.Should().Be(WebPushCrypto.RecordSize);
    }

    [Fact]
    public void A_VAPID_token_names_the_push_origin_expires_within_a_day_and_verifies_with_the_key()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UtcNow;
        var header = Vapid.Authorization(new Uri("https://push.example.net:8443/send/abc?x=1"), key, "mailto:ops@bluechat.test", now);
        header.Should().StartWith("vapid t=");
        var token = header["vapid t=".Length..header.IndexOf(", k=", StringComparison.Ordinal)];
        var k = header[(header.IndexOf(", k=", StringComparison.Ordinal) + 4)..];
        B64(k).Should().Equal(WebPushCrypto.PublicKey(key));
        var parts = token.Split('.');
        using var claims = JsonDocument.Parse(B64(parts[1]));
        claims.RootElement.GetProperty("aud").GetString().Should().Be("https://push.example.net:8443");
        claims.RootElement.GetProperty("sub").GetString().Should().Be("mailto:ops@bluechat.test");
        DateTimeOffset.FromUnixTimeSeconds(claims.RootElement.GetProperty("exp").GetInt64()).Should().BeBefore(now.AddHours(24));
        using var verifier = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = key.ExportParameters(false).Q });
        verifier.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), B64(parts[2]), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation).Should().BeTrue();
    }
}
