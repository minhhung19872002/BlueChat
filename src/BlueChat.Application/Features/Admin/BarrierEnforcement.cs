using BlueChat.Application.Features.Chat;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Compliance;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Admin;

/// <summary>
/// Applies information barriers to what already exists (T-253, docs/00 D59), as Microsoft describes it: people whose
/// participation breaks a barrier are removed from group chats ("They can still see old conversations, but can't see or
/// participate in any new conversations with the group") and from teams. One-to-one chats only turn read-only, which the
/// send checks already do. Who goes is decided the same way every time: members are taken in the order they joined (team
/// owners first) and anyone blocked from someone already kept is removed.
/// </summary>
public sealed class BarrierEnforcement(BlueChatDbContext db, ICurrentUser currentUser, IMessageStore store, TeamAccess teams, TimeProvider clock)
{
    /// <summary>Removes the people barriers now keep apart; returns how many memberships ended.</summary>
    public async Task<int> ApplyAsync(CancellationToken ct)
    {
        // A fresh read: the caller has just changed segments or barriers.
        var blocked = await new InformationBarriers(db).BlockedAsync(ct);
        if (blocked.Count == 0)
        {
            return 0;
        }

        var people = blocked.Keys.ToList();
        return await GroupChatsAsync(blocked, people, ct) + await TeamsAsync(blocked, people, ct);
    }

    /// <summary>Members to remove, from an ordered list: each is kept unless blocked from someone kept before.</summary>
    public static List<Guid> Conflicting(IEnumerable<Guid> ordered, IReadOnlyDictionary<Guid, HashSet<Guid>> blocked)
    {
        var kept = new List<Guid>();
        var removed = new List<Guid>();
        foreach (var user in ordered)
        {
            (blocked.TryGetValue(user, out var set) && kept.Any(set.Contains) ? removed : kept).Add(user);
        }

        return removed;
    }

    private async Task<int> GroupChatsAsync(IReadOnlyDictionary<Guid, HashSet<Guid>> blocked, List<Guid> people, CancellationToken ct)
    {
        var chats = await db.ConversationMembers.AsNoTracking()
            .Where(member => member.LeftAt == null && people.Contains(member.UserId))
            .Join(db.Conversations.Where(conversation => conversation.Type == ConversationType.Group), member => member.ConversationId, conversation => conversation.Id,
                (member, _) => member.ConversationId)
            .Distinct().ToListAsync(ct);
        var ended = 0;
        foreach (var chat in chats)
        {
            var members = await db.ConversationMembers.AsNoTracking().Where(member => member.ConversationId == chat && member.LeftAt == null)
                .OrderBy(member => member.JoinedAt).ThenBy(member => member.Role == ConversationMemberRole.Owner ? 0 : 1).ThenBy(member => member.Id)
                .Select(member => member.UserId).ToListAsync(ct);
            var removed = Conflicting(members, blocked);
            if (removed.Count == 0)
            {
                continue;
            }

            await store.StoreSystemAsync(chat, new SystemEvent(SystemEventTypes.MemberRemoved, currentUser.UserId, removed),
                async sequence =>
                {
                    // Read again under the store's lock: someone may have left meanwhile.
                    foreach (var member in (await GroupMembership.ActiveMembersAsync(db, chat, ct)).Where(member => removed.Contains(member.UserId)))
                    {
                        GroupMembership.End(member, sequence, clock);
                        ended++;
                    }
                }, ct);
        }

        return ended;
    }

    private async Task<int> TeamsAsync(IReadOnlyDictionary<Guid, HashSet<Guid>> blocked, List<Guid> people, CancellationToken ct)
    {
        var teamIds = await db.TeamMembers.AsNoTracking().Where(member => people.Contains(member.UserId)).Select(member => member.TeamId).Distinct().ToListAsync(ct);
        var ended = 0;
        foreach (var teamId in teamIds)
        {
            var removed = new List<Guid>();
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                await teams.LockAsync(teamId, ct);
                var members = await db.TeamMembers.Where(member => member.TeamId == teamId)
                    .OrderBy(member => member.Role == TeamMemberRole.Owner ? 0 : 1).ThenBy(member => member.CreatedAt).ThenBy(member => member.Id).ToListAsync(ct);
                var now = clock.GetUtcNow();
                foreach (var userId in Conflicting(members.Select(member => member.UserId), blocked))
                {
                    members.First(member => member.UserId == userId).DeletedAt = now;
                    await PrivateChannels.LeaveAllAsync(db, teamId, userId, now, ct, handOver: true);
                    await TeamTags.UntagAsync(db, teamId, userId, now, ct);
                    await teams.CloseChannelPostsAsync(teamId, userId, now, ct);
                    removed.Add(userId);
                }

                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }

            if (removed.Count > 0)
            {
                ended += removed.Count;
                await teams.PublishAsync(teamId, removed, ct);
            }
        }

        return ended;
    }
}
