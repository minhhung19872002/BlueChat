using BlueChat.Api.Web;
using BlueChat.Application.Features.Push;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Web Push subscriptions of the caller's browsers (spec 8.4, docs/00 D26).</summary>
[ApiController]
[Route("api/v1/push")]
[SelfGuarded("Subscriptions are the caller's own; the config is the server's public key.")]
public sealed class PushController(IMediator mediator) : ControllerBase
{
    public sealed record SubscriptionBody(string Endpoint, string P256dh, string Auth);

    public sealed record EndpointBody(string Endpoint);

    [HttpGet("config")]
    public async Task<ApiResponse<PushConfigDto>> Config(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetPushConfig(), ct));

    [HttpPost("subscriptions")]
    public async Task<ApiResponse<object>> Subscribe(SubscriptionBody body, CancellationToken ct)
    {
        await mediator.Send(new SubscribePush(body.Endpoint, body.P256dh, body.Auth), ct);
        return ApiResponse.Ok<object>(new { subscribed = true });
    }

    [HttpPost("subscriptions/remove")]
    public async Task<ApiResponse<object>> Unsubscribe(EndpointBody body, CancellationToken ct)
    {
        await mediator.Send(new UnsubscribePush(body.Endpoint), ct);
        return ApiResponse.Ok<object>(new { subscribed = false });
    }
}
