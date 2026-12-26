using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Meetings;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>Changes one occurrence of a recurring meeting, named by when the rule puts it: its time (T-141), and its own title and details
/// (T-960) and place (T-1006) when given (null leaves them as they are, empty details or place are none).</summary>
public sealed record ChangeOccurrence(Guid MeetingId, DateTimeOffset OriginalStart, DateTimeOffset StartAt, DateTimeOffset EndAt,
    string? Title = null, string? DescriptionHtml = null, string? Location = null) : IRequest<MeetingDto>;

/// <summary>Cancels one occurrence of a recurring meeting; the others stay (T-141).</summary>
public sealed record CancelOccurrence(Guid MeetingId, DateTimeOffset OriginalStart) : IRequest<MeetingDto>;

public sealed class ChangeOccurrenceValidator : AbstractValidator<ChangeOccurrence>
{
    public ChangeOccurrenceValidator(TimeProvider clock)
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(256).When(x => x.Title is not null);
        RuleFor(x => x.DescriptionHtml).MaximumLength(32_000);
        RuleFor(x => x.Location).MaximumLength(MeetingRules.MaxLocation);
        RuleFor(x => x.EndAt).Must((x, end) => end > x.StartAt && end - x.StartAt <= TimeSpan.FromDays(WholeDays.Max)).WithErrorCode("meeting_time_invalid");
        RuleFor(x => x.StartAt).Must(start => start < clock.GetUtcNow() + MeetingRules.MaxAhead).WithErrorCode("meeting_time_invalid");
    }
}

public sealed class MeetingOccurrences(BlueChatDbContext db, MeetingAccess access, BlueChat.Infrastructure.Activity.ActivityFeed activity)
{
    /// <summary>The series' meeting as this occurrence is now: its own times, title and details.</summary>
    public static MeetingDto Shown(MeetingDto series, MeetingOccurrence occurrence) => series with
    {
        StartAt = occurrence.StartAt, EndAt = occurrence.EndAt, OccurrenceStart = occurrence.OriginalStart, Title = occurrence.Title ?? series.Title,
        DescriptionHtml = occurrence.DescriptionHtml is { } own ? own.Length > 0 ? own : null : series.DescriptionHtml,
        Location = occurrence.Location is { } place ? place.Length > 0 ? place : null : series.Location,
    };

    /// <summary>The organiser's recurring meeting, and the exception row for that occurrence (new when it has none yet).</summary>
    public async Task<(Meeting Meeting, MeetingOccurrence Occurrence)> RequireAsync(Guid meetingId, DateTimeOffset originalStart, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(meetingId, ct);
        if (meeting.CancelledAt is not null)
        {
            throw AppException.Conflict("meeting_cancelled");
        }

        if (meeting.Recurrence is null)
        {
            throw AppException.BadRequest("meeting_not_recurring");
        }

        var original = originalStart.ToUniversalTime();
        // It must be an occurrence the rule really makes.
        if (!Recurrence.Occurrences(meeting.StartAt, meeting.TimeZone, meeting.Recurrence, original.AddMinutes(-1), original.AddMinutes(1))
                .Any(o => o == original))
        {
            throw AppException.NotFound("occurrence_not_found");
        }

        var row = await db.MeetingOccurrences.FirstOrDefaultAsync(o => o.MeetingId == meeting.Id && o.OriginalStart == original, ct);
        if (row is null)
        {
            row = new MeetingOccurrence { MeetingId = meeting.Id, OriginalStart = original, StartAt = original, EndAt = Recurrence.EndOf(meeting, original) };
            db.MeetingOccurrences.Add(row);
        }

        return (meeting, row);
    }

    /// <summary>iTIP for that occurrence only (RECURRENCE-ID), with a higher SEQUENCE, to everyone invited to it; those of the organisation are told
    /// in Activity too, as each chose (T-567).</summary>
    public async Task NotifyAsync(Meeting meeting, MeetingOccurrence occurrence, string method, DateTimeOffset now, CancellationToken ct)
    {
        meeting.IcsSequence++;
        var invitees = await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id
            && (i.OnlyOccurrence == null || i.OnlyOccurrence == occurrence.OriginalStart)).ToListAsync(ct);
        await MeetingMails.EnqueueAsync(db, meeting, method, invitees, now, ct, occurrence.OriginalStart);
        var people = invitees.Where(i => i.UserId is not null).Select(i => i.UserId!.Value).Distinct().ToList();
        await activity.PrepareCalendarAsync(people, method == "CANCEL" ? "cancellations" : "updates", ct);
        foreach (var userId in people)
        {
            if (method == "CANCEL")
            {
                activity.MeetingCancelled(userId, meeting.ConversationId, occurrence.Title ?? meeting.Title);
            }
            else
            {
                activity.MeetingUpdated(userId, meeting.ConversationId, occurrence.Title ?? meeting.Title);
            }
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            // The same occurrence changed twice at once: the other change won; the caller sees the meeting as it is.
            db.ChangeTracker.Clear();
            return;
        }

        await activity.PublishAsync(ct);
    }
}

public sealed class ChangeOccurrenceHandler(MeetingOccurrences occurrences, MeetingAccess access, TimeProvider clock)
    : IRequestHandler<ChangeOccurrence, MeetingDto>
{
    public async Task<MeetingDto> Handle(ChangeOccurrence request, CancellationToken ct)
    {
        var (meeting, occurrence) = await occurrences.RequireAsync(request.MeetingId, request.OriginalStart, ct);
        var (startAt, endAt) = SeriesTimes.Of(request.StartAt, request.EndAt, meeting.TimeZone, meeting.AllDay);
        occurrence.StartAt = startAt.ToUniversalTime();
        occurrence.EndAt = endAt.ToUniversalTime();
        occurrence.Cancelled = false;
        if (request.Title?.Trim() is { } title)
        {
            occurrence.Title = title == meeting.Title ? null : title;
        }

        if (request.DescriptionHtml is not null)
        {
            var details = MeetingRules.CleanDescription(request.DescriptionHtml);
            occurrence.DescriptionHtml = details == meeting.DescriptionHtml ? null : details ?? "";
        }

        if (request.Location is not null)
        {
            var place = MeetingRules.CleanLocation(request.Location);
            occurrence.Location = place == meeting.Location ? null : place ?? "";
        }

        await occurrences.NotifyAsync(meeting, occurrence, "REQUEST", clock.GetUtcNow(), ct);
        return MeetingOccurrences.Shown(await access.DtoAsync(meeting, ct), occurrence);
    }
}

public sealed class CancelOccurrenceHandler(MeetingOccurrences occurrences, MeetingAccess access, TimeProvider clock)
    : IRequestHandler<CancelOccurrence, MeetingDto>
{
    public async Task<MeetingDto> Handle(CancelOccurrence request, CancellationToken ct)
    {
        var (meeting, occurrence) = await occurrences.RequireAsync(request.MeetingId, request.OriginalStart, ct);
        occurrence.Cancelled = true;
        await occurrences.NotifyAsync(meeting, occurrence, "CANCEL", clock.GetUtcNow(), ct);
        return MeetingOccurrences.Shown(await access.DtoAsync(meeting, ct), occurrence) with { Cancelled = true };
    }
}
