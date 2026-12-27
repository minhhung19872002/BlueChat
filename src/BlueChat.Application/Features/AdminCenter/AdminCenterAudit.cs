using System.Globalization;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.AdminCenter;

public sealed record AdminCenterAuditParty(string Type, string? Id, string? DisplayName);

public sealed record AdminCenterAuditItem(string Id, DateTimeOffset OccurredAt, AdminCenterAuditParty Actor, string Action, string ActionLabel,
    AdminCenterAuditParty? Target, string Result, string? Ip, IReadOnlyDictionary<string, string> Details);

public sealed record AdminCenterAuditDto(IReadOnlyList<AdminCenterAuditItem> Items, string? NextCursor);

public sealed record GetAdminCenterAudit(DateTimeOffset? From, DateTimeOffset? To, string? Actor, string? Action, string? Target, string? Q, int? Top, string? Cursor)
    : IRequest<AdminCenterAuditDto>;

/// <summary>
/// The organisation's audit log for BlueAdmin's combined search (contract 11, docs/00 D81): newest first, at most 90 days a time, paged by
/// the last row's id. People are named by their BlueID subject; teams, channels and policies by their name as it is now.
/// </summary>
public sealed class GetAdminCenterAuditHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetAdminCenterAudit, AdminCenterAuditDto>
{
    public const int MaxDays = 90;
    private const string CursorPrefix = "a_";

    public async Task<AdminCenterAuditDto> Handle(GetAdminCenterAudit request, CancellationToken ct)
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

        long? before = null;
        if (request.Cursor is { Length: > 0 } cursor)
        {
            before = cursor.StartsWith(CursorPrefix, StringComparison.Ordinal)
                && long.TryParse(cursor.AsSpan(CursorPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                    ? id : throw AppException.BadRequest("cursor_invalid");
        }

        var rows = Admin.AuditExport.Query(db, currentUser.TenantId, from, to, request.Action, null);
        if (before is { } b)
        {
            rows = rows.Where(a => a.Id < b);
        }

        if (request.Actor is { Length: > 0 } actor)
        {
            // Someone BlueChat has never seen did nothing here (P-CHAT-20): rows without a person are the system's, not theirs.
            if (await AdminCenterCards.FindAsync(db, actor, ct) is not { } who)
            {
                return new AdminCenterAuditDto([], null);
            }

            rows = rows.Where(a => a.UserId == who.Id);
        }

        if (request.Target is { Length: > 0 } target)
        {
            // People are given by subject; everything else by its own id.
            var person = await db.Users.AsNoTracking().Where(u => u.BlueIdUserId == target).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
            var id = person?.ToString() ?? target;
            rows = rows.Where(a => a.EntityId == id);
        }

        if (request.Q is { Length: > 0 } q && q.Trim() is { Length: > 0 } text)
        {
            var like = "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            var people = await db.Users.AsNoTracking().Where(u => EF.Functions.ILike(u.DisplayName, like)).Select(u => u.Id).Take(1000).ToListAsync(ct);
            var named = people.Select(p => p.ToString()).ToList();
            named.AddRange(await db.Teams.AsNoTracking().Where(t => EF.Functions.ILike(t.Name, like)).Select(t => t.Id.ToString()).Take(1000).ToListAsync(ct));
            named.AddRange(await db.Channels.AsNoTracking().Where(c => EF.Functions.ILike(c.Name, like)).Select(c => c.Id.ToString()).Take(1000).ToListAsync(ct));
            named.AddRange(await db.Policies.AsNoTracking().Where(p => EF.Functions.ILike(p.Name, like)).Select(p => p.Id.ToString()).Take(1000).ToListAsync(ct));
            rows = rows.Where(a => EF.Functions.ILike(a.Action, like) || (a.UserId != null && people.Contains(a.UserId.Value))
                || (a.EntityId != null && named.Contains(a.EntityId)));
        }

        var top = Math.Clamp(request.Top ?? 100, 1, 500);
        var page = await rows.OrderByDescending(a => a.Id).Take(top + 1).ToListAsync(ct);
        var more = page.Count > top;
        page = page.Take(top).ToList();

        // Names as they are now.
        var userIds = page.Select(a => a.UserId).OfType<Guid>().ToHashSet();
        var entityIds = page.Select(a => Guid.TryParse(a.EntityId, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToHashSet();
        userIds.UnionWith(page.Where(a => a.Entity is "user" or "policy_assignment").Select(a => Guid.TryParse(a.EntityId, out var g) ? g : Guid.Empty));
        var users = await db.Users.AsNoTracking().IgnoreQueryFilters().Where(u => u.TenantId == currentUser.TenantId && userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => (u.BlueIdUserId, u.DisplayName), ct);
        var teams = await db.Teams.AsNoTracking().IgnoreQueryFilters().Where(t => t.TenantId == currentUser.TenantId && entityIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        var channels = await db.Channels.AsNoTracking().IgnoreQueryFilters().Where(c => c.TenantId == currentUser.TenantId && entityIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var policies = await db.Policies.AsNoTracking().IgnoreQueryFilters().Where(p => p.TenantId == currentUser.TenantId && entityIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, ct);

        AdminCenterAuditParty Person(Guid id) => users.TryGetValue(id, out var u)
            ? new AdminCenterAuditParty("user", u.BlueIdUserId, u.DisplayName) : new AdminCenterAuditParty("user", null, null);

        AdminCenterAuditParty? Target(AuditLog a)
        {
            var id = Guid.TryParse(a.EntityId, out var g) ? g : Guid.Empty;
            return a.Entity switch
            {
                null => null,
                "user" or "policy_assignment" => Person(id),
                "team" => new AdminCenterAuditParty("team", a.EntityId, teams.GetValueOrDefault(id)),
                "channel" => new AdminCenterAuditParty("channel", a.EntityId, channels.GetValueOrDefault(id)),
                "policy" => new AdminCenterAuditParty("policy", a.EntityId, policies.GetValueOrDefault(id)),
                var kind => new AdminCenterAuditParty(kind, a.EntityId, null),
            };
        }

        var items = page.Select(a => new AdminCenterAuditItem(CursorPrefix + a.Id.ToString(CultureInfo.InvariantCulture), a.OccurredAt,
            a.UserId is { } by ? Person(by) : new AdminCenterAuditParty("system", null, null), a.Action, Label(a.Action), Target(a),
            a.Result == AuditResult.Success ? "SUCCESS" : "FAILURE", a.Ip, Details(a.NewValue))).ToList();
        return new AdminCenterAuditDto(items, more ? CursorPrefix + page[^1].Id.ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <summary>The action in words, or its name where BlueChat has no words for it.</summary>
    private static string Label(string action)
    {
        var key = "admin_center.audit." + action;
        var text = AdminCenterTexts.Text(key);
        return text == key ? action : text;
    }

    /// <summary>The top-level plain values of what was written (contract: a flat string map); nested values are left out.</summary>
    private static IReadOnlyDictionary<string, string> Details(string? json)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(json))
        {
            return details;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return details;
            }

            foreach (var p in doc.RootElement.EnumerateObject())
            {
                var value = p.Value.ValueKind switch
                {
                    JsonValueKind.String => p.Value.GetString(),
                    JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => p.Value.GetRawText(),
                    JsonValueKind.Array when p.Value.EnumerateArray().All(e => e.ValueKind is JsonValueKind.String or JsonValueKind.Number) =>
                        string.Join(",", p.Value.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetRawText())),
                    _ => null,
                };
                if (value is not null)
                {
                    details[p.Name] = value;
                }
            }
        }
        catch (JsonException)
        {
            // Older rows may hold text that is not JSON: shown without details.
        }

        return details;
    }
}
