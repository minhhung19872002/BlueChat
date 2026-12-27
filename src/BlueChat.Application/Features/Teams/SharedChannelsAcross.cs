using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>A channel owner adds a person of another organisation to a shared channel by their e-mail address (T-073, docs/00 D92).</summary>
public sealed record AddExternalChannelMember(Guid TeamId, Guid ChannelId, string Address) : IRequest<IReadOnlyList<PrivateChannelMemberDto>>;

/// <summary>Shared channels of other organisations the caller is in.</summary>
public sealed record GetExternalChannels : IRequest<IReadOnlyList<ExternalChannelDto>>;

/// <param name="HostId">The host organisation, which the client names in <c>X-BlueChat-Host</c> to work in the channel.</param>
/// <summary><c>MeId</c>: the person there (their stand-in in the host organisation), whose messages are theirs to edit or delete.
/// <c>Unread</c>: something from others since their last visit (T-954).</summary>
public sealed record ExternalChannelDto(Guid HostId, string HostName, Guid TeamId, string TeamName, Guid ChannelId, string ChannelName, Guid MeId,
    bool Unread = false);

public sealed class AddExternalChannelMemberValidator : AbstractValidator<AddExternalChannelMember>
{
    public AddExternalChannelMemberValidator() =>
        RuleFor(r => r.Address).NotEmpty().MaximumLength(320).EmailAddress().WithErrorCode("external_address_invalid");
}

/// <summary>The teams policies on inviting people of another organisation into a shared channel (T-813): the inviting owner's
/// "Invite external users to shared channels" and the invited person's own organisation's "Join external shared channels". Only new invites:
/// people and teams already in keep their access.</summary>
public sealed class ExternalChannelPolicies(BlueChat.Infrastructure.Policies.IPolicyResolver policies, Microsoft.Extensions.DependencyInjection.IServiceScopeFactory scopes)
{
    public async Task RequireAsync(Guid ownerId, Guid theirTenantId, Guid theirUserId, CancellationToken ct)
    {
        if (!(await policies.TeamsAsync(ownerId, ct)).AllowChannelSharingToExternalUser)
        {
            throw AppException.Forbidden("policy_denied");
        }

        // Their organisation's policy, read in its own scope as them (the host's resolver sees only the host organisation).
        await using var scope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateAsyncScope(scopes);
        var provider = scope.ServiceProvider;
        if (await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<JobIdentity>(provider)
                .ActAsAsync(theirTenantId, theirUserId, ct) != ResolveFailure.None)
        {
            throw AppException.NotFound("external_user_not_found");
        }

        if (!(await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
                .GetRequiredService<BlueChat.Infrastructure.Policies.IPolicyResolver>(provider).TeamsAsync(theirUserId, ct)).AllowUserToParticipateInExternalSharedChannel)
        {
            throw AppException.Forbidden("external_channel_join_off");
        }
    }
}

public sealed class AddExternalChannelMemberHandler(BlueChatDbContext db, ICurrentUser currentUser, PrivateChannelAccess channels, TeamAccess teams,
    ExternalAccess access, ExternalChannelPolicies channelPolicies) : IRequestHandler<AddExternalChannelMember, IReadOnlyList<PrivateChannelMemberDto>>
{
    public async Task<IReadOnlyList<PrivateChannelMemberDto>> Handle(AddExternalChannelMember request, CancellationToken ct)
    {
        var (team, channel, _) = await channels.RequireAsync(request.TeamId, request.ChannelId, owner: true, ct);
        TeamAccess.RequireActive(team);
        if (channel.Type != ChannelType.Shared)
        {
            throw AppException.BadRequest("external_channel_not_shared");
        }

        // Only the host organisation's own people invite (a guest or a stand-in acts for someone else's).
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

        var standIn = await ExternalPeople.StandInAsync(db, person.Subject, theirs.Id, them.DisplayName, them.Email, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await channels.LockAsync(channel.Id, ct);
        var existing = await db.ChannelMembers.Where(item => item.ChannelId == channel.Id).Select(item => item.UserId).ToListAsync(ct);
        if (existing.Contains(standIn))
        {
            throw AppException.Conflict("already_channel_member");
        }

        if (existing.Count + 1 > PrivateChannels.MaxMembers)
        {
            throw AppException.BadRequest("channel_full");
        }

        db.ChannelMembers.Add(new ChannelMember { ChannelId = channel.Id, TeamId = team.Id, UserId = standIn });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
        return await channels.MembersAsync(channel.Id, ct);
    }
}

/// <summary>
/// Read across organisations: the caller's stand-ins in other organisations and the shared channels they are members of, while both
/// organisations still allow direct connect. Memberships through the caller's teams are brought up to date first, each in its host's own unit
/// of work.
/// </summary>
public sealed class GetExternalChannelsHandler(BlueChatDbContext db, ICurrentUser currentUser, ExternalAccess access, ExternalTeamMemberships teamMemberships)
    : IRequestHandler<GetExternalChannels, IReadOnlyList<ExternalChannelDto>>
{
    public async Task<IReadOnlyList<ExternalChannelDto>> Handle(GetExternalChannels request, CancellationToken ct)
    {
        // Channels shared with the caller's teams (T-073): their memberships there follow the teams they are in now.
        await teamMemberships.SyncAsync(ct);
        var rows = await (from user in db.Users.IgnoreQueryFilters()
                          join member in db.ChannelMembers.IgnoreQueryFilters() on user.Id equals member.UserId
                          join channel in db.Channels.IgnoreQueryFilters() on member.ChannelId equals channel.Id
                          join team in db.Teams.IgnoreQueryFilters() on channel.TeamId equals team.Id
                          join host in db.Tenants.IgnoreQueryFilters() on team.TenantId equals host.Id
                          where user.ExternalTenantId == currentUser.TenantId && user.BlueIdUserId == currentUser.BlueIdUserId && user.DeletedAt == null
                              && user.Status == UserStatus.Active && member.DeletedAt == null && channel.DeletedAt == null && channel.Type == ChannelType.Shared
                              && team.DeletedAt == null && host.DeletedAt == null && host.Status == TenantStatus.Active
                          orderby host.Name, team.Name, channel.Name
                          select new { HostId = host.Id, HostName = host.Name, HostTid = host.BlueIdTenantId, TeamId = team.Id, TeamName = team.Name,
                              ChannelId = channel.Id, ChannelName = channel.Name, MeId = user.Id }).AsNoTracking().ToListAsync(ct);
        if (rows.Count == 0)
        {
            return [];
        }

        var mine = await db.Tenants.AsNoTracking().Where(t => t.Id == currentUser.TenantId).Select(t => t.BlueIdTenantId).SingleAsync(ct);
        var allowed = new Dictionary<string, bool>();
        foreach (var tid in rows.Select(r => r.HostTid).Distinct())
        {
            allowed[tid] = (await access.BetweenAsync(mine, tid, ct))?.DirectOutbound == true;
        }

        var open = rows.Where(r => allowed[r.HostTid]).ToList();
        var unread = new HashSet<Guid>();
        foreach (var there in open.GroupBy(r => r.MeId, r => r.ChannelId))
        {
            unread.UnionWith(await ChannelUnread.OfAsync(db, there.Key, there.ToList(), ct, elsewhere: true));
        }

        return open.Select(r => new ExternalChannelDto(r.HostId, r.HostName, r.TeamId, r.TeamName, r.ChannelId, r.ChannelName, r.MeId, unread.Contains(r.ChannelId))).ToList();
    }
}
