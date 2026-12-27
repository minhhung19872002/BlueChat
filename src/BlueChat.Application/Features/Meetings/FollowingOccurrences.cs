using BlueChat.Domain;
using BlueChat.Infrastructure.Activity;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Meetings;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>A series from one of its occurrences on (T-1009), as the form that changes it starts: its first time is that occurrence and its
/// rule makes those that are left.</summary>
public sealed record GetFollowing(Guid MeetingId, DateTimeOffset OriginalStart) : IRequest<MeetingDto>;

/// <summary>Changes an occurrence and all after it (T-1009; Microsoft Support "Create, modify, or delete a meeting request or appointment in
/// Outlook.com", read 2026-12-27: "This and all following events" — "the event you've selected in the calendar and all subsequent events in the
/// series"). Those before it stay as they were, a series that ends there; the rest becomes a series of its own, with its own chat and
/// link.</summary>
public sealed record ChangeFollowing(Guid MeetingId, DateTimeOffset OriginalStart, UpdateMeeting Change) : IRequest<MeetingDto>;

/// <summary>Cancels an occurrence and all after it (T-1009): the series ends before it. From the first one, the whole series.</summary>
public sealed record CancelFollowing(Guid MeetingId, DateTimeOffset OriginalStart) : IRequest<MeetingDto>;

public sealed class ChangeFollowingValidator : AbstractValidator<ChangeFollowing>
{
    public ChangeFollowingValidator(TimeProvider clock) => RuleFor(x => x.Change).SetValidator(new UpdateMeetingValidator(clock));
}

public sealed class FollowingOccurrences(BlueChatDbContext db, MeetingAccess access, ActivityFeed activity)
{
    /// <summary>The organiser's series, the occurrence's start and how many come before it.</summary>
    public async Task<(Meeting Meeting, DateTimeOffset Start, int Before)> RequireAsync(Guid meetingId, DateTimeOffset originalStart, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(meetingId, ct);
        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        if (meeting.Recurrence is null || meeting.Type != MeetingType.Scheduled)
        {
            throw AppException.BadRequest("meeting_not_recurring");
        }

        var start = originalStart.ToUniversalTime();
        return Recurrence.CountBefore(meeting.StartAt, meeting.TimeZone, meeting.Recurrence, start) is { } before ? (meeting, start, before)
            : throw AppException.NotFound("occurrence_not_found");
    }

    /// <summary>Ends the series before <paramref name="start"/> and tells everyone invited to it. What had been changed from there on is
    /// <paramref name="following"/>'s, or gone when there is none. Saves.</summary>
    public async Task EndBeforeAsync(Meeting meeting, DateTimeOffset start, Meeting? following, DateTimeOffset now, CancellationToken ct)
    {
        meeting.Recurrence = Recurrence.Until(meeting.Recurrence!, start.AddSeconds(-1));
        meeting.IcsSequence++;
        foreach (var row in await db.MeetingOccurrences.Where(o => o.MeetingId == meeting.Id && o.OriginalStart >= start).ToListAsync(ct))
        {
            if (following is null)
            {
                row.DeletedAt = now;
            }
            else
            {
                row.MeetingId = following.Id;
            }
        }

        // The series that follows is a new invitation, answered anew.
        foreach (var answer in await db.MeetingOccurrenceResponses.Where(r => r.MeetingId == meeting.Id && r.OriginalStart >= start).ToListAsync(ct))
        {
            answer.DeletedAt = now;
        }

        var invitees = await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id).ToListAsync(ct);
        // Those invited only to occurrences that are no longer this series' (T-747); the ones before stay theirs.
        foreach (var invitee in invitees)
        {
            var (left, gone) = (invitee.Singles().Where(o => o < start).ToList(), invitee.Singles().Where(o => o >= start).ToList());
            foreach (var original in gone)
            {
                await MeetingMails.EnqueueAsync(db, meeting, "CANCEL", [invitee], now, ct, original);
            }

            if (gone.Count > 0 && left.Count == 0)
            {
                invitee.DeletedAt = now;
            }
            else if (gone.Count > 0)
            {
                invitee.SetSingles(left);
                await MeetingOccurrences.KeepChatAsync(db, meeting, invitee, now, ct);
            }
        }

        var series = invitees.Where(i => i.OnlyOccurrence is null).ToList();
        await MeetingMails.EnqueueAsync(db, meeting, "REQUEST", series, now, ct);
        var people = series.Where(i => i.UserId is not null).Select(i => i.UserId!.Value).Distinct().ToList();
        await activity.PrepareCalendarAsync(people, "updates", ct);
        foreach (var userId in people)
        {
            activity.MeetingUpdated(userId, meeting.ConversationId, meeting.Title);
        }

        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
    }
}

public sealed class GetFollowingHandler(FollowingOccurrences following, MeetingAccess access) : IRequestHandler<GetFollowing, MeetingDto>
{
    public async Task<MeetingDto> Handle(GetFollowing request, CancellationToken ct)
    {
        var (meeting, start, before) = await following.RequireAsync(request.MeetingId, request.OriginalStart, ct);
        return await access.DtoAsync(meeting, ct) with
        {
            StartAt = start, EndAt = Recurrence.EndOf(meeting, start), Recurrence = Recurrence.Without(meeting.Recurrence!, before),
        };
    }
}

public sealed class ChangeFollowingHandler(BlueChatDbContext db, FollowingOccurrences following, MeetingAccess access, IMediator mediator, RoomBookings bookings,
    TimeProvider clock) : IRequestHandler<ChangeFollowing, MeetingDto>
{
    public async Task<MeetingDto> Handle(ChangeFollowing request, CancellationToken ct)
    {
        var (meeting, start, before) = await following.RequireAsync(request.MeetingId, request.OriginalStart, ct);
        var change = request.Change;
        if (before == 0)
        {
            return await mediator.Send(change, ct); // all of them
        }

        var now = clock.GetUtcNow();
        var allDay = change.AllDay ?? meeting.AllDay;
        var (startAt, endAt, recurrence) = SeriesTimes.Of(change, allDay);
        var kept = startAt.ToUniversalTime() == start && endAt.ToUniversalTime() == Recurrence.EndOf(meeting, start) && change.TimeZone == meeting.TimeZone
            && recurrence == Recurrence.Without(meeting.Recurrence!, before);
        var room = meeting.RoomId is { } roomId && await db.BookableRooms.AnyAsync(r => r.Id == roomId, ct) ? meeting.RoomId : null;
        if (room is { } wanted)
        {
            // Its room must be free at the new times (T-511): asked before anything is made, and as this series, whose own times do not count.
            var probe = new Meeting
            {
                Id = meeting.Id, OrganizerId = meeting.OrganizerId, Title = meeting.Title, StartAt = startAt.ToUniversalTime(), EndAt = endAt.ToUniversalTime(),
                TimeZone = change.TimeZone, Recurrence = recurrence, AllDay = allDay, JoinCode = "", PasscodeHash = "", IcsUid = "",
            };
            await RoomCheck.FreeAsync(bookings, probe, wanted, now, ct);
        }

        // Those invited to single occurrences only (T-747) stay so: to those days' of the new series, or not at all when all were before.
        var only = await db.MeetingInvitees.AsNoTracking().Where(i => i.MeetingId == meeting.Id && i.OnlyOccurrence != null).ToListAsync(ct);
        bool IsFor(MeetingInviteeInput input, MeetingInvitee invitee) => input.UserId is { } id ? id == invitee.UserId
            : string.Equals(input.Email?.Trim(), invitee.Email, StringComparison.OrdinalIgnoreCase);
        var ones = only.Where(i => i.Singles().Any(o => o >= start) && change.Invitees.Any(input => !input.WholeSeries && IsFor(input, i))).ToList();
        change = change with { Invitees = [.. change.Invitees.Where(input => input.WholeSeries || !only.Any(i => IsFor(input, i)))] };
        var team = meeting.ChannelId is { } channelId ? await db.Channels.Where(c => c.Id == channelId).Select(c => (Guid?)c.TeamId).FirstOrDefaultAsync(ct) : null;
        var options = MeetingOptionsDto.Read(meeting.Options);
        var made = await mediator.Send(new CreateMeeting(change.Title, change.DescriptionHtml, change.StartAt, change.EndAt, change.TimeZone, change.Recurrence,
            change.Invitees, team, team is null ? null : meeting.ChannelId, LabelId: options.LabelId, Location: change.Location ?? meeting.Location, AllDay: allDay), ct);
        var rest = await db.Meetings.FirstAsync(m => m.Id == made.Meeting.Id, ct);
        // As the series was set up.
        rest.Options = meeting.Options;
        rest.CartToken = options.CartCaptions ? rest.CartToken ?? Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)) : null;
        rest.BreakoutManagerIds = [.. meeting.BreakoutManagerIds];
        rest.RoomId = room;
        foreach (var shown in await db.MeetingShowAs.AsNoTracking().Where(s => s.MeetingId == meeting.Id && s.UserId == meeting.OrganizerId).ToListAsync(ct))
        {
            db.MeetingShowAs.Add(new MeetingShowAsChoice { MeetingId = rest.Id, UserId = shown.UserId, ShowAs = shown.ShowAs, ReminderMinutes = shown.ReminderMinutes });
        }

        foreach (var mine in await db.MeetingCategoryChoices.AsNoTracking().Where(c => c.MeetingId == meeting.Id && c.UserId == meeting.OrganizerId).ToListAsync(ct))
        {
            db.MeetingCategoryChoices.Add(new MeetingCategoryChoice { MeetingId = rest.Id, UserId = mine.UserId, Categories = mine.Categories });
        }

        var added = ones.Select(i =>
        {
            var invitee = new MeetingInvitee { MeetingId = rest.Id, UserId = i.UserId, Email = i.Email, Required = i.Required };
            invitee.SetSingles(i.Singles().Where(o => o >= start));
            return invitee;
        }).ToList();
        db.MeetingInvitees.AddRange(added);
        // Those taken off occurrences from here on (T-1013) stay off them.
        var off = await db.MeetingInvitees.AsNoTracking().Where(i => i.MeetingId == meeting.Id && i.NotOccurrences.Count > 0).ToListAsync(ct);
        foreach (var invitee in await db.MeetingInvitees.Where(i => i.MeetingId == rest.Id).ToListAsync(ct))
        {
            invitee.NotOccurrences = [.. off.Where(i => i.UserId == invitee.UserId && i.Email == invitee.Email).SelectMany(i => i.NotOccurrences).Where(o => o >= start)];
        }

        await following.EndBeforeAsync(meeting, start, rest, now, ct);
        if (!kept)
        {
            // Occurrences cancelled or changed on their own keep that on their day, as when a series is changed (T-946).
            await SeriesExceptions.FollowAsync(db, rest, now, ct);
        }

        var members = await db.ConversationMembers.Where(m => m.ConversationId == rest.ConversationId).Select(m => m.UserId).ToListAsync(ct);
        foreach (var invitee in added)
        {
            var met = rest.Recurrence is null ? []
                : invitee.Singles().Where(o => Recurrence.CountBefore(rest.StartAt, rest.TimeZone, rest.Recurrence, o) is not null).ToList();
            if (met.Count == 0)
            {
                invitee.DeletedAt = now; // the new series does not meet those days
                continue;
            }

            invitee.SetSingles(met);

            if (invitee.UserId is { } userId && !members.Contains(userId))
            {
                db.ConversationMembers.Add(new ConversationMember
                {
                    ConversationId = rest.ConversationId, UserId = userId, Role = ConversationMemberRole.Member, JoinedAt = now,
                    AccessEndsAt = Recurrence.EndOf(rest, met[^1]), // the chat is theirs until then (T-553)
                });
            }

            await MeetingMails.EnqueueAsync(db, rest, "REQUEST", [invitee], now, ct);
        }

        await db.SaveChangesAsync(ct);

        return await access.DtoAsync(rest, ct);
    }
}

public sealed class CancelFollowingHandler(FollowingOccurrences following, MeetingAccess access, IMediator mediator, TimeProvider clock)
    : IRequestHandler<CancelFollowing, MeetingDto>
{
    public async Task<MeetingDto> Handle(CancelFollowing request, CancellationToken ct)
    {
        var (meeting, start, before) = await following.RequireAsync(request.MeetingId, request.OriginalStart, ct);
        if (before == 0)
        {
            return await mediator.Send(new CancelMeeting(meeting.Id), ct);
        }

        await following.EndBeforeAsync(meeting, start, null, clock.GetUtcNow(), ct);
        return await access.DtoAsync(meeting, ct);
    }
}
