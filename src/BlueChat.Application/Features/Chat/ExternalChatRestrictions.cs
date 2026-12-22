using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>
/// Turning on the organisation's external access restrictions for chat participants (T-831; Message Center MC1423114, updated 2026-08-04)
/// also takes out those not allowed: "Those users are automatically removed from existing active federated group chats that include external
/// participants"; "Automatic participant removal applies only to active group chats (a chat that has had a message sent within the previous
/// two hours)"; "The user who initiated the chat is never automatically removed." The other organisation's copy follows through the relay.
/// </summary>
public sealed class ExternalChatRestrictions(BlueChatDbContext db, ICurrentUser currentUser, IMessageStore store, IPolicyResolver policies,
    ExternalChatRelay relay, TimeProvider clock)
{
    public static readonly TimeSpan ActiveWithin = TimeSpan.FromHours(2);

    /// <summary>Removes the people the restriction keeps out; returns how many memberships ended.</summary>
    public async Task<int> ApplyAsync(CancellationToken ct)
    {
        var since = clock.GetUtcNow() - ActiveWithin;
        var chats = await db.Conversations.AsNoTracking()
            .Where(c => c.Type == ConversationType.Group && c.FederationId != null && c.LastMessageAt >= since
                && db.ConversationMembers.Any(m => m.ConversationId == c.Id && m.LeftAt == null && db.Users.Any(u => u.Id == m.UserId && u.ExternalTenantId != null)))
            .Select(c => c.Id).ToListAsync(ct);
        var ended = 0;
        foreach (var chat in chats)
        {
            var ours = await db.ConversationMembers.AsNoTracking()
                .Where(m => m.ConversationId == chat && m.LeftAt == null && m.Role != ConversationMemberRole.Owner
                    && db.Users.Any(u => u.Id == m.UserId && u.ExternalTenantId == null))
                .Select(m => m.UserId).ToListAsync(ct);
            var outside = await db.Users.AsNoTracking().Where(u => u.ExternalTenantId != null
                && db.ConversationMembers.Any(m => m.ConversationId == chat && m.UserId == u.Id && m.LeftAt == null)).Select(u => u.Email).ToListAsync(ct);
            var removed = new List<Guid>();
            foreach (var userId in ours)
            {
                var policy = await policies.ExternalAccessAsync(userId, ct);
                if (!outside.All(policy.Allows))
                {
                    removed.Add(userId);
                }
            }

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
            await relay.RosterAsync(chat, add: [], remove: [], ct);
        }

        return ended;
    }
}
