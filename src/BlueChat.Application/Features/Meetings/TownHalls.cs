using System.Text.Json;
using BlueChat.Application.Features.Calls;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// A town hall (T-189, T-190, docs/00 D61): a meeting for a large view-only audience. Presenters (named) and organisers use
/// audio and video; attendees watch, react and ask through moderated Q&amp;A. Organisers and presenters gather first; attendees
/// wait until an organiser starts the event, then come straight in (no lobby). <paramref name="Public"/>: people without an
/// account may watch too (if the organiser's meeting policy lets anonymous people join).
/// </summary>
public sealed record CreateTownHall(string Title, string? DescriptionHtml, DateTimeOffset StartAt, DateTimeOffset EndAt, string TimeZone,
    IReadOnlyList<Guid> PresenterIds, bool Public) : IRequest<MeetingDto>;

/// <summary>Starts a town hall: attendees waiting come in, others go straight in from now on.</summary>
public sealed record StartTownHall(Guid MeetingId) : IRequest<MeetingDto>;

public sealed class CreateTownHallValidator : AbstractValidator<CreateTownHall>
{
    public CreateTownHallValidator() => RuleFor(r => r.PresenterIds).NotNull().Must(p => p.Count <= TownHalls.MaxPresenters).WithErrorCode("townhall_presenters_invalid");
}

public static class TownHalls
{
    /// <summary>"Presenters are limited to 100" (learn.microsoft.com/microsoftteams/plan-events, 2026-11-04).</summary>
    public const int MaxPresenters = 100;

    /// <summary>Attendees never send audio or video; questions wait for a moderator.</summary>
    public static MeetingOptionsDto ViewOnly(MeetingOptionsDto options) => options with { AttendeeMic = false, AttendeeCamera = false };

    /// <summary>A green room before the start: every town hall, and a meeting with "Enable Green room" (T-600).</summary>
    public static bool HasGreenRoom(Meeting meeting, MeetingOptionsDto options) =>
        meeting.Type == MeetingType.TownHall || (meeting.Type == MeetingType.Scheduled && options.GreenRoom);

    /// <summary>Waiting for the start: an attendee of a town hall, or of a meeting with a green room, that has not started.</summary>
    public static bool WaitsForStart(Meeting meeting, MeetingOptionsDto options, Guid userId) =>
        HasGreenRoom(meeting, options) && meeting.EventStartedAt is null && MeetingRooms.RoleOf(meeting, options, userId) == CallRole.Attendee;
}

public sealed class CreateTownHallHandler(BlueChatDbContext db, IMediator mediator, MeetingAccess access, IPolicyResolver policies, ICurrentUser user)
    : IRequestHandler<CreateTownHall, MeetingDto>
{
    public async Task<MeetingDto> Handle(CreateTownHall request, CancellationToken ct)
    {
        // The events policy (docs/00 D63): may this person hold town halls, and open to anyone with the link?
        var policy = await policies.EventsAsync(user.UserId, ct);
        if (!policy.AllowTownhalls)
        {
            throw AppException.Forbidden("townhalls_disabled");
        }

        if (request.Public && policy.TownhallEventAttendeeAccess != EventAccess.Everyone)
        {
            throw AppException.Forbidden("townhall_public_disabled");
        }

        // Presenters are invited (their calendar, the event's chat); attendees come by the link.
        var presenters = request.PresenterIds.Distinct().ToList();
        var created = await mediator.Send(new CreateMeeting(request.Title, request.DescriptionHtml, request.StartAt, request.EndAt, request.TimeZone, null,
            presenters.Select(id => new MeetingInviteeInput(id, null)).ToList()), ct);
        var meeting = await db.Meetings.FirstAsync(m => m.Id == created.Meeting.Id, ct);
        meeting.Type = MeetingType.TownHall;
        meeting.Options = JsonSerializer.Serialize(TownHalls.ViewOnly(new MeetingOptionsDto
        {
            LobbyBypass = request.Public ? LobbyBypass.Everyone : LobbyBypass.Organization, Presenters = Presenters.Specific, PresenterIds = presenters,
            QaModerated = true,
            // Attendance and engagement reports as the events policy sets them (T-646).
            AttendanceReport = (await MeetingOptionsDto.ReportRuleAsync(policies, meeting, ct)).Default,
        }), MeetingOptionsDto.Json);
        await db.SaveChangesAsync(ct);
        return await access.DtoAsync(meeting, ct);
    }
}

public sealed class StartTownHallHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, CallAccess calls, IPolicyResolver policies,
    TimeProvider clock) : IRequestHandler<StartTownHall, MeetingDto>
{
    public async Task<MeetingDto> Handle(StartTownHall request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        var options = MeetingOptionsDto.Read(meeting.Options);
        // A meeting with a green room (T-600): "only presenters or organizers can start the meeting".
        var greenRoom = meeting.Type == MeetingType.Scheduled && options.GreenRoom;
        if (!Organizers.Produces(meeting, currentUser.UserId)
            && !(greenRoom && MeetingRooms.RoleOf(meeting, options, currentUser.UserId) == CallRole.Presenter))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        if (meeting.Type != MeetingType.TownHall && !greenRoom)
        {
            throw AppException.BadRequest("townhall_not_found");
        }

        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        // "If you change the value to Off after a user schedules an event, they can't run or start the event."
        if (meeting.Type == MeetingType.TownHall && !(await policies.EventsAsync(meeting.OrganizerId, ct)).AllowTownhalls)
        {
            throw AppException.Forbidden("townhalls_disabled");
        }

        if (meeting.EventStartedAt is null)
        {
            meeting.EventStartedAt = clock.GetUtcNow();
            // Everyone waiting for the start comes in; the room tells them.
            var call = await db.Calls.FirstOrDefaultAsync(c => c.ConversationId == meeting.ConversationId && c.State != CallState.Ended, ct);
            if (call is not null)
            {
                await db.CallParticipants.Where(p => p.CallId == call.Id && p.Response == CallResponse.Lobby)
                    .ForEachAsync(p => p.Response = CallResponse.Admitted, ct);
            }

            await db.SaveChangesAsync(ct);
            if (call is not null)
            {
                await calls.PublishAsync(call, "call.changed", ct);
            }
        }

        return await access.DtoAsync(meeting, ct);
    }
}
