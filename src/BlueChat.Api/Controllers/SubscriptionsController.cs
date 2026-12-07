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
[SelfGuarded("The caller's own subscriptions of the calling application; the chat or channel must be readable by the caller when subscribing and on every delivery.")]
public sealed class SubscriptionsController(IMediator mediator, BcSettings settings) : ControllerBase
{
    [HttpPost]
    public async Task<ApiResponse<ChangeSubscriptionDto>> Create(SubscriptionBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateChangeSubscription(body.Resource, body.ChangeType, body.NotificationUrl, body.ClientState,
            body.ExpirationDateTime, Rights()), ct));

    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<ChangeSubscriptionDto>>> List(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChangeSubscriptions(Rights().ClientId), ct));

    [HttpPatch("{id:guid}")]
    public async Task<ApiResponse<ChangeSubscriptionDto>> Renew(Guid id, RenewSubscriptionBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RenewChangeSubscription(id, body.ExpirationDateTime, Rights().ClientId), ct));

    [HttpDelete("{id:guid}")]
    public async Task<ApiResponse<bool>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteChangeSubscription(id, Rights().ClientId), ct);
        return ApiResponse.Ok(true);
    }

    private SubscriptionRights Rights()
    {
        var client = User.FindFirst("client_id")?.Value ?? User.FindFirst("azp")?.Value ?? "";
        if (PublicApi.IsFirstParty(User, settings))
        {
            return new SubscriptionRights(client, true, true);
        }

        return new SubscriptionRights(client,
            BlueIdClaims.HasScope(User, BlueIdClaims.ReadScope) || BlueIdClaims.HasScope(User, BlueIdClaims.WriteScope),
            BlueIdClaims.HasScope(User, PublicApi.ChannelMessagesRead));
    }
}

public sealed record SubscriptionBody(string Resource, string ChangeType, string NotificationUrl, string? ClientState, DateTimeOffset ExpirationDateTime);

public sealed record RenewSubscriptionBody(DateTimeOffset ExpirationDateTime);
