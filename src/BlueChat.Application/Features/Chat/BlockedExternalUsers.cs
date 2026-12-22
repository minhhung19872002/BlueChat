using System.Net.Mail;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>
/// People of other organisations this one blocks (T-899; Microsoft Learn "Manage external meetings and chat", updated 2026-08-07, read
/// 2026-12-22): "If a user is added to the blocklist, your organization can't have 1:1 and group chats with these users. If chats already
/// exist before a user is added to the blocklist, the blocked user is removed from the chat. This feature is turned off by default.";
/// "A maximum of 200 users can be entered in this list."
/// </summary>
public sealed record BlockedExternalUsersDto(bool Enabled, IReadOnlyList<string> Addresses);

public sealed record GetBlockedExternalUsers : IRequest<BlockedExternalUsersDto>;

/// <summary>Sets the whole list.</summary>
public sealed record SetBlockedExternalUsers(bool Enabled, IReadOnlyList<string> Addresses) : IRequest<BlockedExternalUsersDto>;

public sealed class SetBlockedExternalUsersValidator : AbstractValidator<SetBlockedExternalUsers>
{
    public const int Max = 200;

    public SetBlockedExternalUsersValidator()
    {
        RuleFor(r => r.Addresses).NotNull().Must(list => list.Count <= Max).WithErrorCode("blocked_users_too_many");
        RuleForEach(r => r.Addresses).Must(a => a is { Length: <= 320 } && MailAddress.TryCreate(a.Trim(), out var parsed) && parsed.Address == a.Trim())
            .WithErrorCode("external_address_invalid");
    }
}

public static class ExternalBlocklist
{
    public static string Normalize(string address) => address.Trim().ToLowerInvariant();

    /// <summary>Whether the organisation blocks the person with this address.</summary>
    public static async Task<bool> BlocksAsync(BlueChatDbContext db, Guid tenantId, string? address, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return false;
        }

        var wanted = Normalize(address);
        return await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(t => t.Id == tenantId && t.BlockExternalUsers && t.BlockedExternalUsers.Contains(wanted), ct);
    }

    /// <summary>Whether either of two people's organisations blocks the other person.</summary>
    public static async Task<bool> BetweenAsync(BlueChatDbContext db, Guid tenantA, string? addressA, Guid tenantB, string? addressB, CancellationToken ct) =>
        await BlocksAsync(db, tenantA, addressB, ct) || await BlocksAsync(db, tenantB, addressA, ct);
}

public sealed class GetBlockedExternalUsersHandler(BlueChatDbContext db) : IRequestHandler<GetBlockedExternalUsers, BlockedExternalUsersDto>
{
    public async Task<BlockedExternalUsersDto> Handle(GetBlockedExternalUsers request, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().Select(t => new { t.BlockExternalUsers, t.BlockedExternalUsers }).FirstAsync(ct);
        return new(tenant.BlockExternalUsers, tenant.BlockedExternalUsers);
    }
}

public sealed class SetBlockedExternalUsersHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, IMessageStore store,
    ExternalChatRelay relay, TimeProvider clock) : IRequestHandler<SetBlockedExternalUsers, BlockedExternalUsersDto>
{
    public async Task<BlockedExternalUsersDto> Handle(SetBlockedExternalUsers request, CancellationToken ct)
    {
        var tenant = await db.Tenants.IgnoreQueryFilters().SingleAsync(t => t.Id == currentUser.TenantId, ct);
        var addresses = request.Addresses.Select(ExternalBlocklist.Normalize).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (tenant.BlockExternalUsers != request.Enabled || !tenant.BlockedExternalUsers.SequenceEqual(addresses))
        {
            var before = new { enabled = tenant.BlockExternalUsers, addresses = tenant.BlockedExternalUsers };
            tenant.BlockExternalUsers = request.Enabled;
            tenant.BlockedExternalUsers = addresses;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("external.blocked_users", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "tenant",
                EntityId: tenant.Id.ToString(), OldValueJson: JsonSerializer.Serialize(before),
                NewValueJson: JsonSerializer.Serialize(new { enabled = request.Enabled, addresses })), ct);
        }

        if (request.Enabled && addresses.Count > 0)
        {
            await RemoveFromGroupsAsync(addresses, ct);
        }

        return new BlockedExternalUsersDto(request.Enabled, addresses);
    }

    /// <summary>Takes the blocked people out of the group chats they are in; their organisation's copies follow through the relay. A
    /// one-on-one chat stays to read, and nothing more is sent in it.</summary>
    private async Task RemoveFromGroupsAsync(List<string> addresses, CancellationToken ct)
    {
        var rows = await (from m in db.ConversationMembers.AsNoTracking()
                          join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                          join c in db.Conversations.AsNoTracking() on m.ConversationId equals c.Id
                          where m.LeftAt == null && c.Type == ConversationType.Group && c.FederationId != null && u.ExternalTenantId != null
                              && u.Email != null && addresses.Contains(u.Email.ToLower())
                          select new { m.ConversationId, m.UserId, u.BlueIdUserId }).ToListAsync(ct);
        foreach (var chat in rows.GroupBy(r => r.ConversationId))
        {
            var people = chat.Select(r => r.UserId).ToList();
            await store.StoreSystemAsync(chat.Key, new SystemEvent(SystemEventTypes.MemberRemoved, currentUser.UserId, people),
                async sequence =>
                {
                    foreach (var member in (await GroupMembership.ActiveMembersAsync(db, chat.Key, ct)).Where(member => people.Contains(member.UserId)))
                    {
                        GroupMembership.End(member, sequence, clock);
                    }
                }, ct);
            await relay.RosterAsync(chat.Key, add: [], remove: chat.Select(r => r.BlueIdUserId).ToList(), ct);
        }
    }
}
