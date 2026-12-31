using System.Text.Json;
using BlueChat.Application.Features.Calls;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Media;
using BlueChat.Media.Recording;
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
/// account may watch too (if the organiser's meeting policy lets anonymous people join). <paramref name="DuplicateOf"/> (T-1016; Microsoft
/// Support "Schedule a town hall in Microsoft Teams", read 2026-12-27: "Duplicate an existing town hall to apply all its details and settings to
/// a new town hall."): a town hall one organises, whose options, theme, external presenters and other invited people the new one has too.
/// <paramref name="Discoverable"/>: the organisation finds it in the Events app's Discover tab (T-1042).
/// </summary>
public sealed record CreateTownHall(string Title, string? DescriptionHtml, DateTimeOffset StartAt, DateTimeOffset EndAt, string TimeZone,
    IReadOnlyList<Guid> PresenterIds, bool Public, Guid? TemplateId = null, Guid? DuplicateOf = null,
    bool Discoverable = false) : IRequest<MeetingDto>;

/// <summary>Starts a town hall: attendees waiting come in, others go straight in from now on.</summary>
public sealed record StartTownHall(Guid MeetingId) : IRequest<MeetingDto>;

/// <summary>
/// Restarts a running event (T-658; Microsoft Support "Host a town hall in Microsoft Teams", read 2026-12-15: "After a town hall restarts,
/// attendees will see a message indicating the event is restarting and return to the join screen, where they can rejoin. Presenters and
/// producers will join the green room, where they can start the event again"; "there will be separate event recordings before and after
/// the restart(s)"; "Q&amp;A and event chat will continue seamlessly").
/// </summary>
public sealed record RestartTownHall(Guid MeetingId) : IRequest<MeetingDto>;

/// <summary>
/// A ticket to watch a live town hall as its audience does (T-660; Microsoft Support "Host a town hall in Microsoft Teams", read 2026-12-15:
/// "Organizers, co-organizers, and presenters can also preview a town hall as an attendee to monitor the event experience from the audience's
/// point of view", "join the event from a different entry point", "The attendance report won't reflect organizers, co-organizers, or
/// presenters previewing as attendees"). The preview is its own participant on the node, so it never pushes out the person's own connection,
/// and it leaves no attendance.
/// </summary>
public sealed record PreviewTownHall(Guid MeetingId) : IRequest<CallTicketDto>;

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

        // One of the organiser's saved templates (T-920): its options and theme go on the new event.
        TownHallTemplate? template = null;
        if (request.TemplateId is { } templateId)
        {
            template = await db.EventTemplates.AsNoTracking().Where(t => t.Id == templateId && t.OwnerId == user.UserId).Select(t => t.Content).FirstOrDefaultAsync(ct) is { } content
                ? JsonSerializer.Deserialize<EventTemplateContent>(content, EventTemplateRules.Json)!.TownHall : null;
            _ = template ?? throw AppException.NotFound("event_template_not_found");
        }

        // A copy of one of the organiser's town halls (T-1016), past and cancelled ones too.
        List<MeetingInviteeInput> alsoInvited = [];
        List<WebinarRegistration> external = [];
        if (request.DuplicateOf is { } sourceId)
        {
            var source = await access.RequireOrganizerAsync(sourceId, ct);
            if (source.Type != MeetingType.TownHall)
            {
                throw AppException.BadRequest("townhall_not_found");
            }

            template = TownHallTemplate.Of(source);
            // Its presenters are the form's to keep or leave out; everyone else who was invited is invited again, but not who left.
            var its = MeetingOptionsDto.Read(source.Options).PresenterIds;
            alsoInvited = await db.MeetingInvitees.AsNoTracking()
                .Where(i => i.MeetingId == source.Id && (i.UserId == null
                    || (!its.Contains(i.UserId.Value) && db.Users.Any(u => u.Id == i.UserId && u.Status == UserStatus.Active))))
                .Select(i => new MeetingInviteeInput(i.UserId, i.Email, i.Required)).ToListAsync(ct);
            external = await db.WebinarRegistrations.AsNoTracking().Where(r => r.MeetingId == source.Id && r.Presenter).OrderBy(r => r.CreatedAt).ToListAsync(ct);
        }

        // Presenters are invited (their calendar, the event's chat); attendees come by the link.
        var presenters = request.PresenterIds.Distinct().ToList();
        var staff = presenters.Union(await EventTemplateDtos.CoOrganizersAsync(db, template, ct)).ToList();
        var created = await mediator.Send(new CreateMeeting(request.Title, request.DescriptionHtml, request.StartAt, request.EndAt, request.TimeZone, null,
            [.. staff.Select(id => new MeetingInviteeInput(id, null)), .. alsoInvited.Where(i => i.UserId is null || !staff.Contains(i.UserId.Value))]), ct);
        var meeting = await db.Meetings.FirstAsync(m => m.Id == created.Meeting.Id, ct);
        meeting.Type = MeetingType.TownHall;
        meeting.Options = JsonSerializer.Serialize(TownHalls.ViewOnly(new MeetingOptionsDto
        {
            LobbyBypass = request.Public ? LobbyBypass.Everyone : LobbyBypass.Organization, Presenters = Presenters.Specific, PresenterIds = presenters,
            QaModerated = true, Discoverable = request.Discoverable,
            // Attendance and engagement reports as the events policy sets them (T-646).
            AttendanceReport = (await MeetingOptionsDto.ReportRuleAsync(policies, meeting, ct)).Default,
        }), MeetingOptionsDto.Json);
        await db.SaveChangesAsync(ct);
        if (template is not null)
        {
            await EventTemplateDtos.ApplyAsync(db, mediator, template, meeting, ct);
        }

        // Each external presenter gets their own link to the new town hall.
        foreach (var presenter in external)
        {
            await mediator.Send(new AddExternalPresenter(meeting.Id, presenter.Name, presenter.Email), ct);
        }

        return await access.DtoAsync(meeting, ct);
    }
}

public sealed class StartTownHallHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, CallAccess calls, IPolicyResolver policies,
    Rewinds rewinds, TimeProvider clock, IMediator mediator, Microsoft.Extensions.Logging.ILogger<StartTownHallHandler> logger) : IRequestHandler<StartTownHall, MeetingDto>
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
                await rewinds.StartAsync(call, meeting, ct);
                // The recording the restart stopped (T-658) goes on as a new one.
                if (meeting.EventRestartedAt is { } restarted
                    && await db.Recordings.AnyAsync(r => r.CallId == call.Id && r.EndedAt == restarted, ct)
                    && !await db.Recordings.AnyAsync(r => r.CallId == call.Id && (r.Status == RecordingStatus.Recording || r.Status == RecordingStatus.Stopping), ct))
                {
                    try
                    {
                        await mediator.Send(new SetRecording(call.Id, true), ct);
                    }
                    catch (AppException error)
                    {
                        Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(logger, "Recording of restarted event {Meeting} did not start: {Code}", meeting.Id, error.Code);
                    }
                }
            }
        }

        return await access.DtoAsync(meeting, ct);
    }
}

public sealed class PreviewTownHallHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, CallPlacement placement,
    CallTicketKeys keys, TimeProvider clock) : IRequestHandler<PreviewTownHall, CallTicketDto>
{
    public async Task<CallTicketDto> Handle(PreviewTownHall request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        if (meeting.Type != MeetingType.TownHall)
        {
            throw AppException.BadRequest("townhall_not_found");
        }

        var options = MeetingOptionsDto.Read(meeting.Options);
        if (MeetingRooms.RoleOf(meeting, options, currentUser.UserId) == CallRole.Attendee)
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        // "This option appears after the meeting is started"; here, once the event is live (before that, attendees only wait).
        var call = await db.Calls.AsNoTracking().FirstOrDefaultAsync(c => c.ConversationId == meeting.ConversationId && c.State != CallState.Ended, ct);
        if (call is null || meeting.EventStartedAt is null)
        {
            throw AppException.Conflict("townhall_not_live");
        }

        var now = clock.GetUtcNow();
        var name = await db.Users.AsNoTracking().Where(u => u.Id == currentUser.UserId).Select(u => u.DisplayName).FirstAsync(ct);
        // One preview per person and call: opening it again takes over the earlier preview, never the person's own connection.
        var viewer = PreviewIdOf(call.Id, currentUser.UserId);
        var permissions = MeetingRooms.PermissionsOf(CallRole.Attendee, options) & ~(CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare)
            | (options.HideAttendeeNames ? CallPermissions.Masked : CallPermissions.None);
        var node = await placement.PlaceAsync(call, meeting, CallRole.Attendee, now);
        var expires = now.Add(CallTicket.Lifetime);
        var ticket = await keys.SignAsync(new CallTicketClaims(call.Id, currentUser.TenantId, viewer, name, permissions, node.Id,
            now.ToUnixTimeSeconds(), expires.ToUnixTimeSeconds(), Guid.NewGuid().ToString("N")));
        return new CallTicketDto(call.Id, ticket, node.SignalUrl, viewer.ToString("N"), expires, CallRole.Attendee, permissions, meeting.Id, CartCaptions: options.CartCaptions);
    }

    /// <summary>The preview's own participant id: stable for a person and call, never anyone's user id.</summary>
    public static Guid PreviewIdOf(Guid callId, Guid userId)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"townhall-preview:{callId:N}:{userId:N}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}

public sealed class RestartTownHallHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, CallAccess calls, MediaNodes nodes,
    Recorders recorders, Rewinds rewinds, TimeProvider clock) : IRequestHandler<RestartTownHall, MeetingDto>
{
    public async Task<MeetingDto> Handle(RestartTownHall request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        // "Organizers, producers, and presenters who were assigned production capabilities can restart a town hall."
        if (!Organizers.Produces(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        if (meeting.Type != MeetingType.TownHall)
        {
            throw AppException.BadRequest("townhall_not_found");
        }

        var call = await db.Calls.FirstOrDefaultAsync(c => c.ConversationId == meeting.ConversationId && c.State != CallState.Ended, ct);
        if (meeting.EventStartedAt is null || call is null)
        {
            throw AppException.Conflict("townhall_not_live");
        }

        var now = clock.GetUtcNow();
        meeting.EventStartedAt = null;
        meeting.EventRestartedAt = now;
        // Attendees go back to the join screen and wait for the start again; organisers, presenters and producers stay, in the green room.
        var options = MeetingOptionsDto.Read(meeting.Options);
        var audience = await db.CallParticipants.Where(p => p.CallId == call.Id && p.Response != CallResponse.Lobby).ToListAsync(ct);
        audience = audience.Where(p => MeetingRooms.RoleOf(meeting, options, p.UserId) == CallRole.Attendee && !Organizers.Produces(meeting, p.UserId)).ToList();
        foreach (var person in audience)
        {
            person.JoinedAt = null;
            person.BroughtOnScreen = false;
            if (person.Response is CallResponse.Joined or CallResponse.Admitted)
            {
                person.Response = CallResponse.Pending;
            }
        }

        // A separate recording before and after the restart: this one stops now.
        var recording = await db.Recordings.FirstOrDefaultAsync(r => r.CallId == call.Id && r.Status == RecordingStatus.Recording, ct);
        if (recording is not null)
        {
            recording.Status = RecordingStatus.Stopping;
            recording.EndedAt = now;
        }

        await db.SaveChangesAsync(ct);
        await rewinds.StopAsync(call.Id, ct);
        if (recording is not null)
        {
            await recorders.SendAsync(recording.RecorderId, new RecorderCommand(RecorderProtocol.Version, RecorderAction.Stop, recording.Id, recording.TenantId, call.Id));
        }

        foreach (var person in audience)
        {
            await nodes.SendToCallAsync(call.NodeId, new NodeCommand(call.Id, NodeAction.Restart, person.UserId.ToString("N")));
        }

        await calls.PublishAsync(call, "call.changed", ct);
        return await access.DtoAsync(meeting, ct);
    }
}
