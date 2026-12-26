using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Compliance;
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
/// Recordings past their expiry (meeting policy, docs/00 D46): the row becomes <see cref="RecordingStatus.Expired"/> (kept, so the chat's
/// notice says it has expired). Its owner is mailed and may recover it for <see cref="ExpiredRecoveryDays"/> days (T-886; Microsoft Support
/// "Start, stop, and find meeting recordings in Microsoft Teams", read 2026-12-21: "The owner of the recording will get an email when it
/// expires. At that point, they'll have up to 90 days to recover it from the recycle bin."); then every file and the manifest are deleted
/// from the recordings bucket, unless a legal hold covers the recording (BUG-355): then they stay, seen by no one, until none does. Rows are claimed with SKIP LOCKED, so several API nodes can run it.
/// </summary>
public sealed class RecordingExpiry(BlueChatDbContext db, IObjectStore store, BcSettings settings, TimeProvider clock,
    ILogger<RecordingExpiry> log)
{
    /// <summary>How long an expired recording can be recovered (T-886).</summary>
    public const int ExpiredRecoveryDays = 90;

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
            // Files kept for recovery (T-886): the recycle bin's clock starts now.
            recording.Status = RecordingStatus.Expired;
            recording.TrashedAt = now;
        }

        // Expired ones past their recovery days: the files go for good.
        var unrecoverable = now.AddDays(-ExpiredRecoveryDays);
        var stale = await db.Recordings.FromSql($"""
                SELECT r.* FROM chat.recordings r
                WHERE r.deleted_at IS NULL AND r.status = 'Expired' AND r.trashed_at <= {unrecoverable}
                ORDER BY r.trashed_at
                LIMIT {BatchSize}
                FOR UPDATE OF r SKIP LOCKED
                """).IgnoreQueryFilters().ToListAsync(ct);
        foreach (var recording in stale)
        {
            await DropFilesAsync(db, store, settings, recording, now, ct);
            recording.TrashedAt = null;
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
            await DropFilesAsync(db, store, settings, recording, now, ct);
            recording.Status = RecordingStatus.Deleted;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        foreach (var recording in rows)
        {
            await MailOwnerAsync(recording, now, ct);
        }

        return Math.Max(Math.Max(Math.Max(rows.Count, trashed.Count), stale.Count), await RemoveReleasedAsync(now, ct));
    }

    /// <summary>Recordings gone while a hold covered them, now that none does: their files go (BUG-355). Such a row still names its files.</summary>
    private async Task<int> RemoveReleasedAsync(DateTimeOffset now, CancellationToken ct)
    {
        var most = 0;
        var kept = db.Recordings.IgnoreQueryFilters().Where(r => r.DeletedAt == null && r.Manifest != "{}"
            && (r.Status == RecordingStatus.Deleted || (r.Status == RecordingStatus.Expired && r.TrashedAt == null)));
        foreach (var tenantId in await kept.Select(r => r.TenantId).Distinct().ToListAsync(ct))
        {
            var (users, teams) = RetentionRules.Held(await db.LegalHolds.IgnoreQueryFilters().AsNoTracking()
                .Where(hold => hold.TenantId == tenantId && hold.DeletedAt == null).ToListAsync(ct), now);
            var held = RetentionRules.HeldRecordings(db, tenantId, users, teams).Select(r => r.Id);
            var released = await kept.Where(r => r.TenantId == tenantId && !held.Contains(r.Id)).OrderBy(r => r.Id).Take(BatchSize).ToListAsync(ct);
            foreach (var recording in released)
            {
                await DeleteFilesAsync(store, settings, recording, ct);
            }

            await db.SaveChangesAsync(ct);
            most = Math.Max(most, released.Count);
        }

        return most;
    }

    /// <summary>"The owner of the recording will get an email when it expires" (T-886): the meeting's organiser, or who recorded a call.</summary>
    private async Task MailOwnerAsync(Recording recording, DateTimeOffset now, CancellationToken ct)
    {
        if (settings.Smtp is null)
        {
            return;
        }

        try
        {
            var meeting = await db.Meetings.IgnoreQueryFilters().AsNoTracking().Where(m => m.ConversationId == recording.ConversationId && m.TenantId == recording.TenantId)
                .Select(m => new { m.OrganizerId, m.Title }).FirstOrDefaultAsync(ct);
            var ownerId = meeting?.OrganizerId ?? recording.StartedBy;
            var owner = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == ownerId && u.TenantId == recording.TenantId)
                .Select(u => new { u.Email }).FirstOrDefaultAsync(ct);
            if (owner?.Email is not { Length: > 0 } email)
            {
                return;
            }

            var language = await db.Tenants.AsNoTracking().Where(t => t.Id == recording.TenantId).Select(t => t.DefaultLocale).FirstOrDefaultAsync(ct) ?? "en";
            var culture = System.Globalization.CultureInfo.GetCultureInfo(language);
            string T(string key) => Localization.JsonStringLocalizerFactory.Get(key, culture);
            var title = meeting?.Title ?? T("recording.expiredMail.call");
            var url = $"{settings.WebUrl}/recordings/{recording.Id}";
            var until = now.AddDays(ExpiredRecoveryDays).ToString("D", culture);
            var subject = string.Format(culture, T("recording.expiredMail.subject"), title);
            var body = string.Format(culture, T("recording.expiredMail.body"), title, until);
            await new Mail.SmtpSender(settings.Smtp, clock).SendAsync(new Mail.MailMessage(email, subject, $"{body}\r\n\r\n{url}\r\n",
                $"<!doctype html><html><body style=\"font-family:system-ui,sans-serif\"><p>{System.Net.WebUtility.HtmlEncode(body)}</p>"
                + $"<p><a href=\"{System.Net.WebUtility.HtmlEncode(url)}\">{System.Net.WebUtility.HtmlEncode(T("recording.expiredMail.open"))}</a></p></body></html>"), ct);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            log.LogWarning(error, "The expiry mail for recording {Recording} was not sent", recording.Id);
        }
    }

    /// <summary>The files of a recording that is gone for its people (expiry, and deleting a recap, T-340): deleted, or left where they are while
    /// a legal hold covers it.</summary>
    public static async Task DropFilesAsync(BlueChatDbContext db, IObjectStore store, BcSettings settings, Recording recording, DateTimeOffset now, CancellationToken ct)
    {
        if (!await RetentionRules.HoldsAsync(db, recording, now, ct))
        {
            await DeleteFilesAsync(store, settings, recording, ct);
        }
    }

    /// <summary>Every file of a recording and its manifest, out of the recordings bucket.</summary>
    private static async Task DeleteFilesAsync(IObjectStore store, BcSettings settings, Recording recording, CancellationToken ct)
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
