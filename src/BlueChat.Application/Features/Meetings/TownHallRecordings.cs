using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// Publishes one of a town hall's recordings, or takes it back (null) (T-1044; learn.microsoft.com/microsoftteams/manage-vod-publishing, updated
/// 2026-11-07: "When published, ... all attendees automatically receive an email with a link to view the recording"; Microsoft Support "Recap and
/// manage past events in the Microsoft Teams Events app", read 2026-12-31). The people of the organisation the town hall was open to watch it,
/// and those who watched the event are mailed its link; "Guests can't view recordings of private events."
/// </summary>
public sealed record PublishTownHallRecording(Guid MeetingId, Guid? RecordingId) : IRequest<MeetingRecapDto>;

public sealed class PublishTownHallRecordingHandler(BlueChatDbContext db, IMediator mediator, MeetingAccess access, IPolicyResolver policies, BcSettings settings,
    TimeProvider clock) : IRequestHandler<PublishTownHallRecording, MeetingRecapDto>
{
    public async Task<MeetingRecapDto> Handle(PublishTownHallRecording request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        if (meeting.Type != MeetingType.TownHall)
        {
            throw AppException.BadRequest("townhall_not_found");
        }

        if (request.RecordingId is { } recordingId && recordingId != meeting.PublishedRecordingId)
        {
            // One of this town hall's own recordings, ready to watch.
            if (!await db.Recordings.AnyAsync(r => r.Id == recordingId && r.ConversationId == meeting.ConversationId && r.Status == RecordingStatus.Ready, ct))
            {
                throw AppException.NotFound("recording_not_found");
            }

            if (!TownHallRecordings.PublishAllowed((await policies.EventsAsync(meeting.OrganizerId, ct)).AllowedTownhallTypesForRecordingPublish,
                MeetingOptionsDto.Read(meeting.Options).LobbyBypass))
            {
                throw AppException.Forbidden("townhall_recording_publish_off");
            }

            var attended = db.CallAttendance.Where(a => db.Calls.Any(c => c.Id == a.CallId && c.ConversationId == meeting.ConversationId)).Select(a => a.UserId);
            var people = await db.Users.AsNoTracking()
                .Where(u => attended.Contains(u.Id) && u.Id != access.UserId && !u.IsGuest && u.ExternalTenantId == null && u.Status == UserStatus.Active && u.Email != null)
                .Select(u => new { u.Email, u.DisplayName }).ToListAsync(ct);
            var now = clock.GetUtcNow();
            db.MeetingMails.AddRange(people.Select(p => new MeetingMail
            {
                MeetingId = meeting.Id, Email = p.Email!, Name = p.DisplayName, Method = MeetingMailMethods.Recording, Sequence = meeting.IcsSequence,
                NextAttemptAt = now, JoinUrl = $"{settings.WebUrl}/recordings/{recordingId}",
            }));
        }

        meeting.PublishedRecordingId = request.RecordingId;
        await db.SaveChangesAsync(ct);
        return await mediator.Send(new GetMeetingRecap(meeting.Id), ct);
    }
}

public static class TownHallRecordings
{
    /// <summary>"AllowedTownhallTypesForRecordingPublish" (the same page): Everyone, any event; EveryoneInCompanyIncludingGuests, "private and
    /// invite-only events"; InviteOnly, "invite-only events"; None, none. Public: anyone with the link comes in; invite-only: the invited alone.</summary>
    public static bool PublishAllowed(RecordingPublishTypes types, LobbyBypass audience) => types switch
    {
        RecordingPublishTypes.Everyone => true,
        RecordingPublishTypes.EveryoneInCompanyIncludingGuests => audience != LobbyBypass.Everyone,
        RecordingPublishTypes.InviteOnly => audience is not (LobbyBypass.Everyone or LobbyBypass.Organization),
        _ => false,
    };

    /// <summary>The recording is its event's published one and this person of the organisation may watch it: a town hall was open to the
    /// organisation, or they were invited or there; for a webinar they are registered (T-654).</summary>
    public static async Task<bool> WatchesAsync(BlueChatDbContext db, Meeting? meeting, Recording recording, Guid userId, CancellationToken ct)
    {
        if (meeting is { Type: MeetingType.Webinar })
        {
            return await db.Webinars.AnyAsync(w => w.MeetingId == meeting.Id && w.RecordingId == recording.Id, ct)
                && await db.WebinarRegistrations.AnyAsync(r => r.MeetingId == meeting.Id && r.UserId == userId && r.Status == RegistrationStatus.Registered, ct);
        }

        if (meeting is not { Type: MeetingType.TownHall } || meeting.PublishedRecordingId != recording.Id
            || !await db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && !u.IsGuest && u.ExternalTenantId == null, ct))
        {
            return false;
        }

        return MeetingOptionsDto.Read(meeting.Options).LobbyBypass is LobbyBypass.Organization or LobbyBypass.Everyone
            || await db.MeetingInvitees.AnyAsync(i => i.MeetingId == meeting.Id && i.UserId == userId, ct)
            || await db.CallAttendance.AnyAsync(a => a.UserId == userId && db.Calls.Any(c => c.Id == a.CallId && c.ConversationId == meeting.ConversationId), ct);
    }
}
