using System.Text.Json;
using BlueChat.Application.Features.Calls;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

// Reporting suspicious messages (T-324; Microsoft Support "What's new in Microsoft Teams", January 2026, read 2026-12-13: "Keep Teams safe
// from suspicious messages" — people flag suspicious messages). A reader reports a chat message or channel post they can read, with a reason;
// the compliance officers (and tenant admins) list the open reports and close each as dismissed or acted on. Reviews are audited.

public sealed record MessageReportDto(Guid Id, Guid ConversationId, Guid? MessageId, Guid ReporterId, string? ReporterName, Guid? SenderId,
    string? SenderName, MessageReportReason Reason, string? Note, string Text, MessageReportStatus Status, DateTimeOffset CreatedAt,
    Guid? ReviewedBy, DateTimeOffset? ReviewedAt, string? ReviewNote, Guid? CallId = null, IReadOnlyList<MessageReportPersonDto>? Reported = null);

/// <summary>A participant a meeting's report names (T-820).</summary>
public sealed record MessageReportPersonDto(Guid UserId, string? DisplayName);

/// <summary>Reports a message; reporting the same message again updates the reason and note of the open report.</summary>
public sealed record ReportMessage(Guid MessageId, MessageReportReason Reason, string? Note) : IRequest<MessageReportDto>;

/// <summary>Reports a call one took part in as suspicious (T-328); the one who started it is the reported person.</summary>
/// <param name="ParticipantIds">A meeting's "Report participants (optional)" (T-820): people who were in it.</param>
public sealed record ReportCall(Guid CallId, MessageReportReason Reason, string? Note, IReadOnlyList<Guid>? ParticipantIds = null) : IRequest<MessageReportDto>;

public sealed class ReportCallValidator : AbstractValidator<ReportCall>
{
    public ReportCallValidator()
    {
        RuleFor(request => request.Reason).IsInEnum();
        RuleFor(request => request.Note).MaximumLength(MessageReportRules.MaxNote);
        RuleFor(request => request.ParticipantIds).Must(ids => ids is null || ids.Count <= MessageReportRules.MaxReported);
    }
}

public sealed record GetMessageReports(MessageReportStatus? Status) : IRequest<IReadOnlyList<MessageReportDto>>;

public sealed record ReviewMessageReport(Guid Id, MessageReportStatus Status, string? Note) : IRequest<MessageReportDto>;

public sealed class ReportMessageValidator : AbstractValidator<ReportMessage>
{
    public ReportMessageValidator()
    {
        RuleFor(request => request.Reason).IsInEnum();
        RuleFor(request => request.Note).MaximumLength(MessageReportRules.MaxNote);
    }
}

public sealed class ReviewMessageReportValidator : AbstractValidator<ReviewMessageReport>
{
    public ReviewMessageReportValidator()
    {
        RuleFor(request => request.Status).Must(status => status is MessageReportStatus.Dismissed or MessageReportStatus.Actioned);
        RuleFor(request => request.Note).MaximumLength(MessageReportRules.MaxNote);
    }
}

internal static class MessageReportViews
{
    /// <summary>Sets the reason and note; a report made again after a review goes back to the queue.</summary>
    public static void Reopen(MessageReport report, MessageReportReason reason, string? note)
    {
        report.Reason = reason;
        report.Note = note;
        if (report.Status != MessageReportStatus.Open)
        {
            report.Status = MessageReportStatus.Open;
            report.ReviewedAt = null;
            report.ReviewedBy = null;
            report.ReviewNote = null;
        }
    }

    public static async Task<IReadOnlyList<MessageReportDto>> DtosAsync(BlueChatDbContext db, IReadOnlyList<MessageReport> reports, CancellationToken ct)
    {
        var ids = reports.SelectMany(report => new[] { report.ReporterId, report.SenderId ?? Guid.Empty }.Concat(report.ReportedUserIds))
            .Where(id => id != Guid.Empty).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(user => ids.Contains(user.Id)).ToDictionaryAsync(user => user.Id, user => user.DisplayName, ct);
        // Someone without an account in a meeting's chat (T-1001).
        var unnamed = reports.Where(report => report.MessageId is not null && report.SenderId is { } id && !names.ContainsKey(id)).Select(report => report.MessageId!.Value).ToList();
        var guests = unnamed.Count == 0 ? []
            : (await db.Messages.AsNoTracking().IgnoreQueryFilters().Where(message => unnamed.Contains(message.Id) && message.GuestName != null)
                .Select(message => new { message.SenderId, message.GuestName }).ToListAsync(ct)).DistinctBy(message => message.SenderId)
                .ToDictionary(message => message.SenderId, message => GuestSender.Shown(message.GuestName!));
        return reports.Select(report => new MessageReportDto(report.Id, report.ConversationId, report.MessageId, report.ReporterId,
            names.GetValueOrDefault(report.ReporterId), report.SenderId, report.SenderId is { } sender ? names.GetValueOrDefault(sender) ?? guests.GetValueOrDefault(sender) : null,
            report.Reason, report.Note, report.Text, report.Status, report.CreatedAt, report.ReviewedBy, report.ReviewedAt, report.ReviewNote, report.CallId,
            report.ReportedUserIds.Select(id => new MessageReportPersonDto(id, names.GetValueOrDefault(id))).ToList())).ToList();
    }
}

public sealed class ReportMessageHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Policies.IPolicyResolver policies)
    : IRequestHandler<ReportMessage, MessageReportDto>
{
    public async Task<MessageReportDto> Handle(ReportMessage request, CancellationToken ct)
    {
        var place = await MessageReminderRules.ReadableAsync(db, currentUser.UserId, request.MessageId, ct) ?? throw AppException.NotFound("message_not_found");
        if (place.Message.SenderId == currentUser.UserId)
        {
            throw AppException.BadRequest("report_own_message");
        }

        // The person's messaging policy may take reporting for this kind of reason away (T-641).
        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).MayReport(request.Reason))
        {
            throw AppException.Forbidden("report_disabled");
        }

        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        var report = await db.MessageReports.FirstOrDefaultAsync(item => item.ReporterId == currentUser.UserId && item.MessageId == request.MessageId, ct);
        if (report is null)
        {
            var text = place.Message.BodyText;
            report = new MessageReport
            {
                ReporterId = currentUser.UserId, ConversationId = place.Message.ConversationId, MessageId = place.Message.Id, SenderId = place.Message.SenderId,
                Text = text.Length > MessageReportRules.MaxText ? text[..MessageReportRules.MaxText] : text,
            };
            db.MessageReports.Add(report);
        }

        MessageReportViews.Reopen(report, request.Reason, note);
        await db.SaveChangesAsync(ct);
        return (await MessageReportViews.DtosAsync(db, [report], ct))[0];
    }
}

// Reporting suspicious calls (T-328; Microsoft Support "What's new in Microsoft Teams", May and June 2026, read 2026-12-13: "Report
// suspicious calls" — Report call in the call's options flags unwanted or malicious activity). Someone who was invited to or took part in
// the call reports it; it goes to the same queue as reported messages, naming the person who started the call.
public sealed class ReportCallHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<ReportCall, MessageReportDto>
{
    public async Task<MessageReportDto> Handle(ReportCall request, CancellationToken ct)
    {
        var call = await db.Calls.AsNoTracking().FirstOrDefaultAsync(item => item.Id == request.CallId, ct);
        // A meeting's people (its organiser and invitees, members of its chat) report it during or after it (T-820, "post-meeting view").
        var meeting = call is not null && await db.Meetings.AsNoTracking().AnyAsync(item => item.ConversationId == call.ConversationId, ct);
        async Task<List<Guid>> InAsync(IReadOnlyList<Guid> people) => (await db.CallParticipants.AsNoTracking()
                .Where(item => item.CallId == call!.Id && people.Contains(item.UserId)).Select(item => item.UserId).ToListAsync(ct))
            .Concat(meeting ? await db.ConversationMembers.AsNoTracking()
                .Where(item => item.ConversationId == call!.ConversationId && item.LeftAt == null && people.Contains(item.UserId)).Select(item => item.UserId).ToListAsync(ct) : [])
            .Distinct().ToList();
        if (call is null || (await InAsync([currentUser.UserId])).Count == 0)
        {
            throw AppException.NotFound("call_not_found");
        }

        // A meeting's "Report a concern" (T-820; Set-CsTeamsMeetingConfiguration ReportMeeting, "Enabled" by default): the organisation may
        // take it away; the reporter may name participants, and with them may report a meeting they started themselves.
        if (meeting && await db.Tenants.AsNoTracking().Select(t => t.MeetingReportsOff).FirstAsync(ct))
        {
            throw AppException.Forbidden("meeting_report_off");
        }

        var named = (request.ParticipantIds ?? []).Distinct().ToList();
        if (named.Count > 0)
        {
            if (!meeting || named.Contains(currentUser.UserId) || (await InAsync(named)).Count != named.Count)
            {
                throw AppException.BadRequest("report_participant_invalid");
            }
        }
        else if (call.StartedBy == currentUser.UserId)
        {
            throw AppException.BadRequest("report_own_call");
        }

        var report = await db.MessageReports.FirstOrDefaultAsync(item => item.ReporterId == currentUser.UserId && item.CallId == call.Id, ct);
        if (report is null)
        {
            report = new MessageReport
            {
                ReporterId = currentUser.UserId, ConversationId = call.ConversationId, CallId = call.Id, SenderId = call.StartedBy, Text = "",
            };
            db.MessageReports.Add(report);
        }

        report.ReportedUserIds = named;

        MessageReportViews.Reopen(report, request.Reason, string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim());
        await db.SaveChangesAsync(ct);
        return (await MessageReportViews.DtosAsync(db, [report], ct))[0];
    }
}

public sealed class GetMessageReportsHandler(BlueChatDbContext db) : IRequestHandler<GetMessageReports, IReadOnlyList<MessageReportDto>>
{
    /// <summary>The newest this many reports are listed.</summary>
    public const int Limit = 200;

    public async Task<IReadOnlyList<MessageReportDto>> Handle(GetMessageReports request, CancellationToken ct)
    {
        var query = db.MessageReports.AsNoTracking();
        if (request.Status is { } status)
        {
            query = query.Where(report => report.Status == status);
        }

        var reports = await query.OrderByDescending(report => report.CreatedAt).Take(Limit).ToListAsync(ct);
        return await MessageReportViews.DtosAsync(db, reports, ct);
    }
}

public sealed class ReviewMessageReportHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock)
    : IRequestHandler<ReviewMessageReport, MessageReportDto>
{
    public async Task<MessageReportDto> Handle(ReviewMessageReport request, CancellationToken ct)
    {
        var report = await db.MessageReports.FirstOrDefaultAsync(item => item.Id == request.Id, ct) ?? throw AppException.NotFound("message_report_not_found");
        report.Status = request.Status;
        report.ReviewedBy = currentUser.UserId;
        report.ReviewedAt = clock.GetUtcNow();
        report.ReviewNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("message_report.review", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "message_report",
            EntityId: report.Id.ToString(), NewValueJson: JsonSerializer.Serialize(new { status = report.Status.ToString(), messageId = report.MessageId })), ct);
        return (await MessageReportViews.DtosAsync(db, [report], ct))[0];
    }
}
