using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Meetings;

/// <summary>What lets someone not invited in: the passcode (null for a meeting from before T-1000 until it is renewed) and the link's secret.</summary>
public sealed record MeetingJoinSecret(string? Passcode, string LinkSecret);

/// <summary>
/// The secret in a meeting's shared link (T-1000, docs/00 D154): it stands in for typing the passcode and for nothing else. The database holds
/// its SHA-256, to check a link, and it and the passcode sealed with ASP.NET Data Protection, to show them again to those who may share the
/// meeting: the keys are in Valkey, so a copy of the database alone opens no meeting. It travels in the link's fragment, which browsers send to
/// no server.
/// </summary>
public sealed class MeetingJoinSecrets(IDataProtectionProvider protection, BcSettings settings)
{
    /// <summary>Letters and digits only, so that no mail program ends the link early: 32 of 62 is 190 bits.</summary>
    public const int SecretLength = 32;

    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    /// <summary>
    /// Whether the meeting's link carries a secret. A webinar is joined by registering and a town hall by its link alone; a breakout room and a
    /// channel's "Meet now" are joined from the meeting and the channel only.
    /// </summary>
    public static bool HasSecret(Meeting meeting) =>
        meeting.Type is MeetingType.Scheduled or MeetingType.Channel || (meeting.Type == MeetingType.MeetNow && meeting.ChannelId is null);

    public static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));

    /// <summary>Compared in constant time; also against nothing for a meeting that is unknown or has no secret.</summary>
    public static bool Matches(Meeting? meeting, string secret)
    {
        var stored = meeting is not null && HasSecret(meeting) ? meeting.LinkHash : null;
        return CryptographicOperations.FixedTimeEquals(Hash(secret), stored ?? new byte[SHA256.HashSizeInBytes]) && stored is not null;
    }

    /// <summary>A new link secret, sealed with the passcode; the link before stops working.</summary>
    public MeetingJoinSecret Renew(Meeting meeting, string? passcode)
    {
        var secret = new MeetingJoinSecret(passcode, RandomNumberGenerator.GetString(Alphabet, SecretLength));
        meeting.LinkHash = Hash(secret.LinkSecret);
        meeting.SealedJoin = Seal(meeting.Id, secret);
        return secret;
    }

    /// <summary>
    /// The meeting's secret, made now for one from before T-1000 (its passcode, known only by its hash, stays as it is). Null when its links
    /// carry none, or when the keys that sealed it are gone: links given out still work, and renewing makes one that can be shown.
    /// </summary>
    public async Task<MeetingJoinSecret?> ReadAsync(BlueChatDbContext db, Meeting meeting, CancellationToken ct)
    {
        if (!HasSecret(meeting))
        {
            return null;
        }

        if (meeting.LinkHash is null)
        {
            // Two servers may do this at once: the first secret stays.
            var made = new MeetingJoinSecret(null, RandomNumberGenerator.GetString(Alphabet, SecretLength));
            var (hash, sealedNew) = (Hash(made.LinkSecret), Seal(meeting.Id, made));
            await db.Meetings.IgnoreQueryFilters().Where(m => m.Id == meeting.Id && m.LinkHash == null)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.LinkHash, hash).SetProperty(m => m.SealedJoin, sealedNew), ct);
            var sealedJoin = await db.Meetings.IgnoreQueryFilters().AsNoTracking().Where(m => m.Id == meeting.Id).Select(m => m.SealedJoin).FirstAsync(ct);
            return Unseal(meeting.Id, sealedJoin);
        }

        return Unseal(meeting.Id, meeting.SealedJoin);
    }

    /// <summary>The address to share; without the secret when there is none to give.</summary>
    public string Link(Meeting meeting, MeetingJoinSecret? secret) =>
        $"{settings.WebUrl}/meet/{meeting.JoinCode}" + (secret is null ? "" : $"#k={secret.LinkSecret}");

    private string Seal(Guid meetingId, MeetingJoinSecret secret) => Protector(meetingId).Protect(JsonSerializer.Serialize(secret));

    private MeetingJoinSecret? Unseal(Guid meetingId, string? sealedJoin)
    {
        try
        {
            return sealedJoin is null ? null : JsonSerializer.Deserialize<MeetingJoinSecret>(Protector(meetingId).Unprotect(sealedJoin));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Bound to the meeting, so that one meeting's sealed secret copied onto another opens nothing.</summary>
    private IDataProtector Protector(Guid meetingId) => protection.CreateProtector("BlueChat.MeetingJoin.v1", meetingId.ToString("N"));
}
