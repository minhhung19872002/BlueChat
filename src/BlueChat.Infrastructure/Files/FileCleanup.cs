using BlueChat.Domain;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Files;

/// <summary>Removes uploads nobody will finish or send: unfinished uploads after a day without activity, finished files never sent with a
/// message (and not a group chat image, nor waiting in its writer's channel draft, T-966, or scheduled post, T-986) after a week, earlier versions of a file that was deleted (T-122). Their bytes are deleted from the store and the rows soft-deleted.
/// Rows are claimed with SKIP LOCKED, so several API nodes can run it.</summary>
public sealed class FileCleanup(BlueChatDbContext db, IObjectStore store, BcSettings settings)
{
    public static readonly TimeSpan UnfinishedAfter = TimeSpan.FromDays(1);
    public static readonly TimeSpan UnsentAfter = TimeSpan.FromDays(7);
    public const int BatchSize = 100;

    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        // BUG-059: read the locked rows afresh on every pass (the worker reuses one context for consecutive batches).
        db.ChangeTracker.Clear();
        var unfinished = now - UnfinishedAfter;
        var unsent = now - UnsentAfter;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var rows = await db.Files.FromSql($"""
                SELECT f.* FROM files.files f
                WHERE f.deleted_at IS NULL
                  AND ((f.status = 'Uploading' AND f.updated_at < {unfinished})
                    OR (f.version_of IS NOT NULL AND NOT EXISTS (SELECT 1 FROM files.files p
                        WHERE p.id = f.version_of AND p.tenant_id = f.tenant_id AND p.deleted_at IS NULL))
                    OR (f.status IN ('Ready', 'Blocked') AND f.created_at < {unsent} AND f.library_at IS NULL AND f.version_of IS NULL
                        AND NOT EXISTS (SELECT 1 FROM chat.attachments a WHERE a.file_id = f.id AND a.tenant_id = f.tenant_id AND a.deleted_at IS NULL)
                        AND NOT EXISTS (SELECT 1 FROM chat.conversations c WHERE c.tenant_id = f.tenant_id AND c.avatar_key = replace(f.id::text, '-', ''))
                        AND NOT EXISTS (SELECT 1 FROM chat.channel_drafts d WHERE d.tenant_id = f.tenant_id AND d.user_id = f.uploaded_by AND d.deleted_at IS NULL
                            AND (d.body @> jsonb_build_object('files', jsonb_build_array(f.id::text)) OR d.body ->> 'banner' = f.id::text))
                        AND NOT EXISTS (SELECT 1 FROM chat.scheduled_messages s WHERE s.tenant_id = f.tenant_id AND s.sender_id = f.uploaded_by AND s.deleted_at IS NULL
                            AND s.status IN ('Pending', 'Failed') AND (s.draft #> array['post','attachmentIds'] @> to_jsonb(f.id::text) OR s.draft #>> array['post','announcementImageId'] = f.id::text))
                        AND NOT EXISTS (SELECT 1 FROM team.teams t WHERE t.tenant_id = f.tenant_id AND t.avatar_key = replace(f.id::text, '-', '') AND t.deleted_at IS NULL)
                        AND NOT EXISTS (SELECT 1 FROM meeting.meetings m WHERE m.tenant_id = f.tenant_id AND m.deleted_at IS NULL
                            AND (m.banner_file_id = f.id OR m.logo_file_id = f.id))))
                ORDER BY f.created_at
                LIMIT {BatchSize}
                FOR UPDATE OF f SKIP LOCKED
                """).IgnoreQueryFilters().ToListAsync(ct);
        foreach (var file in rows)
        {
            if (file.Status == FileStatus.Uploading && file.UploadId is not null)
            {
                await store.AbortMultipartAsync(settings.FilesBucket, file.ObjectKey, file.UploadId, ct);
                await store.DeleteAsync(settings.FilesBucket, $"{file.ObjectKey}.tail.{file.ReceivedBytes - file.TailLength}", ct);
            }
            else
            {
                await store.DeleteAsync(settings.FilesBucket, file.ObjectKey, ct);
                if (file.HasPreview)
                {
                    await store.DeleteAsync(settings.FilesBucket, file.PreviewKey, ct);
                }
            }

            file.DeletedAt = now;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return rows.Count;
    }
}

public sealed class FileCleanupWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<FileCleanupWorker> log) : BackgroundService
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
                var cleanup = scope.ServiceProvider.GetRequiredService<FileCleanup>();
                while (await cleanup.RunAsync(clock.GetUtcNow(), stoppingToken) == FileCleanup.BatchSize)
                {
                    // Keep going while full batches come back.
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "File cleanup pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
