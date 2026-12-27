using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Meetings;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

public enum BusyKind
{
    Busy,
    Tentative,
    OutOfOffice,

    /// <summary>Outside the work hours the person set (T-485).</summary>
    OutsideWorkHours,
}

public sealed record BusySlotDto(DateTimeOffset StartAt, DateTimeOffset EndAt, BusyKind Kind);

/// <summary>When one person is taken, and nothing else: no titles, no who with (T-347). <c>TimeZone</c> (T-983): the zone in the person's
/// settings, else the one they set their work hours in, both of which their profile card shows the same callers; null when they set
/// neither, as the organisation's zone would be a guess (docs/00 D145).</summary>
public sealed record PersonAvailabilityDto(Guid UserId, IReadOnlyList<BusySlotDto> Busy, string? TimeZone = null);

/// <summary>
/// The scheduler of a new meeting (T-347): when the people to invite are busy or tentative in [From, To). Microsoft Support "Schedule a
/// meeting in Microsoft Teams" (read 2026-12-13): "The Scheduler grid will show each attendee's schedule. Shaded areas show when attendees are
/// busy or have tentative meetings. Unshaded areas show when attendees are free." Busy: meetings they organise or accepted; tentative:
/// those they answered tentatively or not yet; declined and cancelled ones leave them free. People of my organisation only (not across an
/// information barrier), not for guests; at most 20 people and 14 days. <c>Except</c> leaves one meeting out: the one being moved, whose
/// current time would otherwise show its own people as busy ("You'll be notified of invitees' availability before you update the meeting time").
/// </summary>
public sealed record GetAvailability(IReadOnlyList<Guid> UserIds, DateTimeOffset From, DateTimeOffset To, Guid? Except = null)
    : IRequest<IReadOnlyList<PersonAvailabilityDto>>;

public sealed class GetAvailabilityValidator : AbstractValidator<GetAvailability>
{
    public GetAvailabilityValidator()
    {
        RuleFor(request => request.UserIds).NotNull().Must(ids => ids.Count is >= 1 and <= 20 && ids.Distinct().Count() == ids.Count)
            .WithErrorCode("availability_invalid");
        RuleFor(request => request).Must(request => request.To > request.From && request.To - request.From <= TimeSpan.FromDays(14))
            .WithErrorCode("availability_invalid");
    }
}

public sealed class GetAvailabilityHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Compliance.InformationBarriers barriers)
    : IRequestHandler<GetAvailability, IReadOnlyList<PersonAvailabilityDto>>
{
    public async Task<IReadOnlyList<PersonAvailabilityDto>> Handle(GetAvailability request, CancellationToken ct)
    {
        var isGuest = await db.Users.Where(user => user.Id == currentUser.UserId).Select(user => user.IsGuest).SingleAsync(ct);
        if (isGuest)
        {
            throw AppException.Forbidden();
        }

        // Only people of this organisation I may reach; anyone else is not reported at all (as if unknown).
        var hidden = await barriers.BlockedForAsync(currentUser.UserId, ct);
        var asked = request.UserIds.Where(id => !hidden.Contains(id)).ToList();
        var people = await db.Users.AsNoTracking().Where(user => asked.Contains(user.Id) && user.Status == UserStatus.Active && user.ExternalTenantId == null
            && user.BotId == null && user.ApplicationClientId == null).Select(user => user.Id).ToListAsync(ct);
        var (from, to) = (request.From.ToUniversalTime(), request.To.ToUniversalTime());
        var meetings = await db.Meetings.AsNoTracking()
            .Where(m => m.Id != request.Except && m.Type != MeetingType.Breakout && m.CancelledAt == null && (m.Recurrence == null ? m.StartAt < to && m.EndAt > from : m.StartAt < to)
                && (people.Contains(m.OrganizerId) || db.MeetingInvitees.Any(i => i.MeetingId == m.Id && i.UserId != null && people.Contains(i.UserId.Value))))
            .OrderBy(m => m.StartAt).Take(2000).ToListAsync(ct);
        var ids = meetings.Select(m => m.Id).ToList();
        var invitees = await db.MeetingInvitees.AsNoTracking().Where(i => ids.Contains(i.MeetingId) && i.UserId != null && people.Contains(i.UserId.Value))
            .ToListAsync(ct);
        var exceptions = await db.MeetingOccurrences.AsNoTracking().Where(o => ids.Contains(o.MeetingId)).ToListAsync(ct);
        // Each person's own "Show as" (T-349) wins: Free leaves them free, the others set the kind.
        var shownAs = await db.MeetingShowAs.AsNoTracking().Where(s => ids.Contains(s.MeetingId) && people.Contains(s.UserId))
            .ToDictionaryAsync(s => (s.MeetingId, s.UserId), s => s.ShowAs, ct);

        var slots = people.ToDictionary(id => id, _ => new List<BusySlotDto>());
        foreach (var meeting in meetings)
        {
            var times = Times(meeting, exceptions.Where(o => o.MeetingId == meeting.Id).ToList(), from, to).ToList();
            if (times.Count == 0)
            {
                continue;
            }

            // Someone invited to single occurrences only (T-960), or taken off some (T-1013), is busy at theirs.
            var partly = new Dictionary<Guid, MeetingInvitee>();
            var who = new Dictionary<Guid, BusyKind>();
            if (slots.ContainsKey(meeting.OrganizerId))
            {
                who[meeting.OrganizerId] = BusyKind.Busy;
            }

            foreach (var invitee in invitees.Where(i => i.MeetingId == meeting.Id && !who.ContainsKey(i.UserId!.Value)))
            {
                if (invitee.Response != MeetingResponse.Declined)
                {
                    partly[invitee.UserId!.Value] = invitee;
                    who[invitee.UserId.Value] = invitee.Response == MeetingResponse.Accepted ? BusyKind.Busy : BusyKind.Tentative;
                }
            }

            foreach (var (userId, answered) in who)
            {
                var kind = answered;
                if (shownAs.TryGetValue((meeting.Id, userId), out var chosen))
                {
                    if (chosen == MeetingShowAs.Free)
                    {
                        continue;
                    }

                    kind = chosen switch { MeetingShowAs.Tentative => BusyKind.Tentative, MeetingShowAs.OutOfOffice => BusyKind.OutOfOffice, _ => BusyKind.Busy };
                }

                slots[userId].AddRange(times.Where(time => time.Original is not { } original || partly.GetValueOrDefault(userId)?.IsInvitedTo(original) != false).Select(time => new BusySlotDto(time.Start, time.End, kind)));
            }
        }

        // Outside each person's work hours (T-485), from the hours they set (T-482).
        var hours = await db.PresenceSettings.AsNoTracking().Where(s => people.Contains(s.UserId) && s.WorkDays != null).ToListAsync(ct);
        foreach (var setting in hours)
        {
            slots[setting.UserId].AddRange(OutsideWorkHours(setting, from, to));
        }

        var zones = hours.Where(setting => setting.WorkPlanTimeZone != null).ToDictionary(setting => setting.UserId, setting => setting.WorkPlanTimeZone);
        foreach (var item in await db.UserSettings.AsNoTracking().Where(item => people.Contains(item.UserId))
            .Select(item => new { item.UserId, item.Settings }).ToListAsync(ct))
        {
            if (System.Text.Json.JsonSerializer.Deserialize<Me.UserSettingsDto>(item.Settings, Me.UserSettingsDto.Json)?.TimeZone is { } own)
            {
                zones[item.UserId] = own;
            }
        }

        return request.UserIds.Where(slots.ContainsKey)
            .Select(id => new PersonAvailabilityDto(id, slots[id].OrderBy(slot => slot.StartAt).ThenBy(slot => slot.Kind).ToList(), zones.GetValueOrDefault(id))).ToList();
    }

    /// <summary>The parts of [from, to) outside the person's work hours, in the time zone they set them in.</summary>
    public static IEnumerable<BusySlotDto> OutsideWorkHours(PresenceSettings settings, DateTimeOffset from, DateTimeOffset to)
    {
        if (BlueChat.Application.Features.Presence.PresenceRules.WorkZone(settings) is not { } zone)
        {
            yield break;
        }

        var cursor = from;
        var day = TimeZoneInfo.ConvertTime(from, zone).Date.AddDays(-1);
        while (cursor < to && day <= TimeZoneInfo.ConvertTime(to, zone).Date)
        {
            foreach (var (start, end) in BlueChat.Application.Features.Presence.PresenceRules.WorkSpans(settings, day.DayOfWeek))
            {
                var workStart = new DateTimeOffset(day.AddMinutes(start), zone.GetUtcOffset(day.AddMinutes(start))).ToUniversalTime();
                var workEnd = new DateTimeOffset(day.AddMinutes(end), zone.GetUtcOffset(day.AddMinutes(end))).ToUniversalTime();
                if (workEnd > cursor && workStart < to)
                {
                    if (workStart > cursor)
                    {
                        yield return new BusySlotDto(cursor, workStart, BusyKind.OutsideWorkHours);
                    }

                    cursor = workEnd > cursor ? workEnd : cursor;
                }
            }

            day = day.AddDays(1);
        }

        if (cursor < to)
        {
            yield return new BusySlotDto(cursor, to, BusyKind.OutsideWorkHours);
        }
    }

    /// <summary>The meeting's times in the range: itself, or each occurrence of a series as it is now (moved, not cancelled), with when the rule puts it.</summary>
    private static IEnumerable<(DateTimeOffset Start, DateTimeOffset End, DateTimeOffset? Original)> Times(Meeting meeting, IReadOnlyList<MeetingOccurrence> changed,
        DateTimeOffset from, DateTimeOffset to)
    {
        if (meeting.Recurrence is null)
        {
            yield return (meeting.StartAt, meeting.EndAt, null);
            yield break;
        }

        var byOriginal = changed.ToDictionary(o => o.OriginalStart);
        foreach (var start in Recurrence.Occurrences(meeting.StartAt, meeting.TimeZone, meeting.Recurrence, from - Recurrence.Reach(meeting), to))
        {
            if (!byOriginal.ContainsKey(start) && Recurrence.EndOf(meeting, start) is var end && end > from)
            {
                yield return (start, end, start);
            }
        }

        foreach (var moved in changed.Where(o => !o.Cancelled && o.StartAt < to && o.EndAt > from))
        {
            yield return (moved.StartAt, moved.EndAt, moved.OriginalStart);
        }
    }
}
