using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace BlueChat.Infrastructure.Identity;

/// <summary>
/// Contract 7.2 (1.18), tenant.deleted: "Sản phẩm PHẢI xoá mọi dữ liệu của tenant này". A tenant marked
/// <see cref="TenantStatus.Deleting"/> loses its stored files (S3) and then every row of every table that has a
/// <c>tenant_id</c> (every business table has one, spec), the tenant row last. Its audit rows are emptied, not deleted: they are links of
/// the chain every organisation shares (BUG-350). Safe to repeat and to run on several nodes.
/// </summary>
public sealed class TenantPurge(BlueChatDbContext db, AuditWriter audit, IObjectStore store, BcSettings settings, ILogger<TenantPurge> log)
{
    private const int FileBatch = 500;
    private const int MaxRounds = 20;

    /// <summary>Purges one tenant waiting for it; returns false when none is waiting.</summary>
    public async Task<bool> PurgeNextAsync(CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var tenant = await db.Tenants.FromSql($"""
                SELECT * FROM tenant.tenants WHERE status = 'Deleting' ORDER BY updated_at LIMIT 1 FOR UPDATE SKIP LOCKED
                """).IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(ct);
        if (tenant is null)
        {
            await transaction.RollbackAsync(ct);
            return false;
        }

        await DeleteFilesAsync(tenant.Id, ct);
        await audit.PurgeTenantAsync(tenant.Id, ct);
        await DeleteRowsAsync(tenant.Id, ct);
        await transaction.CommitAsync(ct);
        log.LogInformation("Purged every row and file of tenant {TenantId} (BlueID tenant.deleted)", tenant.Id);
        return true;
    }

    private async Task DeleteFilesAsync(Guid tenantId, CancellationToken ct)
    {
        Guid? after = null;
        while (true)
        {
            var batch = await db.Files.IgnoreQueryFilters().AsNoTracking()
                .Where(f => f.TenantId == tenantId && (after == null || f.Id.CompareTo(after.Value) > 0))
                .OrderBy(f => f.Id).Take(FileBatch)
                .Select(f => new { f.Id, f.ObjectKey, f.UploadId, f.Status, f.ReceivedBytes, f.TailLength, f.HasPreview }).ToListAsync(ct);
            foreach (var file in batch)
            {
                if (file.Status == FileStatus.Uploading && file.UploadId is not null)
                {
                    await store.AbortMultipartAsync(settings.FilesBucket, file.ObjectKey, file.UploadId, ct);
                    await store.DeleteAsync(settings.FilesBucket, $"{file.ObjectKey}.tail.{file.ReceivedBytes - file.TailLength}", ct);
                }

                await store.DeleteAsync(settings.FilesBucket, file.ObjectKey, ct);
                if (file.HasPreview)
                {
                    await store.DeleteAsync(settings.FilesBucket, $"{file.ObjectKey}.preview", ct);
                }
            }

            if (batch.Count < FileBatch)
            {
                return;
            }

            after = batch[^1].Id;
        }
    }

    /// <summary>Deletes the tenant's rows table by table; a table still referenced by another is retried in the next round.</summary>
    private async Task DeleteRowsAsync(Guid tenantId, CancellationToken ct)
    {
        var tables = await db.Database.SqlQuery<TenantTable>($"""
                SELECT c.table_schema AS "Schema", c.table_name AS "Name"
                FROM information_schema.columns c
                JOIN information_schema.tables t ON t.table_schema = c.table_schema AND t.table_name = c.table_name AND t.table_type = 'BASE TABLE'
                WHERE c.column_name = 'tenant_id' AND c.table_schema NOT IN ('pg_catalog', 'information_schema')
                ORDER BY c.table_schema, c.table_name
                """).ToListAsync(ct);
        var pending = tables.Where(t => !(t.Schema == "tenant" && t.Name == "tenants")).ToList();
        for (var round = 0; round < MaxRounds && pending.Count > 0; round++)
        {
            var blocked = new List<TenantTable>();
            foreach (var table in pending)
            {
                await db.Database.ExecuteSqlRawAsync("SAVEPOINT purge_table", ct);
                try
                {
                    // Identifiers come from the catalog, never from input; quoted as identifiers.
                    var sql = "DELETE FROM " + Quoted(table.Schema) + "." + Quoted(table.Name) + " WHERE tenant_id = @tenant";
                    await db.Database.ExecuteSqlRawAsync(sql, [new NpgsqlParameter("tenant", tenantId)], ct);
                    await db.Database.ExecuteSqlRawAsync("RELEASE SAVEPOINT purge_table", ct);
                }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
                {
                    await db.Database.ExecuteSqlRawAsync("ROLLBACK TO SAVEPOINT purge_table", ct);
                    blocked.Add(table);
                }
            }

            pending = blocked;
        }

        if (pending.Count > 0)
        {
            throw new InvalidOperationException("Tenant purge blocked by references on: " + string.Join(", ", pending.Select(t => t.Schema + "." + t.Name)));
        }

        await db.Database.ExecuteSqlAsync($"DELETE FROM tenant.tenants WHERE id = {tenantId}", ct);
    }

    private static string Quoted(string identifier) => '"' + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + '"';

    private sealed record TenantTable(string Schema, string Name);
}

/// <summary>Runs <see cref="TenantPurge"/> in the API process.</summary>
public sealed class TenantPurgeWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<TenantPurgeWorker> log) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var purge = scope.ServiceProvider.GetRequiredService<TenantPurge>();
                while (await purge.PurgeNextAsync(stoppingToken))
                {
                    // Several tenants may be waiting.
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Tenant purge pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
