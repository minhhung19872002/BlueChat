using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Compliance;

/// <summary>One removal pass: a location, its period, and either what it is limited to (chats, or teams for channels) or what it leaves to
/// scoped policies (their people's chats, their teams' channels).</summary>
public sealed record RetentionJob(RetentionLocations Location, int Days, IReadOnlyList<Guid>? Conversations, IReadOnlyList<Guid> ExceptUsers,
    IReadOnlyList<Guid> ExceptTeams, IReadOnlyList<Guid>? Teams = null);

public static class RetentionRules
{
    /// <summary>
    /// Days after creation from which messages of <paramref name="location"/> are removed, or null when no policy removes them.
    /// Retention wins over deletion (Purview's first principle): removal waits for the longest retain period covering them.
    /// </summary>
    public static int? RemoveAfterDays(IEnumerable<RetentionPolicy> policies, RetentionLocations location)
    {
        var covering = policies.Where(p => p.Enabled && p.Locations.HasFlag(location)).ToList();
        var deletes = covering.Where(p => p.Action is RetentionAction.Delete or RetentionAction.RetainThenDelete).Select(p => p.Days).ToList();
        if (deletes.Count == 0)
        {
            return null;
        }

        var retains = covering.Where(p => p.Action is RetentionAction.Retain or RetentionAction.RetainThenDelete).Select(p => p.Days).DefaultIfEmpty(0);
        return Math.Max(deletes.Min(), retains.Max());
    }

    /// <summary>Every location a policy can name.</summary>
    public static readonly RetentionLocations[] All =
        [RetentionLocations.Chats, RetentionLocations.ChannelMessages, RetentionLocations.ChatFiles, RetentionLocations.ChannelFiles];

    public static bool InChannels(RetentionLocations location) => location is RetentionLocations.ChannelMessages or RetentionLocations.ChannelFiles;

    public static bool OfFiles(RetentionLocations location) => location is RetentionLocations.ChatFiles or RetentionLocations.ChannelFiles;

    public static IReadOnlyList<Guid> Users(RetentionPolicy policy) => JsonSerializer.Deserialize<List<Guid>>(policy.UserIds) ?? [];

    public static IReadOnlyList<Guid> Teams(RetentionPolicy policy) => JsonSerializer.Deserialize<List<Guid>>(policy.TeamIds) ?? [];

    /// <summary>No people and no teams named: the policy covers the whole organisation.</summary>
    public static bool OrgWide(RetentionPolicy policy) => Users(policy).Count == 0 && Teams(policy).Count == 0;

    /// <summary>
    /// What to remove, as jobs (T-250): messages of conversations no scoped policy covers go by the organisation-wide policies;
    /// conversations a scoped policy covers (a chat one of its people is or was in, a channel of one of its teams) go by the
    /// organisation-wide policies together with every scoped policy covering them — retention still wins over deletion.
    /// </summary>
    public static async Task<IReadOnlyList<RetentionJob>> PlanAsync(BlueChatDbContext db, Guid tenantId, IReadOnlyList<RetentionPolicy> policies,
        CancellationToken ct)
    {
        var enabled = policies.Where(p => p.Enabled).ToList();
        var orgWide = enabled.Where(OrgWide).ToList();
        var jobs = new List<RetentionJob>();
        foreach (var location in All)
        {
            var channel = InChannels(location);
            var scoped = enabled.Where(p => !OrgWide(p) && p.Locations.HasFlag(location) && (channel ? Teams(p).Count > 0 : Users(p).Count > 0)).ToList();
            var scopedUsers = channel ? [] : scoped.SelectMany(Users).Distinct().ToList();
            var scopedTeams = channel ? scoped.SelectMany(Teams).Distinct().ToList() : [];
            if (RemoveAfterDays(orgWide, location) is { } days)
            {
                jobs.Add(new RetentionJob(location, days, null, scopedUsers, scopedTeams));
            }

            if (scoped.Count == 0)
            {
                continue;
            }

            // What the scoped policies reach: the named teams, or the chats the named people are or were in; each with the policies that apply to
            // it. Teams rather than their channels' conversations: a file put straight into a Files tab is in none (BUG-342).
            var reached = channel
                ? scopedTeams.Select(team => (Id: team, Keys: new HashSet<Guid> { team })).ToList()
                : (await (from m in db.ConversationMembers.IgnoreQueryFilters()
                          join c in db.Conversations.IgnoreQueryFilters() on m.ConversationId equals c.Id
                          where c.TenantId == tenantId && c.Type != ConversationType.ChannelThread && scopedUsers.Contains(m.UserId)
                          select new { c.Id, Key = m.UserId }).ToListAsync(ct))
                    .GroupBy(c => c.Id).Select(g => (Id: g.Key, Keys: g.Select(x => x.Key).ToHashSet())).ToList();
            foreach (var group in reached.GroupBy(c => string.Join(',', scoped.Where(p => (channel ? Teams(p) : Users(p)).Any(c.Keys.Contains))
                         .Select(p => p.Id).Order())))
            {
                var applying = scoped.Where(p => group.Key.Contains(p.Id.ToString(), StringComparison.Ordinal)).Concat(orgWide);
                if (RemoveAfterDays(applying, location) is { } scopedDays)
                {
                    var ids = group.Select(c => c.Id).ToList();
                    jobs.Add(new RetentionJob(location, scopedDays, channel ? null : ids, [], [], channel ? ids : null));
                }
            }
        }

        return jobs;
    }

    /// <summary>The messages a job removes now: text messages older than its period, not purged yet, outside every hold.</summary>
    public static IQueryable<ChatMessage> Candidates(BlueChatDbContext db, Guid tenantId, RetentionJob job, IReadOnlyCollection<Guid> heldUsers,
        IReadOnlyCollection<Guid> heldTeams, DateTimeOffset now)
    {
        var channel = InChannels(job.Location);
        var cutoff = now.AddDays(-job.Days);
        var users = heldUsers.Concat(job.ExceptUsers).ToList();
        var teams = heldTeams.Concat(job.ExceptTeams).ToList();
        var only = job.Conversations?.ToList();
        var onlyTeams = job.Teams?.ToList();
        return from m in db.Messages.IgnoreQueryFilters()
               join c in db.Conversations.IgnoreQueryFilters() on m.ConversationId equals c.Id
               where m.TenantId == tenantId && m.PurgedAt == null && m.Kind == MessageKind.Text && m.CreatedAt < cutoff
                     && (channel ? c.Type == ConversationType.ChannelThread : c.Type != ConversationType.ChannelThread)
                     && (only == null || only.Contains(c.Id))
                     && (onlyTeams == null || (c.TeamId != null && onlyTeams.Contains(c.TeamId.Value)))
                     && !(channel && c.TeamId != null && teams.Contains(c.TeamId.Value))
                     && !(!channel && db.ConversationMembers.IgnoreQueryFilters().Any(cm => cm.ConversationId == c.Id && users.Contains(cm.UserId)))
               select m;
    }

    /// <summary>The files a job removes now: shared in its chats or channels, older than its period, outside every hold. A file
    /// still uploading is left to the upload cleanup.</summary>
    public static IQueryable<FileItem> FileCandidates(BlueChatDbContext db, Guid tenantId, RetentionJob job, IReadOnlyCollection<Guid> heldUsers,
        IReadOnlyCollection<Guid> heldTeams, DateTimeOffset now)
    {
        var channel = InChannels(job.Location);
        var cutoff = now.AddDays(-job.Days);
        var users = heldUsers.Concat(job.ExceptUsers).ToList();
        var teams = heldTeams.Concat(job.ExceptTeams).ToList();
        var only = job.Conversations?.ToList();
        var onlyTeams = job.Teams?.ToList();
        var posted = from f in db.Files.IgnoreQueryFilters()
               join c in db.Conversations.IgnoreQueryFilters() on f.ConversationId equals c.Id
               where f.TenantId == tenantId && f.DeletedAt == null && f.Status != FileStatus.Uploading && f.CreatedAt < cutoff
                     && (channel ? c.Type == ConversationType.ChannelThread : c.Type != ConversationType.ChannelThread)
                     && (only == null || only.Contains(c.Id))
                     && (onlyTeams == null || (c.TeamId != null && onlyTeams.Contains(c.TeamId.Value)))
                     && !(channel && c.TeamId != null && teams.Contains(c.TeamId.Value))
                     && !(!channel && db.ConversationMembers.IgnoreQueryFilters().Any(cm => cm.ConversationId == c.Id && users.Contains(cm.UserId)))
               select f;
        if (!channel)
        {
            return posted;
        }

        // Files put straight into a channel's Files tab (T-083) belong to no post: the channel says which team they are in.
        var library = from f in db.Files.IgnoreQueryFilters()
                      join ch in db.Channels.IgnoreQueryFilters() on f.ChannelId equals ch.Id
                      where f.TenantId == tenantId && f.DeletedAt == null && f.LibraryAt != null && f.Status != FileStatus.Uploading && f.CreatedAt < cutoff
                            && !teams.Contains(ch.TeamId) && (onlyTeams == null || onlyTeams.Contains(ch.TeamId))
                      select f;
        return posted.Concat(library);
    }

    /// <summary>How long what a hold covered stays kept after it, or its place in it, is released (T-964; Microsoft Learn "Create holds in
    /// eDiscovery", updated 2026-12-08, read 2026-12-25: a delay hold "delays the actual removal of the hold for 30 days").</summary>
    public static readonly TimeSpan DelayHold = TimeSpan.FromDays(30);

    /// <summary>The files (deleted ones too) that people or teams under a hold keep, <see cref="Held"/> as for messages: shared in a chat a held
    /// person is or was in, or in a channel of a held team, by a post or straight into its Files tab (BUG-341).</summary>
    public static IQueryable<FileItem> HeldFiles(BlueChatDbContext db, Guid tenantId, IReadOnlyCollection<Guid> heldUsers, IReadOnlyCollection<Guid> heldTeams)
    {
        var (users, teams) = (heldUsers.ToList(), heldTeams.ToList());
        return db.Files.IgnoreQueryFilters().Where(f => f.TenantId == tenantId
            && (db.Channels.IgnoreQueryFilters().Any(ch => ch.Id == f.ChannelId && teams.Contains(ch.TeamId))
                || db.Conversations.IgnoreQueryFilters().Any(c => c.Id == f.ConversationId && (c.Type == ConversationType.ChannelThread
                    ? c.TeamId != null && teams.Contains(c.TeamId.Value)
                    : db.ConversationMembers.IgnoreQueryFilters().Any(cm => cm.ConversationId == c.Id && users.Contains(cm.UserId))))));
    }

    /// <summary>The recordings (deleted and expired ones too) that people or teams under a hold keep, by the chat of their call as for files (BUG-355).</summary>
    public static IQueryable<Recording> HeldRecordings(BlueChatDbContext db, Guid tenantId, IReadOnlyCollection<Guid> heldUsers, IReadOnlyCollection<Guid> heldTeams)
    {
        var (users, teams) = (heldUsers.ToList(), heldTeams.ToList());
        return db.Recordings.IgnoreQueryFilters().Where(r => r.TenantId == tenantId
            && db.Conversations.IgnoreQueryFilters().Any(c => c.Id == r.ConversationId && (c.Type == ConversationType.ChannelThread
                ? c.TeamId != null && teams.Contains(c.TeamId.Value)
                : db.ConversationMembers.IgnoreQueryFilters().Any(cm => cm.ConversationId == c.Id && users.Contains(cm.UserId)))));
    }

    /// <summary>Whether a hold of its organisation covers this recording now.</summary>
    public static async Task<bool> HoldsAsync(BlueChatDbContext db, Recording recording, DateTimeOffset now, CancellationToken ct)
    {
        var (users, teams) = Held(await db.LegalHolds.IgnoreQueryFilters().AsNoTracking()
            .Where(h => h.TenantId == recording.TenantId && h.DeletedAt == null).ToListAsync(ct), now);
        return (users.Count > 0 || teams.Count > 0) && await HeldRecordings(db, recording.TenantId, users, teams).AnyAsync(r => r.Id == recording.Id, ct);
    }

    /// <summary>Which of these files a hold of their organisation covers now.</summary>
    public static async Task<HashSet<Guid>> HeldAmongAsync(BlueChatDbContext db, Guid tenantId, IReadOnlyCollection<Guid> fileIds, DateTimeOffset now, CancellationToken ct)
    {
        var (users, teams) = Held(await db.LegalHolds.IgnoreQueryFilters().AsNoTracking().Where(h => h.TenantId == tenantId && h.DeletedAt == null).ToListAsync(ct), now);
        if (users.Count == 0 && teams.Count == 0)
        {
            return [];
        }

        var ids = fileIds.ToList();
        return [.. await HeldFiles(db, tenantId, users, teams).Where(f => ids.Contains(f.Id)).Select(f => f.Id).ToListAsync(ct)];
    }

    public static (HashSet<Guid> Users, HashSet<Guid> Teams) Held(IEnumerable<LegalHold> holds, DateTimeOffset now)
    {
        var users = new HashSet<Guid>();
        var teams = new HashSet<Guid>();
        foreach (var hold in holds.Where(h => h.ReleasedAt is null || h.ReleasedAt + DelayHold > now))
        {
            users.UnionWith(JsonSerializer.Deserialize<List<Guid>>(hold.UserIds) ?? []);
            teams.UnionWith(JsonSerializer.Deserialize<List<Guid>>(hold.TeamIds) ?? []);
        }

        return (users, teams);
    }
}

/// <summary>
/// Removes messages past their organisation's retention (T-250, docs/00 D57): body, card, mentions, forwarded copies and every
/// earlier version go for good; the row stays (sequence numbers stay whole) marked purged and deleted, so readers no longer
/// see the message. Files shared in chats or channels go the same way when a policy names them: the stored bytes are deleted
/// and the file is gone from the message, the Files lists and downloads. Messages and files in a chat a held person is or was
/// in, or in a held team's channels, are never removed (T-251).
/// </summary>
public sealed class RetentionSweep(BlueChatDbContext db, ITenantContext tenant, Chat.IMessageStore store, IServiceScopeFactory scopes, ILogger<RetentionSweep> log,
    Storage.IObjectStore objects, Configuration.BcSettings settings)
{
    public const int BatchSize = 500;

    /// <summary>One pass over every organisation with a policy; returns how many messages were removed.</summary>
    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        var tenants = await db.RetentionPolicies.IgnoreQueryFilters().Where(p => p.DeletedAt == null && p.Enabled).Select(p => p.TenantId).Distinct().ToListAsync(ct);
        var removed = 0;
        foreach (var tenantId in tenants)
        {
            // A unit of work acts for one organisation: each gets its own scope.
            await using var scope = scopes.CreateAsyncScope();
            removed += await scope.ServiceProvider.GetRequiredService<RetentionSweep>().SweepAsync(tenantId, now, ct);
        }

        if (removed > 0)
        {
            log.LogInformation("Retention removed {Count} messages", removed);
        }

        return removed;
    }

    private async Task<int> SweepAsync(Guid tenantId, DateTimeOffset now, CancellationToken ct)
    {
        tenant.Set(tenantId, null);
        var removed = 0;
        var policies = await db.RetentionPolicies.AsNoTracking().ToListAsync(ct);
        var (heldUsers, heldTeams) = RetentionRules.Held(await db.LegalHolds.AsNoTracking().ToListAsync(ct), now);
        foreach (var job in await RetentionRules.PlanAsync(db, tenantId, policies, ct))
        {
            if (RetentionRules.OfFiles(job.Location))
            {
                removed += await RemoveFilesAsync(tenantId, job, heldUsers, heldTeams, now, ct);
                continue;
            }

            int batch;
            do
            {
                var ids = await RetentionRules.Candidates(db, tenantId, job, heldUsers, heldTeams, now).OrderBy(m => m.CreatedAt).Select(m => m.Id)
                    .Take(BatchSize).ToListAsync(ct);
                batch = ids.Count;
                if (batch > 0)
                {
                    await store.PurgeAsync(tenantId, ids, now, ct);
                }

                removed += batch;
            }
            while (batch == BatchSize);
        }

        await RemoveWordsBesideAsync(tenantId, ct);
        return removed;
    }

    /// <summary>The words kept beside a removed message go with it (BUG-340): a poll's question, answers and votes, a post's subject. Asked of
    /// every removed message, so that a pass cut short, or one from before this was done, leaves nothing for good.</summary>
    private async Task RemoveWordsBesideAsync(Guid tenantId, CancellationToken ct)
    {
        var purged = db.Messages.IgnoreQueryFilters().Where(m => m.TenantId == tenantId && m.PurgedAt != null);
        var polls = db.Polls.IgnoreQueryFilters().Where(p => p.TenantId == tenantId && purged.Any(m => m.Id == p.MessageId));
        await db.PollVotes.IgnoreQueryFilters().Where(v => v.TenantId == tenantId && polls.Any(p => p.Id == v.PollId)).ExecuteDeleteAsync(ct);
        await polls.ExecuteDeleteAsync(ct);
        await db.Conversations.IgnoreQueryFilters()
            .Where(c => c.TenantId == tenantId && c.Type == ConversationType.ChannelThread && c.Title != null && purged.Any(m => m.ConversationId == c.Id && m.Sequence == 1))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Title, (string?)null), ct);
    }

    private async Task<int> RemoveFilesAsync(Guid tenantId, RetentionJob job, HashSet<Guid> heldUsers, HashSet<Guid> heldTeams, DateTimeOffset now,
        CancellationToken ct)
    {
        var removed = 0;
        List<FileItem> batch;
        do
        {
            batch = await RetentionRules.FileCandidates(db, tenantId, job, heldUsers, heldTeams, now).OrderBy(f => f.CreatedAt).Take(BatchSize).ToListAsync(ct);
            foreach (var file in batch)
            {
                file.DeletedAt = now;
            }

            // The rows first: once marked, nobody is handed the file again, even if deleting the bytes fails and waits for the next pass.
            await db.SaveChangesAsync(ct);
            foreach (var file in batch)
            {
                await objects.DeleteAsync(settings.FilesBucket, file.ObjectKey, ct);
                if (file.HasPreview)
                {
                    await objects.DeleteAsync(settings.FilesBucket, file.PreviewKey, ct);
                }
            }

            removed += batch.Count;
        }
        while (batch.Count == BatchSize);

        return removed;
    }
}

/// <summary>Runs the retention sweep every hour (Purview's own timer runs every 1–7 days).</summary>
public sealed class RetentionWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<RetentionWorker> log) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<RetentionSweep>().RunAsync(clock.GetUtcNow(), stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Retention pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
