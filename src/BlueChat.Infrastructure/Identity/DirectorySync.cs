using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueID.AspNetCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace BlueChat.Infrastructure.Identity;

/// <summary>
/// Keeps <c>org.users_cache</c> a copy of each organisation's BlueID directory (contract 8.5, docs/00 D83): every person of the
/// tenant, not only those who signed in, so "New chat" finds anyone and org-wide teams know everyone. A delta round per tenant
/// (users/delta, client credentials with <c>tenant</c>); the token is kept in Valkey with the round it came from (lost: a full
/// sync, which is only slower). People appear as BlueID has them: name, sign-in address, department, job title, manager, guest,
/// locked (DISABLED) or deleted. Resource accounts (rooms, shared mailboxes) are not people of BlueChat and are left out.
/// </summary>
public sealed class DirectorySync(BlueChatDbContext db, IBlueIdTenants tenants, IConnectionMultiplexer valkey, DirectoryListeners listeners, TimeProvider clock,
    DirectoryGroupOwners owners, ILogger<DirectorySync> log)
{
    private static readonly TimeSpan LockFor = TimeSpan.FromMinutes(5);

    /// <summary>Syncs one organisation BlueChat already serves (its row exists: someone signed in once). False when another node
    /// is syncing it right now.</summary>
    public async Task<bool> SyncAsync(Tenant tenant, CancellationToken ct)
    {
        var store = valkey.GetDatabase();
        var lockKey = $"bc:directory:lock:{tenant.Id:N}";
        var owner = Guid.NewGuid().ToString("N");
        var againKey = $"bc:directory:again:{tenant.Id:N}";
        if (!await store.StringSetAsync(lockKey, owner, LockFor, When.NotExists))
        {
            // The node syncing it now runs one more round, so a change made during its round is not left for the next pass.
            await store.StringSetAsync(againKey, "1", LockFor);
            return false;
        }

        try
        {
            // "v2": the first round with photos (T-968) is a full one, so people whose photo was set long ago have it too.
            var tokenKey = $"bc:directory:users:v2:{tenant.Id:N}";
            // "v2": the first round that keeps the kind of each group (D156) is a full one.
            var groupsKey = $"bc:directory:groups:v2:{tenant.Id:N}";
            var directory = tenants.Directory(tenant.BlueIdTenantId);
            do
            {
                var token = await store.StringGetAsync(tokenKey);
                var round = await directory.DeltaAsync("users", token.IsNullOrEmpty ? null : token.ToString(), ct);
                // An organisation in use always has someone in its directory: "no one at all" is a directory that lost its data or is not
                // ready, never a reason to shut everyone out (BUG-157). Nothing is kept of the round, so the next one is a full one again.
                if (round.IsFullSync && round.Items.Count == 0
                    && await db.Users.IgnoreQueryFilters().AnyAsync(u => u.TenantId == tenant.Id && u.DeletedAt == null && u.Status == UserStatus.Active, ct))
                {
                    log.LogError("Directory of tenant {TenantId} came back empty; the people BlueChat knows are kept as they are", tenant.Id);
                    break;
                }

                await ApplyAsync(tenant.Id, round, ct);
                await store.StringSetAsync(tokenKey, round.DeltaToken, TimeSpan.FromDays(25));

                // Groups after people, so their members are known (policy assignment to groups, D86).
                var groupsToken = await store.StringGetAsync(groupsKey);
                var groups = await directory.DeltaAsync("groups", groupsToken.IsNullOrEmpty ? null : groupsToken.ToString(), ct);
                await ApplyGroupsAsync(tenant.Id, groups, ct);
                await store.StringSetAsync(groupsKey, groups.DeltaToken, TimeSpan.FromDays(25));
                await ReadOwnersAsync(tenant, ct);
                await ReadGuestAccessAsync(tenant, ct);
            }
            while (await store.KeyDeleteAsync(againKey));

            await listeners.PeopleChangedAsync(tenant.Id, ct);
            return true;
        }
        finally
        {
            if ((string?)await store.StringGetAsync(lockKey) == owner)
            {
                await store.KeyDeleteAsync(lockKey);
            }
        }
    }

    /// <summary>A BlueID <c>user.*</c> event for one organisation: sync it now. Failures are logged, the periodic pass repeats it.</summary>
    public async Task SyncTenantAsync(string blueIdTenantId, CancellationToken ct)
    {
        var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(t => t.BlueIdTenantId == blueIdTenantId && t.DeletedAt == null && t.Status == TenantStatus.Active, ct);
        if (tenant is null)
        {
            return;
        }

        try
        {
            if (await SyncAsync(tenant, ct))
            {
                return;
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            log.LogWarning(error, "Directory sync of tenant {TenantId} after an event failed", tenant.Id);
        }

        // No round ran here (another node is on it, or the directory could not be read): the event already changed the person
        // (locked, deleted…), so those that follow the organisation's people still hear of it.
        await listeners.PeopleChangedAsync(tenant.Id, ct);
    }

    private async Task ApplyAsync(Guid tenantId, DeltaRound round, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var known = await db.Users.IgnoreQueryFilters().Where(u => u.TenantId == tenantId && u.DeletedAt == null).ToDictionaryAsync(u => u.BlueIdUserId, ct);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var managers = new Dictionary<string, string?>(StringComparer.Ordinal);
        var (added, changed, removed) = (0, 0, 0);
        foreach (var item in round.Items)
        {
            if (Text(item, "id") is not { } sub)
            {
                continue;
            }

            seen.Add(sub);
            var gone = item.TryGetProperty("@removed", out _) || Text(item, "status") == "DELETED";
            if (gone || Text(item, "accountType") == "RESOURCE")
            {
                if (known.TryGetValue(sub, out var leaving) && leaving.Status != UserStatus.Deleted)
                {
                    leaving.Status = UserStatus.Deleted;
                    leaving.UpdatedFromBlueIdAt = now;
                    removed++;
                }

                continue;
            }

            if (!known.TryGetValue(sub, out var user))
            {
                user = new UserCache { TenantId = tenantId, BlueIdUserId = sub, DisplayName = "", UpdatedFromBlueIdAt = now };
                db.Users.Add(user);
                known[sub] = user;
                added++;
            }
            else
            {
                changed++;
            }

            user.DisplayName = Text(item, "displayName") is { Length: > 0 } name ? name[..Math.Min(name.Length, 200)] : user.DisplayName.Length > 0 ? user.DisplayName : sub;
            user.Email = Text(item, "mail") ?? Text(item, "userPrincipalName") ?? user.Email;
            user.Department = Text(item, "department");
            user.JobTitle = Text(item, "jobTitle");
            user.AvatarKey = PhotoVersion(item);
            user.IsGuest = Text(item, "accountType") == "GUEST";
            user.Status = Text(item, "status") == "DISABLED" || (item.TryGetProperty("accountEnabled", out var enabled) && enabled.ValueKind == JsonValueKind.False)
                ? UserStatus.Locked : UserStatus.Active;
            user.UpdatedFromBlueIdAt = now;
            managers[sub] = Text(item, "managerId");
        }

        // A full round is the whole live directory: whoever BlueChat holds and BlueID no longer has is gone.
        if (round.IsFullSync)
        {
            foreach (var (sub, user) in known)
            {
                if (!seen.Contains(sub) && user.Status != UserStatus.Deleted)
                {
                    user.Status = UserStatus.Deleted;
                    user.UpdatedFromBlueIdAt = now;
                    removed++;
                }
            }
        }

        await db.SaveChangesAsync(ct);
        // Managers by subject, once everyone of the round has an id.
        foreach (var (sub, manager) in managers)
        {
            known[sub].ManagerId = manager is not null && known.TryGetValue(manager, out var boss) ? boss.Id : null;
        }

        await db.SaveChangesAsync(ct);
        log.LogInformation("Directory of tenant {TenantId}: {Added} added, {Changed} updated, {Removed} removed{Full}", tenantId, added, changed, removed,
            round.IsFullSync ? " (full)" : "");
    }

    /// <summary>Groups and their direct members (only <c>type = user</c>; nested groups are not followed). A deleted group loses
    /// its policy assignments, and the ranks below it move up.</summary>
    private async Task ApplyGroupsAsync(Guid tenantId, DeltaRound round, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var known = await db.DirectoryGroups.IgnoreQueryFilters().Where(g => g.TenantId == tenantId && g.DeletedAt == null)
            .ToDictionaryAsync(g => g.BlueIdGroupId, ct);
        var people = await db.Users.IgnoreQueryFilters().Where(u => u.TenantId == tenantId && u.DeletedAt == null)
            .Select(u => new { u.BlueIdUserId, u.Id }).ToDictionaryAsync(u => u.BlueIdUserId, u => u.Id, ct);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var gone = new List<DirectoryGroup>();
        var memberships = new List<(DirectoryGroup Group, List<Guid> Added, List<Guid> Removed)>();
        foreach (var item in round.Items)
        {
            if (Text(item, "id") is not { } id)
            {
                continue;
            }

            seen.Add(id);
            if (item.TryGetProperty("@removed", out _))
            {
                if (known.TryGetValue(id, out var leaving))
                {
                    gone.Add(leaving);
                }

                continue;
            }

            if (!known.TryGetValue(id, out var group))
            {
                group = new DirectoryGroup { TenantId = tenantId, BlueIdGroupId = id, DisplayName = id };
                db.DirectoryGroups.Add(group);
                known[id] = group;
            }

            group.DisplayName = Text(item, "displayName") is { Length: > 0 } name ? name[..Math.Min(name.Length, 256)] : group.DisplayName;
            group.Mail = Text(item, "mail");
            group.Type = Text(item, "type");
            group.Visibility = Text(item, "visibility");
            group.OwnersReadAt = null;
            if (item.TryGetProperty("membersDelta", out var delta) && delta.ValueKind == JsonValueKind.Object)
            {
                memberships.Add((group, Members(delta, "added"), Members(delta, "removed")));
            }
        }

        if (round.IsFullSync)
        {
            gone.AddRange(known.Where(k => !seen.Contains(k.Key)).Select(k => k.Value));
        }

        foreach (var group in gone)
        {
            group.DeletedAt = now;
        }

        await db.SaveChangesAsync(ct);
        foreach (var group in gone)
        {
            await db.DirectoryGroupMembers.IgnoreQueryFilters().Where(m => m.TenantId == tenantId && m.GroupId == group.Id).ExecuteDeleteAsync(ct);
            await PolicyGroupRanks.RemoveGroupAsync(db, tenantId, group.Id, now, ct);
        }

        foreach (var (group, added, removed) in memberships)
        {
            // The first round of a group carries all its members as "added": what BlueChat held before is replaced.
            var current = await db.DirectoryGroupMembers.IgnoreQueryFilters().Where(m => m.TenantId == tenantId && m.GroupId == group.Id)
                .Select(m => m.UserId).ToListAsync(ct);
            var drop = round.IsFullSync ? current.Except(added).ToList() : removed;
            if (drop.Count > 0)
            {
                await db.DirectoryGroupMembers.IgnoreQueryFilters().Where(m => m.TenantId == tenantId && m.GroupId == group.Id && drop.Contains(m.UserId))
                    .ExecuteDeleteAsync(ct);
            }

            db.DirectoryGroupMembers.AddRange(added.Except(current).Distinct()
                .Select(userId => new DirectoryGroupMember { TenantId = tenantId, GroupId = group.Id, UserId = userId }));
        }

        await db.SaveChangesAsync(ct);
        log.LogInformation("Directory groups of tenant {TenantId}: {Changed} changed, {Removed} removed{Full}", tenantId, memberships.Count, gone.Count,
            round.IsFullSync ? " (full)" : "");

        List<Guid> Members(JsonElement delta, string side) =>
            delta.TryGetProperty(side, out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray()
                    .Where(m => Text(m, "type") is null or "user")
                    .Select(m => Text(m, "id") is { } sub && people.TryGetValue(sub, out var userId) ? userId : Guid.Empty)
                    .Where(userId => userId != Guid.Empty).ToList()
                : [];
    }

    /// <summary>The owners of collaboration groups that changed since they were last read; one that cannot be read keeps the owners it had.</summary>
    private async Task ReadOwnersAsync(Tenant tenant, CancellationToken ct)
    {
        var stale = await db.DirectoryGroups.IgnoreQueryFilters()
            .Where(g => g.TenantId == tenant.Id && g.DeletedAt == null && g.Type == "COLLABORATION" && g.OwnersReadAt == null).ToListAsync(ct);
        foreach (var group in stale)
        {
            if (await owners.GetAsync(tenant.BlueIdTenantId, group.BlueIdGroupId, ct) is not { } subjects)
            {
                continue;
            }

            group.OwnerIds = await db.Users.IgnoreQueryFilters().Where(u => u.TenantId == tenant.Id && u.DeletedAt == null && subjects.Contains(u.BlueIdUserId))
                .OrderBy(u => u.Id).Select(u => u.Id).ToListAsync(ct);
            group.OwnersReadAt = clock.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Whether guests may see what is in each collaboration group (contract 1.89). Asked every round: the organisation's setting changes it
    /// without a change of the groups. What was read last stays when it cannot be read.</summary>
    private async Task ReadGuestAccessAsync(Tenant tenant, CancellationToken ct)
    {
        var groups = await db.DirectoryGroups.IgnoreQueryFilters()
            .Where(g => g.TenantId == tenant.Id && g.DeletedAt == null && g.Type == "COLLABORATION").ToListAsync(ct);
        if (groups.Count == 0 || await owners.ClosedToGuestsAsync(tenant.BlueIdTenantId, ct) is not { } closed)
        {
            return;
        }

        foreach (var group in groups)
        {
            group.GuestAccess = !closed.Contains(group.BlueIdGroupId, StringComparer.Ordinal);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>The version of a person's photo (T-968): BlueID's etag of it, null without a photo.</summary>
    private static string? PhotoVersion(JsonElement item) =>
        item.TryGetProperty("photo", out var photo) && photo.ValueKind == JsonValueKind.Object && Text(photo, "etag") is { Length: > 0 and <= 200 } etag ? etag : null;

    private static string? Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>
/// Runs <see cref="DirectorySync"/> for every organisation BlueChat serves (contract 3.4, <c>GET /internal/v1/tenants</c>) that has
/// its row here, every <see cref="BcSettings.DirectorySyncSeconds"/> (0: off). BlueID's <c>user.*</c> events also start one.
/// </summary>
public sealed class DirectorySyncWorker(IServiceScopeFactory scopes, BcSettings settings, TimeProvider clock, ILogger<DirectorySyncWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (settings.DirectorySyncSeconds <= 0 || string.IsNullOrEmpty(settings.BlueIdPrivateKeyPem))
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.DirectorySyncSeconds), clock);
        do
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Directory sync pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var tenants = scope.ServiceProvider.GetRequiredService<IBlueIdTenants>();
        var db = scope.ServiceProvider.GetRequiredService<BlueChatDbContext>();
        string? cursor = null;
        do
        {
            var page = await tenants.ListAsync(cursor, ct);
            await scope.ServiceProvider.GetRequiredService<TenantNames>().RememberAsync(page.Items, ct);
            var ids = page.Items.Select(t => t.Id).ToList();
            var ours = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
                .Where(t => ids.Contains(t.BlueIdTenantId) && t.DeletedAt == null && t.Status == TenantStatus.Active).ToListAsync(ct);
            foreach (var tenant in ours)
            {
                try
                {
                    await using var inner = scopes.CreateAsyncScope();
                    await inner.ServiceProvider.GetRequiredService<DirectorySync>().SyncAsync(tenant, ct);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    log.LogWarning(error, "Directory sync of tenant {TenantId} failed", tenant.Id);
                }
            }

            cursor = page.NextCursor;
        }
        while (cursor is not null);
    }
}
