using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

// The security detections report (T-525; Microsoft Tech Community "What's new in Microsoft Teams | October - December 2026", read
// 2026-12-14: "A new Security Detection Report in the Teams admin center provides a unified view of messaging security detections",
// "Admins can review detection activity in one place and export detailed data"). What the protections caught — blocked file types
// (T-493), impersonating message requests (T-330), automated meeting guests (T-515) — counted by kind over a period and listed newest
// first; the web exports the list as CSV.

public sealed record SecurityDetectionDto(Guid Id, SecurityDetectionKind Kind, DateTimeOffset At, Guid? UserId, string? UserName, string Subject,
    string? Detail, Guid? ConversationId, Guid? CallId);

public sealed record SecurityDetectionCount(SecurityDetectionKind Kind, int Count);

public sealed record SecurityDetectionsDto(IReadOnlyList<SecurityDetectionCount> Counts, IReadOnlyList<SecurityDetectionDto> Items, bool Truncated);

/// <summary>Detections from <paramref name="From"/> (default: 30 days ago) to <paramref name="To"/> (default: now), of one kind or all.</summary>
public sealed record GetSecurityDetections(SecurityDetectionKind? Kind, DateTimeOffset? From, DateTimeOffset? To) : IRequest<SecurityDetectionsDto>;

public sealed class GetSecurityDetectionsValidator : AbstractValidator<GetSecurityDetections>
{
    public GetSecurityDetectionsValidator()
    {
        RuleFor(request => request.Kind).IsInEnum().When(request => request.Kind is not null);
        RuleFor(request => request.To).GreaterThan(request => request.From).When(request => request.From is not null && request.To is not null);
    }
}

public sealed class GetSecurityDetectionsHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<GetSecurityDetections, SecurityDetectionsDto>
{
    /// <summary>The newest this many detections are listed; the counts cover the whole period.</summary>
    public const int Limit = 1000;

    public async Task<SecurityDetectionsDto> Handle(GetSecurityDetections request, CancellationToken ct)
    {
        var to = request.To ?? clock.GetUtcNow();
        var from = request.From ?? to.AddDays(-30);
        var period = db.SecurityDetections.AsNoTracking().Where(item => item.CreatedAt >= from && item.CreatedAt < to);
        var counts = await period.GroupBy(item => item.Kind).Select(group => new SecurityDetectionCount(group.Key, group.Count())).ToListAsync(ct);
        var query = request.Kind is { } kind ? period.Where(item => item.Kind == kind) : period;
        var rows = await query.OrderByDescending(item => item.CreatedAt).Take(Limit + 1).ToListAsync(ct);
        var ids = rows.Where(item => item.UserId is not null).Select(item => item.UserId!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(user => ids.Contains(user.Id)).ToDictionaryAsync(user => user.Id, user => user.DisplayName, ct);
        var items = rows.Take(Limit).Select(item => new SecurityDetectionDto(item.Id, item.Kind, item.CreatedAt, item.UserId,
            item.UserId is { } user ? names.GetValueOrDefault(user) : null, item.Subject, item.Detail, item.ConversationId, item.CallId)).ToList();
        return new SecurityDetectionsDto(Enum.GetValues<SecurityDetectionKind>()
            .Select(kind => new SecurityDetectionCount(kind, counts.FirstOrDefault(count => count.Kind == kind)?.Count ?? 0)).ToList(), items, rows.Count > Limit);
    }
}
