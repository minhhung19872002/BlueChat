using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using BlueChat.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>
/// Org-wide teams (T-053, docs/00 D84; Learn "Create an org-wide team", updated 2026-10-07): made only by an admin, at most
/// <see cref="MaxPerTenant"/> per organisation and only while it has at most <see cref="MaxPeople"/> people. Every active member
/// account of the organisation is a member, kept in step with the BlueID directory copy (D83): people who join are added, people
/// locked or deleted are removed. Guests and resource accounts are never added. Someone an owner removed (or who was removed while
/// locked) is not added back by the sync — an owner adds them again by hand, as in Teams. Members cannot leave.
/// </summary>
public sealed class OrgWideTeams(BlueChatDbContext db, ITenantContext tenant, IUserEventPublisher events, TimeProvider clock) : IDirectoryListener
{
    public const int MaxPerTenant = 5;
    public const int MaxPeople = 10_000;

    /// <summary>Who an org-wide team holds: active, not a guest.</summary>
    public static IQueryable<UserCache> People(BlueChatDbContext db) => db.Users.Where(user => user.Status == UserStatus.Active && !user.IsGuest && user.ExternalTenantId == null && user.BotId == null);

    public async Task PeopleChangedAsync(Guid tenantId, CancellationToken ct)
    {
        tenant.Set(tenantId, null);
        var teams = await db.Teams.AsNoTracking().Where(team => team.Visibility == TeamVisibility.OrgWide && team.ArchivedAt == null)
            .Select(team => team.Id).ToListAsync(ct);
        foreach (var teamId in teams)
        {
            await SyncAsync(tenantId, teamId, ct);
        }
    }

    /// <summary>Brings one org-wide team in step with the organisation's people; the caller's transaction (if any) holds the team lock.</summary>
    public async Task SyncAsync(Guid tenantId, Guid teamId, CancellationToken ct)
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
            foreach (var userId in added)
            {
                db.TeamMembers.Add(new TeamMember { TeamId = teamId, UserId = userId, Role = TeamMemberRole.Member });
            }

            var removed = rows.Where(member => member.DeletedAt == null && member.Role == TeamMemberRole.Member && !people.Contains(member.UserId)).ToList();
            foreach (var member in removed)
            {
                member.DeletedAt = now;
                await PrivateChannels.LeaveAllAsync(db, teamId, member.UserId, now, ct);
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
        }
    }
}
