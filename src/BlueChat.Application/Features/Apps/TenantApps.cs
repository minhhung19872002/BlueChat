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

/// <summary>A tab app of the organisation as admins see it (T-213, D87), with how many tabs use it.</summary>
public sealed record TenantAppDto(Guid Id, string Name, string? Description, string BlueIdClientId, string ContentUrl, IReadOnlyList<string> ValidDomains,
    bool Enabled, int Tabs);

/// <summary>What a tab of the app needs to show and to talk to BlueChat: the page, and the hosts it may run on.</summary>
public sealed record AppTabInfo(Guid Id, string Name, string ContentUrl, IReadOnlyList<string> ValidDomains);

public sealed record GetTenantApps : IRequest<IReadOnlyList<TenantAppDto>>;

/// <summary>Apps people may add as tabs (the enabled ones).</summary>
public sealed record GetAvailableApps : IRequest<IReadOnlyList<AppTabInfo>>;

public sealed record SaveTenantApp(Guid? Id, string Name, string? Description, string BlueIdClientId, string ContentUrl, IReadOnlyList<string> ValidDomains,
    bool Enabled) : IRequest<TenantAppDto>;

/// <summary>Deletes the app; its tabs go with it.</summary>
public sealed record DeleteTenantApp(Guid Id) : IRequest;

/// <summary>A token for the app's API for the person asking (contract 9.1), for its tab's page.</summary>
public sealed record GetAppTabToken(Guid AppId) : IRequest<AppTabToken>;

/// <summary>
/// Addresses of tab apps. Microsoft's app manifest: <c>validDomains</c> lists the hosts the tab loads content from; "domain listings can
/// include wildcards, for example *.example.com", where "*" stands for one whole label; the content address's own host is trusted.
/// </summary>
public static class AppRules
{
    public const int MaxDomains = 100;

    public static bool IsContentUrl(string url, out Uri? uri)
    {
        uri = null;
        if (url.Length > 2048 || !Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme != Uri.UriSchemeHttps
            || string.IsNullOrEmpty(parsed.Host) || !string.IsNullOrEmpty(parsed.UserInfo))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    /// <summary>A host name, or <c>*.</c> before one with at least two labels; lower case, no scheme, port or path.</summary>
    public static bool IsDomain(string domain)
    {
        var host = domain.StartsWith("*.", StringComparison.Ordinal) ? domain[2..] : domain;
        return domain.Length <= 253 && host.Contains('.') && Uri.CheckHostName(host) == UriHostNameType.Dns && host == host.ToLowerInvariant()
            && !host.Contains('*');
    }

    /// <summary>Whether <paramref name="host"/> may host the tab: the content's own host, or one of the valid domains.</summary>
    public static bool Allows(string host, string contentUrl, IEnumerable<string> domains)
    {
        host = host.ToLowerInvariant();
        if (Uri.TryCreate(contentUrl, UriKind.Absolute, out var content) && content.Host.Equals(host, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return domains.Any(domain => domain.StartsWith("*.", StringComparison.Ordinal)
            ? host.EndsWith(domain[1..], StringComparison.Ordinal) && !host[..^(domain.Length - 1)].Contains('.') && host.Length > domain.Length - 1
            : host == domain);
    }

    internal static TenantAppDto Dto(TenantApp app, int tabs) =>
        new(app.Id, app.Name, app.Description, app.BlueIdClientId, app.ContentUrl, app.ValidDomains, app.Enabled, tabs);
}

public sealed class SaveTenantAppValidator : AbstractValidator<SaveTenantApp>
{
    public SaveTenantAppValidator()
    {
        RuleFor(r => r.Name).NotNull().Must(n => n.Trim().Length is > 0 and <= 64 && !n.Any(char.IsControl)).WithErrorCode("app_invalid");
        RuleFor(r => r.Description).MaximumLength(500).WithErrorCode("app_invalid");
        // BlueID client ids are short tokens; they become api://{id} at BlueID.
        RuleFor(r => r.BlueIdClientId).NotNull().Must(id => id.Length is > 0 and <= 100 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            .WithErrorCode("app_client_id_invalid");
        RuleFor(r => r.ContentUrl).NotNull().Must(url => AppRules.IsContentUrl(url, out _)).WithErrorCode("app_url_invalid");
        RuleFor(r => r.ValidDomains).NotNull().Must(list => list.Count <= AppRules.MaxDomains && list.All(AppRules.IsDomain))
            .WithErrorCode("app_domains_invalid");
    }
}

public sealed class GetTenantAppsHandler(BlueChatDbContext db) : IRequestHandler<GetTenantApps, IReadOnlyList<TenantAppDto>>
{
    public async Task<IReadOnlyList<TenantAppDto>> Handle(GetTenantApps request, CancellationToken ct)
    {
        var apps = await db.Apps.AsNoTracking().OrderBy(a => a.Name).ToListAsync(ct);
        var ids = apps.Select(a => (Guid?)a.Id).ToList();
        var tabs = await db.ChannelTabs.Where(t => ids.Contains(t.AppId)).GroupBy(t => t.AppId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key!.Value, g => g.Count, ct);
        var chatTabs = await db.ChatTabs.Where(t => ids.Contains(t.AppId)).GroupBy(t => t.AppId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key!.Value, g => g.Count, ct);
        return apps.Select(a => AppRules.Dto(a, tabs.GetValueOrDefault(a.Id) + chatTabs.GetValueOrDefault(a.Id))).ToList();
    }
}

/// <summary>The apps the caller may add as tabs: turned on, and not blocked by their app permission policy.</summary>
public sealed class GetAvailableAppsHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies)
    : IRequestHandler<GetAvailableApps, IReadOnlyList<AppTabInfo>>
{
    public async Task<IReadOnlyList<AppTabInfo>> Handle(GetAvailableApps request, CancellationToken ct)
    {
        var permissions = await policies.AppsAsync(currentUser.UserId, ct);
        return (await db.Apps.AsNoTracking().Where(a => a.Enabled).OrderBy(a => a.Name).ToListAsync(ct))
            .Where(a => permissions.AllowsTenantApp(a.Id))
            .Select(a => new AppTabInfo(a.Id, a.Name, a.ContentUrl, a.ValidDomains)).ToList();
    }
}

/// <summary>An app the caller may use (T-214): turned on by the organisation and not blocked for them.</summary>
public static class TenantAppAccess
{
    public static async Task<TenantApp> RequireAsync(BlueChatDbContext db, IPolicyResolver policies, ICurrentUser user, Guid appId, CancellationToken ct)
    {
        var app = await db.Apps.AsNoTracking().FirstOrDefaultAsync(a => a.Id == appId, ct) ?? throw AppException.NotFound("app_not_found");
        if (!app.Enabled || !(await policies.AppsAsync(user.UserId, ct)).AllowsTenantApp(app.Id))
        {
            throw AppException.Forbidden("app_blocked");
        }

        return app;
    }
}

public sealed class SaveTenantAppHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit) : IRequestHandler<SaveTenantApp, TenantAppDto>
{
    public async Task<TenantAppDto> Handle(SaveTenantApp request, CancellationToken ct)
    {
        var app = request.Id is { } id
            ? await db.Apps.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw AppException.NotFound("app_not_found")
            : null;
        var name = request.Name.Trim();
        if (await db.Apps.AnyAsync(a => a.Name == name && a.Id != request.Id, ct))
        {
            throw AppException.Conflict("app_name_taken");
        }

        var old = app is null ? null : JsonSerializer.Serialize(AppRules.Dto(app, 0));
        if (app is null)
        {
            app = new TenantApp { Name = name, BlueIdClientId = request.BlueIdClientId, ContentUrl = request.ContentUrl };
            db.Apps.Add(app);
        }

        app.Name = name;
        app.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        app.BlueIdClientId = request.BlueIdClientId;
        AppRules.IsContentUrl(request.ContentUrl, out var content);
        app.ContentUrl = content!.AbsoluteUri;
        app.ValidDomains = request.ValidDomains.Distinct(StringComparer.Ordinal).ToList();
        app.Enabled = request.Enabled;
        await db.SaveChangesAsync(ct);
        // The tabs of the app show its current page.
        await db.ChannelTabs.Where(t => t.AppId == app.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.Url, app.ContentUrl), ct);
        await db.ChatTabs.Where(t => t.AppId == app.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.Url, app.ContentUrl), ct);
        var dto = AppRules.Dto(app, await db.ChannelTabs.CountAsync(t => t.AppId == app.Id, ct) + await db.ChatTabs.CountAsync(t => t.AppId == app.Id, ct));
        await audit.WriteAsync(new AuditEntry(old is null ? "app.create" : "app.update", AuditResult.Success, currentUser.TenantId, currentUser.UserId,
            Entity: "app", EntityId: app.Id.ToString(), OldValueJson: old, NewValueJson: JsonSerializer.Serialize(dto)), ct);
        return dto;
    }
}

public sealed class DeleteTenantAppHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock) : IRequestHandler<DeleteTenantApp>
{
    public async Task Handle(DeleteTenantApp request, CancellationToken ct)
    {
        var app = await db.Apps.FirstOrDefaultAsync(a => a.Id == request.Id, ct) ?? throw AppException.NotFound("app_not_found");
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.ChannelTabs.Where(t => t.AppId == app.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.DeletedAt, now), ct);
        await db.ChatTabs.Where(t => t.AppId == app.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.DeletedAt, now), ct);
        // Its submissions too (T-214): there is no app left to update.
        await db.AppSubmissions.Where(s => s.AppId == app.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.DeletedAt, now), ct);
        app.DeletedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("app.delete", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "app",
            EntityId: app.Id.ToString(), OldValueJson: JsonSerializer.Serialize(AppRules.Dto(app, 0))), ct);
        await transaction.CommitAsync(ct);
    }
}

public sealed class GetAppTabTokenHandler(BlueChatDbContext db, AppTabTokens tokens, ICurrentUser currentUser, IPolicyResolver policies)
    : IRequestHandler<GetAppTabToken, AppTabToken>
{
    public async Task<AppTabToken> Handle(GetAppTabToken request, CancellationToken ct)
    {
        var app = await TenantAppAccess.RequireAsync(db, policies, currentUser, request.AppId, ct);
        return await tokens.IssueAsync(app.BlueIdClientId, ct);
    }
}
