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

    /// <summary>Someone just invited, who has not answered: their meeting chat starts muted.</summary>
    public static void MuteNew(ConversationMember member)
    {
        member.MutedUntil = DateTimeOffset.MaxValue;
        member.RsvpMuted = Muted;
    }

    /// <summary>The chat as the answer has it, unless the person already took part (a message of theirs, or in its call).</summary>
    public static async Task ApplyAsync(BlueChatDbContext db, Guid conversationId, Guid userId, MeetingResponse response, CancellationToken ct)
    {
        var member = await db.ConversationMembers.FirstOrDefaultAsync(m => m.ConversationId == conversationId && m.UserId == userId && m.LeftAt == null, ct);
        if (member is null || !await db.Conversations.AnyAsync(c => c.Id == conversationId && c.Type == ConversationType.Meeting, ct))
        {
            return;
        }

        if (response == MeetingResponse.Accepted)
        {
            Clear(member);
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
