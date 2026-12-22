using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Tenancy;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.Application.Features.Teams;

/// <summary>
/// A shared channel shared with a team of another organisation (T-073, docs/00 D92). Microsoft Support "Share a channel with a team" (read
/// 2026-12-08): "you can share it with teams inside or outside your organization"; "To share a channel with a team that's outside your org, type
/// in the email of the team owner"; the owner accepts within 14 days, then a channel owner approves within 14 days.
/// </summary>
public sealed record InviteExternalTeam(Guid TeamId, Guid ChannelId, string Address) : IRequest<IReadOnlyList<ExternalTeamShareDto>>;

public sealed record GetExternalTeamShares(Guid TeamId, Guid ChannelId) : IRequest<IReadOnlyList<ExternalTeamShareDto>>;

public sealed record ApproveExternalTeam(Guid TeamId, Guid ChannelId, Guid ShareId) : IRequest<IReadOnlyList<ExternalTeamShareDto>>;

public sealed record RemoveExternalTeam(Guid TeamId, Guid ChannelId, Guid ShareId) : IRequest<IReadOnlyList<ExternalTeamShareDto>>;

/// <summary>The invited owner answers, through the host as themselves: accepting names one of the teams they own at home.</summary>
public sealed record AnswerExternalTeamInvite(Guid TeamId, Guid ChannelId, Guid ShareId, bool Accept, Guid? PartnerTeamId) : IRequest;

/// <summary>At home: invites of other organisations' shared channels waiting for the caller, as a team owner.</summary>
public sealed record GetExternalTeamInvites : IRequest<IReadOnlyList<ExternalTeamInviteDto>>;

public sealed record ExternalTeamShareDto(Guid Id, string Organisation, string OwnerName, string? TeamName, ChannelShareStatus Status, DateTimeOffset? ExpiresAt);

public sealed record ExternalTeamInviteDto(Guid ShareId, Guid HostId, string HostName, Guid TeamId, string TeamName, Guid ChannelId, string ChannelName,
    string? InvitedByName, DateTimeOffset ExpiresAt);

public sealed class InviteExternalTeamValidator : AbstractValidator<InviteExternalTeam>
{
    public InviteExternalTeamValidator() =>
        RuleFor(r => r.Address).NotEmpty().MaximumLength(320).EmailAddress().WithErrorCode("external_address_invalid");
}

public sealed class ExternalTeamShareList(BlueChatDbContext db, TimeProvider clock)
{
    public static readonly TimeSpan StepFor = TimeSpan.FromDays(14);

    public async Task<IReadOnlyList<ExternalTeamShareDto>> ListAsync(Guid channelId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var shares = await db.ChannelExternalShares.AsNoTracking()
            .Where(s => s.ChannelId == channelId && (s.Status == ChannelShareStatus.Active || s.ExpiresAt > now)).OrderBy(s => s.CreatedAt).ToListAsync(ct);
        var partners = shares.Select(s => s.PartnerTenantId).Distinct().ToList();
        var names = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(t => partners.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct);
        return shares.Select(s => new ExternalTeamShareDto(s.Id, names.GetValueOrDefault(s.PartnerTenantId, ""), s.OwnerName, s.PartnerTeamName, s.Status,
            s.Status == ChannelShareStatus.Active ? null : s.ExpiresAt)).ToList();
    }

    /// <summary>Brings every person of the share's team into the channel (or out of it), each by the same rule as when they come through the host.</summary>
    public async Task SyncTeamAsync(ChannelExternalShare share, CancellationToken ct)
    {
        if (share.PartnerTeamId is not { } team)
        {
            return;
        }

        var subjects = await (from member in db.TeamMembers.IgnoreQueryFilters()
                              join user in db.Users.IgnoreQueryFilters() on member.UserId equals user.Id
                              where member.TenantId == share.PartnerTenantId && member.TeamId == team && member.DeletedAt == null
                                  && user.ExternalTenantId == null && !user.IsGuest && user.DeletedAt == null && user.Status == UserStatus.Active
                              select user.BlueIdUserId).ToListAsync(ct);
        var now = clock.GetUtcNow();
        foreach (var subject in subjects)
        {
            await ExternalTeamShares.SyncAsync(db, share.TenantId, share.PartnerTenantId, subject, now, ct);
        }
    }
}

public sealed class InviteExternalTeamHandler(BlueChatDbContext db, ICurrentUser currentUser, PrivateChannelAccess channels, ExternalAccess access,
    ExternalTeamShareList list, TimeProvider clock, ExternalChannelPolicies channelPolicies) : IRequestHandler<InviteExternalTeam, IReadOnlyList<ExternalTeamShareDto>>
{
    public async Task<IReadOnlyList<ExternalTeamShareDto>> Handle(InviteExternalTeam request, CancellationToken ct)
    {
        var (team, channel, _) = await channels.RequireAsync(request.TeamId, request.ChannelId, owner: true, ct);
        TeamAccess.RequireActive(team);
        if (channel.Type != ChannelType.Shared)
        {
            throw AppException.BadRequest("external_channel_not_shared");
        }

        await TeamLabelRules.RequireMayShareAsync(db, team, target: null, external: true, ct);
        var me = await db.Users.AsNoTracking().SingleAsync(u => u.Id == currentUser.UserId, ct);
        if (me.IsGuest || me.ExternalTenantId is not null)
        {
            throw AppException.Forbidden("external_access_blocked");
        }

        var mine = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == currentUser.TenantId, ct);
        var person = await access.FindAsync(mine.BlueIdTenantId, request.Address.Trim(), ct);
        if (!person.Access.DirectOutbound)
        {
            throw AppException.Forbidden("external_access_blocked");
        }

        var theirs = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.BlueIdTenantId == person.TenantId && t.DeletedAt == null && t.Status == TenantStatus.Active, ct)
            ?? throw AppException.NotFound("external_org_not_served");
        var them = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(u => u.TenantId == theirs.Id && u.BlueIdUserId == person.Subject && u.DeletedAt == null
                && u.Status == UserStatus.Active && u.ExternalTenantId == null && !u.IsGuest, ct)
            ?? throw AppException.NotFound("external_user_not_found");
        await channelPolicies.RequireAsync(currentUser.UserId, theirs.Id, them.Id, ct);

        // The owner answers through the host as themselves, so they need their stand-in here.
        await ExternalPeople.StandInAsync(db, person.Subject, theirs.Id, them.DisplayName, them.Email, ct);
        var now = clock.GetUtcNow();
        var existing = await db.ChannelExternalShares
            .FirstOrDefaultAsync(s => s.ChannelId == channel.Id && s.PartnerTenantId == theirs.Id && s.OwnerSubject == person.Subject, ct);
        if (existing is not null && (existing.Status == ChannelShareStatus.Active || existing.ExpiresAt > now))
        {
            throw AppException.Conflict("external_team_already_invited");
        }

        await ChannelSharing.RequireRoomAsync(db, channel.Id, now, ct);
        if (existing is not null)
        {
            existing.DeletedAt = now;
        }

        db.ChannelExternalShares.Add(new ChannelExternalShare
        {
            ChannelId = channel.Id, TeamId = team.Id, PartnerTenantId = theirs.Id, OwnerSubject = person.Subject, OwnerName = them.DisplayName,
            Status = ChannelShareStatus.Invited, ExpiresAt = now + ExternalTeamShareList.StepFor, InvitedBy = currentUser.UserId,
        });
        await db.SaveChangesAsync(ct);
        return await list.ListAsync(channel.Id, ct);
    }
}

public sealed class GetExternalTeamSharesHandler(PrivateChannelAccess channels, ExternalTeamShareList list)
    : IRequestHandler<GetExternalTeamShares, IReadOnlyList<ExternalTeamShareDto>>
{
    public async Task<IReadOnlyList<ExternalTeamShareDto>> Handle(GetExternalTeamShares request, CancellationToken ct)
    {
        var (_, channel, _) = await channels.RequireAsync(request.TeamId, request.ChannelId, owner: true, ct);
        return await list.ListAsync(channel.Id, ct);
    }
}

public sealed class ApproveExternalTeamHandler(BlueChatDbContext db, PrivateChannelAccess channels, TeamAccess teams, ExternalTeamShareList list, TimeProvider clock)
    : IRequestHandler<ApproveExternalTeam, IReadOnlyList<ExternalTeamShareDto>>
{
    public async Task<IReadOnlyList<ExternalTeamShareDto>> Handle(ApproveExternalTeam request, CancellationToken ct)
    {
        var (team, channel, _) = await channels.RequireAsync(request.TeamId, request.ChannelId, owner: true, ct);
        TeamAccess.RequireActive(team);
        var now = clock.GetUtcNow();
        var share = await db.ChannelExternalShares.FirstOrDefaultAsync(s => s.Id == request.ShareId && s.ChannelId == channel.Id
                && s.Status == ChannelShareStatus.Accepted && s.ExpiresAt > now, ct)
            ?? throw AppException.NotFound("channel_invite_not_found");
        // Read across: the partner organisation's team, for a label that asks for private teams (T-918).
        await TeamLabelRules.RequireMayShareAsync(db, team, await db.Teams.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.TenantId == share.PartnerTenantId && t.Id == share.PartnerTeamId, ct), external: true, ct);
        share.Status = ChannelShareStatus.Active;
        share.ExpiresAt = null;
        await db.SaveChangesAsync(ct);
        await list.SyncTeamAsync(share, ct);
        await teams.PublishAsync(team.Id, null, ct);
        return await list.ListAsync(channel.Id, ct);
    }
}

public sealed class RemoveExternalTeamHandler(BlueChatDbContext db, PrivateChannelAccess channels, TeamAccess teams, ExternalTeamShareList list, TimeProvider clock)
    : IRequestHandler<RemoveExternalTeam, IReadOnlyList<ExternalTeamShareDto>>
{
    public async Task<IReadOnlyList<ExternalTeamShareDto>> Handle(RemoveExternalTeam request, CancellationToken ct)
    {
        var (team, channel, _) = await channels.RequireAsync(request.TeamId, request.ChannelId, owner: true, ct);
        var share = await db.ChannelExternalShares.FirstOrDefaultAsync(s => s.Id == request.ShareId && s.ChannelId == channel.Id, ct)
            ?? throw AppException.NotFound("channel_invite_not_found");
        var now = clock.GetUtcNow();
        share.DeletedAt = now;
        await db.ChannelMembers.Where(m => m.ExternalShareId == share.Id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(m => m.DeletedAt, now), ct);
        await db.SaveChangesAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
        return await list.ListAsync(channel.Id, ct);
    }
}

public sealed class AnswerExternalTeamInviteHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<AnswerExternalTeamInvite>
{
    public async Task Handle(AnswerExternalTeamInvite request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var me = await db.Users.AsNoTracking().SingleAsync(u => u.Id == currentUser.UserId, ct);
        var share = await db.ChannelExternalShares.FirstOrDefaultAsync(s => s.Id == request.ShareId && s.ChannelId == request.ChannelId
                && s.TeamId == request.TeamId && s.Status == ChannelShareStatus.Invited && s.ExpiresAt > now
                && s.PartnerTenantId == me.ExternalTenantId && s.OwnerSubject == me.BlueIdUserId, ct)
            ?? throw AppException.NotFound("channel_invite_not_found");
        if (!request.Accept)
        {
            share.DeletedAt = now;
            await db.SaveChangesAsync(ct);
            return;
        }

        // Read across: the team must be one the caller owns at home, now.
        var teamName = await (from member in db.TeamMembers.IgnoreQueryFilters()
                              join user in db.Users.IgnoreQueryFilters() on member.UserId equals user.Id
                              join team in db.Teams.IgnoreQueryFilters() on member.TeamId equals team.Id
                              where member.TenantId == share.PartnerTenantId && member.TeamId == request.PartnerTeamId && member.DeletedAt == null
                                  && member.Role == TeamMemberRole.Owner && user.BlueIdUserId == share.OwnerSubject && user.ExternalTenantId == null
                                  && team.DeletedAt == null && team.ArchivedAt == null
                              select team.Name).FirstOrDefaultAsync(ct)
            ?? throw AppException.Forbidden("team_owner_required");
        share.PartnerTeamId = request.PartnerTeamId;
        share.PartnerTeamName = teamName;
        share.Status = ChannelShareStatus.Accepted;
        share.ExpiresAt = now + ExternalTeamShareList.StepFor;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Read across organisations (never written): invites for the caller, as a team owner, while direct connect allows it.</summary>
public sealed class GetExternalTeamInvitesHandler(BlueChatDbContext db, ICurrentUser currentUser, ExternalAccess access, TimeProvider clock)
    : IRequestHandler<GetExternalTeamInvites, IReadOnlyList<ExternalTeamInviteDto>>
{
    public async Task<IReadOnlyList<ExternalTeamInviteDto>> Handle(GetExternalTeamInvites request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var rows = await (from share in db.ChannelExternalShares.IgnoreQueryFilters()
                          join channel in db.Channels.IgnoreQueryFilters() on share.ChannelId equals channel.Id
                          join team in db.Teams.IgnoreQueryFilters() on share.TeamId equals team.Id
                          join host in db.Tenants.IgnoreQueryFilters() on share.TenantId equals host.Id
                          where share.PartnerTenantId == currentUser.TenantId && share.OwnerSubject == currentUser.BlueIdUserId && share.DeletedAt == null
                              && share.Status == ChannelShareStatus.Invited && share.ExpiresAt > now && channel.DeletedAt == null && team.DeletedAt == null
                              && host.DeletedAt == null && host.Status == TenantStatus.Active
                          orderby share.CreatedAt
                          select new { share, HostName = host.Name, HostTid = host.BlueIdTenantId, TeamName = team.Name, ChannelName = channel.Name }).AsNoTracking().ToListAsync(ct);
        var mine = await db.Tenants.AsNoTracking().Where(t => t.Id == currentUser.TenantId).Select(t => t.BlueIdTenantId).SingleAsync(ct);
        var inviters = rows.Select(r => r.share.InvitedBy).ToList();
        var names = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => inviters.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var result = new List<ExternalTeamInviteDto>();
        foreach (var row in rows)
        {
            if ((await access.BetweenAsync(mine, row.HostTid, ct))?.DirectOutbound == true)
            {
                result.Add(new ExternalTeamInviteDto(row.share.Id, row.share.TenantId, row.HostName, row.share.TeamId, row.TeamName, row.share.ChannelId,
                    row.ChannelName, row.share.InvitedBy is { } by ? names.GetValueOrDefault(by) : null, row.share.ExpiresAt!.Value));
            }
        }

        return result;
    }
}

/// <summary>Before listing the caller's channels of other organisations: their memberships through teams follow the teams they are in now,
/// in a unit of work of each host (the only way to write there).</summary>
public sealed class ExternalTeamMemberships(BlueChatDbContext db, ICurrentUser currentUser, IServiceScopeFactory scopes, TimeProvider clock)
{
    public async Task SyncAsync(CancellationToken ct)
    {
        var hosts = await db.ChannelExternalShares.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.PartnerTenantId == currentUser.TenantId && s.DeletedAt == null && s.Status == ChannelShareStatus.Active)
            .Select(s => s.TenantId).Distinct().ToListAsync(ct);
        foreach (var host in hosts)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(host, null);
            await ExternalTeamShares.SyncAsync(scope.ServiceProvider.GetRequiredService<BlueChatDbContext>(), host, currentUser.TenantId,
                currentUser.BlueIdUserId, clock.GetUtcNow(), ct);
        }
    }
}
