using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Policies;

/// <summary>
/// Ranks of group policy assignments (T-238, D86), as Microsoft describes them ("Assign policies to users and groups",
/// learn.microsoft.com/microsoftteams/assign-policies-users-and-groups, updated 2026-10-09): rank 1 is the highest, ranks count
/// per policy type, an assignment without a rank gets the lowest, and removing one moves those below it up.
/// Callers hold the tenant's "policy-groups" lock.
/// </summary>
public static class PolicyGroupRanks
{
    /// <summary>Makes room at <paramref name="rank"/> (null or past the end: the end) and returns the rank to use.</summary>
    public static async Task<int> InsertAsync(BlueChatDbContext db, Guid tenantId, PolicyType type, int? rank, CancellationToken ct)
    {
        var count = await db.PolicyGroupAssignments.IgnoreQueryFilters()
            .CountAsync(a => a.TenantId == tenantId && a.Type == type && a.DeletedAt == null, ct);
        var at = rank is { } wanted && wanted <= count ? Math.Max(1, wanted) : count + 1;
        if (at <= count)
        {
            await db.PolicyGroupAssignments.IgnoreQueryFilters()
                .Where(a => a.TenantId == tenantId && a.Type == type && a.DeletedAt == null && a.Rank >= at)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Rank, a => a.Rank + 1), ct);
        }

        return at;
    }

    /// <summary>Removes one assignment and moves the ranks below it up.</summary>
    public static async Task RemoveAsync(BlueChatDbContext db, PolicyGroupAssignment assignment, DateTimeOffset now, CancellationToken ct)
    {
        await db.PolicyGroupAssignments.IgnoreQueryFilters().Where(a => a.Id == assignment.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.DeletedAt, now), ct);
        await db.PolicyGroupAssignments.IgnoreQueryFilters()
            .Where(a => a.TenantId == assignment.TenantId && a.Type == assignment.Type && a.DeletedAt == null && a.Rank > assignment.Rank)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.Rank, a => a.Rank - 1), ct);
    }

    /// <summary>A group left the directory: its assignments go, of every type.</summary>
    public static async Task RemoveGroupAsync(BlueChatDbContext db, Guid tenantId, Guid groupId, DateTimeOffset now, CancellationToken ct)
    {
        var assignments = await db.PolicyGroupAssignments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.TenantId == tenantId && a.GroupId == groupId && a.DeletedAt == null).ToListAsync(ct);
        foreach (var assignment in assignments)
        {
            await RemoveAsync(db, assignment, now, ct);
        }
    }

    /// <summary>A policy was deleted: its group assignments go.</summary>
    public static async Task RemovePolicyAsync(BlueChatDbContext db, Guid tenantId, Guid policyId, DateTimeOffset now, CancellationToken ct)
    {
        var assignments = await db.PolicyGroupAssignments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.TenantId == tenantId && a.PolicyId == policyId && a.DeletedAt == null).ToListAsync(ct);
        foreach (var assignment in assignments.OrderByDescending(a => a.Rank))
        {
            await RemoveAsync(db, assignment, now, ct);
        }
    }
}
