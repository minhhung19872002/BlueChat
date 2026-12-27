using System.Globalization;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Tenancy;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Calls;

// The meeting's chat for someone without an account (T-1001). Microsoft Learn "Manage chat in Teams meetings" (updated 2026-07-09, read
// 2026-12-27): with "On for everyone" "All participants can read and send chat messages"; "Join meetings without a Teams account" (updated
// 2026-11-07): anonymous participants "Don't have access to meeting chat before and after the meeting". A guest reads what is written from the
// moment they were let in, writes plain text, and has neither files, reactions nor anyone's id. They have no live events: their page asks.

/// <param name="Files">Names only: a guest's pass opens no file.</param>
public sealed record GuestChatMessageDto(Guid Id, long Sequence, string SenderName, bool Mine, bool Guest, string Text, IReadOnlyList<string> Files,
    DateTimeOffset SentAt, bool Edited, bool Deleted);

/// <param name="Cursor">Give it back as <c>After</c> to get only what is new or changed since.</param>
public sealed record GuestChatDto(IReadOnlyList<GuestChatMessageDto> Messages, long Cursor);

public sealed record GetGuestChat(string? Pass, Guid CallId, long After = 0) : IRequest<GuestChatDto>;

public sealed record SendGuestMessage(string? Pass, Guid CallId, Guid ClientMessageId, string Text) : IRequest<GuestChatMessageDto>;

public sealed class SendGuestMessageValidator : AbstractValidator<SendGuestMessage>
{
    public SendGuestMessageValidator()
    {
        RuleFor(request => request.ClientMessageId).NotEmpty();
        RuleFor(request => request.Text).Must(text => !string.IsNullOrWhiteSpace(text) && text.Length <= GuestChats.MaxText && !text.Contains('\0'))
            .WithErrorCode("message_invalid");
    }
}

public sealed class GuestChats(BlueChatDbContext db, ITenantContext tenant, GuestPasses passes, IPolicyResolver policies)
{
    public const int MaxText = 4000;

    /// <summary>Messages one guest may send in <see cref="Window"/>.</summary>
    public const int MaxInWindow = 10;

    public static readonly TimeSpan Window = TimeSpan.FromSeconds(30);

    /// <summary>Most messages in one answer: the newest of a long absence.</summary>
    public const int Page = 200;

    public sealed record Place(Meeting Meeting, Guid GuestId, CallParticipant? Guest = null);

    /// <summary>An ordinary meeting whose organiser's policy gives people without an account its chat. The audience of a webinar or town hall
    /// has none (BUG-079), nor does an end-to-end encrypted meeting take guests at all.</summary>
    public static bool Open(Meeting meeting, MeetingOptionsDto options, MeetingPolicySettings organizer) =>
        meeting.Type == MeetingType.Scheduled && options.Chat != MeetingChat.Off && organizer is { MeetingChatEnabled: true, AnonymousMeetingChat: true };

    /// <summary>The meeting this pass is in now: let in, not removed, and not over.</summary>
    public async Task<Place> RequireAsync(string? sealedPass, Guid callId, CancellationToken ct)
    {
        var pass = passes.Read(sealedPass) ?? throw AppException.NotFound("call_not_found");
        tenant.Set(pass.TenantId, null);
        var found = await (from p in db.CallParticipants.AsNoTracking()
                           join c in db.Calls on p.CallId equals c.Id
                           join m in db.Meetings on c.ConversationId equals m.ConversationId
                           join chat in db.Conversations on c.ConversationId equals chat.Id
                           where p.CallId == callId && p.UserId == pass.GuestId && p.GuestName != null && p.JoinedAt != null && p.Response == CallResponse.Joined
                               && m.Id == pass.MeetingId && c.State != CallState.Ended && chat.Type == ConversationType.Meeting
                           select new { Meeting = m, Guest = p }).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("call_not_found");
        var options = MeetingOptionsDto.Read(found.Meeting.Options);
        // Turned off during the meeting: what was read stays on their page, nothing more is given or taken.
        if (!Open(found.Meeting, options, await policies.MeetingAsync(found.Meeting.OrganizerId, ct)))
        {
            throw AppException.Forbidden("meeting_chat_off");
        }

        return new Place(found.Meeting, found.Guest.UserId, found.Guest);
    }

    public async Task<IReadOnlyList<GuestChatMessageDto>> ViewAsync(Place place, IReadOnlyList<StoredMessage> messages, CancellationToken ct)
    {
        var senders = messages.Where(m => m.GuestName is null).Select(m => m.SenderId).Distinct().ToList();
        var names = await db.Users.AsNoTracking().IgnoreQueryFilters().Where(u => senders.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        // Hidden attendee names (T-508) are hidden from guests too.
        var mask = await new NameMasks(db).ForAsync(place.Meeting.ConversationId, place.GuestId, ct);
        return [.. messages.Select(m => new GuestChatMessageDto(m.Id, m.Sequence,
            mask.Hides(m.SenderId) ? JsonStringLocalizerFactory.Get("chat.hiddenAttendee", CultureInfo.CurrentUICulture)
                : m.ByApp && m.Via is not null ? m.Via : m.GuestName ?? names.GetValueOrDefault(m.SenderId, ""),
            m.SenderId == place.GuestId, m.GuestName is not null && !mask.Hides(m.SenderId), m.BodyText, [.. (m.Attachments ?? []).Select(file => file.Name)],
            m.SentAt, m.EditedAt is not null, m.IsDeleted))];
    }
}

public sealed class GetGuestChatHandler(BlueChatDbContext db, GuestChats chats) : IRequestHandler<GetGuestChat, GuestChatDto>
{
    public async Task<GuestChatDto> Handle(GetGuestChat request, CancellationToken ct)
    {
        var place = await chats.RequireAsync(request.Pass, request.CallId, ct);
        var chat = place.Meeting.ConversationId;
        // Read before the messages, so a change made meanwhile is given again rather than missed.
        var cursor = await db.Conversations.Where(c => c.Id == chat).Select(c => c.NextChangeSequence - 1).FirstAsync(ct);
        var from = place.Guest!.ChatFromSequence ?? long.MaxValue;
        var rows = await db.Messages.AsNoTracking().Where(m => m.ConversationId == chat && m.Sequence >= from && m.ChangeSequence > request.After
            && m.Kind == MessageKind.Text).OrderByDescending(m => m.Sequence).Take(GuestChats.Page).ToListAsync(ct);
        rows.Reverse();
        return new GuestChatDto(await chats.ViewAsync(place, await MessageViews.LoadAsync(db, rows, ct), ct), cursor);
    }
}

public sealed class SendGuestMessageHandler(BlueChatDbContext db, GuestChats chats, IMessageStore store, TimeProvider clock)
    : IRequestHandler<SendGuestMessage, GuestChatMessageDto>
{
    public async Task<GuestChatMessageDto> Handle(SendGuestMessage request, CancellationToken ct)
    {
        var place = await chats.RequireAsync(request.Pass, request.CallId, ct);
        var since = clock.GetUtcNow() - GuestChats.Window;
        if (await db.Messages.CountAsync(m => m.ConversationId == place.Meeting.ConversationId && m.SenderId == place.GuestId && m.CreatedAt > since
                && m.ClientMessageId != request.ClientMessageId, ct) >= GuestChats.MaxInWindow)
        {
            throw new AppException(429, "rate_limited");
        }

        var stored = await store.StoreGuestAsync(place.Meeting.ConversationId, place.GuestId, place.Guest!.GuestName!, request.ClientMessageId, request.Text.Trim(), ct);
        return (await chats.ViewAsync(place, [stored], ct))[0];
    }
}

/// <summary>The name of someone without an account where only a name is shown to compliance officers and admins: "Nam (no account)".</summary>
public static class GuestSender
{
    public static string Shown(string name) => string.Format(CultureInfo.CurrentUICulture,
        JsonStringLocalizerFactory.Get("chat.guestSender", CultureInfo.CurrentUICulture), name);
}
