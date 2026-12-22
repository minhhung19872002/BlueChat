using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Presence;

/// <summary>
/// Whether someone is in Do not disturb, and for whom it does not count (T-891). Microsoft Learn presence-admins (updated 2026-12-09,
/// read 2026-12-22): "Users receive calls in all presence states except for Do not disturb, in which case incoming calls go to
/// voicemail."; of the priority access list, "Even if the user is in a Do not disturb state, the user still receives calls from these
/// people.". Sharing their screen puts people in it too, unless they turned that off (T-892).
/// </summary>
public static class DoNotDisturb
{
    /// <summary>True when notifications and calls from <paramref name="actorId"/> (null: nobody in particular) are held. Read in the
    /// person's own organisation whatever tenant is current.</summary>
    public static async Task<bool> HoldsAsync(BlueChatDbContext db, Guid tenantId, Guid userId, Guid? actorId, DateTimeOffset now, CancellationToken ct)
    {
        var set = await db.PresenceSettings.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(item => item.TenantId == tenantId && item.UserId == userId && item.DeletedAt == null, ct);
        // A status set by hand is the one that counts, also while presenting (BUG-149).
        var chosen = set?.Status is not null && (set.StatusUntil is null || set.StatusUntil > now) ? set.Status : null;
        var on = chosen is null ? await PresentingAsync(db, tenantId, userId, ct) : chosen == PresenceAvailability.DoNotDisturb;
        return on && (actorId is not { } actor || set is null || !(JsonSerializer.Deserialize<List<Guid>>(set.PriorityAccess) ?? []).Contains(actor));
    }

    private static async Task<bool> PresentingAsync(BlueChatDbContext db, Guid tenantId, Guid userId, CancellationToken ct) =>
        await db.CallAttendance.IgnoreQueryFilters().AsNoTracking().AnyAsync(a => a.TenantId == tenantId && a.UserId == userId && a.DeletedAt == null
            && a.LeftAt == null && a.Presenting && db.Calls.IgnoreQueryFilters().Any(c => c.Id == a.CallId && c.State != CallState.Ended), ct)
        && !StaysAvailableWhenSharing(await db.UserSettings.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.UserId == userId && s.DeletedAt == null).Select(s => s.Settings).FirstOrDefaultAsync(ct));

    /// <summary>"Set my status to Do not disturb when I'm sharing my screen" (T-892; Microsoft Support "Change your status in Microsoft
    /// Teams", read 2026-12-22) turned off in the person's settings; it is on by default.</summary>
    public static bool StaysAvailableWhenSharing(string? settingsJson)
    {
        if (settingsJson is null)
        {
            return false;
        }

        using var doc = JsonDocument.Parse(settingsJson);
        return doc.RootElement.TryGetProperty("doNotDisturbWhenSharing", out var value) && value.ValueKind == JsonValueKind.False;
    }
}
