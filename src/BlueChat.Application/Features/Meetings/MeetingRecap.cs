using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Storage;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

public sealed record RecapRoomDto(Guid CallId, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, int People);

public sealed record RecapPollDto(Guid Id, Guid MessageId, string Question, bool Closed);

/// <summary>A recording of the meeting (T-174): its state, length and expiry; the player opens it by id.</summary>
public sealed record RecapRecordingDto(Guid Id, Guid CallId, RecordingStatus Status, DateTimeOffset StartedAt, long DurationMs, DateTimeOffset? ExpiresAt);

/// <summary>
/// After a meeting (T-177, spec 9.3 "tổng kết sau họp"): each time it met and how many came, its chat (by message count, to
/// open it), its notes, its Q&amp;A, its polls; attendance for those who run it. Recordings join when T-174 lands.
/// </summary>
public sealed record MeetingRecapDto(Guid MeetingId, string Title, Guid ConversationId, IReadOnlyList<RecapRoomDto> Rooms, int ChatMessages,
    MeetingNoteDto? Notes, int Questions, int AnsweredQuestions, IReadOnlyList<RecapPollDto> Polls, bool CanSeeAttendance,
    IReadOnlyList<RecapRecordingDto>? Recordings = null, bool MoreRooms = false,
    // A town hall's published recording, and whether I may publish one (T-1044).
    Guid? PublishedRecordingId = null, bool PublishesRecording = false);

/// <summary><paramref name="Rooms"/>: how many of the latest times it met to list (T-880, "Load more meetings"), 1–500.</summary>
public sealed record GetMeetingRecap(Guid MeetingId, int Rooms = GetMeetingRecap.DefaultRooms) : IRequest<MeetingRecapDto>
{
    public const int DefaultRooms = 50;
    public const int MaxRooms = 500;
}

public sealed class GetMeetingRecapHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<GetMeetingRecap, MeetingRecapDto>
{
    public async Task<MeetingRecapDto> Handle(GetMeetingRecap request, CancellationToken ct)
    {
        var meeting = await access.RequireRecapAsync(request.MeetingId, ct);
        var runs = Organizers.Includes(meeting, currentUser.UserId);
        var take = Math.Clamp(request.Rooms, 1, GetMeetingRecap.MaxRooms);
        var rooms = await db.Calls.AsNoTracking().Where(c => c.ConversationId == meeting.ConversationId).OrderByDescending(c => c.CreatedAt).Take(take + 1)
            .Select(c => new RecapRoomDto(c.Id, c.CreatedAt, c.EndedAt, db.CallAttendance.Where(a => a.CallId == c.Id).Select(a => a.UserId).Distinct().Count()))
            .ToListAsync(ct);
        var moreRooms = rooms.Count > take;
        if (moreRooms)
        {
            rooms.RemoveAt(rooms.Count - 1);
        }

        // People's messages only (not the call events the chat also holds).
        var messages = await db.Messages.AsNoTracking().CountAsync(m => m.ConversationId == meeting.ConversationId && m.Kind == MessageKind.Text
            && m.DeletedAt == null, ct);
        var note = await db.MeetingNotes.AsNoTracking().FirstOrDefaultAsync(n => n.MeetingId == meeting.Id, ct);
        var questions = await db.MeetingQuestions.AsNoTracking().Where(q => q.MeetingId == meeting.Id && q.State == QuestionState.Published)
            .GroupBy(q => 1).Select(g => new { Total = g.Count(), Answered = g.Count(q => q.Answered) }).FirstOrDefaultAsync(ct);
        var polls = await db.Polls.AsNoTracking().Where(p => p.ConversationId == meeting.ConversationId).OrderBy(p => p.CreatedAt)
            .Select(p => new RecapPollDto(p.Id, p.MessageId, p.Question, p.ClosedAt != null)).ToListAsync(ct);
        // Only for those the meeting's options let watch them (T-372).
        var recordings = !Organizers.WatchesRecordings(meeting, currentUser.UserId) ? []
            : await db.Recordings.AsNoTracking().Where(r => r.ConversationId == meeting.ConversationId).OrderBy(r => r.CreatedAt)
                .Select(r => new RecapRecordingDto(r.Id, r.CallId, r.Status, r.CreatedAt, r.DurationMs, r.ExpiresAt)).ToListAsync(ct);
        return new MeetingRecapDto(meeting.Id, meeting.Title, meeting.ConversationId, rooms, messages,
            note is null ? null : new MeetingNoteDto(note.Html, note.Text, note.Version, note.UpdatedBy, note.UpdatedAt),
            questions?.Total ?? 0, questions?.Answered ?? 0, polls, runs && await MeetingOptionsDto.AttendanceReportAsync(policies, meeting, ct), recordings, moreRooms,
            meeting.PublishedRecordingId, meeting.Type == MeetingType.TownHall && meeting.OrganizerId == currentUser.UserId);
    }
}

/// <summary>
/// "Delete recap content" (T-340; Microsoft Support "Recap in Microsoft Teams", read 2026-12-13: "Meeting organizers and co-organizers can
/// delete a recap and its contents, such as the meeting recording, transcript"; "Selective deletion of recap contents isn't currently
/// available"; "permanently deletes … and can't be undone"; "Shared files will stay in their original locations"). Here: every recording of
/// the meeting (files gone, row kept as <see cref="RecordingStatus.Deleted"/> for the chat's notice) and its notes (emptied). The chat, its
/// files, Q&amp;A, polls and attendance stay. Refused while a recording is still being made.
/// </summary>
public sealed record DeleteMeetingRecap(Guid MeetingId) : IRequest<int>;

public sealed class DeleteMeetingRecapHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, IObjectStore store, BcSettings settings,
    TimeProvider clock)
    : IRequestHandler<DeleteMeetingRecap, int>
{
    public async Task<int> Handle(DeleteMeetingRecap request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        if (!Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        var recordings = await db.Recordings.Where(r => r.ConversationId == meeting.ConversationId).ToListAsync(ct);
        if (recordings.Any(r => r.Status is RecordingStatus.Recording or RecordingStatus.Stopping))
        {
            throw AppException.Conflict("recap_recording_in_progress");
        }

        var deleted = 0;
        foreach (var recording in recordings.Where(r => r.Status is RecordingStatus.Ready or RecordingStatus.Failed or RecordingStatus.Trashed
            || r is { Status: RecordingStatus.Expired, TrashedAt: not null }))
        {
            await RecordingExpiry.DropFilesAsync(db, store, settings, recording, clock.GetUtcNow(), ct);
            recording.Status = RecordingStatus.Deleted;
            deleted++;
        }

        // The notes are emptied, not removed: an editor still open saves against the next version and is told it changed.
        var note = await db.MeetingNotes.FirstOrDefaultAsync(n => n.MeetingId == meeting.Id, ct);
        if (note is not null && (note.Html.Length > 0 || note.Text.Length > 0))
        {
            note.Html = "";
            note.Text = "";
            note.Version++;
            deleted++;
            // A line of the notes shown with a mention (T-982) goes with them.
            await db.ActivityItems.Where(item => item.MeetingId == meeting.Id && item.Kind == ActivityKind.Mention && item.Preview != null)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.Preview, (string?)null), ct);
        }

        await db.SaveChangesAsync(ct);
        return deleted;
    }
}

/// <summary>
/// "Share" a recap (T-881; Microsoft Support "Recap in Microsoft Teams", read 2026-12-21: "Open the recap and select Share. Add recipients
/// names, emails, groups, or tags. Then, select Share. The specified people will have recap access when you share."): anyone who may see
/// the meeting gives people of the organisation the recap (not the meeting, its chat or its recordings, which keep their own rules). Each
/// new person is told in their activity. Returns how many were new.
/// </summary>
public sealed record ShareMeetingRecap(Guid MeetingId, IReadOnlyList<Guid> UserIds) : IRequest<int>;

public sealed class ShareMeetingRecapValidator : AbstractValidator<ShareMeetingRecap>
{
    public const int MaxPerShare = 50;
    public const int MaxShares = 500;

    public ShareMeetingRecapValidator() =>
        RuleFor(x => x.UserIds).NotEmpty().Must(ids => ids.Count <= MaxPerShare && ids.All(id => id != Guid.Empty));
}

public sealed class ShareMeetingRecapHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access,
    BlueChat.Infrastructure.Activity.ActivityFeed activity) : IRequestHandler<ShareMeetingRecap, int>
{
    public async Task<int> Handle(ShareMeetingRecap request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        var ids = request.UserIds.Distinct().ToList();
        // People of this organisation only (the query filter keeps to the tenant), and not guests.
        var people = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && !u.IsGuest).Select(u => u.Id).ToListAsync(ct);
        if (people.Count != ids.Count)
        {
            throw AppException.BadRequest("recap_share_people_invalid");
        }

        var already = await db.MeetingRecapShares.Where(s => s.MeetingId == meeting.Id && ids.Contains(s.UserId)).Select(s => s.UserId).ToListAsync(ct);
        var added = ids.Except(already).ToList();
        if (await db.MeetingRecapShares.CountAsync(s => s.MeetingId == meeting.Id, ct) + added.Count > ShareMeetingRecapValidator.MaxShares)
        {
            throw AppException.Conflict("recap_shares_full");
        }

        foreach (var userId in added)
        {
            db.MeetingRecapShares.Add(new MeetingRecapShare { MeetingId = meeting.Id, UserId = userId, SharedBy = currentUser.UserId });
            activity.RecapShared(userId, meeting.Id, meeting.Title);
        }

        await db.SaveChangesAsync(ct);
        return added.Count;
    }
}

/// <summary>
/// Who the recap is shared with, and taking that back (T-921), for the meeting's organisers. As with a file (Microsoft Support "Manage sharing
/// and permissions in OneDrive and SharePoint", read 2026-12-22), this ends the share only: people invited to the meeting keep the recap.
/// </summary>
public sealed record GetRecapShares(Guid MeetingId) : IRequest<IReadOnlyList<RecapShareDto>>;

public sealed record RecapShareDto(Guid UserId, string DisplayName);

/// <param name="UserId">Whose access ends; null for everyone's.</param>
public sealed record StopSharingRecap(Guid MeetingId, Guid? UserId) : IRequest<IReadOnlyList<RecapShareDto>>;

public sealed class RecapSharesHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, TimeProvider clock)
    : IRequestHandler<GetRecapShares, IReadOnlyList<RecapShareDto>>, IRequestHandler<StopSharingRecap, IReadOnlyList<RecapShareDto>>
{
    public async Task<IReadOnlyList<RecapShareDto>> Handle(GetRecapShares request, CancellationToken ct)
    {
        await RequireOrganizerAsync(request.MeetingId, ct);
        return await ListAsync(request.MeetingId, ct);
    }

    public async Task<IReadOnlyList<RecapShareDto>> Handle(StopSharingRecap request, CancellationToken ct)
    {
        await RequireOrganizerAsync(request.MeetingId, ct);
        var now = clock.GetUtcNow();
        // Taken back already is what was asked for: no error.
        await db.MeetingRecapShares.Where(s => s.MeetingId == request.MeetingId && (request.UserId == null || s.UserId == request.UserId))
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.DeletedAt, now), ct);
        return await ListAsync(request.MeetingId, ct);
    }

    private async Task RequireOrganizerAsync(Guid meetingId, CancellationToken ct)
    {
        if (!Organizers.Includes(await access.RequireAsync(meetingId, ct), currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }
    }

    private async Task<IReadOnlyList<RecapShareDto>> ListAsync(Guid meetingId, CancellationToken ct) =>
        await (from share in db.MeetingRecapShares.AsNoTracking()
               join person in db.Users.AsNoTracking() on share.UserId equals person.Id
               where share.MeetingId == meetingId
               orderby person.DisplayName, person.Id
               select new RecapShareDto(person.Id, person.DisplayName)).ToListAsync(ct);
}

/// <summary>
/// "Anyone who doesn't already have access to the recap can request access." (T-882; Microsoft Support "Recap in Microsoft Teams", read
/// 2026-12-21): someone of the organisation without the recap asks; the organiser and co-organisers are told and answer from the recap.
/// </summary>
public sealed record RequestRecapAccess(Guid MeetingId) : IRequest;

public sealed class RequestRecapAccessHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access,
    BlueChat.Infrastructure.Activity.ActivityFeed activity) : IRequestHandler<RequestRecapAccess>
{
    public const int MaxPending = 200;

    public async Task Handle(RequestRecapAccess request, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (await db.Users.AsNoTracking().AnyAsync(u => u.Id == me && u.IsGuest, ct))
        {
            throw AppException.Forbidden("recap_access_guest");
        }

        var meeting = await db.Meetings.AsNoTracking().FirstOrDefaultAsync(m => m.Id == request.MeetingId, ct) ?? throw AppException.NotFound("meeting_not_found");
        var has = true;
        try
        {
            await access.RequireRecapAsync(meeting.Id, ct);
        }
        catch (AppException)
        {
            has = false;
        }

        if (has)
        {
            throw AppException.Conflict("recap_access_already");
        }

        if (await db.MeetingRecapAccessRequests.AnyAsync(r => r.MeetingId == meeting.Id && r.UserId == me, ct))
        {
            return;
        }

        if (await db.MeetingRecapAccessRequests.CountAsync(r => r.MeetingId == meeting.Id, ct) >= MaxPending)
        {
            throw AppException.Conflict("recap_access_requests_full");
        }

        db.MeetingRecapAccessRequests.Add(new MeetingRecapAccessRequest { MeetingId = meeting.Id, UserId = me });
        foreach (var organizer in MeetingOptionsDto.Read(meeting.Options).CoOrganizerIds.Prepend(meeting.OrganizerId).Distinct())
        {
            activity.RecapAccessRequested(organizer, meeting.Id, meeting.Title);
        }

        await db.SaveChangesAsync(ct);
    }
}

public sealed record RecapAccessRequestDto(Guid UserId, string DisplayName, DateTimeOffset RequestedAt);

/// <summary>Who asked for the recap (T-882), oldest first: for its organisers.</summary>
public sealed record GetRecapAccessRequests(Guid MeetingId) : IRequest<IReadOnlyList<RecapAccessRequestDto>>;

public sealed class GetRecapAccessRequestsHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access)
    : IRequestHandler<GetRecapAccessRequests, IReadOnlyList<RecapAccessRequestDto>>
{
    public async Task<IReadOnlyList<RecapAccessRequestDto>> Handle(GetRecapAccessRequests request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        if (!Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        return await (from r in db.MeetingRecapAccessRequests.AsNoTracking()
                      where r.MeetingId == meeting.Id
                      join u in db.Users.AsNoTracking() on r.UserId equals u.Id
                      orderby r.CreatedAt
                      select new RecapAccessRequestDto(r.UserId, u.DisplayName, r.CreatedAt)).ToListAsync(ct);
    }
}

/// <summary>An organiser answers a request for the recap (T-882): yes shares it (and tells them, as a share does), no just closes it.</summary>
public sealed record AnswerRecapAccess(Guid MeetingId, Guid UserId, bool Approve) : IRequest;

public sealed class AnswerRecapAccessHandler(BlueChatDbContext db, ICurrentUser currentUser, MeetingAccess access, IMediator mediator, TimeProvider clock)
    : IRequestHandler<AnswerRecapAccess>
{
    public async Task Handle(AnswerRecapAccess request, CancellationToken ct)
    {
        var meeting = await access.RequireAsync(request.MeetingId, ct);
        if (!Organizers.Includes(meeting, currentUser.UserId))
        {
            throw AppException.Forbidden("meeting_organizer_only");
        }

        var pending = await db.MeetingRecapAccessRequests.FirstOrDefaultAsync(r => r.MeetingId == meeting.Id && r.UserId == request.UserId, ct)
            ?? throw AppException.NotFound("recap_access_request_not_found");
        pending.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        if (request.Approve)
        {
            await mediator.Send(new ShareMeetingRecap(meeting.Id, [request.UserId]), ct);
        }
    }
}
