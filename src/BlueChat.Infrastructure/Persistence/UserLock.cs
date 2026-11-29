using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Persistence;

/// <summary>Serialises one person's own list changes (pins, sections) across requests and nodes with a PostgreSQL
/// transaction-scoped advisory lock, so "count, then insert" limits and order numbers hold under concurrency. Must run
/// inside a transaction; the lock ends with it.</summary>
public static class UserLock
{
    public static Task AcquireAsync(BlueChatDbContext db, Guid tenantId, Guid userId, string scope, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"{scope}:{tenantId:N}:{userId:N}"}, 0))", ct);
}
