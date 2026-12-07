using BlueChat.Infrastructure.Persistence;
using BlueID.AspNetCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Identity;

/// <summary>
/// Tokens do not carry the tenant's name (contract 5.3), and a session's refresh token cannot be widened to BlueID's directory
/// (BlueID answers invalid_grant "scope is invalid"): the name comes from the list of tenants BlueChat serves (contract 3.4,
/// an application token), at a sign-in of a tenant BlueChat has no name for and at every directory sync pass (renames).
/// </summary>
public sealed class TenantNames(IBlueIdTenants tenants, BlueChatDbContext db, ILogger<TenantNames> log)
{
    /// <summary>The name of <paramref name="tid"/> from the served-tenant list, or null when it is not listed or BlueID cannot be asked.</summary>
    public async Task<string?> FindAsync(string tid, CancellationToken ct)
    {
        try
        {
            string? cursor = null;
            do
            {
                var page = await tenants.ListAsync(cursor, ct);
                if (page.Items.FirstOrDefault(t => t.Id == tid) is { Name.Length: > 0 } served)
                {
                    return served.Name;
                }

                cursor = page.NextCursor;
            }
            while (cursor is not null);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            log.LogWarning(error, "Reading the tenant's name from BlueID failed");
        }

        return null;
    }

    /// <summary>Renames tenants BlueChat has whose name in BlueID differs (one page of the served list).</summary>
    public async Task RememberAsync(IReadOnlyList<BlueIdServedTenant> served, CancellationToken ct)
    {
        foreach (var tenant in served.Where(t => t.Name is { Length: > 0 }))
        {
            await db.Tenants.IgnoreQueryFilters()
                .Where(t => t.BlueIdTenantId == tenant.Id && t.DeletedAt == null && t.Name != tenant.Name)
                .ExecuteUpdateAsync(t => t.SetProperty(x => x.Name, tenant.Name), ct);
        }
    }
}
