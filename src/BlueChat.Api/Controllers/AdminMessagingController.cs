using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The organisation's messaging settings (T-743: Teams admin center > Messaging > Messaging settings).</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/messaging-settings")]
public sealed class AdminMessagingController(IMediator mediator) : ControllerBase
{
    public sealed record SettingsBody(bool PriorityAccountChatControl, bool? NamePronunciation = null, bool? ChannelEmail = null,
        bool? ExternalChatParticipantRestrictions = null, bool? PresencePrivacyMode = null);

    [HttpGet]
    [RequirePermission(Permissions.PoliciesView)]
    public async Task<ApiResponse<MessagingSettingsDto>> Get(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetMessagingSettings(), ct));

    [HttpPut]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<MessagingSettingsDto>> Put(SettingsBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetMessagingSettings(body.PriorityAccountChatControl, body.NamePronunciation, body.ChannelEmail,
            body.ExternalChatParticipantRestrictions, body.PresencePrivacyMode), ct));
}
