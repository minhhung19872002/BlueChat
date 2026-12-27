using BlueChat.Application.Features.Chat;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Calls;

// The meeting's chat for someone of another organisation, invited as themselves (T-1015). Microsoft Learn "Manage chat in Teams meetings" (updated
// 2026-07-09, read 2026-12-27): with "On for everyone" "All participants can read and send chat messages", and "On for everyone but anonymous
// users" keeps only anonymous ones out. They are in the meeting through its organisation (docs/00 D88), so the chat is asked for there, from
// joining until the meeting ends or they are removed: what was written since they were invited, and plain text back. The rest of a chat's routes stay closed to them.

/// <param name="After">The cursor of the last answer: only what is new or changed since.</param>
public sealed record GetOutsiderChat(Guid CallId, long After = 0) : IRequest<GuestChatDto>;

public sealed record SendOutsiderMessage(Guid CallId, Guid ClientMessageId, string Text) : IRequest<GuestChatMessageDto>;

public sealed class SendOutsiderMessageValidator : AbstractValidator<SendOutsiderMessage>
{
    public SendOutsiderMessageValidator()
    {
        RuleFor(request => request.ClientMessageId).NotEmpty();
        RuleFor(request => request.Text).Must(text => !string.IsNullOrWhiteSpace(text) && text.Length <= GuestChats.MaxText && !text.Contains('\0'))
            .WithErrorCode("message_invalid");
    }
}

public sealed class OutsiderChats(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies)
{
    public sealed record Place(GuestChats.Place Shown, long From, long? To);

    /// <summary>The meeting the caller, a person of another organisation, is in now.</summary>
    public async Task<Place> RequireAsync(Guid callId, CancellationToken ct)
    {
        var found = await (from p in db.CallParticipants.AsNoTracking()
                           join c in db.Calls on p.CallId equals c.Id
                           join m in db.Meetings on c.ConversationId equals m.ConversationId
                           join chat in db.Conversations on c.ConversationId equals chat.Id
                           join member in db.ConversationMembers on new { Chat = chat.Id, p.UserId } equals new { Chat = member.ConversationId, member.UserId }
                           where p.CallId == callId && p.UserId == currentUser.UserId && p.JoinedAt != null && p.Response == CallResponse.Joined
                               && c.State != CallState.Ended && chat.Type == ConversationType.Meeting && member.LeftAt == null
                               && db.Users.Any(u => u.Id == p.UserId && u.ExternalTenantId != null)
                           select new { Meeting = m, Participant = p, member.HistoryFromSequence, member.HistoryToSequence }).FirstOrDefaultAsync(ct)
            ?? throw AppException.NotFound("call_not_found");
        // As for guests without an account, but for their own switch in the organiser's policy: events have no such chat for their audience.
        if (found.Meeting.Type != MeetingType.Scheduled || MeetingOptionsDto.Read(found.Meeting.Options).Chat == MeetingChat.Off
            || !(await policies.MeetingAsync(found.Meeting.OrganizerId, ct)).MeetingChatEnabled)
        {
            throw AppException.Forbidden("meeting_chat_off");
        }

        return new Place(new GuestChats.Place(found.Meeting, found.Participant), found.HistoryFromSequence, found.HistoryToSequence);
    }
}

public sealed class GetOutsiderChatHandler(BlueChatDbContext db, OutsiderChats outsiders, GuestChats chats) : IRequestHandler<GetOutsiderChat, GuestChatDto>
{
    public async Task<GuestChatDto> Handle(GetOutsiderChat request, CancellationToken ct)
    {
        var place = await outsiders.RequireAsync(request.CallId, ct);
        var chat = place.Shown.Meeting.ConversationId;
        // Read before the messages, so a change made meanwhile is given again rather than missed.
        var cursor = await db.Conversations.Where(c => c.Id == chat).Select(c => c.NextChangeSequence - 1).FirstAsync(ct);
        var rows = await db.Messages.AsNoTracking().Where(m => m.ConversationId == chat && m.Sequence >= place.From && (place.To == null || m.Sequence <= place.To)
            && m.ChangeSequence > request.After && m.Kind == MessageKind.Text).OrderByDescending(m => m.Sequence).Take(GuestChats.Page).ToListAsync(ct);
        rows.Reverse();
        return new GuestChatDto(await chats.ViewAsync(place.Shown, await MessageViews.LoadAsync(db, rows, ct), ct), cursor);
    }
}

public sealed class SendOutsiderMessageHandler(BlueChatDbContext db, OutsiderChats outsiders, GuestChats chats, IMediator mediator, TimeProvider clock)
    : IRequestHandler<SendOutsiderMessage, GuestChatMessageDto>
{
    public async Task<GuestChatMessageDto> Handle(SendOutsiderMessage request, CancellationToken ct)
    {
        var place = await outsiders.RequireAsync(request.CallId, ct);
        var (chat, me) = (place.Shown.Meeting.ConversationId, place.Shown.Guest.UserId);
        var since = clock.GetUtcNow() - GuestChats.Window;
        if (await db.Messages.CountAsync(m => m.ConversationId == chat && m.SenderId == me && m.CreatedAt > since && m.ClientMessageId != request.ClientMessageId, ct)
            >= GuestChats.MaxInWindow)
        {
            throw new AppException(429, "rate_limited");
        }

        // The usual way to send, so every rule of the meeting's chat and of the organisation holds.
        var sent = await mediator.Send(new SendMessage(chat, request.ClientMessageId, request.Text.Trim(), MessageImportance.Normal), ct);
        var row = await db.Messages.AsNoTracking().Where(m => m.Id == sent.Id).ToListAsync(ct);
        return (await chats.ViewAsync(place.Shown, await MessageViews.LoadAsync(db, row, ct), ct))[0];
    }
}
