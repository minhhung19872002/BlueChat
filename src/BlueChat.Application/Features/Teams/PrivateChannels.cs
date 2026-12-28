using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>The people of private channels (T-071), following Microsoft Learn
/// (learn.microsoft.com/en-us/microsoftteams/private-channels, updated 2026-10-07, read 2026-11-29): only the channel's owners
/// add, remove and change people; members leave; "If a team member leaves or is removed from a team, that user is removed
/// from all private channels in the team"; a private channel always keeps an owner; "Team owners who aren't a member of a
/// private channel can see the channel under Manage team but not in the channels and teams list".</summary>
public static class PrivateChannels
{
    /// <summary>Microsoft Learn limits: 5 000 members per private channel (docs/doi-chieu-teams.md, Z6).</summary>
    public const int MaxMembers = ChannelAutoMembers.MaxMembers;

    public static async Task<Dictionary<Guid, ChannelMemberRole>> MyRolesAsync(BlueChatDbContext db, Guid userId, IReadOnlyCollection<Guid> teamIds, CancellationToken ct) =>
        await db.ChannelMembers.AsNoTracking().Where(item => item.UserId == userId && teamIds.Contains(item.TeamId))
            .ToDictionaryAsync(item => item.ChannelId, item => item.Role, ct);

    public static async Task<ChannelMemberRole?> RoleAsync(BlueChatDbContext db, Guid channelId, Guid userId, CancellationToken ct) =>
        await db.ChannelMembers.AsNoTracking().Where(item => item.ChannelId == channelId && item.UserId == userId)
            .Select(item => (ChannelMemberRole?)item.Role).FirstOrDefaultAsync(ct);

    /// <summary>Takes the person out of every private channel of the team; refused while they are the last owner of one of
    /// them ("can't be removed … if they're the last owner of one or more private channels"). Whoever leaves because the directory or a rule says
    /// so is not kept for that (<paramref name="handOver"/>): "a member of the private channel is automatically promoted to be the private channel
    /// owner" (learn.microsoft.com/en-us/microsoftteams/private-channels, updated 2026-10-07, read 2026-12-27; BUG-365). The caller saves.</summary>
    public static async Task LeaveAllAsync(BlueChatDbContext db, Guid teamId, Guid userId, DateTimeOffset now, CancellationToken ct, bool handOver = false)
    {
        // People of shared channels keep them when they leave the parent team: they need not be in it (T-072). Private
        // channels go, deleted ones too: a restored channel must not bring back someone who left the team meanwhile.
        var shared = await db.Channels.IgnoreQueryFilters().Where(channel => channel.TenantId == db.CurrentTenantId && channel.TeamId == teamId
            && channel.Type == ChannelType.Shared).Select(channel => channel.Id).ToListAsync(ct);
        var rows = await db.ChannelMembers.Where(item => item.TeamId == teamId && item.UserId == userId && !shared.Contains(item.ChannelId)).ToListAsync(ct);
        foreach (var row in rows.Where(item => item.Role == ChannelMemberRole.Owner))
        {
            if (handOver)
            {
                await HandOverAsync(db, row, ct);
                continue;
            }

            var live = await db.Channels.AnyAsync(channel => channel.Id == row.ChannelId, ct);
            if (live && !await db.ChannelMembers.AnyAsync(item => item.ChannelId == row.ChannelId && item.UserId != userId && item.Role == ChannelMemberRole.Owner, ct))
            {
                throw AppException.BadRequest("channel_last_owner");
            }
        }

        foreach (var row in rows)
        {
            row.DeletedAt = now;
        }
    }

    /// <summary>The one longest in the channel owns it when its last owner leaves; a guest cannot, and with nobody else it has no owner.</summary>
    private static async Task HandOverAsync(BlueChatDbContext db, ChannelMember leaving, CancellationToken ct)
    {
        // As they are now, not as saved: others may be leaving in the same change.
        var others = (await db.ChannelMembers.Where(item => item.ChannelId == leaving.ChannelId && item.UserId != leaving.UserId).ToListAsync(ct))
            .Where(item => item.DeletedAt is null).ToList();
        if (others.Any(item => item.Role == ChannelMemberRole.Owner))
        {
            return;
        }

        var ids = others.Select(item => item.UserId).ToList();
        var able = await db.Users.Where(user => ids.Contains(user.Id) && user.Status == UserStatus.Active && !user.IsGuest && user.ExternalTenantId == null)
            .Select(user => user.Id).ToListAsync(ct);
        if (others.Where(item => able.Contains(item.UserId)).OrderBy(item => item.CreatedAt).ThenBy(item => item.Id).FirstOrDefault() is { } next)
        {
            next.Role = ChannelMemberRole.Owner;
        }
    }

    /// <summary>Gives someone let into the team again what they had there until <paramref name="leftAt"/>: private channels and tags still there. The
    /// caller saves.</summary>
    public static async Task ReturnAsync(BlueChatDbContext db, Guid teamId, Guid userId, DateTimeOffset leftAt, CancellationToken ct)
    {
        var live = await db.Channels.Where(channel => channel.TeamId == teamId && channel.Type == ChannelType.Private).Select(channel => channel.Id).ToListAsync(ct);
        foreach (var row in await db.ChannelMembers.IgnoreQueryFilters().Where(item => item.TenantId == db.CurrentTenantId && item.TeamId == teamId
                     && item.UserId == userId && item.DeletedAt == leftAt && live.Contains(item.ChannelId)).ToListAsync(ct))
        {
            row.DeletedAt = null;
        }

        var tags = await db.TeamTags.Where(tag => tag.TeamId == teamId).Select(tag => tag.Id).ToListAsync(ct);
        foreach (var row in await db.TeamTagMembers.IgnoreQueryFilters().Where(item => item.TenantId == db.CurrentTenantId && item.TeamId == teamId
                     && item.UserId == userId && item.DeletedAt == leftAt && tags.Contains(item.TagId)).ToListAsync(ct))
        {
            row.DeletedAt = null;
        }
    }
}

/// <param name="External">A person of another organisation (cross-tenant shared channel, docs/00 D92).</param>
public sealed record PrivateChannelMemberDto(Guid UserId, string DisplayName, string? Email, ChannelMemberRole Role, bool External = false);

/// <summary>A private channel as team owners see it under Manage team, whether or not they are in it.</summary>
public sealed record PrivateChannelSummaryDto(Guid Id, string Name, int MemberCount, ChannelMemberRole? MyRole);

public sealed record GetChannelMembers(Guid TeamId, Guid ChannelId) : IRequest<IReadOnlyList<PrivateChannelMemberDto>>;

public sealed record AddChannelMembers(Guid TeamId, Guid ChannelId, IReadOnlyList<Guid> UserIds) : IRequest<IReadOnlyList<PrivateChannelMemberDto>>;

public sealed record SetChannelMemberRole(Guid TeamId, Guid ChannelId, Guid UserId, ChannelMemberRole Role) : IRequest<IReadOnlyList<PrivateChannelMemberDto>>;

/// <summary>Removes someone (a channel owner's action) or, for the caller themself, leaves the channel.</summary>
public sealed record RemoveChannelMember(Guid TeamId, Guid ChannelId, Guid UserId) : IRequest;

public sealed record GetPrivateChannels(Guid TeamId) : IRequest<IReadOnlyList<PrivateChannelSummaryDto>>;

public sealed class GetChannelMembersValidator : AbstractValidator<GetChannelMembers>
{
    public GetChannelMembersValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
    }
}

public sealed class AddChannelMembersValidator : AbstractValidator<AddChannelMembers>
{
    public AddChannelMembersValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        TeamValidation.UserIds(this, request => request.UserIds, required: true);
    }
}

public sealed class SetChannelMemberRoleValidator : AbstractValidator<SetChannelMemberRole>
{
    public SetChannelMemberRoleValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.UserId).NotEmpty();
        RuleFor(request => request.Role).IsInEnum().WithErrorCode("team_role_invalid");
    }
}

public sealed class RemoveChannelMemberValidator : AbstractValidator<RemoveChannelMember>
{
    public RemoveChannelMemberValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.UserId).NotEmpty();
    }
}

public sealed class GetPrivateChannelsValidator : AbstractValidator<GetPrivateChannels>
{
    public GetPrivateChannelsValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

/// <summary>Loads a private channel the caller is in; anything else reads as missing.</summary>
public sealed class PrivateChannelAccess(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess teams)
{
    /// <summary>A private or shared channel the caller is in. People of a shared channel need not be in the parent team.</summary>
    public async Task<(Team Team, Channel Channel, ChannelMemberRole Role)> RequireAsync(Guid teamId, Guid channelId, bool owner, CancellationToken ct)
    {
        var channel = await db.Channels.AsNoTracking().FirstOrDefaultAsync(item => item.Id == channelId && item.TeamId == teamId && item.Type != ChannelType.Standard, ct);
        if (channel?.Type != ChannelType.Shared)
        {
            await teams.RequireMemberAsync(teamId, ct);
        }

        if (channel is null)
        {
            throw AppException.NotFound("channel_not_found");
        }

        var team = await db.Teams.AsNoTracking().FirstOrDefaultAsync(item => item.Id == teamId, ct) ?? throw AppException.NotFound("team_not_found");
        // An admin managing the organisation's teams (T-230) has the channel owner's say without being in it.
        var role = teams.ActingAsAdmin ? ChannelMemberRole.Owner
            : await PrivateChannels.RoleAsync(db, channel.Id, currentUser.UserId, ct) ?? throw AppException.NotFound("channel_not_found");
        if (owner && role != ChannelMemberRole.Owner)
        {
            throw AppException.Forbidden("channel_owner_required");
        }

        return (team, channel, role);
    }

    public async Task<IReadOnlyList<PrivateChannelMemberDto>> MembersAsync(Guid channelId, CancellationToken ct) =>
        await (from member in db.ChannelMembers.AsNoTracking()
               join user in db.Users.AsNoTracking() on member.UserId equals user.Id
               where member.ChannelId == channelId
               orderby member.Role, user.DisplayName, user.Id
               select new PrivateChannelMemberDto(user.Id, user.DisplayName, user.Email, member.Role, user.ExternalTenantId != null)).ToListAsync(ct);

    public Task LockAsync(Guid channelId, CancellationToken ct) => UserLock.AcquireAsync(db, currentUser.TenantId, channelId, "private-channel", ct);
}

public sealed class GetChannelMembersHandler(PrivateChannelAccess access) : IRequestHandler<GetChannelMembers, IReadOnlyList<PrivateChannelMemberDto>>
{
    public async Task<IReadOnlyList<PrivateChannelMemberDto>> Handle(GetChannelMembers request, CancellationToken ct)
    {
        var (_, channel, _) = await access.RequireAsync(request.TeamId, request.ChannelId, owner: false, ct);
        return await access.MembersAsync(channel.Id, ct);
    }
}

public sealed class AddChannelMembersHandler(BlueChatDbContext db, PrivateChannelAccess access, TeamAccess teams) : IRequestHandler<AddChannelMembers, IReadOnlyList<PrivateChannelMemberDto>>
{
    public async Task<IReadOnlyList<PrivateChannelMemberDto>> Handle(AddChannelMembers request, CancellationToken ct)
    {
        var (team, channel, _) = await access.RequireAsync(request.TeamId, request.ChannelId, owner: true, ct);
        TeamAccess.RequireActive(team);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(channel.Id, ct);
        // Private channels take members of the team; shared channels anyone active in the organisation (T-072).
        if (channel.Type == ChannelType.Private
            ? await db.TeamMembers.CountAsync(member => member.TeamId == team.Id && request.UserIds.Contains(member.UserId), ct) != request.UserIds.Count
            // People of other organisations come only by address, through direct connect (D92); bots never.
            : await db.Users.CountAsync(user => request.UserIds.Contains(user.Id) && user.Status == UserStatus.Active && user.ExternalTenantId == null
                && user.BotId == null && user.ApplicationClientId == null, ct) != request.UserIds.Count)
        {
            throw AppException.BadRequest(channel.Type == ChannelType.Private ? "channel_members_not_in_team" : "user_not_found");
        }

        var existing = await db.ChannelMembers.Where(item => item.ChannelId == channel.Id).Select(item => item.UserId).ToListAsync(ct);
        if (existing.Any(request.UserIds.Contains))
        {
            throw AppException.Conflict("already_channel_member");
        }

        if (existing.Count + request.UserIds.Count > PrivateChannels.MaxMembers)
        {
            throw AppException.BadRequest("channel_full");
        }

        foreach (var userId in request.UserIds)
        {
            db.ChannelMembers.Add(new ChannelMember { ChannelId = channel.Id, TeamId = team.Id, UserId = userId });
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
        return await access.MembersAsync(channel.Id, ct);
    }
}

public sealed class SetChannelMemberRoleHandler(BlueChatDbContext db, PrivateChannelAccess access, TeamAccess teams) : IRequestHandler<SetChannelMemberRole, IReadOnlyList<PrivateChannelMemberDto>>
{
    public async Task<IReadOnlyList<PrivateChannelMemberDto>> Handle(SetChannelMemberRole request, CancellationToken ct)
    {
        var (team, channel, _) = await access.RequireAsync(request.TeamId, request.ChannelId, owner: true, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(channel.Id, ct);
        var target = await db.ChannelMembers.FirstOrDefaultAsync(item => item.ChannelId == channel.Id && item.UserId == request.UserId, ct)
            ?? throw AppException.NotFound("channel_member_not_found");
        if (request.Role == ChannelMemberRole.Owner && await db.Users.AnyAsync(u => u.Id == target.UserId && u.ExternalTenantId != null, ct))
        {
            throw AppException.BadRequest("external_member_not_owner");
        }

        if (target.Role == ChannelMemberRole.Owner && request.Role != ChannelMemberRole.Owner
            && await db.ChannelMembers.CountAsync(item => item.ChannelId == channel.Id && item.Role == ChannelMemberRole.Owner, ct) == 1)
        {
            throw AppException.BadRequest("channel_last_owner");
        }

        target.Role = request.Role;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
        return await access.MembersAsync(channel.Id, ct);
    }
}

public sealed class RemoveChannelMemberHandler(BlueChatDbContext db, ICurrentUser currentUser, PrivateChannelAccess access, TeamAccess teams, TimeProvider clock)
    : IRequestHandler<RemoveChannelMember>
{
    public async Task Handle(RemoveChannelMember request, CancellationToken ct)
    {
        var leaving = request.UserId == currentUser.UserId;
        var (team, channel, _) = await access.RequireAsync(request.TeamId, request.ChannelId, owner: !leaving, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(channel.Id, ct);
        var target = await db.ChannelMembers.FirstOrDefaultAsync(item => item.ChannelId == channel.Id && item.UserId == request.UserId, ct)
            ?? throw AppException.NotFound("channel_member_not_found");
        if (target.Role == ChannelMemberRole.Owner
            && await db.ChannelMembers.CountAsync(item => item.ChannelId == channel.Id && item.Role == ChannelMemberRole.Owner, ct) == 1)
        {
            throw AppException.BadRequest("channel_last_owner");
        }

        target.DeletedAt = clock.GetUtcNow();
        // Their rows in the channel's posts close as well, as when leaving the team.
        await db.ConversationMembers.Where(member => member.UserId == request.UserId && member.LeftAt == null
                && db.Conversations.Any(conversation => conversation.Id == member.ConversationId && conversation.ChannelId == channel.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(member => member.LeftAt, target.DeletedAt), ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await teams.PublishAsync(team.Id, [request.UserId], ct);
    }
}

public sealed class GetPrivateChannelsHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess teams) : IRequestHandler<GetPrivateChannels, IReadOnlyList<PrivateChannelSummaryDto>>
{
    public async Task<IReadOnlyList<PrivateChannelSummaryDto>> Handle(GetPrivateChannels request, CancellationToken ct)
    {
        await teams.RequireOwnerAsync(request.TeamId, ct);
        // Private and shared channels (team owners see their names and may delete them).
        return await db.Channels.AsNoTracking().Where(channel => channel.TeamId == request.TeamId && channel.Type != ChannelType.Standard)
            .OrderBy(channel => channel.Name).ThenBy(channel => channel.Id)
            .Select(channel => new PrivateChannelSummaryDto(channel.Id, channel.Name, db.ChannelMembers.Count(item => item.ChannelId == channel.Id),
                db.ChannelMembers.Where(item => item.ChannelId == channel.Id && item.UserId == currentUser.UserId).Select(item => (ChannelMemberRole?)item.Role).FirstOrDefault()))
            .ToListAsync(ct);
    }
}

/// <summary>A team a shared channel is shared with, or invited to it.</summary>
public sealed record ChannelShareDto(Guid TeamId, string TeamName, int MemberCount, ChannelShareStatus Status = ChannelShareStatus.Active, DateTimeOffset? ExpiresAt = null);

public sealed record GetChannelShares(Guid TeamId, Guid ChannelId) : IRequest<IReadOnlyList<ChannelShareDto>>;

/// <summary>Shares a shared channel with another team. Microsoft: sharing with "a team you own" takes effect at once; any
/// other team of the organisation gets an invite its owners accept within 14 days, then a channel owner approves (docs/00 D20).</summary>
public sealed record ShareChannelWithTeam(Guid TeamId, Guid ChannelId, Guid TargetTeamId) : IRequest<IReadOnlyList<ChannelShareDto>>;

/// <summary>Stops sharing with a team; the channel's owners or the owners of that team may.</summary>
public sealed record UnshareChannel(Guid TeamId, Guid ChannelId, Guid TargetTeamId) : IRequest;

public sealed class GetChannelSharesValidator : AbstractValidator<GetChannelShares>
{
    public GetChannelSharesValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
    }
}

public sealed class ShareChannelWithTeamValidator : AbstractValidator<ShareChannelWithTeam>
{
    public ShareChannelWithTeamValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.TargetTeamId).NotEmpty().NotEqual(request => request.TeamId).WithErrorCode("channel_share_invalid");
    }
}

public sealed class UnshareChannelValidator : AbstractValidator<UnshareChannel>
{
    public UnshareChannelValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.TargetTeamId).NotEmpty();
    }
}

internal static class ChannelSharing
{
    public static readonly TimeSpan StepWindow = TimeSpan.FromDays(14);

    /// <summary>Teams a channel can be shared with, its own excluded, of this organisation and others together (Learn "Limits and
    /// specifications for Microsoft Teams", read 2026-12-13: "Teams a channel can be shared with | 50 | Excluding parent team"; T-332).</summary>
    public const int MaxTeams = 50;

    /// <summary>Refuses one more team when the channel is shared with, or has open invites to, <see cref="MaxTeams"/> already.</summary>
    public static async Task RequireRoomAsync(BlueChatDbContext db, Guid channelId, DateTimeOffset now, CancellationToken ct)
    {
        var teams = await db.ChannelShares.CountAsync(s => s.ChannelId == channelId && (s.Status == ChannelShareStatus.Active || s.ExpiresAt > now), ct)
            + await db.ChannelExternalShares.CountAsync(s => s.ChannelId == channelId && (s.Status == ChannelShareStatus.Active || s.ExpiresAt > now), ct);
        if (teams >= MaxTeams)
        {
            throw AppException.Conflict("channel_shares_full");
        }
    }

    /// <summary>Shares and the invites still open; an invite past its step's 14 days is gone.</summary>
    public static async Task<IReadOnlyList<ChannelShareDto>> ListAsync(BlueChatDbContext db, Guid channelId, DateTimeOffset now, CancellationToken ct) =>
        await (from share in db.ChannelShares.AsNoTracking()
               join team in db.Teams.AsNoTracking() on share.SharedWithTeamId equals team.Id
               where share.ChannelId == channelId && (share.Status == ChannelShareStatus.Active || share.ExpiresAt > now)
               orderby share.Status, team.Name, team.Id
               select new ChannelShareDto(team.Id, team.Name, db.TeamMembers.Count(member => member.TeamId == team.Id), share.Status, share.ExpiresAt))
            .ToListAsync(ct);
}

public sealed class GetChannelSharesHandler(BlueChatDbContext db, PrivateChannelAccess access, TimeProvider clock) : IRequestHandler<GetChannelShares, IReadOnlyList<ChannelShareDto>>
{
    public async Task<IReadOnlyList<ChannelShareDto>> Handle(GetChannelShares request, CancellationToken ct)
    {
        var (_, channel, _) = await access.RequireAsync(request.TeamId, request.ChannelId, owner: false, ct);
        return await ChannelSharing.ListAsync(db, channel.Id, clock.GetUtcNow(), ct);
    }
}

public sealed class ShareChannelWithTeamHandler(BlueChatDbContext db, ICurrentUser currentUser, PrivateChannelAccess access, TeamAccess teams, TimeProvider clock)
    : IRequestHandler<ShareChannelWithTeam, IReadOnlyList<ChannelShareDto>>
{
    public async Task<IReadOnlyList<ChannelShareDto>> Handle(ShareChannelWithTeam request, CancellationToken ct)
    {
        var (team, channel, _) = await access.RequireAsync(request.TeamId, request.ChannelId, owner: true, ct);
        if (channel.Type != ChannelType.Shared)
        {
            throw AppException.BadRequest("channel_share_invalid");
        }

        TeamAccess.RequireActive(team);
        var target = await db.Teams.AsNoTracking().FirstOrDefaultAsync(item => item.Id == request.TargetTeamId, ct)
            ?? throw AppException.NotFound("team_not_found");
        TeamAccess.RequireActive(target);
        await TeamLabelRules.RequireMayShareAsync(db, team, target, external: false, ct);
        var ownsTarget = await db.TeamMembers.AnyAsync(member => member.TeamId == target.Id && member.UserId == currentUser.UserId
            && member.Role == TeamMemberRole.Owner, ct);
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(channel.Id, ct);
        var share = await db.ChannelShares.FirstOrDefaultAsync(item => item.ChannelId == channel.Id && item.SharedWithTeamId == target.Id, ct);
        var expired = share is not null && share.Status != ChannelShareStatus.Active && share.ExpiresAt <= now;
        if (share is null || expired)
        {
            await ChannelSharing.RequireRoomAsync(db, channel.Id, now, ct);
            if (share is not null)
            {
                share.DeletedAt = now;
                await db.SaveChangesAsync(ct);
            }

            db.ChannelShares.Add(new ChannelShare
            {
                ChannelId = channel.Id, TeamId = team.Id, SharedWithTeamId = target.Id, InvitedBy = currentUser.UserId,
                Status = ownsTarget ? ChannelShareStatus.Active : ChannelShareStatus.Invited,
                ExpiresAt = ownsTarget ? null : now + ChannelSharing.StepWindow,
            });
            await db.SaveChangesAsync(ct);
        }
        else if (ownsTarget && share.Status != ChannelShareStatus.Active)
        {
            // The inviter owns that team too: nothing is left to accept or approve.
            share.Status = ChannelShareStatus.Active;
            share.ExpiresAt = null;
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        await teams.PublishAsync(target.Id, null, ct);
        await teams.PublishAsync(team.Id, null, ct);
        return await ChannelSharing.ListAsync(db, channel.Id, now, ct);
    }
}

public sealed class UnshareChannelHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess teams, TimeProvider clock) : IRequestHandler<UnshareChannel>
{
    public async Task Handle(UnshareChannel request, CancellationToken ct)
    {
        var share = await db.ChannelShares.FirstOrDefaultAsync(item => item.ChannelId == request.ChannelId && item.TeamId == request.TeamId
            && item.SharedWithTeamId == request.TargetTeamId, ct) ?? throw AppException.NotFound("channel_not_found");
        var channelOwner = await PrivateChannels.RoleAsync(db, request.ChannelId, currentUser.UserId, ct) == ChannelMemberRole.Owner;
        var targetOwner = await db.TeamMembers.AnyAsync(member => member.TeamId == request.TargetTeamId && member.UserId == currentUser.UserId
            && member.Role == TeamMemberRole.Owner, ct);
        if (!channelOwner && !targetOwner)
        {
            throw AppException.NotFound("channel_not_found");
        }

        share.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await teams.PublishAsync(request.TargetTeamId, null, ct);
        await teams.PublishAsync(request.TeamId, null, ct);
    }
}

/// <summary>An open invite for a team to join a shared channel of another team.</summary>
public sealed record ChannelInviteDto(Guid TeamId, string TeamName, Guid ChannelId, string ChannelName, string? InvitedByName, DateTimeOffset ExpiresAt);

/// <summary>Invites waiting for the owners of <c>TeamId</c>.</summary>
public sealed record GetChannelInvites(Guid TeamId) : IRequest<IReadOnlyList<ChannelInviteDto>>;

/// <summary>An owner of the invited team accepts or declines within 14 days.</summary>
public sealed record AnswerChannelInvite(Guid TeamId, Guid ChannelId, bool Accept) : IRequest;

/// <summary>A channel owner approves or rejects an accepted invite within 14 days.</summary>
public sealed record ApproveChannelShare(Guid TeamId, Guid ChannelId, Guid TargetTeamId, bool Approve) : IRequest<IReadOnlyList<ChannelShareDto>>;

/// <summary>Teams of the organisation that <c>OwnerId</c> owns, to invite to a shared channel (Microsoft: pick a team owner, then their team).</summary>
public sealed record GetChannelShareTargets(Guid TeamId, Guid ChannelId, Guid OwnerId) : IRequest<IReadOnlyList<ChannelShareTargetDto>>;

public sealed record ChannelShareTargetDto(Guid TeamId, string TeamName);

public sealed class GetChannelInvitesValidator : AbstractValidator<GetChannelInvites>
{
    public GetChannelInvitesValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

public sealed class AnswerChannelInviteValidator : AbstractValidator<AnswerChannelInvite>
{
    public AnswerChannelInviteValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
    }
}

public sealed class ApproveChannelShareValidator : AbstractValidator<ApproveChannelShare>
{
    public ApproveChannelShareValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.TargetTeamId).NotEmpty();
    }
}

public sealed class GetChannelShareTargetsValidator : AbstractValidator<GetChannelShareTargets>
{
    public GetChannelShareTargetsValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.OwnerId).NotEmpty();
    }
}

public sealed class GetChannelInvitesHandler(BlueChatDbContext db, TeamAccess teams, TimeProvider clock) : IRequestHandler<GetChannelInvites, IReadOnlyList<ChannelInviteDto>>
{
    public async Task<IReadOnlyList<ChannelInviteDto>> Handle(GetChannelInvites request, CancellationToken ct)
    {
        await teams.RequireOwnerAsync(request.TeamId, ct);
        var now = clock.GetUtcNow();
        return await (from share in db.ChannelShares.AsNoTracking()
                      join channel in db.Channels.AsNoTracking() on share.ChannelId equals channel.Id
                      join parent in db.Teams.AsNoTracking() on share.TeamId equals parent.Id
                      where share.SharedWithTeamId == request.TeamId && share.Status == ChannelShareStatus.Invited && share.ExpiresAt > now
                      orderby share.ExpiresAt, share.Id
                      select new ChannelInviteDto(parent.Id, parent.Name, channel.Id, channel.Name,
                          db.Users.Where(user => user.Id == share.InvitedBy).Select(user => user.DisplayName).FirstOrDefault(), share.ExpiresAt!.Value))
            .ToListAsync(ct);
    }
}

public sealed class AnswerChannelInviteHandler(BlueChatDbContext db, TeamAccess teams, TimeProvider clock) : IRequestHandler<AnswerChannelInvite>
{
    public async Task Handle(AnswerChannelInvite request, CancellationToken ct)
    {
        var (team, _) = await teams.RequireOwnerAsync(request.TeamId, ct);
        var now = clock.GetUtcNow();
        var share = await db.ChannelShares.FirstOrDefaultAsync(item => item.SharedWithTeamId == team.Id && item.ChannelId == request.ChannelId
            && item.Status == ChannelShareStatus.Invited && item.ExpiresAt > now, ct) ?? throw AppException.NotFound("channel_invite_not_found");
        if (request.Accept)
        {
            TeamAccess.RequireActive(team);
            share.Status = ChannelShareStatus.Accepted;
            share.ExpiresAt = now + ChannelSharing.StepWindow;
        }
        else
        {
            share.DeletedAt = now;
        }

        await db.SaveChangesAsync(ct);
        await teams.PublishAsync(share.TeamId, null, ct);
        await teams.PublishAsync(team.Id, null, ct);
    }
}

public sealed class ApproveChannelShareHandler(BlueChatDbContext db, PrivateChannelAccess access, TeamAccess teams, TimeProvider clock)
    : IRequestHandler<ApproveChannelShare, IReadOnlyList<ChannelShareDto>>
{
    public async Task<IReadOnlyList<ChannelShareDto>> Handle(ApproveChannelShare request, CancellationToken ct)
    {
        var (team, channel, _) = await access.RequireAsync(request.TeamId, request.ChannelId, owner: true, ct);
        var now = clock.GetUtcNow();
        var share = await db.ChannelShares.FirstOrDefaultAsync(item => item.ChannelId == channel.Id && item.SharedWithTeamId == request.TargetTeamId
            && item.Status == ChannelShareStatus.Accepted && item.ExpiresAt > now, ct) ?? throw AppException.NotFound("channel_invite_not_found");
        if (request.Approve)
        {
            TeamAccess.RequireActive(team);
            await TeamLabelRules.RequireMayShareAsync(db, team, await db.Teams.AsNoTracking().SingleAsync(item => item.Id == request.TargetTeamId, ct), external: false, ct);
            share.Status = ChannelShareStatus.Active;
            share.ExpiresAt = null;
        }
        else
        {
            share.DeletedAt = now;
        }

        await db.SaveChangesAsync(ct);
        await teams.PublishAsync(request.TargetTeamId, null, ct);
        await teams.PublishAsync(team.Id, null, ct);
        return await ChannelSharing.ListAsync(db, channel.Id, now, ct);
    }
}

public sealed class GetChannelShareTargetsHandler(BlueChatDbContext db, PrivateChannelAccess access)
    : IRequestHandler<GetChannelShareTargets, IReadOnlyList<ChannelShareTargetDto>>
{
    public async Task<IReadOnlyList<ChannelShareTargetDto>> Handle(GetChannelShareTargets request, CancellationToken ct)
    {
        var (team, channel, _) = await access.RequireAsync(request.TeamId, request.ChannelId, owner: true, ct);
        if (channel.Type != ChannelType.Shared)
        {
            throw AppException.BadRequest("channel_share_invalid");
        }

        return await (from member in db.TeamMembers.AsNoTracking()
                      join target in db.Teams.AsNoTracking() on member.TeamId equals target.Id
                      where member.UserId == request.OwnerId && member.Role == TeamMemberRole.Owner && target.Id != team.Id && target.ArchivedAt == null
                      orderby target.Name, target.Id
                      select new ChannelShareTargetDto(target.Id, target.Name)).ToListAsync(ct);
    }
}
