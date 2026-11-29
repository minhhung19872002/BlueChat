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
    public const int MaxMembers = 5_000;

    public static async Task<Dictionary<Guid, ChannelMemberRole>> MyRolesAsync(BlueChatDbContext db, Guid userId, IReadOnlyCollection<Guid> teamIds, CancellationToken ct) =>
        await db.ChannelMembers.AsNoTracking().Where(item => item.UserId == userId && teamIds.Contains(item.TeamId))
            .ToDictionaryAsync(item => item.ChannelId, item => item.Role, ct);

    public static async Task<ChannelMemberRole?> RoleAsync(BlueChatDbContext db, Guid channelId, Guid userId, CancellationToken ct) =>
        await db.ChannelMembers.AsNoTracking().Where(item => item.ChannelId == channelId && item.UserId == userId)
            .Select(item => (ChannelMemberRole?)item.Role).FirstOrDefaultAsync(ct);

    /// <summary>Takes the person out of every private channel of the team; refused while they are the last owner of one of
    /// them ("can't be removed … if they're the last owner of one or more private channels"). The caller saves.</summary>
    public static async Task LeaveAllAsync(BlueChatDbContext db, Guid teamId, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.ChannelMembers.Where(item => item.TeamId == teamId && item.UserId == userId).ToListAsync(ct);
        foreach (var row in rows.Where(item => item.Role == ChannelMemberRole.Owner))
        {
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
}

public sealed record PrivateChannelMemberDto(Guid UserId, string DisplayName, string? Email, ChannelMemberRole Role);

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
    public async Task<(Team Team, Channel Channel, ChannelMemberRole Role)> RequireAsync(Guid teamId, Guid channelId, bool owner, CancellationToken ct)
    {
        var (team, _) = await teams.RequireMemberAsync(teamId, ct);
        var channel = await db.Channels.AsNoTracking().FirstOrDefaultAsync(item => item.Id == channelId && item.TeamId == teamId && item.Type == ChannelType.Private, ct)
            ?? throw AppException.NotFound("channel_not_found");
        var role = await PrivateChannels.RoleAsync(db, channel.Id, currentUser.UserId, ct) ?? throw AppException.NotFound("channel_not_found");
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
               select new PrivateChannelMemberDto(user.Id, user.DisplayName, user.Email, member.Role)).ToListAsync(ct);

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
        if (await db.TeamMembers.CountAsync(member => member.TeamId == team.Id && request.UserIds.Contains(member.UserId), ct) != request.UserIds.Count)
        {
            throw AppException.BadRequest("channel_members_not_in_team");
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
        return await db.Channels.AsNoTracking().Where(channel => channel.TeamId == request.TeamId && channel.Type == ChannelType.Private)
            .OrderBy(channel => channel.Name).ThenBy(channel => channel.Id)
            .Select(channel => new PrivateChannelSummaryDto(channel.Id, channel.Name, db.ChannelMembers.Count(item => item.ChannelId == channel.Id),
                db.ChannelMembers.Where(item => item.ChannelId == channel.Id && item.UserId == currentUser.UserId).Select(item => (ChannelMemberRole?)item.Role).FirstOrDefault()))
            .ToListAsync(ct);
    }
}
