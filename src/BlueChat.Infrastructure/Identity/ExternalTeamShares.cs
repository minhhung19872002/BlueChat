using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Identity;

/// <summary>
/// A shared channel shared with a team of another organisation (T-073, docs/00 D92): that team's people are in the channel as stand-ins, each
/// with a channel membership that names the share. <see cref="SyncAsync"/> brings one person's memberships in line with the teams they are in
/// at home: called whenever they come through the host, list their channels, and when a share is approved. It runs in a unit of work of the
/// host organisation.
/// </summary>
public static class ExternalTeamShares
{
    /// <summary>The person's stand-in in the host (created when a share now lets them in), or null when they have none and no share does.</summary>
    public static async Task<Guid?> SyncAsync(BlueChatDbContext db, Guid hostId, Guid homeId, string subject, DateTimeOffset now, CancellationToken ct)
    {
        var standIn = await db.Users.IgnoreQueryFilters()
            .FirstOrDefaultAsync(u => u.TenantId == hostId && u.BlueIdUserId == subject && u.DeletedAt == null, ct);
        if (standIn is not null && standIn.ExternalTenantId != homeId)
        {
            // The host's own member or guest with this BlueID account: never stood in for.
            return null;
        }

        var person = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(u => u.TenantId == homeId && u.BlueIdUserId == subject && u.ExternalTenantId == null && !u.IsGuest
                && u.DeletedAt == null && u.Status == UserStatus.Active, ct);
        var teams = person is null ? []
            : await db.TeamMembers.IgnoreQueryFilters()
                .Where(m => m.TenantId == homeId && m.UserId == person.Id && m.DeletedAt == null
                    && db.Teams.IgnoreQueryFilters().Any(t => t.Id == m.TeamId && t.DeletedAt == null))
                .Select(m => m.TeamId).ToListAsync(ct);
        var entitled = await db.ChannelExternalShares.IgnoreQueryFilters()
            .Where(s => s.TenantId == hostId && s.PartnerTenantId == homeId && s.DeletedAt == null && s.Status == ChannelShareStatus.Active
                && s.PartnerTeamId != null && teams.Contains(s.PartnerTeamId.Value)
                && db.Channels.IgnoreQueryFilters().Any(c => c.Id == s.ChannelId && c.DeletedAt == null))
            .Select(s => new { s.Id, s.ChannelId, s.TeamId }).ToListAsync(ct);
        if (standIn is null)
        {
            if (entitled.Count == 0)
            {
                return null;
            }

            standIn = new UserCache { TenantId = hostId, BlueIdUserId = subject, DisplayName = person!.DisplayName, Email = person.Email, ExternalTenantId = homeId };
            db.Users.Add(standIn);
        }

        var current = await db.ChannelMembers.IgnoreQueryFilters()
            .Where(m => m.TenantId == hostId && m.UserId == standIn.Id && m.DeletedAt == null).ToListAsync(ct);
        foreach (var gone in current.Where(m => m.ExternalShareId is { } share && entitled.All(e => e.Id != share)))
        {
            gone.DeletedAt = now;
        }

        foreach (var share in entitled.Where(e => current.All(m => m.ChannelId != e.ChannelId || m.DeletedAt != null)))
        {
            db.ChannelMembers.Add(new ChannelMember { TenantId = hostId, ChannelId = share.ChannelId, TeamId = share.TeamId, UserId = standIn.Id, ExternalShareId = share.Id });
        }

        await db.SaveChangesAsync(ct);
        return standIn.Id;
    }
}
