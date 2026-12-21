using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using BlueChat.Media.Recording;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Calls;

/// <summary>
/// Recordings past their expiry (meeting policy, docs/00 D46): every file and the manifest are deleted from the recordings
/// bucket and the row becomes <see cref="RecordingStatus.Expired"/> (kept, so the chat's notice says it has expired). Rows
/// are claimed with SKIP LOCKED, so several API nodes can run it.
/// </summary>
public sealed class RecordingExpiry(BlueChatDbContext db, IObjectStore store, BcSettings settings)
{
    public const int BatchSize = 50;

    /// <summary>How long a deleted recording stays in the recycle bin (T-884): BlueChat's choice, Microsoft's page names none.</summary>
    public const int TrashDays = 30;

    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        db.ChangeTracker.Clear(); // BUG-059: fresh rows on every pass
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var rows = await db.Recordings.FromSql($"""
                SELECT r.* FROM chat.recordings r
                WHERE r.deleted_at IS NULL AND r.expires_at IS NOT NULL AND r.expires_at <= {now}
                  AND r.status IN ('Ready', 'Failed')
                ORDER BY r.expires_at
                LIMIT {BatchSize}
                FOR UPDATE OF r SKIP LOCKED
                """).IgnoreQueryFilters().ToListAsync(ct);
        foreach (var recording in rows)
        {
            await DeleteFilesAsync(store, settings, recording, ct);
            recording.Status = RecordingStatus.Expired;
        }

        // Out of the recycle bin for good (T-884) once its days are up.
        var emptied = now.AddDays(-TrashDays);
        var trashed = await db.Recordings.FromSql($"""
                SELECT r.* FROM chat.recordings r
                WHERE r.deleted_at IS NULL AND r.status = 'Trashed' AND r.trashed_at <= {emptied}
                ORDER BY r.trashed_at
                LIMIT {BatchSize}
                FOR UPDATE OF r SKIP LOCKED
                """).IgnoreQueryFilters().ToListAsync(ct);
        foreach (var recording in trashed)
        {
            await DeleteFilesAsync(store, settings, recording, ct);
            recording.Status = RecordingStatus.Deleted;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Math.Max(rows.Count, trashed.Count);
    }

    /// <summary>Every file of a recording and its manifest, out of the recordings bucket (expiry, and deleting a recap, T-340).</summary>
    public static async Task DeleteFilesAsync(IObjectStore store, BcSettings settings, Recording recording, CancellationToken ct)
    {
        foreach (var file in Files(recording.Manifest).Append(RecordingSession.ManifestFile))
        {
            await store.DeleteAsync(settings.RecordingsBucket, RecorderProtocol.ObjectKey(recording.TenantId, recording.Id, file), ct);
        }

        recording.Manifest = "{}";
    }

    private static List<string> Files(string manifest)
    {
        using var doc = JsonDocument.Parse(manifest);
        return doc.RootElement.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array
            ? streams.EnumerateArray().Select(s => s.TryGetProperty("file", out var f) ? f.GetString() : null)
                .OfType<string>().Where(f => f.Length > 0 && !f.Contains('/', StringComparison.Ordinal)).ToList()
            : [];
    }
}

public sealed class RecordingExpiryWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<RecordingExpiryWorker> log) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var expiry = scope.ServiceProvider.GetRequiredService<RecordingExpiry>();
                while (await expiry.RunAsync(clock.GetUtcNow(), stoppingToken) == RecordingExpiry.BatchSize)
                {
                    // Keep going while full batches come back.
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Recording expiry pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
