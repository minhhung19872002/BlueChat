using System.Security.Cryptography;
using System.Text;
using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>What the mail system shows to hand received mail over.</summary>
internal static class InboundMail
{
    /// <summary><c>Authorization: Bearer</c> BC_INBOUND_MAIL_SECRET, compared in constant time; without it there is nothing here.</summary>
    public static void RequireSecret(HttpRequest request, BcSettings settings)
    {
        var header = request.Headers.Authorization.ToString();
        var given = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header[7..] : "";
        if (settings.InboundMailSecret is not { Length: > 0 } secret
            || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(secret))))
        {
            throw AppException.NotFound("not_found");
        }
    }
}

/// <summary>Answers from the Accept, Tentative and Decline buttons of calendar apps, as received by the mail system (T-977).</summary>
[ApiController]
[Route("api/v1")]
[SelfGuarded("Only the mail system, which holds BC_INBOUND_MAIL_SECRET (compared in constant time).")]
public sealed class InboundMeetingRepliesController(IMediator mediator, BcSettings settings) : ControllerBase
{
    /// <summary>A received reply: the raw message as the body, the envelope recipient in <c>to</c>, <c>Authorization: Bearer</c> the inbound secret.</summary>
    [AllowAnonymous]
    [HttpPost("inbound/meeting-reply")]
    [RequestSizeLimit(DeliverMeetingReply.MaxMessageBytes)]
    public async Task<ApiResponse<MeetingReplyDto>> Deliver([FromQuery] string to, CancellationToken ct)
    {
        InboundMail.RequireSecret(Request, settings);
        if (Request.ContentLength > DeliverMeetingReply.MaxMessageBytes)
        {
            throw new AppException(413, "meeting_reply_too_large");
        }

        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        return ApiResponse.Ok(await mediator.Send(new DeliverMeetingReply(to ?? "", buffer.ToArray()), ct));
    }
}
