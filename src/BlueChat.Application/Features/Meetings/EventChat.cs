using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// An event's group chat (T-497; Microsoft Learn "Manage chat for town halls", read 2026-12-14: "organizers, co-organizers, and
/// presenters can chat with each other in the event group chat", before, during and after the event). Webinars and town halls only;
/// opening it makes it the first time and brings its members in line with who runs and presents the event now.
/// </summary>
public sealed record OpenEventChat(Guid MeetingId) : IRequest<EventChatDto>;

public sealed record EventChatDto(Guid ConversationId);

public sealed class OpenEventChatHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<OpenEventChat, EventChatDto>
{
    public async Task<EventChatDto> Handle(OpenEventChat request, CancellationToken ct)
    {
        var meeting = await db.Meetings.FirstOrDefaultAsync(m => m.Id == request.MeetingId && m.DeletedAt == null, ct)
            ?? throw AppException.NotFound("meeting_not_found");
        if (meeting.Type is not (MeetingType.Webinar or MeetingType.TownHall))
        {
            throw AppException.BadRequest("event_chat_events_only");
        }

        var staff = Staff(meeting);
        if (!staff.Contains(currentUser.UserId))
        {
            throw AppException.Forbidden("event_chat_staff_only");
        }

        var now = clock.GetUtcNow();
        if (meeting.EventChatId is null)
        {
            var chat = new Conversation { Type = ConversationType.Group, Title = meeting.Title };
            db.Conversations.Add(chat);
            meeting.EventChatId = chat.Id;
        }

        var chatId = meeting.EventChatId.Value;
        var members = await db.ConversationMembers.Where(m => m.ConversationId == chatId).ToListAsync(ct);
        var newest = await db.Conversations.Where(c => c.Id == chatId).Select(c => (long?)c.NextSequence - 1).SingleOrDefaultAsync(ct) ?? 0;
        foreach (var member in members)
        {
            if (staff.Contains(member.UserId) && member.LeftAt is not null)
            {
                // Back on the event's staff: in again, with what was said meanwhile.
                member.LeftAt = null;
                member.HistoryToSequence = null;
            }
            else if (!staff.Contains(member.UserId) && member.LeftAt is null)
            {
                // No longer runs or presents the event: keeps what they saw, nothing after.
                member.LeftAt = now;
                member.HistoryToSequence = newest;
            }
        }

        foreach (var userId in staff.Where(id => members.All(m => m.UserId != id)))
        {
            db.ConversationMembers.Add(new ConversationMember
            {
                ConversationId = chatId, UserId = userId, JoinedAt = now,
                Role = userId == meeting.OrganizerId ? ConversationMemberRole.Owner : ConversationMemberRole.Member,
            });
        }

        await db.SaveChangesAsync(ct);
        return new EventChatDto(chatId);
    }

    /// <summary>The organiser, the co-organisers and the named presenters.</summary>
    public static HashSet<Guid> Staff(Meeting meeting)
    {
        var options = MeetingOptionsDto.Read(meeting.Options);
        return [meeting.OrganizerId, .. options.CoOrganizerIds, .. options.PresenterIds];
    }
}
