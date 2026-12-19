using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>
/// Priority account chat control (T-743; Microsoft Learn "Block incoming chats from people inside your organization", updated 2026-02-04):
/// "The messaging setting and the messaging policy must both be enabled for a user to be able to block new incoming chats."
/// </summary>
public static class PriorityChatControl
{
    /// <summary>Whether <paramref name="userId"/> of the current organisation may block new one-on-one chats from colleagues.</summary>
    public static async Task<bool> OnForAsync(BlueChatDbContext db, IPolicyResolver policies, Guid userId, CancellationToken ct) =>
        (await policies.MessagingAsync(userId, ct)).AllowPriorityAccountChatControl
        && await db.Tenants.AsNoTracking().Select(t => t.PriorityChatControl).FirstOrDefaultAsync(ct);
}

/// <summary>The organisation's messaging settings (Teams admin center > Messaging > Messaging settings).</summary>
public sealed record MessagingSettingsDto(bool PriorityAccountChatControl);

public sealed record GetMessagingSettings : IRequest<MessagingSettingsDto>;

public sealed record SetMessagingSettings(bool PriorityAccountChatControl) : IRequest<MessagingSettingsDto>;

public sealed class GetMessagingSettingsHandler(BlueChatDbContext db) : IRequestHandler<GetMessagingSettings, MessagingSettingsDto>
{
    public async Task<MessagingSettingsDto> Handle(GetMessagingSettings request, CancellationToken ct) =>
        new(await db.Tenants.AsNoTracking().Select(t => t.PriorityChatControl).FirstOrDefaultAsync(ct));
}

public sealed class SetMessagingSettingsHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit) : IRequestHandler<SetMessagingSettings, MessagingSettingsDto>
{
    public async Task<MessagingSettingsDto> Handle(SetMessagingSettings request, CancellationToken ct)
    {
        var tenant = await db.Tenants.IgnoreQueryFilters().SingleAsync(item => item.Id == currentUser.TenantId, ct);
        if (tenant.PriorityChatControl != request.PriorityAccountChatControl)
        {
            var before = tenant.PriorityChatControl;
            tenant.PriorityChatControl = request.PriorityAccountChatControl;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("messaging.settings", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "tenant",
                EntityId: tenant.Id.ToString(), OldValueJson: JsonSerializer.Serialize(new { priorityAccountChatControl = before }),
                NewValueJson: JsonSerializer.Serialize(new { priorityAccountChatControl = request.PriorityAccountChatControl })), ct);
        }

        return new MessagingSettingsDto(tenant.PriorityChatControl);
    }
}
