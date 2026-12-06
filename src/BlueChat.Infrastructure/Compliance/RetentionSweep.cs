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
        foreach (var location in new[] { RetentionLocations.Chats, RetentionLocations.ChannelMessages })
        {
            if (RetentionRules.RemoveAfterDays(policies, location) is not { } days)
            {
                continue;
            }

            var cutoff = now.AddDays(-days);
            int batch;
            do
            {
                batch = await RemoveBatchAsync(location, cutoff, heldUsers, heldTeams, now, ct);
                removed += batch;
            }
            while (batch == BatchSize);
        }

        return removed;
    }

    private async Task<int> RemoveBatchAsync(RetentionLocations location, DateTimeOffset cutoff, HashSet<Guid> heldUsers, HashSet<Guid> heldTeams,
        DateTimeOffset now, CancellationToken ct)
    {
        var channel = location == RetentionLocations.ChannelMessages;
        var users = heldUsers.ToList();
        var teams = heldTeams.ToList();
        // Deleted messages too (retention covers what people deleted); the message filter hides those, so it is bypassed with the tenant kept.
        var currentTenant = tenant.TenantId!.Value;
        var ids = await (from m in db.Messages.IgnoreQueryFilters()
                         join c in db.Conversations.IgnoreQueryFilters() on m.ConversationId equals c.Id
                         where m.TenantId == currentTenant && m.PurgedAt == null && m.Kind == MessageKind.Text && m.CreatedAt < cutoff
                               && (channel ? c.Type == ConversationType.ChannelThread : c.Type != ConversationType.ChannelThread)
                               && !(channel && c.TeamId != null && teams.Contains(c.TeamId.Value))
                               && !(!channel && db.ConversationMembers.IgnoreQueryFilters().Any(cm => cm.ConversationId == c.Id && users.Contains(cm.UserId)))
                         orderby m.CreatedAt
                         select m.Id).Take(BatchSize).ToListAsync(ct);
        if (ids.Count == 0)
        {
            return 0;
        }

        await store.PurgeAsync(currentTenant, ids, now, ct);
        return ids.Count;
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
