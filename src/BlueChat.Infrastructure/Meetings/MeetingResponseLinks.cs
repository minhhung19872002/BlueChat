using BlueChat.Domain;
using BlueChat.Infrastructure.Configuration;
using Microsoft.AspNetCore.DataProtection;

namespace BlueChat.Infrastructure.Meetings;

/// <summary>
/// Answer links in invitation mails (T-144): a guest without a BlueChat account answers by a link that carries a signed,
/// time-limited token naming the tenant, the meeting and their address (ASP.NET Data Protection, the key ring in Valkey).
/// The link opens a confirmation page; only its button changes the answer (mail scanners open links on their own).
/// </summary>
public sealed class MeetingResponseLinks(IDataProtectionProvider protection, BcSettings settings)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(120);
    private const string Purpose = "BlueChat.Meetings.ResponseLink.v1";

    public sealed record Claim(Guid TenantId, Guid MeetingId, string Email);

    private ITimeLimitedDataProtector Protector => protection.CreateProtector(Purpose).ToTimeLimitedDataProtector();

    public string Token(Guid tenantId, Guid meetingId, string email) =>
        Protector.Protect($"{tenantId:N}|{meetingId:N}|{email.Trim().ToLowerInvariant()}", Lifetime);

    /// <summary>The page for one answer: <c>{web}/invite/respond?t=…&amp;r=accepted</c>.</summary>
    public string Url(Guid tenantId, Guid meetingId, string email, MeetingResponse response) =>
        $"{settings.WebUrl}/invite/respond?t={Uri.EscapeDataString(Token(tenantId, meetingId, email))}&r={response.ToString().ToLowerInvariant()}";

    public bool TryRead(string? token, out Claim? claim)
    {
        claim = null;
        if (string.IsNullOrEmpty(token) || token.Length > 2000)
        {
            return false;
        }

        try
        {
            var parts = Protector.Unprotect(token).Split('|');
            if (parts.Length == 3 && Guid.TryParseExact(parts[0], "N", out var tenant) && Guid.TryParseExact(parts[1], "N", out var meeting))
            {
                claim = new Claim(tenant, meeting, parts[2]);
                return true;
            }
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // tampered, expired or from another key ring
        }

        return false;
    }
}
