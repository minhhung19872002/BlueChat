using System.Text.Json;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Calls;

/// <summary>A lobby chat message (T-711). Plain text only: no reactions, replies, mentions or files, as the Microsoft page lists.</summary>
public sealed record LobbyMessageDto(Guid Id, Guid SenderId, string SenderName, string Text, DateTimeOffset SentAt);

/// <summary>The organisers write to everyone waiting in the meeting's lobby (T-711; Microsoft Support "Using the lobby in Microsoft Teams
/// meetings", read 2026-12-16: "Send chat messages to attendees waiting in the lobby to communicate delays, waiting times, or any
/// prerequisites"; "Organizers can view and send messages in the lobby chat when at least one person is in the lobby.").</summary>
public sealed record SendLobbyMessage(Guid CallId, string Text) : IRequest<LobbyMessageDto>;

public sealed class SendLobbyMessageValidator : AbstractValidator<SendLobbyMessage>
{
    public SendLobbyMessageValidator() =>
        RuleFor(request => request.Text).Must(text => !string.IsNullOrWhiteSpace(text) && text.Trim().Length <= LobbyMessage.MaxText)
            .WithErrorCode("lobby_message_invalid");
}

public sealed class SendLobbyMessageHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, MeetingRooms rooms,
    IUserEventPublisher events, TimeProvider clock, BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<SendLobbyMessage, LobbyMessageDto>
{
    public async Task<LobbyMessageDto> Handle(SendLobbyMessage request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        var meeting = await rooms.ForChatAsync(call.ConversationId, ct) ?? throw AppException.NotFound("meeting_not_found");
        if (!Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("lobby_chat_forbidden");
        }

        // The organiser's meeting policy turns lobby chat off, or meeting chat with it (T-802).
        if (!LobbyChat.Allowed(await policies.MeetingAsync(meeting.OrganizerId, ct)))
        {
            throw AppException.Forbidden("lobby_chat_off");
        }

        // "If the lobby is empty, lobby chat won't be available."
        var waiting = await db.CallParticipants.AsNoTracking().Where(p => p.CallId == call.Id && p.Response == CallResponse.Lobby)
            .Select(p => p.UserId).ToListAsync(ct);
        if (call.State == CallState.Ended || waiting.Count == 0)
        {
            throw AppException.Conflict("lobby_empty");
        }

        var message = new LobbyMessage { CallId = call.Id, SenderId = currentUser.UserId, Text = request.Text.Trim(), SentAt = clock.GetUtcNow() };
        db.LobbyMessages.Add(message);
        await db.SaveChangesAsync(ct);
        var name = await db.Users.AsNoTracking().Where(user => user.Id == currentUser.UserId).Select(user => user.DisplayName).FirstOrDefaultAsync(ct) ?? "";
        var dto = new LobbyMessageDto(message.Id, message.SenderId, name, message.Text, message.SentAt);
        // Those waiting and the organisers (every device of the sender too).
        var payload = JsonSerializer.SerializeToElement(new { callId = call.Id, message = dto }, ValkeyUserEventPublisher.Json);
        var recipients = waiting.Concat(LobbyChat.OrganizerIds(meeting)).Distinct();
        await events.PublishManyAsync(recipients.Select(userId => new UserEvent(Guid.CreateVersion7(), call.TenantId, userId, "call.lobbyMessage",
            payload, message.SentAt)).ToList(), ct);
        return dto;
    }
}

/// <summary>The lobby chat as the caller may see it (T-711): all of it for the organisers ("before, during, and after the meeting"), what
/// was sent while they wait for someone in the lobby ("will only see messages sent while they were in the lobby"), nothing for anyone
/// else ("aren't accessible to attendees after they join the meeting").</summary>
public sealed record GetLobbyMessages(Guid CallId) : IRequest<IReadOnlyList<LobbyMessageDto>>;

public sealed class GetLobbyMessagesHandler(BlueChatDbContext db, ICurrentUser currentUser, CallAccess access, MeetingRooms rooms)
    : IRequestHandler<GetLobbyMessages, IReadOnlyList<LobbyMessageDto>>
{
    public async Task<IReadOnlyList<LobbyMessageDto>> Handle(GetLobbyMessages request, CancellationToken ct)
    {
        var call = await access.RequireAsync(request.CallId, ct);
        var meeting = await rooms.ForChatAsync(call.ConversationId, ct) ?? throw AppException.NotFound("meeting_not_found");
        DateTimeOffset start;
        if (Organizers.Includes(meeting, currentUser.UserId))
        {
            start = DateTimeOffset.MinValue;
        }
        else
        {
            var me = await db.CallParticipants.AsNoTracking().FirstOrDefaultAsync(p => p.CallId == call.Id && p.UserId == currentUser.UserId, ct);
            if (me is not { Response: CallResponse.Lobby, LobbyAt: { } since })
            {
                return [];
            }

            start = since;
        }

        return await LobbyChat.SinceAsync(db, call.Id, start, ct);
    }
}

public static class LobbyChat
{
    /// <summary>Lobby chat in an organiser's meetings (T-802): their policy's "Organizers can chat with lobby participants", with meeting chat on.</summary>
    public static bool Allowed(BlueChat.Infrastructure.Policies.MeetingPolicySettings organizer) => organizer is { LobbyChat: true, MeetingChatEnabled: true };

    /// <summary>The lobby chat of a call sent from <paramref name="start"/> on, oldest first.</summary>
    public static async Task<IReadOnlyList<LobbyMessageDto>> SinceAsync(BlueChatDbContext db, Guid callId, DateTimeOffset start, CancellationToken ct) =>
        await (from message in db.LobbyMessages.AsNoTracking()
               where message.CallId == callId && message.SentAt >= start
               join user in db.Users.AsNoTracking().IgnoreQueryFilters() on message.SenderId equals user.Id into senders
               from sender in senders.DefaultIfEmpty()
               orderby message.SentAt, message.Id
               select new LobbyMessageDto(message.Id, message.SenderId, sender == null ? "" : sender.DisplayName, message.Text, message.SentAt))
            .ToListAsync(ct);

    public static IEnumerable<Guid> OrganizerIds(Meeting meeting) =>
        new[] { meeting.OrganizerId }.Concat(MeetingOptionsDto.Read(meeting.Options).CoOrganizerIds);
}
