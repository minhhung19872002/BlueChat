using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>A tab of a channel: a website (T-085, docs/00 D31), opened in a new browser tab and never framed; or one of the
/// organisation's apps (T-086, D87), framed at the app's page with SSO (<see cref="App"/>).</summary>
public sealed record ChannelTabDto(Guid Id, string Name, string Url, Guid? CreatedBy, BlueChat.Application.Features.Apps.AppTabInfo? App = null);

public sealed record GetChannelTabs(Guid TeamId, Guid ChannelId) : IRequest<IReadOnlyList<ChannelTabDto>>;

/// <summary>Adds a website tab (<see cref="Url"/>) or a tab of one of the organisation's apps (<see cref="AppId"/>, its page as the address).</summary>
public sealed record AddChannelTab(Guid TeamId, Guid ChannelId, string Name, string Url, Guid? AppId = null) : IRequest<ChannelTabDto>;

public sealed record RemoveChannelTab(Guid TeamId, Guid ChannelId, Guid TabId) : IRequest;

/// <summary>Renames a tab (T-085). Microsoft Support (rename-or-remove-a-list-in-a-teams-channel, read 2026-12-06): "select the down
/// arrow next to the current name … then select Rename"; the address stays.</summary>
public sealed record RenameChannelTab(Guid TeamId, Guid ChannelId, Guid TabId, string Name) : IRequest<ChannelTabDto>;

public static class ChannelTabRules
{
    public const int MaxTabs = 25;
    public const int MaxName = 64;
    public const int MaxUrl = 2048;

    /// <summary>An https address with a host, no credentials, on an allowed domain (the Teams policy's list; empty: any).</summary>
    public static bool Allows(string url, IReadOnlyList<string> domains, out Uri? uri)
    {
        uri = null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(parsed.Host)
            || !string.IsNullOrEmpty(parsed.UserInfo) || url.Length > MaxUrl)
        {
            return false;
        }

        uri = parsed;
        return domains.Count == 0 || domains.Any(domain => parsed.Host.Equals(domain, StringComparison.OrdinalIgnoreCase)
            || parsed.Host.EndsWith("." + domain.TrimStart('.'), StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class GetChannelTabsValidator : AbstractValidator<GetChannelTabs>
{
    public GetChannelTabsValidator() => ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
}

public sealed class AddChannelTabValidator : AbstractValidator<AddChannelTab>
{
    public AddChannelTabValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.Name).NotNull().Must(name => name.Trim().Length is > 0 and <= ChannelTabRules.MaxName && !name.Any(char.IsControl))
            .WithErrorCode("tab_invalid");
        RuleFor(request => request.Url).NotEmpty().MaximumLength(ChannelTabRules.MaxUrl).When(request => request.AppId is null).WithErrorCode("tab_url_invalid");
    }
}

public sealed class RemoveChannelTabValidator : AbstractValidator<RemoveChannelTab>
{
    public RemoveChannelTabValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.TabId).NotEmpty();
    }
}

public sealed class RenameChannelTabValidator : AbstractValidator<RenameChannelTab>
{
    public RenameChannelTabValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.TabId).NotEmpty();
        RuleFor(request => request.Name).NotNull().Must(name => name.Trim().Length is > 0 and <= ChannelTabRules.MaxName && !name.Any(char.IsControl))
            .WithErrorCode("tab_invalid");
    }
}

public sealed class RenameChannelTabHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TeamAccess teams)
    : IRequestHandler<RenameChannelTab, ChannelTabDto>
{
    public async Task<ChannelTabDto> Handle(RenameChannelTab request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        await ChannelTabAccess.RequireMayChangeAsync(db, currentUser, team, channel, ct);
        var tab = await db.ChannelTabs.FirstOrDefaultAsync(item => item.Id == request.TabId && item.ChannelId == channel.Id, ct)
            ?? throw AppException.NotFound("tab_not_found");
        tab.Name = request.Name.Trim();
        await db.SaveChangesAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
        return (await ChannelTabAccess.ViewsAsync(db, db.ChannelTabs.Where(item => item.Id == tab.Id), ct)).Single();
    }
}

internal static class ChannelTabAccess
{
    /// <summary>Team owners, the channel's own owners, and members when the team allows it ("create, update, and remove
    /// tabs"); never in an archived team.</summary>
    public static async Task RequireMayChangeAsync(BlueChatDbContext db, ICurrentUser currentUser, Team team, Channel channel, CancellationToken ct)
    {
        TeamAccess.RequireActive(team);
        // No apps are added to an archived channel (T-738).
        if (channel.ArchivedAt is not null)
        {
            throw AppException.BadRequest("channel_archived");
        }

        var role = await db.TeamMembers.Where(member => member.TeamId == team.Id && member.UserId == currentUser.UserId)
            .Select(member => (TeamMemberRole?)member.Role).FirstOrDefaultAsync(ct);
        var channelOwner = await PrivateChannels.RoleAsync(db, channel.Id, currentUser.UserId, ct) == ChannelMemberRole.Owner;
        if (role == TeamMemberRole.Owner || channelOwner || (role == TeamMemberRole.Member && TeamSettings.Parse(team.Settings).MembersCanManageTabs))
        {
            return;
        }

        throw AppException.Forbidden("team_permission_denied");
    }

    /// <summary>Tabs as people see them: an app's tab carries the app; tabs of an app the organisation turned off, or that
    /// <paramref name="permissions"/> blocks for the viewer, are not shown.</summary>
    public static async Task<List<ChannelTabDto>> ViewsAsync(BlueChatDbContext db, IQueryable<ChannelTab> tabs, CancellationToken ct,
        AppPermissionPolicySettings? permissions = null)
    {
        var rows = await (
            from tab in tabs.AsNoTracking()
            join app in db.Apps on tab.AppId equals (Guid?)app.Id into apps
            from app in apps.DefaultIfEmpty()
            orderby tab.SortOrder, tab.Id
            select new { tab, app }).ToListAsync(ct);
        return rows.Where(r => r.tab.AppId is null || (r.app is { Enabled: true } && permissions?.AllowsTenantApp(r.app.Id) != false))
            .Select(r => new ChannelTabDto(r.tab.Id, r.tab.Name, r.tab.Url, r.tab.CreatedBy,
                r.app is null ? null : new BlueChat.Application.Features.Apps.AppTabInfo(r.app.Id, r.app.Name, r.app.ContentUrl, r.app.ValidDomains)))
            .ToList();
    }
}

public sealed class GetChannelTabsHandler(BlueChatDbContext db, ChannelPostAccess access, ICurrentUser currentUser, IPolicyResolver policies)
    : IRequestHandler<GetChannelTabs, IReadOnlyList<ChannelTabDto>>
{
    public async Task<IReadOnlyList<ChannelTabDto>> Handle(GetChannelTabs request, CancellationToken ct)
    {
        var (_, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        return await ChannelTabAccess.ViewsAsync(db, db.ChannelTabs.Where(tab => tab.ChannelId == channel.Id), ct,
            await policies.AppsAsync(currentUser.UserId, ct));
    }
}

public sealed class AddChannelTabHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TeamAccess teams, IPolicyResolver policies)
    : IRequestHandler<AddChannelTab, ChannelTabDto>
{
    public async Task<ChannelTabDto> Handle(AddChannelTab request, CancellationToken ct)
    {
        await BlueChat.Application.Features.People.GuestRules.RequireMemberAsync(db, currentUser, ct);
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        await ChannelTabAccess.RequireMayChangeAsync(db, currentUser, team, channel, ct);
        string url;
        if (request.AppId is { } appId)
        {
            url = (await BlueChat.Application.Features.Apps.TenantAppAccess.RequireAsync(db, policies, currentUser, appId, ct)).ContentUrl;
        }
        else
        {
            await BlueChat.Application.Features.Apps.AppAccess.RequireAsync(policies, currentUser, BuiltInApps.Website, ct);
            var domains = (await policies.TeamsAsync(currentUser.UserId, ct)).WebsiteTabDomains;
            if (!ChannelTabRules.Allows(request.Url.Trim(), domains, out var uri))
            {
                throw AppException.BadRequest("tab_url_invalid");
            }

            url = uri!.AbsoluteUri;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, channel.Id, "channel-tabs", ct);
        var count = await db.ChannelTabs.CountAsync(tab => tab.ChannelId == channel.Id, ct);
        if (count >= ChannelTabRules.MaxTabs)
        {
            throw AppException.BadRequest("tabs_full");
        }

        var tab = new ChannelTab { TeamId = team.Id, ChannelId = channel.Id, Name = request.Name.Trim(), Url = url, SortOrder = count, AppId = request.AppId };
        db.ChannelTabs.Add(tab);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
        return (await ChannelTabAccess.ViewsAsync(db, db.ChannelTabs.Where(item => item.Id == tab.Id), ct)).Single();
    }
}

public sealed class RemoveChannelTabHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TeamAccess teams, TimeProvider clock)
    : IRequestHandler<RemoveChannelTab>
{
    public async Task Handle(RemoveChannelTab request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        await ChannelTabAccess.RequireMayChangeAsync(db, currentUser, team, channel, ct);
        var tab = await db.ChannelTabs.FirstOrDefaultAsync(item => item.Id == request.TabId && item.ChannelId == channel.Id, ct)
            ?? throw AppException.NotFound("tab_not_found");
        tab.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
    }
}
