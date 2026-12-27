using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using BlueChat.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.Application.Features.Teams;

/// <summary>
/// Org-wide teams (T-053, docs/00 D84; Learn "Create an org-wide team", updated 2026-10-07): made only by an admin, at most
/// <see cref="MaxPerTenant"/> per organisation and only while it has at most <see cref="MaxPeople"/> people. Every active member
/// account of the organisation is a member, kept in step with the BlueID directory copy (D83): people who join are added, people
/// locked or deleted are removed. Guests and resource accounts are never added. Someone an owner removed (or who was removed while
/// locked) is not added back by the sync — an owner adds them again by hand, as in Teams. Members cannot leave. People the sync
/// adds or removes after the team was made are named in a notice in the first channel ("When Teams automatically adds or removes
/// someone, a notification is sent to the first created channel of the team").
/// </summary>
public sealed class OrgWideTeams(BlueChatDbContext db, ITenantContext tenant, IUserEventPublisher events, IServiceScopeFactory scopes, TimeProvider clock)
    : IDirectoryListener
{
    public const int MaxPerTenant = 5;
    public const int MaxPeople = 10_000;

    /// <summary>Who an org-wide team holds: active, not a guest.</summary>
    public static IQueryable<UserCache> People(BlueChatDbContext db) => db.Users.Where(user => user.Status == UserStatus.Active && !user.IsGuest && user.ExternalTenantId == null && user.BotId == null && user.ApplicationClientId == null);

    public async Task PeopleChangedAsync(Guid tenantId, CancellationToken ct)
    {
        tenant.Set(tenantId, null);
        var teams = await db.Teams.AsNoTracking().Where(team => team.Visibility == TeamVisibility.OrgWide && team.ArchivedAt == null)
            .Select(team => team.Id).ToListAsync(ct);
        foreach (var teamId in teams)
        {
            await SyncAsync(tenantId, teamId, ct, announce: true);
        }
    }

    /// <summary>Brings one org-wide team in step with the organisation's people; the caller's transaction (if any) holds the team lock.</summary>
    /// <paramref name="announce"/> posts the notices; making the team adds everyone without one.</summary>
    public async Task SyncAsync(Guid tenantId, Guid teamId, CancellationToken ct, bool announce = false)
    {
        var own = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await using (own)
        {
            await UserLock.AcquireAsync(db, tenantId, teamId, "team", ct);
            var people = (await People(db).Select(user => user.Id).ToListAsync(ct)).ToHashSet();
            var rows = await db.TeamMembers.IgnoreQueryFilters().Where(member => member.TenantId == tenantId && member.TeamId == teamId).ToListAsync(ct);
            var ever = rows.Select(member => member.UserId).ToHashSet();
            var now = clock.GetUtcNow();
            var added = people.Where(id => !ever.Contains(id)).ToList();
            // Someone already in 1,000 teams is not added (T-332).
            var full = await TeamLimits.AtTeamLimitAsync(db, added, ct);
            added = added.Where(id => !full.Contains(id)).ToList();
            foreach (var userId in added)
            {
                db.TeamMembers.Add(new TeamMember { TeamId = teamId, UserId = userId, Role = TeamMemberRole.Member });
            }

            var removed = rows.Where(member => member.DeletedAt == null && member.Role == TeamMemberRole.Member && !people.Contains(member.UserId)).ToList();
            foreach (var member in removed)
            {
                member.DeletedAt = now;
                await PrivateChannels.LeaveAllAsync(db, teamId, member.UserId, now, ct, handOver: true);
                await TeamTags.UntagAsync(db, teamId, member.UserId, now, ct);
            }

            await db.SaveChangesAsync(ct);
            if (own is not null)
            {
                await own.CommitAsync(ct);
            }

            var told = added.Concat(removed.Select(member => member.UserId)).ToList();
            if (told.Count > 0)
            {
                var payload = JsonSerializer.SerializeToElement(new { teamId });
                await events.PublishManyAsync(told.Select(userId => new UserEvent(Guid.CreateVersion7(), tenantId, userId, "team.changed", payload, now)).ToList(), ct);
            }

            if (announce)
            {
                await AnnounceAsync(tenantId, teamId, SystemEventTypes.MembersAutoAdded, added, ct);
                await AnnounceAsync(tenantId, teamId, SystemEventTypes.MembersAutoRemoved, removed.Select(member => member.UserId).ToList(), ct);
            }
        }
    }

    /// <summary>A notice post in the team's first channel naming who the sync added or removed. It is written as the team's longest
    /// standing owner (a message has a sender), in a scope of its own, so the caller's identity and unit of work stay untouched.</summary>
    private async Task AnnounceAsync(Guid tenantId, Guid teamId, string type, IReadOnlyList<Guid> people, CancellationToken ct)
    {
        if (people.Count == 0)
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var scoped = services.GetRequiredService<BlueChatDbContext>();
        services.GetRequiredService<ITenantContext>().Set(tenantId, null);
        var channel = await scoped.Channels.AsNoTracking().Where(item => item.TeamId == teamId && item.IsGeneral).Select(item => (Guid?)item.Id).FirstOrDefaultAsync(ct);
        var owner = await (
            from member in scoped.TeamMembers.AsNoTracking()
            join user in scoped.Users.AsNoTracking() on member.UserId equals user.Id
            where member.TeamId == teamId && member.Role == TeamMemberRole.Owner && user.Status == UserStatus.Active
            orderby member.CreatedAt
            select (Guid?)member.UserId).FirstOrDefaultAsync(ct);
        if (channel is not { } channelId || owner is not { } ownerId
            || await services.GetRequiredService<JobIdentity>().ActAsAsync(tenantId, ownerId, ct) != ResolveFailure.None)
        {
            return;
        }

        var post = new Conversation { Type = ConversationType.ChannelThread, TeamId = teamId, ChannelId = channelId };
        scoped.Conversations.Add(post);
        scoped.ConversationMembers.Add(new ConversationMember { ConversationId = post.Id, UserId = ownerId, Role = ConversationMemberRole.Owner, JoinedAt = clock.GetUtcNow() });
        await scoped.SaveChangesAsync(ct);
        await services.GetRequiredService<IMessageStore>().StoreSystemAsync(post.Id, new SystemEvent(type, ownerId, people), _ => Task.CompletedTask, ct);
        await services.GetRequiredService<ChannelPostAccess>().PublishAsync(teamId, channelId, post.Id, ct);
    }
}
