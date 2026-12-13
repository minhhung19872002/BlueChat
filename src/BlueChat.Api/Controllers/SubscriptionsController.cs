using BlueChat.Api.Web;
using BlueChat.Application.Features.Apps;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Change notifications for applications (T-215, docs/00 D90): messages of one chat or channel, Graph's subscription shape.</summary>
[ApiController]
[Authorize]
[Route("api/v1/subscriptions")]
[SelfGuarded("The caller's own subscriptions of the calling application; the chat or channel must be readable by the caller when subscribing and on every delivery. An organisation's application token (Chat.Messages.Read.All / Channel.Messages.Read.All) reaches only its own organisation-wide subscriptions.")]
public sealed class SubscriptionsController(IMediator mediator, BcSettings settings) : ControllerBase
{
    [HttpPost]
    public async Task<ApiResponse<ChangeSubscriptionDto>> Create(SubscriptionBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateChangeSubscription(body.Resource, body.ChangeType, body.NotificationUrl, body.ClientState,
            body.ExpirationDateTime, Rights(), body.LifecycleNotificationUrl,
            new ResourceDataRequest(body.IncludeResourceData, body.EncryptionCertificate, body.EncryptionCertificateId)), ct));

    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<ChangeSubscriptionDto>>> List(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChangeSubscriptions(Rights()), ct));

    [HttpPatch("{id:guid}")]
    public async Task<ApiResponse<ChangeSubscriptionDto>> Renew(Guid id, RenewSubscriptionBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RenewChangeSubscription(id, body.ExpirationDateTime, Rights(), body.EncryptionCertificate,
            body.EncryptionCertificateId), ct));

    /// <summary>Graph's answer to reauthorizationRequired: 204 when the token and the person's right still hold.</summary>
    [HttpPost("{id:guid}/reauthorize")]
    public async Task<IActionResult> Reauthorize(Guid id, CancellationToken ct)
    {
        await mediator.Send(new ReauthorizeChangeSubscription(id, Rights()), ct);
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<ApiResponse<bool>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteChangeSubscription(id, Rights()), ct);
        return ApiResponse.Ok(true);
    }

    private SubscriptionRights Rights()
    {
        var client = User.FindFirst("client_id")?.Value ?? User.FindFirst("azp")?.Value ?? "";
        // An organisation's application acting as itself (only its organisation-wide subscriptions, OrganisationApps).
        if (OrganisationApps.IsApp(User))
        {
            return new SubscriptionRights(client, OrganisationApps.Has(User, OrganisationApps.ChatsRole), OrganisationApps.Has(User, OrganisationApps.ChannelsRole), App: true,
                Teams: OrganisationApps.Has(User, OrganisationApps.TeamsRole) || OrganisationApps.Has(User, OrganisationApps.ManageTeamsRole),
                Recordings: OrganisationApps.Has(User, OrganisationApps.MeetingsRole));
        }

        if (PublicApi.IsFirstParty(User, settings))
        {
            return new SubscriptionRights(client, true, true, Teams: true, Presence: true, Recordings: true);
        }

        return new SubscriptionRights(client,
            BlueIdClaims.HasScope(User, BlueIdClaims.ReadScope) || BlueIdClaims.HasScope(User, BlueIdClaims.WriteScope),
            BlueIdClaims.HasScope(User, PublicApi.ChannelMessagesRead),
            Teams: BlueIdClaims.HasScope(User, PublicApi.ChannelRead) || BlueIdClaims.HasScope(User, PublicApi.TeamManage),
            Presence: BlueIdClaims.HasScope(User, PublicApi.PresenceRead), Recordings: BlueIdClaims.HasScope(User, PublicApi.MeetingsArtifactsRead));
    }
}

public sealed record SubscriptionBody(string Resource, string ChangeType, string NotificationUrl, string? ClientState, DateTimeOffset ExpirationDateTime,
    string? LifecycleNotificationUrl = null, bool IncludeResourceData = false, string? EncryptionCertificate = null, string? EncryptionCertificateId = null);

/// <summary>A new certificate with its id rotates the encryption key of a subscription that includes resource data.</summary>
public sealed record RenewSubscriptionBody(DateTimeOffset ExpirationDateTime, string? EncryptionCertificate = null, string? EncryptionCertificateId = null);
