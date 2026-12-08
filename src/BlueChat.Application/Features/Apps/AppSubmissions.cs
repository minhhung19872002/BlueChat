using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Apps;

/// <summary>A custom app sent for approval (T-214, docs/00 D87), as its sender and the organisation's admins see it.</summary>
public sealed record AppSubmissionDto(Guid Id, Guid? AppId, string Name, string? Description, string BlueIdClientId, string ContentUrl,
    IReadOnlyList<string> ValidDomains, string Status, Guid SubmittedBy, string SubmitterName, DateTimeOffset SubmittedAt,
    DateTimeOffset? DecidedAt, string? Reason);

/// <summary>
/// Sends a custom app for approval: a new app (<paramref name="AppId"/> null) or an update of a published one. Needs the app setup
/// policy's "upload custom apps". Sending again while the person's own update of the same app waits replaces it; someone else's
/// waiting update blocks it (Learn: while a submission is pending, "only the developer who submitted it can submit an update").
/// </summary>
public sealed record SubmitApp(Guid? AppId, string Name, string? Description, string BlueIdClientId, string ContentUrl,
    IReadOnlyList<string> ValidDomains) : IRequest<AppSubmissionDto>;

/// <summary>The caller's own submissions, newest first.</summary>
public sealed record GetMyAppSubmissions : IRequest<IReadOnlyList<AppSubmissionDto>>;

/// <summary>Submissions waiting for an admin, oldest first.</summary>
public sealed record GetPendingAppSubmissions : IRequest<IReadOnlyList<AppSubmissionDto>>;

/// <summary>Publishes a waiting submission: a new app is added (turned on), an update replaces the published app's details.</summary>
public sealed record PublishAppSubmission(Guid Id) : IRequest<AppSubmissionDto>;

/// <summary>Rejects a waiting submission; an update's published app stays as it was.</summary>
public sealed record RejectAppSubmission(Guid Id, string? Reason) : IRequest<AppSubmissionDto>;

public sealed class SubmitAppValidator : AbstractValidator<SubmitApp>
{
    public SubmitAppValidator()
    {
        RuleFor(r => r.Name).NotNull().Must(n => n.Trim().Length is > 0 and <= 64 && !n.Any(char.IsControl)).WithErrorCode("app_invalid");
        RuleFor(r => r.Description).MaximumLength(500).WithErrorCode("app_invalid");
        RuleFor(r => r.BlueIdClientId).NotNull().Must(id => id.Length is > 0 and <= 100 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            .WithErrorCode("app_client_id_invalid");
        RuleFor(r => r.ContentUrl).NotNull().Must(url => AppRules.IsContentUrl(url, out _)).WithErrorCode("app_url_invalid");
        RuleFor(r => r.ValidDomains).NotNull().Must(list => list.Count <= AppRules.MaxDomains && list.All(AppRules.IsDomain))
            .WithErrorCode("app_domains_invalid");
    }
}

public sealed class RejectAppSubmissionValidator : AbstractValidator<RejectAppSubmission>
{
    public RejectAppSubmissionValidator() => RuleFor(r => r.Reason).MaximumLength(500).WithErrorCode("app_invalid");
}

internal static class AppSubmissionView
{
    public static async Task<IReadOnlyList<AppSubmissionDto>> ListAsync(BlueChatDbContext db, IQueryable<AppSubmission> query, CancellationToken ct)
    {
        var items = await query.AsNoTracking().ToListAsync(ct);
        var ids = items.Select(s => s.SubmittedBy).Distinct().ToList();
        var names = await db.Users.IgnoreQueryFilters().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        return items.Select(s => Dto(s, names.GetValueOrDefault(s.SubmittedBy) ?? "")).ToList();
    }

    public static async Task<AppSubmissionDto> OneAsync(BlueChatDbContext db, AppSubmission submission, CancellationToken ct) =>
        Dto(submission, await db.Users.IgnoreQueryFilters().Where(u => u.Id == submission.SubmittedBy).Select(u => u.DisplayName).FirstOrDefaultAsync(ct) ?? "");

    private static AppSubmissionDto Dto(AppSubmission s, string name) => new(s.Id, s.AppId, s.Name, s.Description, s.BlueIdClientId, s.ContentUrl,
        s.ValidDomains, s.Status.ToString(), s.SubmittedBy, name, s.CreatedAt, s.DecidedAt, s.Reason);

    public static async Task<AppSubmission> PendingAsync(BlueChatDbContext db, Guid id, CancellationToken ct)
    {
        var submission = await db.AppSubmissions.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw AppException.NotFound("app_submission_not_found");
        return submission.Status == AppSubmissionStatus.Pending ? submission : throw AppException.Conflict("app_submission_decided");
    }
}

public sealed class SubmitAppHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, AuditWriter audit)
    : IRequestHandler<SubmitApp, AppSubmissionDto>
{
    public async Task<AppSubmissionDto> Handle(SubmitApp request, CancellationToken ct)
    {
        if (!(await policies.AppSetupAsync(currentUser.UserId, ct)).UploadCustomApps)
        {
            throw AppException.Forbidden("app_upload_not_allowed");
        }

        if (request.AppId is { } appId && !await db.Apps.AnyAsync(a => a.Id == appId, ct))
        {
            throw AppException.NotFound("app_not_found");
        }

        var name = request.Name.Trim();
        if (await db.Apps.AnyAsync(a => a.Name == name && a.Id != request.AppId, ct))
        {
            throw AppException.Conflict("app_name_taken");
        }

        var waiting = request.AppId is null ? null
            : await db.AppSubmissions.FirstOrDefaultAsync(s => s.AppId == request.AppId && s.Status == AppSubmissionStatus.Pending, ct);
        if (waiting is not null && waiting.SubmittedBy != currentUser.UserId)
        {
            throw AppException.Conflict("app_submission_pending");
        }

        AppRules.IsContentUrl(request.ContentUrl, out var content);
        var submission = waiting ?? new AppSubmission { AppId = request.AppId, SubmittedBy = currentUser.UserId, Name = name,
            BlueIdClientId = request.BlueIdClientId, ContentUrl = content!.AbsoluteUri, Status = AppSubmissionStatus.Pending };
        if (waiting is null)
        {
            db.AppSubmissions.Add(submission);
        }

        submission.Name = name;
        submission.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        submission.BlueIdClientId = request.BlueIdClientId;
        submission.ContentUrl = content!.AbsoluteUri;
        submission.ValidDomains = request.ValidDomains.Distinct(StringComparer.Ordinal).ToList();
        await db.SaveChangesAsync(ct);
        var dto = await AppSubmissionView.OneAsync(db, submission, ct);
        await audit.WriteAsync(new AuditEntry(waiting is null ? "app.submit" : "app.submit_again", AuditResult.Success, currentUser.TenantId,
            currentUser.UserId, Entity: "app_submission", EntityId: submission.Id.ToString(), NewValueJson: JsonSerializer.Serialize(dto)), ct);
        return dto;
    }
}

public sealed class GetMyAppSubmissionsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetMyAppSubmissions, IReadOnlyList<AppSubmissionDto>>
{
    public Task<IReadOnlyList<AppSubmissionDto>> Handle(GetMyAppSubmissions request, CancellationToken ct) =>
        AppSubmissionView.ListAsync(db, db.AppSubmissions.Where(s => s.SubmittedBy == currentUser.UserId).OrderByDescending(s => s.CreatedAt), ct);
}

public sealed class GetPendingAppSubmissionsHandler(BlueChatDbContext db) : IRequestHandler<GetPendingAppSubmissions, IReadOnlyList<AppSubmissionDto>>
{
    public Task<IReadOnlyList<AppSubmissionDto>> Handle(GetPendingAppSubmissions request, CancellationToken ct) =>
        AppSubmissionView.ListAsync(db, db.AppSubmissions.Where(s => s.Status == AppSubmissionStatus.Pending).OrderBy(s => s.CreatedAt), ct);
}

public sealed class PublishAppSubmissionHandler(BlueChatDbContext db, IMediator mediator, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock)
    : IRequestHandler<PublishAppSubmission, AppSubmissionDto>
{
    public async Task<AppSubmissionDto> Handle(PublishAppSubmission request, CancellationToken ct)
    {
        var submission = await AppSubmissionView.PendingAsync(db, request.Id, ct);
        var current = submission.AppId is { } id
            ? await db.Apps.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw AppException.NotFound("app_not_found")
            : null;
        // The same save as an admin's own edit (names unique, tabs follow the page, audited); an update keeps the app on or off.
        var app = await mediator.Send(new SaveTenantApp(submission.AppId, submission.Name, submission.Description, submission.BlueIdClientId,
            submission.ContentUrl, submission.ValidDomains, current?.Enabled ?? true), ct);
        submission.AppId = app.Id;
        submission.Status = AppSubmissionStatus.Published;
        submission.DecidedBy = currentUser.UserId;
        submission.DecidedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("app.submission_publish", AuditResult.Success, currentUser.TenantId, currentUser.UserId,
            Entity: "app_submission", EntityId: submission.Id.ToString(), NewValueJson: JsonSerializer.Serialize(new { appId = app.Id })), ct);
        return await AppSubmissionView.OneAsync(db, submission, ct);
    }
}

public sealed class RejectAppSubmissionHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock)
    : IRequestHandler<RejectAppSubmission, AppSubmissionDto>
{
    public async Task<AppSubmissionDto> Handle(RejectAppSubmission request, CancellationToken ct)
    {
        var submission = await AppSubmissionView.PendingAsync(db, request.Id, ct);
        submission.Status = AppSubmissionStatus.Rejected;
        submission.DecidedBy = currentUser.UserId;
        submission.DecidedAt = clock.GetUtcNow();
        submission.Reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("app.submission_reject", AuditResult.Success, currentUser.TenantId, currentUser.UserId,
            Entity: "app_submission", EntityId: submission.Id.ToString(), NewValueJson: JsonSerializer.Serialize(new { reason = submission.Reason })), ct);
        return await AppSubmissionView.OneAsync(db, submission, ct);
    }
}
