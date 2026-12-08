using BlueChat.Application.Features.Me;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.AdminCenter;

public sealed record AdminCenterFeedbackUser(string Id, string DisplayName, string? UserPrincipalName);

public sealed record AdminCenterFeedbackItem(string Id, DateTimeOffset SubmittedAt, string Kind, int? Rating, string Text, string Area, string AreaLabel,
    string Platform, string? AppVersion, bool ContactAllowed, AdminCenterFeedbackUser? User);

public sealed record AdminCenterFeedbackDto(IReadOnlyList<AdminCenterFeedbackItem> Items, string? NextCursor);

public sealed record GetAdminCenterFeedback(DateTimeOffset? From, DateTimeOffset? To, string? Kind, int? Top, string? Cursor) : IRequest<AdminCenterFeedbackDto>;

/// <summary>
/// Product feedback for BlueAdmin's Health › Product feedback (contract 11.1, P-CHAT-14): newest first, at most 90 days a time, paged
/// after the last item. The sender is named only when they allowed contact; an area is labelled in the caller's language.
/// </summary>
public sealed class GetAdminCenterFeedbackHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetAdminCenterFeedback, AdminCenterFeedbackDto>
{
    public const int MaxDays = 90;
    private const string CursorPrefix = "f_";

    public async Task<AdminCenterFeedbackDto> Handle(GetAdminCenterFeedback request, CancellationToken ct)
    {
        if (request.From is not { } from || request.To is not { } to)
        {
            throw new FluentValidation.ValidationException([new FluentValidation.Results.ValidationFailure(request.From is null ? "from" : "to", "required")
                { ErrorCode = "field_required" }]);
        }

        if (to <= from || to - from > TimeSpan.FromDays(MaxDays))
        {
            throw AppException.BadRequest("range_too_large");
        }

        FeedbackKind? kind = request.Kind switch
        {
            null or "" => null,
            "PRAISE" => FeedbackKind.Praise,
            "PROBLEM" => FeedbackKind.Problem,
            "SUGGESTION" => FeedbackKind.Suggestion,
            _ => throw AppException.BadRequest("kind_invalid"),
        };
        var rows = db.ProductFeedback.AsNoTracking().Where(f => f.CreatedAt >= from && f.CreatedAt < to);
        if (kind is { } k)
        {
            rows = rows.Where(f => f.Kind == k);
        }

        if (request.Cursor is { Length: > 0 } cursor)
        {
            // The cursor is the last item's id; the page goes on with what came before it.
            var last = cursor.StartsWith(CursorPrefix, StringComparison.Ordinal) && Guid.TryParse(cursor.AsSpan(CursorPrefix.Length), out var id)
                ? await db.ProductFeedback.AsNoTracking().Where(f => f.Id == id).Select(f => new { f.Id, f.CreatedAt }).FirstOrDefaultAsync(ct)
                : null;
            if (last is null)
            {
                throw AppException.BadRequest("cursor_invalid");
            }

            rows = rows.Where(f => f.CreatedAt < last.CreatedAt || (f.CreatedAt == last.CreatedAt && f.Id.CompareTo(last.Id) < 0));
        }

        var top = Math.Clamp(request.Top ?? 100, 1, 200);
        var page = await rows.OrderByDescending(f => f.CreatedAt).ThenByDescending(f => f.Id).Take(top + 1).ToListAsync(ct);
        var more = page.Count > top;
        page = page.Take(top).ToList();
        var senderIds = page.Where(f => f.ContactAllowed && f.UserId is not null).Select(f => f.UserId!.Value).ToHashSet();
        var senders = await db.Users.AsNoTracking().IgnoreQueryFilters().Where(u => u.TenantId == currentUser.TenantId && senderIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new AdminCenterFeedbackUser(u.BlueIdUserId, u.DisplayName, u.Email), ct);
        var items = page.Select(f => new AdminCenterFeedbackItem(CursorPrefix + f.Id.ToString("N"), f.CreatedAt, f.Kind.ToString().ToUpperInvariant(), f.Rating,
            f.Text, f.Area, AdminCenterTexts.Text("admin_center.feedback.area." + f.Area), f.Platform, f.AppVersion, f.ContactAllowed,
            f.ContactAllowed && f.UserId is { } who ? senders.GetValueOrDefault(who) : null)).ToList();
        return new AdminCenterFeedbackDto(items, more ? CursorPrefix + page[^1].Id.ToString("N") : null);
    }
}
