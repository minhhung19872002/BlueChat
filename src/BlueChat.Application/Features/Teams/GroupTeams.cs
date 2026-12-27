using System.Globalization;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using BlueChat.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>
/// The chat space of BlueID's collaboration groups (contract 1.84, 8.7 "Nhóm cộng tác"; P-CHAT-24, docs/00 D156): every such group has one team
/// here, made when the directory first shows the group. The group decides the team's name, privacy, people and owners, so those are changed
/// in the group and refused here (<c>team_managed_by_group</c>); channels, posts and the team's other settings are the team's own. A group that
/// is deleted takes its team out of sight with everything in it, and a group that is restored brings the same team back.
/// </summary>
public sealed class GroupTeams(BlueChatDbContext db, ITenantContext tenant, TeamAccess access, IUserEventPublisher events, AuditWriter audit, TimeProvider clock)
    : IDirectoryListener
{
    public const string GroupType = "COLLABORATION";

    private sealed record Linked(Guid Id, string GroupId, string Name, string? Description, TeamVisibility Visibility, DateTimeOffset? DeletedAt);

    public async Task PeopleChangedAsync(Guid tenantId, CancellationToken ct)
    {
        tenant.Set(tenantId, null);
        var groups = await db.DirectoryGroups.AsNoTracking().Where(g => g.Type == GroupType).ToListAsync(ct);
        var teams = await db.Teams.IgnoreQueryFilters().AsNoTracking().Where(t => t.TenantId == tenantId && t.BlueIdGroupId != null)
            .Select(t => new Linked(t.Id, t.BlueIdGroupId!, t.Name, t.Description, t.Visibility, t.DeletedAt)).ToListAsync(ct);
        if (groups.Count == 0 && teams.Count == 0)
        {
            return;
        }

        var live = groups.Select(g => g.BlueIdGroupId).ToHashSet(StringComparer.Ordinal);
        foreach (var team in teams.Where(t => t.DeletedAt is null && !live.Contains(t.GroupId)))
        {
            await CloseAsync(tenantId, team.Id, ct);
        }

        var ids = groups.Select(g => g.Id).ToList();
        var inGroups = (await db.DirectoryGroupMembers.AsNoTracking().Where(m => ids.Contains(m.GroupId)).Select(m => new { m.GroupId, m.UserId }).ToListAsync(ct))
            .ToLookup(m => m.GroupId, m => m.UserId);
        var asked = inGroups.SelectMany(g => g).Concat(groups.SelectMany(g => g.OwnerIds)).Distinct().ToList();
        // Someone locked cannot use the team; they are in it again once they can sign in.
        var people = await db.Users.AsNoTracking().Where(u => asked.Contains(u.Id) && u.Status == UserStatus.Active && u.ExternalTenantId == null && u.BotId == null
            && u.ApplicationClientId == null).Select(u => new { u.Id, u.IsGuest }).ToDictionaryAsync(u => u.Id, u => u.IsGuest, ct);
        var teamIds = teams.Select(t => t.Id).ToList();
        var inTeams = (await db.TeamMembers.AsNoTracking().Where(m => teamIds.Contains(m.TeamId)).Select(m => new { m.TeamId, m.UserId, m.Role }).ToListAsync(ct))
            .ToLookup(m => m.TeamId);
        // Someone kept out who is no longer in the group gets nothing back when they are in it again.
        var keptOut = await db.TeamMembers.IgnoreQueryFilters().Where(m => m.TenantId == tenantId && m.KeptOut).ToListAsync(ct);
        foreach (var row in keptOut)
        {
            if (groups.FirstOrDefault(g => g.BlueIdGroupId == teams.FirstOrDefault(t => t.Id == row.TeamId)?.GroupId) is { } group
                && !inGroups[group.Id].Contains(row.UserId) && !group.OwnerIds.Contains(row.UserId))
            {
                row.KeptOut = false;
            }
        }

        await db.SaveChangesAsync(ct);
        foreach (var group in groups)
        {
            // Owners are people of the team even when the group does not list them as members. Guests are in it only while the organisation lets
            // them see what is in its groups (D157).
            var wanted = group.OwnerIds.Concat(inGroups[group.Id]).Distinct().Where(id => people.TryGetValue(id, out var guest) && (!guest || group.GuestAccess)).Take(TeamLimits.MaxMembers)
                .ToDictionary(id => id, id => people[id] ? TeamMemberRole.Guest : group.OwnerIds.Contains(id) ? TeamMemberRole.Owner : TeamMemberRole.Member);
            var team = teams.FirstOrDefault(t => t.GroupId == group.BlueIdGroupId);
            // Most passes change nothing: that costs no lock.
            if (team is { DeletedAt: null } && team.Name == group.DisplayName && team.Visibility == PrivacyOf(group)
                && inTeams[team.Id].Count() == wanted.Count && inTeams[team.Id].All(m => wanted.TryGetValue(m.UserId, out var role) && role == m.Role))
            {
                continue;
            }

            await SyncAsync(tenantId, group, wanted, inGroups[group.Id].Concat(group.OwnerIds).ToHashSet(), ct);
        }
    }

    /// <summary>Whether the team's name, privacy and people are a collaboration group's.</summary>
    public static bool IsManaged(Team team) => team.BlueIdGroupId is not null;

    private static TeamVisibility PrivacyOf(DirectoryGroup group) => group.Visibility == "PUBLIC" ? TeamVisibility.Public : TeamVisibility.Private;

    private async Task SyncAsync(Guid tenantId, DirectoryGroup group, Dictionary<Guid, TeamMemberRole> wanted, HashSet<Guid> inGroup,
        CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One team per group is also a database rule; the lock keeps two nodes from running into it.
        await UserLock.AcquireAsync(db, tenantId, tenantId, "group-teams", ct);
        var now = clock.GetUtcNow();
        var team = await db.Teams.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.TenantId == tenantId && t.BlueIdGroupId == group.BlueIdGroupId, ct);
        string? action = null;
        if (team is null)
        {
            var language = await db.Tenants.Where(t => t.Id == tenantId).Select(t => t.DefaultLocale).FirstOrDefaultAsync(ct) ?? "en";
            team = new Team { Name = group.DisplayName, Visibility = PrivacyOf(group), BlueIdGroupId = group.BlueIdGroupId,
                Settings = (await TagManagementDto.OfAsync(db, tenantId, ct)).ForNewTeam().Serialize() };
            db.Teams.Add(team);
            db.Channels.Add(new Channel { TeamId = team.Id, IsGeneral = true, Name = JsonStringLocalizerFactory.Get("team.first_channel", CultureInfo.GetCultureInfo(language)) });
            action = "team.create";
        }
        else
        {
            await UserLock.AcquireAsync(db, tenantId, team.Id, "team", ct);
            if (team.DeletedAt is not null)
            {
                team.DeletedAt = null;
                action = "team.restore";
            }

            (team.Name, team.Visibility) = (group.DisplayName, PrivacyOf(group));
        }

        var rows = await db.TeamMembers.Where(m => m.TeamId == team.Id).ToListAsync(ct);
        var told = rows.Select(m => m.UserId).ToHashSet();
        foreach (var member in rows)
        {
            if (wanted.TryGetValue(member.UserId, out var role))
            {
                member.Role = role;
                continue;
            }

            member.DeletedAt = now;
            member.KeptOut = inGroup.Contains(member.UserId);
            await PrivateChannels.LeaveAllAsync(db, team.Id, member.UserId, now, ct, handOver: true);
            await TeamTags.UntagAsync(db, team.Id, member.UserId, now, ct);
            await access.CloseChannelPostsAsync(team.Id, member.UserId, now, ct);
        }

        var added = wanted.Keys.Where(id => !told.Contains(id)).ToList();
        // Someone already in 1,000 teams is not added (T-332).
        var full = await TeamLimits.AtTeamLimitAsync(db, added, ct);
        var before = await db.TeamMembers.IgnoreQueryFilters().Where(m => m.TenantId == tenantId && m.TeamId == team.Id && m.KeptOut && added.Contains(m.UserId)).ToListAsync(ct);
        foreach (var userId in added.Where(id => !full.Contains(id)))
        {
            foreach (var row in before.Where(m => m.UserId == userId))
            {
                row.KeptOut = false;
                await PrivateChannels.ReturnAsync(db, team.Id, userId, row.DeletedAt!.Value, ct);
            }

            db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = userId, Role = wanted[userId] });
            told.Add(userId);
        }

        // Someone in too many teams already stays out, and brings the pass here each time: nothing changed then, and nobody is told.
        var changed = db.ChangeTracker.HasChanges();
        await db.SaveChangesAsync(ct);
        if (action is not null)
        {
            await AuditAsync(action, tenantId, team, ct);
        }

        await transaction.CommitAsync(ct);
        if (changed)
        {
            await TellAsync(tenantId, team.Id, told, now, ct);
        }
    }

    private async Task CloseAsync(Guid tenantId, Guid teamId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, tenantId, teamId, "team", ct);
        if (await db.Teams.FirstOrDefaultAsync(t => t.Id == teamId, ct) is not { } team)
        {
            return;
        }

        var people = await db.TeamMembers.Where(m => m.TeamId == teamId).Select(m => m.UserId).ToListAsync(ct);
        var now = clock.GetUtcNow();
        team.DeletedAt = now;
        await db.SaveChangesAsync(ct);
        await AuditAsync("team.delete", tenantId, team, ct);
        await transaction.CommitAsync(ct);
        await TellAsync(tenantId, teamId, people, now, ct);
    }

    private Task AuditAsync(string action, Guid tenantId, Team team, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(action, AuditResult.Success, tenantId, Actor: "system", Entity: "team", EntityId: team.Id.ToString(),
            NewValueJson: JsonSerializer.Serialize(new { name = team.Name, group = team.BlueIdGroupId })), ct);

    private async Task TellAsync(Guid tenantId, Guid teamId, IEnumerable<Guid> people, DateTimeOffset now, CancellationToken ct)
    {
        var payload = JsonSerializer.SerializeToElement(new { teamId });
        await events.PublishManyAsync(people.Select(userId => new UserEvent(Guid.CreateVersion7(), tenantId, userId, "team.changed", payload, now)).ToList(), ct);
    }
}
