using System.Security.Cryptography;
using System.Text;
using BlueChat.Domain;

namespace BlueChat.Infrastructure.Meetings;

/// <summary>
/// Where an invitee's calendar app sends its answer (T-977, docs/00 D141): <c>r-{invitee}-{token}@{domain}</c>. The token is random, one per invitee,
/// and goes only into that invitee's own invitations; whoever writes to the address with it holds that invitation, whatever the mail's From says.
/// 59 characters before the @, all lower case: under the 64 of RFC 5321, and safe where a mail system folds case.
/// </summary>
public static class MeetingReplyAddresses
{
    private const int IdLength = 32;
    private const int TokenBytes = 12;
    private const int LocalLength = 2 + IdLength + 1 + (TokenBytes * 2);

    public static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(TokenBytes));

    public static string Address(MeetingInvitee invitee, string domain) => $"r-{invitee.Id:N}-{invitee.ReplyToken}@{domain}";

    /// <summary>The invitee and token an envelope recipient names; false when it is not a reply address of <paramref name="domain"/>.</summary>
    public static bool TryRead(string recipient, string domain, out Guid inviteeId, out string token)
    {
        (inviteeId, token) = (default, "");
        var address = recipient.Trim().Trim('<', '>').ToLowerInvariant();
        if (address.Length != LocalLength + 1 + domain.Length || !address.EndsWith("@" + domain, StringComparison.Ordinal)
            || !address.StartsWith("r-", StringComparison.Ordinal) || address[2 + IdLength] != '-'
            || !Guid.TryParseExact(address.AsSpan(2, IdLength), "N", out inviteeId))
        {
            return false;
        }

        token = address.Substring(3 + IdLength, TokenBytes * 2);
        return true;
    }

    /// <summary>In constant time.</summary>
    public static bool Matches(MeetingInvitee invitee, string token) => invitee.ReplyToken is { Length: > 0 } own
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(own), Encoding.UTF8.GetBytes(token));
}
