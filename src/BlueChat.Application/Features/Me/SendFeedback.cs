using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace BlueChat.Application.Features.Me;

/// <summary>The parts of BlueChat a piece of feedback can be about (P-CHAT-14); BlueAdmin shows each by its label.</summary>
public static class FeedbackAreas
{
    public static readonly IReadOnlyList<string> All = ["chat", "teams", "meetings", "calls", "files", "notifications", "calendar", "apps", "other"];

    public static readonly IReadOnlyList<string> Platforms = ["web", "desktop", "android", "ios"];

    public const int MaxText = 4000;

    /// <summary>At most this many a person sends in an hour; more is refused (a stuck button or a script, not a person).</summary>
    public const int MaxPerHour = 10;
}

/// <summary>
/// Feedback a person sends from the app to their organisation's administrators (P-CHAT-14, BlueAdmin contract 11.1). Microsoft Learn
/// "Manage feedback policies in Teams" (updated 2026-08-28, read 2026-12-08): "Settings and more (...) &gt; Feedback &gt; Report a
/// problem"; the admin center's Product feedback shows who sent it only "If the user is ok with providing their email address for
/// follow-up" (feedback-overview, updated 2026-10-29). BlueChat keeps the sender only when they allowed contact: otherwise the row has
/// no creator either (written without the usual stamp), so nothing in it leads back to the person.
/// </summary>
public sealed record SendFeedback(FeedbackKind Kind, int? Rating, string Text, string Area, string Platform, string? AppVersion, bool ContactAllowed)
    : IRequest<SendFeedbackResult>;

public sealed record SendFeedbackResult(Guid Id);

public sealed class SendFeedbackValidator : AbstractValidator<SendFeedback>
{
    public SendFeedbackValidator()
    {
        RuleFor(r => r.Kind).IsInEnum();
        RuleFor(r => r.Rating).InclusiveBetween(1, 5);
        RuleFor(r => r.Text).NotEmpty().Must(t => t.Trim().Length > 0).MaximumLength(FeedbackAreas.MaxText);
        RuleFor(r => r.Area).Must(a => FeedbackAreas.All.Contains(a)).WithErrorCode("feedback_area_invalid");
        RuleFor(r => r.Platform).Must(p => FeedbackAreas.Platforms.Contains(p)).WithErrorCode("feedback_platform_invalid");
        RuleFor(r => r.AppVersion).MaximumLength(40);
    }
}

public sealed class SendFeedbackHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Policies.IPolicyResolver policies,
    IConnectionMultiplexer valkey, TimeProvider clock)
    : IRequestHandler<SendFeedback, SendFeedbackResult>
{
    public async Task<SendFeedbackResult> Handle(SendFeedback request, CancellationToken ct)
    {
        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowUserFeedback)
        {
            throw AppException.Forbidden("feedback_disabled");
        }

        // The limit is counted in Valkey per person and hour, since an anonymous row does not say who sent it.
        var now = clock.GetUtcNow();
        var key = $"bc:feedback:{currentUser.TenantId:N}:{currentUser.UserId:N}:{now:yyyyMMddHH}";
        var store = valkey.GetDatabase();
        var count = await store.StringIncrementAsync(key);
        if (count == 1)
        {
            await store.KeyExpireAsync(key, TimeSpan.FromHours(2));
        }

        if (count > FeedbackAreas.MaxPerHour)
        {
            throw new AppException(429, "feedback_too_many");
        }

        var id = Guid.CreateVersion7();
        var by = request.ContactAllowed ? currentUser.UserId : (Guid?)null;
        var version = string.IsNullOrWhiteSpace(request.AppVersion) ? null : request.AppVersion.Trim();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO admin.product_feedback (id, tenant_id, kind, rating, text, area, platform, app_version, contact_allowed, user_id,
                created_at, created_by, updated_at, updated_by)
            VALUES ({id}, {currentUser.TenantId}, {request.Kind.ToString()}, {request.Rating}, {request.Text.Trim()}, {request.Area}, {request.Platform},
                {version}, {request.ContactAllowed}, {by}, {now}, {by}, {now}, {by})
            """, ct);
        return new SendFeedbackResult(id);
    }
}
