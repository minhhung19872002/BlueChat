using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// The organiser's wording of a webinar's registrant mails (T-655; Microsoft Support "Manage webinar emails in Microsoft Teams", read
/// 2026-12-15: "You can edit: Sender name; Email subject; Banner and logo images; Body of the email"). Per kind, a subject in place of the
/// usual one and a message above the mail's details; the banner and logo come from the event's theming (T-337). The events policy's
/// AllowEmailEditing decides whether the organiser may change them.
/// </summary>
public sealed record GetWebinarMails(Guid MeetingId) : IRequest<IReadOnlyDictionary<string, WebinarMailTemplate>>;

public sealed record SetWebinarMails(Guid MeetingId, IReadOnlyDictionary<string, WebinarMailTemplate> Templates)
    : IRequest<IReadOnlyDictionary<string, WebinarMailTemplate>>;

public sealed class SetWebinarMailsValidator : AbstractValidator<SetWebinarMails>
{
    public const int MaxSubject = 200;
    public const int MaxBody = 2000;
    public const int MaxSenderName = 100;

    public SetWebinarMailsValidator()
    {
        RuleFor(r => r.Templates).NotNull().Must(t => t.All(e => MeetingMailMethods.TemplateKinds.Contains(e.Key) && e.Value is not null
            && (e.Value.Subject?.Trim().Length ?? 0) <= MaxSubject && (e.Value.Body?.Trim().Length ?? 0) <= MaxBody
            && (e.Value.SenderName?.Trim().Length ?? 0) <= MaxSenderName && !(e.Value.SenderName ?? "").Any(char.IsControl))).WithErrorCode("webinar_settings_invalid");
    }
}

public sealed class GetWebinarMailsHandler(BlueChatDbContext db, MeetingAccess access) : IRequestHandler<GetWebinarMails, IReadOnlyDictionary<string, WebinarMailTemplate>>
{
    public async Task<IReadOnlyDictionary<string, WebinarMailTemplate>> Handle(GetWebinarMails request, CancellationToken ct)
    {
        await access.RequireOrganizerAsync(request.MeetingId, ct);
        var json = await db.Webinars.Where(w => w.MeetingId == request.MeetingId).Select(w => w.MailTemplates).FirstOrDefaultAsync(ct)
            ?? throw AppException.NotFound("webinar_not_found");
        return WebinarMailTemplates.Read(json);
    }
}

public sealed class SetWebinarMailsHandler(BlueChatDbContext db, MeetingAccess access, IPolicyResolver policies)
    : IRequestHandler<SetWebinarMails, IReadOnlyDictionary<string, WebinarMailTemplate>>
{
    public async Task<IReadOnlyDictionary<string, WebinarMailTemplate>> Handle(SetWebinarMails request, CancellationToken ct)
    {
        var meeting = await access.RequireOrganizerAsync(request.MeetingId, ct);
        if (!(await policies.EventsAsync(meeting.OrganizerId, ct)).AllowEmailEditing)
        {
            throw AppException.Forbidden("webinar_mail_editing_disabled");
        }

        var webinar = await db.Webinars.FirstOrDefaultAsync(w => w.MeetingId == meeting.Id, ct) ?? throw AppException.NotFound("webinar_not_found");
        // Blank parts fall back to the usual wording; a kind with nothing left is dropped.
        var kept = request.Templates
            .Select(e => (e.Key, Template: new WebinarMailTemplate(Blank(e.Value.Subject), Blank(e.Value.Body), Blank(e.Value.SenderName))))
            .Where(e => e.Template.Subject is not null || e.Template.Body is not null || e.Template.SenderName is not null)
            .ToDictionary(e => e.Key, e => e.Template);
        webinar.MailTemplates = WebinarMailTemplates.Write(kept);
        await db.SaveChangesAsync(ct);
        return kept;
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
