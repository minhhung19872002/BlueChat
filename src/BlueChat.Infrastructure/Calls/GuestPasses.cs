using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace BlueChat.Infrastructure.Calls;

/// <summary>Who an anonymous guest is (T-178, docs/00 D47): a name they typed, for one meeting, until it expires.</summary>
public sealed record GuestPass(Guid TenantId, Guid MeetingId, Guid GuestId, string Name, DateTimeOffset ExpiresAt);

/// <summary>
/// Passes for people without an account who join a meeting by its link (docs/00 D47): sealed with ASP.NET Data Protection
/// (the same keys as sessions and ticket keys), sent by the browser in a header — no cookie, so nothing to forge across sites.
/// A pass names one meeting; it reads and writes that meeting's chat while its guest is in the
/// meeting (T-1001), and no other chat, file or person.
/// </summary>
public sealed class GuestPasses(IDataProtectionProvider protection, TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);
    public const string Header = "X-BC-Guest";
    private readonly IDataProtector _protector = protection.CreateProtector("BlueChat.GuestPasses.v1");

    public (GuestPass Pass, string Sealed) Issue(Guid tenantId, Guid meetingId, Guid? guestId, string name)
    {
        var pass = new GuestPass(tenantId, meetingId, guestId ?? Guid.NewGuid(), name, clock.GetUtcNow().Add(Lifetime));
        return (pass, _protector.Protect(JsonSerializer.Serialize(pass)));
    }

    /// <summary>The pass, or null when it is not one of ours, was changed or has expired.</summary>
    public GuestPass? Read(string? sealedPass)
    {
        if (string.IsNullOrEmpty(sealedPass) || sealedPass.Length > 4096)
        {
            return null;
        }

        try
        {
            var pass = JsonSerializer.Deserialize<GuestPass>(_protector.Unprotect(sealedPass));
            return pass is not null && pass.ExpiresAt > clock.GetUtcNow() ? pass : null;
        }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }
}
