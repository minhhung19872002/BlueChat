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
/// <param name="Invitees">People to invite to this occurrence alone (T-960); those invited to it already stay as they are.</param>
/// <param name="Removed">People to take off this occurrence alone (T-1013); they stay invited to the others.</param>
public sealed record ChangeOccurrence(Guid MeetingId, DateTimeOffset OriginalStart, DateTimeOffset StartAt, DateTimeOffset EndAt,
    string? Title = null, string? DescriptionHtml = null, string? Location = null,
    IReadOnlyList<MeetingInviteeInput>? Invitees = null, IReadOnlyList<MeetingInviteeInput>? Removed = null) : IRequest<MeetingDto>;

/// <summary>Cancels one occurrence of a recurring meeting; the others stay (T-141).</summary>
public sealed record CancelOccurrence(Guid MeetingId, DateTimeOffset OriginalStart) : IRequest<MeetingDto>;

public sealed class ChangeOccurrenceValidator : AbstractValidator<ChangeOccurrence>
{
    public ChangeOccurrenceValidator(TimeProvider clock)
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(256).When(x => x.Title is not null);
        RuleFor(x => x.DescriptionHtml).MaximumLength(32_000);
        RuleFor(x => x.Location).MaximumLength(MeetingRules.MaxLocation);
        RuleFor(x => x.Invitees).Must(MeetingRules.AreInvitees).When(x => x.Invitees is not null).WithErrorCode("meeting_invitees_invalid");
        RuleFor(x => x.Removed).Must(MeetingRules.AreInvitees).When(x => x.Removed is not null).WithErrorCode("meeting_invitees_invalid");
        RuleFor(x => x.EndAt).Must((x, end) => end > x.StartAt && end - x.StartAt <= TimeSpan.FromDays(WholeDays.Max)).WithErrorCode("meeting_time_invalid");
        RuleFor(x => x.StartAt).Must(start => start < clock.GetUtcNow() + MeetingRules.MaxAhead).WithErrorCode("meeting_time_invalid");
    }
}

public sealed class MeetingOccurrences(BlueChatDbContext db, MeetingAccess access, BlueChat.Infrastructure.Activity.ActivityFeed activity,
    ExternalInvitees external)
{
    /// <summary>Someone invited joins the meeting's chat until <paramref name="until"/> (T-553); unanswered, so muted as they chose (T-550).</summary>
    public static async Task AddToChatAsync(BlueChatDbContext db, Meeting meeting, Guid userId, DateTimeOffset? until, DateTimeOffset now, CancellationToken ct)
    {
        var member = new ConversationMember
        {
            ConversationId = meeting.ConversationId, UserId = userId, Role = ConversationMemberRole.Member, JoinedAt = now, AccessEndsAt = until,
        };
        MeetingChatNotifications.MuteNew(member, (await MeetingChatNotifications.PreferencesAsync(db, [userId], ct)).GetValueOrDefault(userId));
        db.ConversationMembers.Add(member);
    }

    private static string Key(Guid? userId, string? email) => userId?.ToString() ?? email!.Trim().ToLowerInvariant();

    /// <summary>Someone invited to single occurrences has the meeting's chat until the last of them ends (T-553), also once one is moved
    /// (<paramref name="changed"/>, perhaps not saved yet). Being <paramref name="invited"/> brings back those whose time in it an earlier one ended.</summary>
    public static async Task KeepChatAsync(BlueChatDbContext db, Meeting meeting, MeetingInvitee invitee, DateTimeOffset now, CancellationToken ct,
        MeetingOccurrence? changed = null, bool invited = false)
    {
        if (invitee.UserId is not { } userId || invitee.Singles() is not { Count: > 0 } singles)
        {
            return;
        }

        var moved = (await db.MeetingOccurrences.Where(o => o.MeetingId == meeting.Id && singles.Contains(o.OriginalStart)).ToListAsync(ct))
            .ToDictionary(o => o.OriginalStart, o => o.EndAt);
        if (changed is not null)
        {
            moved[changed.OriginalStart] = changed.EndAt;
        }

        var until = singles.Max(o => moved.TryGetValue(o, out var end) ? end : Recurrence.EndOf(meeting, o));
        if (await db.ConversationMembers.FirstOrDefaultAsync(m => m.ConversationId == meeting.ConversationId && m.UserId == userId, ct) is not { } member)
        {
            if (invited)
            {
                await AddToChatAsync(db, meeting, userId, until, now, ct);
            }
        }
        else if (invited && member.LeftAt is not null)
        {
            (member.LeftAt, member.HistoryToSequence, member.JoinedAt, member.AccessEndsAt) = (null, null, now, until);
        }
        else if (member.AccessEndsAt is not null)
        {
            member.AccessEndsAt = until;
        }
    }

    /// <summary>Takes people off this occurrence alone (T-1013); returns those who were invited to it. Someone invited to no other one is no
    /// longer invited at all. Their answer to it goes, so that an old one does not count when they are invited to it again.</summary>
    public async Task<IReadOnlyList<MeetingInvitee>> RemoveAsync(Meeting meeting, MeetingOccurrence occurrence, IReadOnlyList<MeetingInviteeInput> people,
        DateTimeOffset now, CancellationToken ct)
    {
        var keys = people.Select(p => Key(p.UserId, p.Email)).ToHashSet();
        var original = occurrence.OriginalStart;
        var removed = (await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id).ToListAsync(ct))
            .Where(i => keys.Contains(Key(i.UserId, i.Email)) && i.IsInvitedTo(original)).ToList();
        foreach (var invitee in removed)
        {
            if (invitee.OnlyOccurrence is null)
            {
                invitee.NotOccurrences = [.. invitee.NotOccurrences, original];
            }
            else if (invitee.Singles().Where(o => o != original).ToList() is { Count: > 0 } left)
            {
                invitee.SetSingles(left);
                await KeepChatAsync(db, meeting, invitee, now, ct);
            }
            else
            {
                invitee.DeletedAt = now; // rows are never hard-deleted (audit)
            }
        }

        var ids = removed.Select(i => i.UserId).OfType<Guid>().ToList();
        foreach (var answer in await db.MeetingOccurrenceResponses
                     .Where(r => r.MeetingId == meeting.Id && r.OriginalStart == original && ids.Contains(r.UserId)).ToListAsync(ct))
        {
            answer.DeletedAt = now;
        }

        return removed;
    }

    /// <summary>Invites people to this occurrence alone (T-960), as forwarding it does (T-747); returns those who were not invited to it yet.
    /// Someone invited to other single occurrences has this one as well (T-1014).</summary>
    public async Task<IReadOnlyList<MeetingInvitee>> InviteAsync(Meeting meeting, MeetingOccurrence occurrence, IReadOnlyList<MeetingInviteeInput> people,
        DateTimeOffset now, CancellationToken ct)
    {
        var wanted = await external.ResolveAsync(people, [], ct);
        await access.CheckInviteesAsync(wanted, meeting.OrganizerId, ct);
        var current = (await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id).ToListAsync(ct)).ToDictionary(i => Key(i.UserId, i.Email));
        var chatMembers = await db.ConversationMembers.Where(m => m.ConversationId == meeting.ConversationId).Select(m => m.UserId).ToListAsync(ct);
        var added = new List<MeetingInvitee>();
        foreach (var input in wanted)
        {
            if (current.TryGetValue(Key(input.UserId, input.Email), out var existing))
            {
                if (!existing.IsInvitedTo(occurrence.OriginalStart))
                {
                    existing.Include(occurrence.OriginalStart);
                    await KeepChatAsync(db, meeting, existing, now, ct, occurrence, invited: true);
                    added.Add(existing);
                }

                continue;
            }

            var invitee = new MeetingInvitee
            {
                MeetingId = meeting.Id, UserId = input.UserId, Email = input.Email?.Trim().ToLowerInvariant(), Required = input.Required,
                OnlyOccurrence = occurrence.OriginalStart,
            };
            added.Add(invitee);
            if (input.UserId is { } userId && !chatMembers.Contains(userId))
            {
                await AddToChatAsync(db, meeting, userId, occurrence.EndAt, now, ct);
            }
        }

        var fresh = added.Where(i => !current.ContainsValue(i)).ToList();
        if (current.Count + fresh.Count > MeetingRules.MaxInvitees)
        {
            throw AppException.BadRequest("meeting_invitees_invalid");
        }

        db.MeetingInvitees.AddRange(fresh);
        return added;
    }

    /// <summary>Someone invited to single occurrences only is invited to the whole series, and the chat is theirs until <paramref name="until"/> (null: as
    /// anyone the organiser invites).</summary>
    public static async Task InviteToAllAsync(BlueChatDbContext db, Meeting meeting, MeetingInvitee invitee, DateTimeOffset? until, CancellationToken ct)
    {
        invitee.OnlyOccurrence = null;
        invitee.AlsoOccurrences = [];
        if (await db.ConversationMembers.FirstOrDefaultAsync(m => m.ConversationId == meeting.ConversationId && m.UserId == invitee.UserId && m.AccessEndsAt != null, ct)
            is { } member)
        {
            member.AccessEndsAt = until;
        }
    }

    /// <summary>The meeting's chat is theirs until their last single occurrence ends (T-553), also once this one is moved.</summary>
    public async Task KeepChatUntilAsync(Meeting meeting, MeetingOccurrence occurrence, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var invitee in (await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id && i.UserId != null && i.OnlyOccurrence != null).ToListAsync(ct))
                     .Where(i => i.IsInvitedTo(occurrence.OriginalStart)))
        {
            await KeepChatAsync(db, meeting, invitee, now, ct, occurrence);
        }
    }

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
    /// in Activity too, as each chose (T-567). Those just invited to it (<paramref name="added"/>, not saved yet) get an invitation, those just taken
    /// off it (<paramref name="removed"/>) a cancellation of it by mail, as when they are taken off the series.</summary>
    public async Task NotifyAsync(Meeting meeting, MeetingOccurrence occurrence, string method, DateTimeOffset now, CancellationToken ct,
        IReadOnlyList<MeetingInvitee>? added = null, IReadOnlyList<MeetingInvitee>? removed = null)
    {
        meeting.IcsSequence++;
        // As they are now, not as saved: what this change did to them counts.
        var invitees = (await db.MeetingInvitees.Where(i => i.MeetingId == meeting.Id).ToListAsync(ct))
            .Where(i => i.DeletedAt is null && i.IsInvitedTo(occurrence.OriginalStart) && added?.Contains(i) != true).ToList();
        await MeetingMails.EnqueueAsync(db, meeting, method, [.. invitees, .. added ?? []], now, ct, occurrence.OriginalStart);
        await MeetingMails.EnqueueAsync(db, meeting, "CANCEL", removed ?? [], now, ct, occurrence.OriginalStart);
        var invited = (added ?? []).Select(i => i.UserId).OfType<Guid>().ToList();
        await activity.PrepareCalendarAsync(invited, "invites", ct);
        foreach (var userId in invited)
        {
            activity.MeetingInvite(userId, meeting.ConversationId, occurrence.Title ?? meeting.Title);
        }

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

        var now = clock.GetUtcNow();
        await occurrences.KeepChatUntilAsync(meeting, occurrence, now, ct);
        var removed = request.Removed is { Count: > 0 } off ? await occurrences.RemoveAsync(meeting, occurrence, off, now, ct) : [];
        var added = request.Invitees is { Count: > 0 } people ? await occurrences.InviteAsync(meeting, occurrence, people, now, ct) : [];
        await occurrences.NotifyAsync(meeting, occurrence, "REQUEST", now, ct, added, removed);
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
