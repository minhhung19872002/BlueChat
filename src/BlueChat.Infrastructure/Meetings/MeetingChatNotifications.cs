using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Meetings;

/// <summary>
/// Meeting chat notifications follow the answer (T-550; Microsoft Support "Chat in Microsoft Teams meetings", read 2026-12-14): "Accept,
/// the meeting chat will be unmuted"; "Tentative, Follow, or don't RSVP at all, the meeting chat will be muted unless you send a message or
/// join the call"; "Decline, the chat will be muted and hidden from your chat list unless you send a message, join the meeting, or are
/// @mentioned by someone directly".
/// </summary>
public static class MeetingChatNotifications
{
    public const int Muted = 1;
    public const int Hidden = 2;

    /// <summary>Each person's own choice (T-565; Microsoft Support "Manage notifications in Microsoft Teams", read 2026-12-15): "Meeting chat
    /// notifications for meetings I've accepted" ("This setting is on by default") and "... for meetings marked as tentative or no
    /// response" ("set to Mute until I join or send a message by default").</summary>
    public sealed record Preferences(string Accepted, string Tentative)
    {
        public static readonly Preferences Default = new("on", "muteUntilJoin");
    }

    public static async Task<IReadOnlyDictionary<Guid, Preferences>> PreferencesAsync(BlueChatDbContext db, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var rows = await db.UserSettings.AsNoTracking().Where(s => userIds.Contains(s.UserId)).Select(s => new { s.UserId, s.Settings }).ToListAsync(ct);
        return rows.ToDictionary(r => r.UserId, r =>
        {
            using var doc = System.Text.Json.JsonDocument.Parse(r.Settings);
            string Read(string name, string fallback) => doc.RootElement.TryGetProperty(name, out var value) && value.GetString() is "on" or "muteUntilJoin" or "mute"
                ? value.GetString()! : fallback;
            return new Preferences(Read("meetingChatAccepted", "on"), Read("meetingChatTentative", "muteUntilJoin"));
        });
    }

    /// <summary>Someone just invited, who has not answered: their meeting chat as their choice for no response has it.</summary>
    public static void MuteNew(ConversationMember member, Preferences? preferences = null) => Set(member, (preferences ?? Preferences.Default).Tentative);

    private static void Set(ConversationMember member, string choice)
    {
        switch (choice)
        {
            case "on":
                // "Accept, the meeting chat will be unmuted."
                member.MutedUntil = null;
                member.RsvpMuted = 0;
                break;
            case "mute":
                // Muted for good: neither a message nor joining brings it back.
                member.MutedUntil = DateTimeOffset.MaxValue;
                member.RsvpMuted = 0;
                break;
            default:
                member.MutedUntil = DateTimeOffset.MaxValue;
                member.RsvpMuted = Muted;
                break;
        }
    }

    /// <summary>The chat as the answer has it, unless the person already took part (a message of theirs, or in its call).</summary>
    public static async Task ApplyAsync(BlueChatDbContext db, Guid conversationId, Guid userId, MeetingResponse response, CancellationToken ct)
    {
        var member = await db.ConversationMembers.FirstOrDefaultAsync(m => m.ConversationId == conversationId && m.UserId == userId && m.LeftAt == null, ct);
        if (member is null || !await db.Conversations.AnyAsync(c => c.Id == conversationId && c.Type == ConversationType.Meeting, ct))
        {
            return;
        }

        var preferences = (await PreferencesAsync(db, [userId], ct)).GetValueOrDefault(userId) ?? Preferences.Default;
        var choice = response == MeetingResponse.Accepted ? preferences.Accepted : preferences.Tentative;
        if (response != MeetingResponse.Declined && choice != "muteUntilJoin")
        {
            member.Hidden = false;
            Set(member, choice);
            return;
        }

        var tookPart = await db.Messages.AnyAsync(m => m.ConversationId == conversationId && m.SenderId == userId, ct)
            || await db.CallParticipants.AnyAsync(p => p.UserId == userId && p.JoinedAt != null && db.Calls.Any(c => c.Id == p.CallId && c.ConversationId == conversationId), ct);
        if (tookPart)
        {
            if (member.RsvpMuted != 0)
            {
                Clear(member);
            }

            return;
        }

        member.MutedUntil = DateTimeOffset.MaxValue;
        member.Hidden = response == MeetingResponse.Declined;
        member.RsvpMuted = response == MeetingResponse.Declined ? Hidden : Muted;

    }

    /// <summary>They sent a message or joined the call: the chat is theirs again.</summary>
    public static Task ClearAsync(BlueChatDbContext db, Guid conversationId, IReadOnlyCollection<Guid> userIds, DateTimeOffset now, CancellationToken ct) =>
        db.ConversationMembers.Where(m => m.ConversationId == conversationId && userIds.Contains(m.UserId) && m.RsvpMuted != 0)
            .ExecuteUpdateAsync(update => update.SetProperty(m => m.RsvpMuted, 0).SetProperty(m => m.MutedUntil, (DateTimeOffset?)null)
                .SetProperty(m => m.Hidden, false).SetProperty(m => m.UpdatedAt, now), ct);

    private static void Clear(ConversationMember member)
    {
        if (member.RsvpMuted != 0 || member.MutedUntil is not null)
        {
            member.MutedUntil = null;
        }

        member.Hidden = false;
        member.RsvpMuted = 0;
    }
}
