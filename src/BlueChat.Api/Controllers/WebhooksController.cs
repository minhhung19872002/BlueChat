using System.Text.Json;
using BlueChat.Api.Web;
using BlueChat.Application.Features.Apps;
using BlueChat.Infrastructure.Common;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Incoming webhooks (T-210, docs/00 D48): their owners manage them; anyone holding a URL posts to it.</summary>
[ApiController]
[Route("api/v1")]
[SelfGuarded("Incoming webhooks belong to their owner (handlers filter by owner, creating one needs the right to post there); outgoing ones to team owners.")]
public sealed class WebhooksController(IMediator mediator) : ControllerBase
{
    public sealed record CreateBody(string Name, Guid? ConversationId, Guid? TeamId, Guid? ChannelId);

    public sealed record EnabledBody(bool Enabled);

    [HttpPost("webhooks")]
    public async Task<ApiResponse<IncomingWebhookDto>> Create(CreateBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateIncomingWebhook(body.Name ?? "", body.ConversationId, body.TeamId, body.ChannelId), ct));

    [HttpGet("webhooks")]
    public async Task<ApiResponse<IReadOnlyList<IncomingWebhookDto>>> Mine([FromQuery] Guid? conversationId, [FromQuery] Guid? channelId,
        CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetMyIncomingWebhooks(conversationId, channelId), ct));

    [HttpPut("webhooks/{id:guid}/enabled")]
    public async Task<ApiResponse<IncomingWebhookDto>> SetEnabled(Guid id, EnabledBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetIncomingWebhookEnabled(id, body.Enabled), ct));

    [HttpDelete("webhooks/{id:guid}")]
    public async Task<ApiResponse<bool>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteIncomingWebhook(id), ct);
        return ApiResponse.Ok(true);
    }

    public sealed record OutgoingBody(string Name, string? Description, string CallbackUrl);

    /// <summary>Outgoing webhooks of a team (T-211): owners add and remove them, members see them (to know what to @mention).</summary>
    [HttpPost("teams/{teamId:guid}/outgoing-webhooks")]
    public async Task<ApiResponse<OutgoingWebhookDto>> CreateOutgoing(Guid teamId, OutgoingBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateOutgoingWebhook(teamId, body.Name ?? "", body.Description, body.CallbackUrl ?? ""), ct));

    [HttpGet("teams/{teamId:guid}/outgoing-webhooks")]
    public async Task<ApiResponse<IReadOnlyList<OutgoingWebhookDto>>> Outgoing(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetOutgoingWebhooks(teamId), ct));

    [HttpDelete("teams/{teamId:guid}/outgoing-webhooks/{id:guid}")]
    public async Task<ApiResponse<bool>> DeleteOutgoing(Guid teamId, Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteOutgoingWebhook(teamId, id), ct);
        return ApiResponse.Ok(true);
    }

    /// <summary>The webhook's URL: JSON text or an Adaptive Card, at most 28 KB; the secret in the path is the only key.</summary>
    [AllowAnonymous]
    [HttpPost("hooks/{id:guid}/{secret}")]
    [RequestSizeLimit(IncomingWebhookRules.MaxBodyBytes)]
    public async Task<ApiResponse<Guid>> Post(Guid id, string secret, CancellationToken ct)
    {
        if (Request.ContentLength > IncomingWebhookRules.MaxBodyBytes)
        {
            throw new AppException(413, "webhook_payload_too_large");
        }

        JsonElement body;
        try
        {
            using var doc = await JsonDocument.ParseAsync(Request.Body, cancellationToken: ct);
            body = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw AppException.BadRequest("webhook_payload_invalid");
        }

        return ApiResponse.Ok(await mediator.Send(new PostToIncomingWebhook(id, secret, body), ct));
    }
}
