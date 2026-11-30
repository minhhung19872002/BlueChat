using System.Security.Cryptography;
using System.Text;

namespace BlueChat.Media.Tests;

public sealed class CallTicketTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    private static CallTicketClaims Claims(string node = "node-1", long? iat = null, long? exp = null) => new(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Lan", CallPermissions.Microphone | CallPermissions.Camera, node,
        iat ?? Now.ToUnixTimeSeconds(), exp ?? Now.AddMinutes(2).ToUnixTimeSeconds(), Guid.NewGuid().ToString("N"));

    [Fact]
    public void A_signed_ticket_verifies_on_the_named_node_and_carries_the_permissions()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var claims = Claims();
        var ticket = CallTicket.Sign(claims, key, "k1");

        var verified = CallTicket.Verify(ticket, new Dictionary<string, ECDsa> { ["k1"] = key }, "node-1", Now.AddSeconds(30), out var error);
        error.Should().BeNull();
        verified.Should().Be(claims);
        verified!.Permissions.HasFlag(CallPermissions.ScreenShare).Should().BeFalse();
    }

    [Fact]
    public void Tickets_are_refused_when_forged_expired_too_long_for_another_node_or_retyped()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keys = new Dictionary<string, ECDsa> { ["k1"] = key };

        string? Why(string ticket, DateTimeOffset? at = null, string node = "node-1")
        {
            CallTicket.Verify(ticket, keys, node, at ?? Now, out var error).Should().BeNull();
            return error;
        }

        Why(CallTicket.Sign(Claims(), other, "k1")).Should().Be("bad_signature");
        Why(CallTicket.Sign(Claims(), key, "k2")).Should().Be("bad_signature", "unknown key id");
        Why(CallTicket.Sign(Claims(), key, "k1"), Now.AddMinutes(3)).Should().Be("expired");
        Why(CallTicket.Sign(Claims(exp: Now.AddHours(1).ToUnixTimeSeconds()), key, "k1")).Should().Be("expired", "longer than two minutes");
        Why(CallTicket.Sign(Claims(), key, "k1"), node: "node-2").Should().Be("wrong_node");
        Why("a.b").Should().Be("malformed");

        // Same payload under another type or algorithm, re-signed: still refused.
        var parts = CallTicket.Sign(Claims(), key, "k1").Split('.');
        var header = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"alg":"ES256","typ":"JWT","kid":"k1"}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var input = header + "." + parts[1];
        var signature = Convert.ToBase64String(key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Why(input + "." + signature).Should().Be("wrong_type");
    }
}
