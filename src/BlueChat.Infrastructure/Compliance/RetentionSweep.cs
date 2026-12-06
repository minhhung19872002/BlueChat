using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Compliance;

/// <summary>When messages of a location become removable under an organisation's policies, or never.</summary>
/// <summary>One removal pass: a location, its period, and either the conversations it is limited to or those it leaves to
/// scoped policies (their people's chats, their teams' channels).</summary>
public sealed record RetentionJob(RetentionLocations Location, int Days, IReadOnlyList<Guid>? Conversations, IReadOnlyList<Guid> ExceptUsers,
    IReadOnlyList<Guid> ExceptTeams);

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
        foreach (var location in new[] { RetentionLocations.Chats, RetentionLocations.ChannelMessages })
        {
            var channel = location == RetentionLocations.ChannelMessages;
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

            // The conversations a scoped policy reaches, each with the policies that apply to it.
            var reached = channel
                ? (await db.Conversations.IgnoreQueryFilters().Where(c => c.TenantId == tenantId && c.Type == ConversationType.ChannelThread
                        && c.TeamId != null && scopedTeams.Contains(c.TeamId.Value)).Select(c => new { c.Id, Key = c.TeamId!.Value }).ToListAsync(ct))
                    .GroupBy(c => c.Id).Select(g => (Id: g.Key, Keys: g.Select(x => x.Key).ToHashSet())).ToList()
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
                    jobs.Add(new RetentionJob(location, scopedDays, group.Select(c => c.Id).ToList(), [], []));
                }
            }
        }

        return jobs;
    }

    /// <summary>The messages a job removes now: text messages older than its period, not purged yet, outside every hold.</summary>
    public static IQueryable<ChatMessage> Candidates(BlueChatDbContext db, Guid tenantId, RetentionJob job, IReadOnlyCollection<Guid> heldUsers,
        IReadOnlyCollection<Guid> heldTeams, DateTimeOffset now)
    {
        var channel = job.Location == RetentionLocations.ChannelMessages;
        var cutoff = now.AddDays(-job.Days);
        var users = heldUsers.Concat(job.ExceptUsers).ToList();
        var teams = heldTeams.Concat(job.ExceptTeams).ToList();
        var only = job.Conversations?.ToList();
        return from m in db.Messages.IgnoreQueryFilters()
               join c in db.Conversations.IgnoreQueryFilters() on m.ConversationId equals c.Id
               where m.TenantId == tenantId && m.PurgedAt == null && m.Kind == MessageKind.Text && m.CreatedAt < cutoff
                     && (channel ? c.Type == ConversationType.ChannelThread : c.Type != ConversationType.ChannelThread)
                     && (only == null || only.Contains(c.Id))
                     && !(channel && c.TeamId != null && teams.Contains(c.TeamId.Value))
                     && !(!channel && db.ConversationMembers.IgnoreQueryFilters().Any(cm => cm.ConversationId == c.Id && users.Contains(cm.UserId)))
                     && !(only != null && channel && c.TeamId != null && heldTeams.Contains(c.TeamId.Value))
               select m;
    }

    public static (HashSet<Guid> Users, HashSet<Guid> Teams) Held(IEnumerable<LegalHold> holds)
    {
        var users = new HashSet<Guid>();
        var teams = new HashSet<Guid>();
        foreach (var hold in holds.Where(h => h.ReleasedAt is null))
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
/// see the message. Messages in a chat a held person is or was in, or in a held team's channels, are never removed (T-251).
/// </summary>
public sealed class RetentionSweep(BlueChatDbContext db, ITenantContext tenant, Chat.IMessageStore store, IServiceScopeFactory scopes, ILogger<RetentionSweep> log)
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
        var (heldUsers, heldTeams) = RetentionRules.Held(await db.LegalHolds.AsNoTracking().ToListAsync(ct));
        foreach (var job in await RetentionRules.PlanAsync(db, tenantId, policies, ct))
        {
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
