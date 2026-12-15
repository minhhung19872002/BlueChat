using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>
/// Supervised chats (T-673; Microsoft Learn "Use supervised chats", updated 2026-10-08, read 2026-12-15): once the organisation turns them on,
/// each person's chat permission role decides whom they start chats with — Full "can start chats with any user", Limited "can start chats with
/// any full or limited users but can't start chats with restricted users", Restricted "can only start chats with users who have full
/// permissions" — and supervisors stay: "supervisors aren't allowed to leave chats and other participants aren't allowed to remove them".
/// "These limitations are only applied to new private chats that are created after supervised chat has been fully enabled."
/// </summary>
public sealed class SupervisedChats(BlueChatDbContext db, IPolicyResolver policies)
{
    /// <summary>Whether a chat started now is supervised.</summary>
    public Task<bool> OnAsync(CancellationToken ct) => policies.ChatsSupervisedAsync(ct);

    /// <summary>"Roles can't be assigned to guests in your tenant. Guests are assigned the limited role."</summary>
    public async Task<ChatPermissionRole> RoleAsync(Guid userId, CancellationToken ct) =>
        await policies.GuestAsync(userId, ct) is not null ? ChatPermissionRole.Limited : (await policies.MessagingAsync(userId, ct)).ChatPermissionRole;

    private async Task<Dictionary<Guid, ChatPermissionRole>> RolesAsync(IEnumerable<Guid> userIds, CancellationToken ct)
    {
        var roles = new Dictionary<Guid, ChatPermissionRole>();
        foreach (var id in userIds.Distinct())
        {
            roles[id] = await RoleAsync(id, ct);
        }

        return roles;
    }

    /// <summary>A new chat between <paramref name="starter"/> and <paramref name="others"/>, while chats are supervised.</summary>
    public async Task RequireMayStartAsync(Guid starter, IReadOnlyCollection<Guid> others, CancellationToken ct)
    {
        var role = await RoleAsync(starter, ct);
        if (role == ChatPermissionRole.Full)
        {
            return;
        }

        var roles = await RolesAsync(others, ct);
        var allowed = role == ChatPermissionRole.Restricted
            ? roles.Values.All(r => r == ChatPermissionRole.Full)
            : roles.Values.All(r => r != ChatPermissionRole.Restricted);
        if (!allowed)
        {
            throw AppException.Forbidden("chat_supervision_blocked");
        }
    }

    /// <summary>
    /// Adding people to a supervised chat: only while someone with full permissions is in it ("Once the original supervisor is removed, new
    /// participants can't be added"); a restricted person brought in only by someone with full permissions, and a restricted person brings in
    /// only such people.
    /// </summary>
    public async Task RequireMayAddAsync(Conversation conversation, Guid adder, IReadOnlyCollection<Guid> members, IReadOnlyCollection<Guid> added,
        CancellationToken ct)
    {
        if (!conversation.Supervised)
        {
            return;
        }

        var activeMembers = await db.Users.AsNoTracking().Where(u => members.Contains(u.Id) && u.Status == UserStatus.Active).Select(u => u.Id).ToListAsync(ct);
        var present = await RolesAsync(activeMembers, ct);
        if (!present.ContainsValue(ChatPermissionRole.Full))
        {
            throw AppException.Forbidden("chat_supervisor_missing");
        }

        var adderRole = await RoleAsync(adder, ct);
        var newcomers = await RolesAsync(added, ct);
        if ((adderRole == ChatPermissionRole.Restricted && newcomers.Values.Any(r => r != ChatPermissionRole.Full))
            || (adderRole != ChatPermissionRole.Full && newcomers.ContainsValue(ChatPermissionRole.Restricted)))
        {
            throw AppException.Forbidden("chat_supervision_blocked");
        }
    }

    /// <summary>A supervisor (someone with full permissions) neither leaves nor is removed from a supervised chat that has a restricted person in it.</summary>
    public async Task RequireMayGoAsync(Conversation conversation, Guid leaving, IReadOnlyCollection<Guid> members, CancellationToken ct)
    {
        if (!conversation.Supervised || await RoleAsync(leaving, ct) != ChatPermissionRole.Full)
        {
            return;
        }

        var others = await RolesAsync(members.Where(id => id != leaving), ct);
        if (others.ContainsValue(ChatPermissionRole.Restricted))
        {
            throw AppException.Forbidden("chat_supervisor_stays");
        }
    }
}
