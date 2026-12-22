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
/// <para><c>NamePronunciation</c> (T-751): people may record how they say their name for their profile card.</para>
/// <para><c>ExternalChatParticipantRestrictions</c> (T-831): see <see cref="Tenant.ExternalChatParticipantRestrictions"/>.</para>
/// <para><c>PresencePrivacyMode</c> (T-896): see <see cref="Tenant.PresencePrivacyMode"/>.</para>
public sealed record MessagingSettingsDto(bool PriorityAccountChatControl, bool NamePronunciation = true, bool ChannelEmail = true,
    bool ExternalChatParticipantRestrictions = false, bool PresencePrivacyMode = false);

public sealed record GetMessagingSettings : IRequest<MessagingSettingsDto>;

public sealed record SetMessagingSettings(bool PriorityAccountChatControl, bool? NamePronunciation = null, bool? ChannelEmail = null,
    bool? ExternalChatParticipantRestrictions = null, bool? PresencePrivacyMode = null) : IRequest<MessagingSettingsDto>;

public sealed class GetMessagingSettingsHandler(BlueChatDbContext db) : IRequestHandler<GetMessagingSettings, MessagingSettingsDto>
{
    public async Task<MessagingSettingsDto> Handle(GetMessagingSettings request, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking()
            .Select(t => new { t.PriorityChatControl, t.NamePronunciationOff, t.ChannelEmailOff, t.ExternalChatParticipantRestrictions, t.PresencePrivacyMode }).FirstAsync(ct);
        return new(tenant.PriorityChatControl, !tenant.NamePronunciationOff, !tenant.ChannelEmailOff, tenant.ExternalChatParticipantRestrictions,
            tenant.PresencePrivacyMode);
    }
}

public sealed class SetMessagingSettingsHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, ExternalChatRestrictions restrictions)
    : IRequestHandler<SetMessagingSettings, MessagingSettingsDto>
{
    public async Task<MessagingSettingsDto> Handle(SetMessagingSettings request, CancellationToken ct)
    {
        var tenant = await db.Tenants.IgnoreQueryFilters().SingleAsync(item => item.Id == currentUser.TenantId, ct);
        var pronunciation = request.NamePronunciation ?? !tenant.NamePronunciationOff;
        var channelEmail = request.ChannelEmail ?? !tenant.ChannelEmailOff;
        var restricted = request.ExternalChatParticipantRestrictions ?? tenant.ExternalChatParticipantRestrictions;
        var privacy = request.PresencePrivacyMode ?? tenant.PresencePrivacyMode;
        var turnedOn = restricted && !tenant.ExternalChatParticipantRestrictions;
        if (tenant.PriorityChatControl != request.PriorityAccountChatControl || tenant.NamePronunciationOff == pronunciation || tenant.ChannelEmailOff == channelEmail
            || tenant.ExternalChatParticipantRestrictions != restricted || tenant.PresencePrivacyMode != privacy)
        {
            var before = new { priorityAccountChatControl = tenant.PriorityChatControl, namePronunciation = !tenant.NamePronunciationOff, channelEmail = !tenant.ChannelEmailOff,
                externalChatParticipantRestrictions = tenant.ExternalChatParticipantRestrictions, presencePrivacyMode = tenant.PresencePrivacyMode };
            tenant.PriorityChatControl = request.PriorityAccountChatControl;
            tenant.NamePronunciationOff = !pronunciation;
            tenant.ChannelEmailOff = !channelEmail;
            tenant.ExternalChatParticipantRestrictions = restricted;
            tenant.PresencePrivacyMode = privacy;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("messaging.settings", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "tenant",
                EntityId: tenant.Id.ToString(), OldValueJson: JsonSerializer.Serialize(before),
                NewValueJson: JsonSerializer.Serialize(new { priorityAccountChatControl = request.PriorityAccountChatControl, namePronunciation = pronunciation, channelEmail,
                    externalChatParticipantRestrictions = restricted, presencePrivacyMode = privacy })), ct);
        }

        if (turnedOn)
        {
            await restrictions.ApplyAsync(ct);
        }

        return new MessagingSettingsDto(tenant.PriorityChatControl, !tenant.NamePronunciationOff, !tenant.ChannelEmailOff, tenant.ExternalChatParticipantRestrictions,
            tenant.PresencePrivacyMode);
    }
}
