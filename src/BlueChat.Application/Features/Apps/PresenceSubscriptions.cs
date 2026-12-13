using System.Text.Json;
using BlueChat.Application.Features.Presence;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Presence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Apps;

/// <summary>
/// Presence change notifications (D90). Presence changes by itself as well as by hand (a device goes idle or quiet, a call or a
/// meeting starts or ends, a status or out of office runs out), so the people watched are looked at every few seconds and what each
/// subscription was last told is compared: only a change of availability or activity is queued.
/// </summary>
public sealed class PresenceChangeWatch(BlueChatDbContext db, JobIdentity identity, PresenceStore store, TimeProvider clock)
{
    public async Task<IReadOnlyList<Guid>> TenantsAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return await db.ChangeSubscriptions.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.DeletedAt == null && s.PresenceOf != null && s.ExpiresAt > now).Select(s => s.TenantId).Distinct().ToListAsync(ct);
    }

    /// <summary>Looks at one organisation's watched people; true when something was queued.</summary>
    public async Task<bool> RunAsync(Guid tenantId, CancellationToken ct)
    {
        if (await identity.ActForTenantAsync(tenantId, ct) != ResolveFailure.None)
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var subscriptions = await db.ChangeSubscriptions.Where(s => s.PresenceOf != null && s.ExpiresAt > now).ToListAsync(ct);
        var watched = subscriptions.ToDictionary(s => s.Id, s => s.PresenceOf!.Split(',').Select(Guid.Parse).ToList());
        var shown = await PresenceGraph.SnapshotAsync(db, store, tenantId, watched.Values.SelectMany(ids => ids).Distinct().ToList(), now, ct);
        var queued = false;
        foreach (var subscription in subscriptions)
        {
            var seen = subscription.PresenceSeen is null ? [] : JsonSerializer.Deserialize<Dictionary<Guid, string>>(subscription.PresenceSeen) ?? [];
            var next = new Dictionary<Guid, string>();
            foreach (var id in watched[subscription.Id])
            {
                if (!shown.TryGetValue(id, out var current))
                {
                    continue;
                }

                next[id] = current;
                if (seen.TryGetValue(id, out var before) && before != current)
                {
                    db.ChangeNotifications.Add(new ChangeNotification
                    {
                        TenantId = tenantId, SubscriptionId = subscription.Id, ChangeType = "updated", Resource = $"/communications/presences/{id}",
                        MemberUserId = id, DueAt = now,
                    });
                    queued = true;
                }
            }

            var json = JsonSerializer.Serialize(next);
            if (json != subscription.PresenceSeen)
            {
                subscription.PresenceSeen = json;
            }
        }

        await db.SaveChangesAsync(ct);
        return queued;
    }
}
