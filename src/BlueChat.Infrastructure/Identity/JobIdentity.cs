using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Identity;

/// <summary>Lets a background job act for one user inside its own scope, for work that user asked for earlier (for
/// example a scheduled message). The user gets no admin permissions in the job, and a suspended tenant or a locked or
/// deleted user stops the job exactly as it would stop a request.</summary>
public sealed class JobIdentity(BlueChatDbContext db, ITenantContext tenantContext, CurrentUser currentUser)
{
    public async Task<ResolveFailure> ActAsAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == tenantId && item.DeletedAt == null, ct);
        if (tenant is null || tenant.Status != TenantStatus.Active)
        {
            return ResolveFailure.TenantSuspended;
        }

        tenantContext.Set(tenantId, userId);
        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(item => item.Id == userId, ct);
        if (user is null || user.Status != UserStatus.Active)
        {
            return ResolveFailure.UserLocked;
        }

        currentUser.Set(new ResolvedIdentity(tenantId, userId, user.BlueIdUserId, user.DisplayName, user.Email,
            new HashSet<string>(StringComparer.Ordinal)), sessionId: null);
        return ResolveFailure.None;
    }

    /// <summary>Work for the organisation itself, done for no person (an application's organisation-wide subscription).</summary>
    public async Task<ResolveFailure> ActForTenantAsync(Guid tenantId, CancellationToken ct)
    {
        var active = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(item => item.Id == tenantId && item.DeletedAt == null && item.Status == TenantStatus.Active, ct);
        if (!active)
        {
            return ResolveFailure.TenantSuspended;
        }

        tenantContext.Set(tenantId, null);
        return ResolveFailure.None;
    }

    /// <summary>
    /// An organisation's application acting under its own user (Team.Manage.All): the user is made on first use, named after the
    /// application, and is never a member of the organisation.
    /// </summary>
    public async Task<ResolveFailure> ActAsApplicationAsync(Guid tenantId, string clientId, string? name, CancellationToken ct)
    {
        if (await ActForTenantAsync(tenantId, ct) != ResolveFailure.None)
        {
            return ResolveFailure.TenantSuspended;
        }

        var subject = "app:" + clientId;
        var displayName = string.IsNullOrWhiteSpace(name) ? clientId : name.Trim();
        displayName = displayName.Length > 256 ? displayName[..256] : displayName;
        var userId = await db.Users.Where(u => u.BlueIdUserId == subject).Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        if (userId is null)
        {
            var user = new UserCache { TenantId = tenantId, BlueIdUserId = subject, DisplayName = displayName, ApplicationClientId = clientId };
            db.Users.Add(user);
            try
            {
                await db.SaveChangesAsync(ct);
                userId = user.Id;
            }
            catch (DbUpdateException exception) when (IdentityResolver.IsUniqueViolation(exception))
            {
                db.ChangeTracker.Clear();
                userId = await db.Users.Where(u => u.BlueIdUserId == subject).Select(u => u.Id).FirstAsync(ct);
            }

            db.ChangeTracker.Clear();
        }
        else
        {
            await db.Users.Where(u => u.Id == userId && u.DisplayName != displayName).ExecuteUpdateAsync(set => set.SetProperty(u => u.DisplayName, displayName), ct);
        }

        return await ActAsAsync(tenantId, userId.Value, ct);
    }
}
