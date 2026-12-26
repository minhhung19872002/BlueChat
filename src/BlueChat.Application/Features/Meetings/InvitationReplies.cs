using System.Text;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Mail;
using BlueChat.Infrastructure.Meetings;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>Answers given from a mail rather than in the app: by its links (T-144) or by the calendar app's own buttons (T-977). Both record them
/// here, so the organiser sees the same thing either way.</summary>
public sealed class InvitationAnswers(JobIdentity identity, IMediator mediator)
{
    /// <summary>
    /// A person of the organisation answers as they would in the app: the organiser is told in Activity, answers to single occurrences and the
    /// meeting chat's notifications follow. A guest invited by e-mail has only the answer itself. False when the person or their organisation is no
    /// longer active.
    /// </summary>
    public async Task<bool> RecordAsync(MeetingInvitee invitee, MeetingResponse response, CancellationToken ct, DateTimeOffset? occurrence = null,
        DateTimeOffset? repliedAt = null, ProposedTime? proposal = null)
    {
        if (invitee.UserId is { } userId)
        {
            if (await identity.ActAsAsync(invitee.TenantId, userId, ct) != ResolveFailure.None)
            {
                return false;
            }

            await mediator.Send(new RespondToMeeting(invitee.MeetingId, response, OccurrenceStart: occurrence, RepliedAt: repliedAt, Proposal: proposal), ct);
            return true;
        }

        if (await identity.ActForTenantAsync(invitee.TenantId, ct) != ResolveFailure.None)
        {
            return false;
        }

        await mediator.Send(new AnswerForGuest(invitee.MeetingId, invitee.Id, response, repliedAt, proposal), ct);
        return true;
    }
}

/// <summary>The answer of someone invited by e-mail address, who has no account to answer with. Only <see cref="InvitationAnswers"/> sends it, after
/// the mail's link or reply address proved who answers.</summary>
public sealed record AnswerForGuest(Guid MeetingId, Guid InviteeId, MeetingResponse Response, DateTimeOffset? RepliedAt,
    ProposedTime? Proposal = null) : IRequest;

public sealed class AnswerForGuestValidator : AbstractValidator<AnswerForGuest>
{
    public AnswerForGuestValidator(TimeProvider clock) =>
        RuleFor(x => x.Proposal).Must(p => MeetingRules.CanPropose(p, clock.GetUtcNow())).WithErrorCode("meeting_time_invalid");
}

public sealed class AnswerForGuestHandler(BlueChatDbContext db, BlueChat.Infrastructure.Activity.ActivityFeed activity) : IRequestHandler<AnswerForGuest>
{
    public async Task Handle(AnswerForGuest request, CancellationToken ct)
    {
        var invitee = await db.MeetingInvitees.FirstAsync(i => i.Id == request.InviteeId && i.MeetingId == request.MeetingId && i.UserId == null, ct);
        (DateTimeOffset StartAt, DateTimeOffset EndAt)? proposed = null;
        if (request.Proposal is { } other)
        {
            var meeting = await db.Meetings.FirstAsync(m => m.Id == request.MeetingId, ct);
            if (!MeetingRules.TakesProposals(meeting))
            {
                throw AppException.Conflict("meeting_proposal_not_allowed");
            }

            proposed = SeriesTimes.Of(other.StartAt, other.EndAt, meeting.TimeZone, meeting.AllDay);
            activity.GuestProposed(meeting.TenantId, meeting.OrganizerId, meeting.ConversationId, meeting.Title, invitee.Email!);
        }

        invitee.Response = request.Response;
        invitee.RepliedAt = request.RepliedAt ?? invitee.RepliedAt;
        (invitee.ProposedStart, invitee.ProposedEnd) = (proposed?.StartAt.ToUniversalTime(), proposed?.EndAt.ToUniversalTime());
        await db.SaveChangesAsync(ct);
        await activity.PublishAsync(ct);
    }
}

/// <summary>What became of a received reply: <c>Recorded</c>, or left aside as <c>Duplicate</c> (this answer or a later one is already in),
/// <c>Outdated</c> (to an invitation that was since replaced) or <c>Cancelled</c> (the meeting is off).</summary>
public sealed record MeetingReplyDto(string Result);

/// <summary>A reply the mail system received for <c>Recipient</c> (the envelope recipient), as raw RFC 5322 bytes (T-977, docs/00 D141).</summary>
public sealed record DeliverMeetingReply(string Recipient, byte[] Raw) : IRequest<MeetingReplyDto>
{
    /// <summary>A reply is a few kilobytes; this leaves room for a signature with pictures.</summary>
    public const int MaxMessageBytes = 1024 * 1024;
}

public sealed class DeliverMeetingReplyHandler(BlueChatDbContext db, BcSettings settings, InvitationAnswers answers, TimeProvider clock)
    : IRequestHandler<DeliverMeetingReply, MeetingReplyDto>
{
    /// <summary>A calendar's clock may run ahead by this much; a reply stamped later than that counts as written now, so it cannot shut out the
    /// person's next answers.</summary>
    private static readonly TimeSpan ClockSkew = TimeSpan.FromHours(1);

    public async Task<MeetingReplyDto> Handle(DeliverMeetingReply request, CancellationToken ct)
    {
        // Every miss looks the same: nothing tells a wrong token from an invitee who does not exist.
        if (settings.MeetingReplyDomain is not { } domain || !MeetingReplyAddresses.TryRead(request.Recipient, domain, out var inviteeId, out var token)
            || await db.MeetingInvitees.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(i => i.Id == inviteeId && i.DeletedAt == null, ct) is not { } invitee
            || !MeetingReplyAddresses.Matches(invitee, token)
            || await db.Meetings.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(m => m.Id == invitee.MeetingId && m.TenantId == invitee.TenantId && m.DeletedAt == null, ct) is not { } meeting)
        {
            throw AppException.NotFound("meeting_reply_not_found");
        }

        var given = Read(request.Raw, meeting);
        var address = invitee.UserId is { } userId
            ? await db.Users.IgnoreQueryFilters().Where(u => u.Id == userId && u.TenantId == invitee.TenantId).Select(u => u.Email).FirstOrDefaultAsync(ct)
            : invitee.Email;
        // Someone the invitation was forwarded to answers for themselves, not for the invitee (RFC 5546 §3.2.3, "Party Crasher").
        if (address is null || given.Any(a => a.Attendee != address.Trim().ToLowerInvariant()))
        {
            throw AppException.Forbidden("meeting_reply_not_invited");
        }

        // An answer to one occurrence is kept per person of the organisation; it must never pass for a guest's answer to the whole series.
        if (invitee.UserId is null && given.Any(a => a.Occurrence is not null))
        {
            throw AppException.BadRequest("meeting_reply_occurrence");
        }

        if (meeting.CancelledAt is not null)
        {
            return new MeetingReplyDto("Cancelled");
        }

        var mail = address.Trim().ToLowerInvariant();
        var invitations = await db.MeetingMails.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.MeetingId == meeting.Id && m.Method == "REQUEST" && m.JoinUrl == null && m.Email.ToLower() == mail)
            .Select(m => new { m.Sequence, m.OccurrenceStart }).ToListAsync(ct);
        var now = clock.GetUtcNow();
        var result = "Outdated";
        // The series before its occurrences: an answer to the series replaces earlier ones to its occurrences.
        foreach (var answer in given.OrderBy(a => a.Occurrence is not null))
        {
            // Outdated when a later invitation to the same thing went to them; one for another occurrence raises the meeting's SEQUENCE, not theirs.
            if (answer.Sequence < invitations.Where(i => i.OccurrenceStart is null || i.OccurrenceStart == answer.Occurrence).Select(i => i.Sequence)
                    .DefaultIfEmpty(0).Max())
            {
                continue;
            }

            if (answer.Occurrence is not null && await db.MeetingOccurrences.IgnoreQueryFilters()
                    .AnyAsync(o => o.MeetingId == meeting.Id && o.OriginalStart == answer.Occurrence && o.Cancelled && o.DeletedAt == null, ct))
            {
                result = result == "Recorded" ? result : "Cancelled";
                continue;
            }

            var stamp = answer.Stamp > now + ClockSkew ? now : answer.Stamp;
            if (await AnsweredSinceAsync(invitee, answer.Occurrence, stamp, ct))
            {
                result = result == "Recorded" ? result : "Duplicate";
                continue;
            }

            if (!await answers.RecordAsync(invitee, answer.Response, ct, answer.Occurrence, stamp,
                    answer.Proposed is { } other ? new ProposedTime(other.StartAt, other.EndAt) : null))
            {
                throw AppException.NotFound("meeting_reply_not_found");
            }

            result = "Recorded";
        }

        return new MeetingReplyDto(result);
    }

    /// <summary>DTSTAMP orders one person's replies (RFC 5546 §2.1.5): mail arrives twice, and out of order.</summary>
    private async Task<bool> AnsweredSinceAsync(MeetingInvitee invitee, DateTimeOffset? occurrence, DateTimeOffset stamp, CancellationToken ct)
    {
        var series = await db.MeetingInvitees.IgnoreQueryFilters().Where(i => i.Id == invitee.Id).Select(i => i.RepliedAt).FirstAsync(ct);
        if (occurrence is null)
        {
            return stamp <= series;
        }

        var own = await db.MeetingOccurrenceResponses.IgnoreQueryFilters()
            .Where(r => r.MeetingId == invitee.MeetingId && r.UserId == invitee.UserId && r.OriginalStart == occurrence && r.DeletedAt == null)
            .Select(r => r.RepliedAt).FirstOrDefaultAsync(ct);
        return stamp < series || stamp <= own;
    }

    /// <summary>The REPLY in the mail: the text/calendar part, or the .ics file next to it. Mail without one (a person's words, an out-of-office
    /// note) is refused, so the mail system returns it to its sender.</summary>
    private static IReadOnlyList<ICalendarAnswer> Read(byte[] raw, Meeting meeting)
    {
        try
        {
            if (raw.Length > DeliverMeetingReply.MaxMessageBytes)
            {
                throw new AppException(413, "meeting_reply_too_large");
            }

            var part = MimeReader.Read(raw).Files.FirstOrDefault(f => f.ContentType is "text/calendar" or "application/ics")
                ?? throw new FormatException("No calendar in the mail.");
            var given = part.Content.Length > ICalendarReply.MaxLength ? throw new FormatException("The calendar is too long.")
                : ICalendarReply.Read(Encoding.UTF8.GetString(part.Content), TimeZoneInfo.FindSystemTimeZoneById(meeting.TimeZone));
            return given.All(a => a.Uid == meeting.IcsUid) ? given : throw new FormatException("Another meeting's reply.");
        }
        catch (FormatException)
        {
            throw AppException.BadRequest("meeting_reply_invalid");
        }
    }
}
