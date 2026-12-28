using BlueChat.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BlueChat.Infrastructure.Persistence;

/// <summary>
/// Puts people into the private and shared channels whose owners asked for it (T-1033), in the same save as what brings them, whichever
/// handler makes it. Microsoft 365 roadmap, read 2026-12-28: 577174 "Workflow to automatically add tag members to relevant channels" and
/// 573452 "Onboarding workflow for new team members". Only coming in counts: someone taken out of the channel stays out until they get the
/// tag or join the team again, and losing the tag takes nobody out. Guests and bots do not come in as new members of the team. Runs
/// before <see cref="TeamChangeNotifications"/>, which tells applications of the channel's new people.
/// </summary>
public sealed class ChannelAutoMembers : SaveChangesInterceptor
{
    /// <summary>Microsoft Learn limits: 5 000 members per private channel (docs/doi-chieu-teams.md, Z6).</summary>
    public const int MaxMembers = 5_000;

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is BlueChatDbContext db)
        {
            await AddAsync(db, cancellationToken);
        }

        return result;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is BlueChatDbContext db)
        {
            AddAsync(db, CancellationToken.None).GetAwaiter().GetResult();
        }

        return result;
    }

    private static async Task AddAsync(BlueChatDbContext db, CancellationToken ct)
    {
        var joined = db.ChangeTracker.Entries<TeamMember>().Where(e => e.State == EntityState.Added && e.Entity.DeletedAt is null
            && e.Entity.Role != TeamMemberRole.Guest).Select(e => (e.Entity.TeamId, e.Entity.UserId)).ToList();
        var tagged = db.ChangeTracker.Entries<TeamTagMember>().Where(e => e.State == EntityState.Added && e.Entity.DeletedAt is null)
            .Select(e => (e.Entity.TagId, e.Entity.UserId)).ToList();
        if (joined.Count == 0 && tagged.Count == 0)
        {
            return;
        }

        var teams = joined.Select(j => j.TeamId).Distinct().ToList();
        var tags = tagged.Select(t => t.TagId).Distinct().ToList();
        var channels = await db.Channels.AsNoTracking()
            .Where(c => c.Type != ChannelType.Standard && c.ArchivedAt == null
                && ((c.AutoAddNewMembers && teams.Contains(c.TeamId)) || c.AutoAddTags.Any(tag => tags.Contains(tag))))
            .OrderBy(c => c.Id).Select(c => new { c.Id, c.TeamId, c.AutoAddNewMembers, c.AutoAddTags }).ToListAsync(ct);
        foreach (var channel in channels)
        {
            var wanted = tagged.Where(t => channel.AutoAddTags.Contains(t.TagId)).Select(t => t.UserId)
                .Concat(channel.AutoAddNewMembers ? joined.Where(j => j.TeamId == channel.TeamId).Select(j => j.UserId) : []).Distinct().ToList();
            await PutInAsync(db, channel.Id, channel.TeamId, wanted, ct);
        }
    }

    /// <summary>Adds those of <paramref name="wanted"/> who are not in the channel yet, while it has room. The caller saves.</summary>
    public static async Task PutInAsync(BlueChatDbContext db, Guid channelId, Guid teamId, IReadOnlyCollection<Guid> wanted, CancellationToken ct)
    {
        if (db.CurrentTenantId is { } tenantId && db.Database.CurrentTransaction is not null)
        {
            // The lock of the channel's own member list: an owner adding the same person now waits for this.
            await UserLock.AcquireAsync(db, tenantId, channelId, "private-channel", ct);
        }

        var inside = (await db.ChannelMembers.AsNoTracking().Where(m => m.ChannelId == channelId).Select(m => m.UserId).ToListAsync(ct)).ToHashSet();
        // Added or let in again (PrivateChannels.ReturnAsync) in this very save.
        inside.UnionWith(db.ChangeTracker.Entries<ChannelMember>().Where(e => e.State is EntityState.Added or EntityState.Modified
                && e.Entity.ChannelId == channelId && e.Entity.DeletedAt is null)
            .Select(e => e.Entity.UserId));
        var missing = wanted.Where(id => !inside.Contains(id)).ToList();
        var people = missing.Count == 0 ? [] : await db.Users.AsNoTracking().Where(u => missing.Contains(u.Id) && u.Status == UserStatus.Active
                && u.ExternalTenantId == null && u.BotId == null && u.ApplicationClientId == null)
            .OrderBy(u => u.Id).Select(u => u.Id).Take(Math.Max(0, MaxMembers - inside.Count)).ToListAsync(ct);
        foreach (var userId in people)
        {
            db.ChannelMembers.Add(new ChannelMember { ChannelId = channelId, TeamId = teamId, UserId = userId });
        }
    }
}
