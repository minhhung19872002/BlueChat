using System.Security.Cryptography;
using System.Text;
using BlueChat.Api.Web;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>A channel's e-mail address (T-754): people in the team get it and its owner or team owners set who may send; the mail system hands
/// received mail over with the inbound secret.</summary>
[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class ChannelEmailsController(IMediator mediator) : ControllerBase
{
    /// <summary><c>Senders</c>: Anyone, Organization or Domains.</summary>
    public sealed record SendersBody(string? Senders, IReadOnlyList<string>? Domains);

    [HttpGet("teams/{teamId:guid}/channels/{channelId:guid}/email")]
    [SelfGuarded("Readers of the channel (ChannelPostAccess in the handler).")]
    public async Task<ApiResponse<ChannelEmailDto>> Get(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetChannelEmail(teamId, channelId), ct));

    [HttpPost("teams/{teamId:guid}/channels/{channelId:guid}/email")]
    [SelfGuarded("Members and owners who may write in the channel (checked in the handler).")]
    public async Task<ApiResponse<ChannelEmailDto>> Create(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateChannelEmail(teamId, channelId), ct));

    [HttpPut("teams/{teamId:guid}/channels/{channelId:guid}/email/senders")]
    [SelfGuarded("The person who got the address or a team owner (checked in the handler).")]
    public async Task<ApiResponse<ChannelEmailDto>> Senders(Guid teamId, Guid channelId, SendersBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetChannelEmailSenders(teamId, channelId,
            Enum.TryParse<ChannelEmailSenders>(body.Senders, ignoreCase: false, out var senders) && Enum.IsDefined(senders) ? senders : (ChannelEmailSenders)(-1),
            body.Domains ?? []), ct));

    [HttpDelete("teams/{teamId:guid}/channels/{channelId:guid}/email")]
    [SelfGuarded("The person who got the address or a team owner (checked in the handler).")]
    public async Task<ApiResponse<ChannelEmailDto>> Remove(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RemoveChannelEmail(teamId, channelId), ct));
}

/// <summary>Mail the mail system received for a channel address (T-754).</summary>
[ApiController]
[Route("api/v1")]
[SelfGuarded("Only the mail system, which holds BC_INBOUND_MAIL_SECRET (compared in constant time).")]
public sealed class InboundChannelMailController(IMediator mediator, BcSettings settings) : ControllerBase
{
    /// <summary>A received mail: the raw message as the body, the envelope recipient in <c>to</c>, <c>Authorization: Bearer</c> the inbound secret.</summary>
    [AllowAnonymous]
    [HttpPost("inbound/channel-mail")]
    [RequestSizeLimit(ChannelEmailRules.MaxMessageBytes)]
    public async Task<ApiResponse<Guid>> Deliver([FromQuery] string to, CancellationToken ct)
    {
        var header = Request.Headers.Authorization.ToString();
        var given = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..] : "";
        if (settings.InboundMailSecret is not { Length: > 0 } secret
            || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(secret))))
        {
            throw AppException.NotFound("not_found");
        }

        if (Request.ContentLength > ChannelEmailRules.MaxMessageBytes)
        {
            throw new AppException(413, "channel_email_too_large");
        }

        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        return ApiResponse.Ok(await mediator.Send(new DeliverChannelEmail(to ?? "", buffer.ToArray()), ct));
    }
}
