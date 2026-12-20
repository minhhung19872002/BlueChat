using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>A CART captioner's software posts captions here (T-793): the link the organiser copied, plain text in the body.</summary>
[ApiController]
[Route("api/v1")]
[SelfGuarded("Only whoever holds a meeting's CART link (a 256-bit secret the organisers hand the captioner) reaches its meeting; it can only add captions.")]
public sealed class CartCaptionsController(IMediator mediator) : ControllerBase
{
    /// <summary>One caption: <c>seq</c> counts up, <c>lang</c> names its language; the body is the caption as plain text.</summary>
    [AllowAnonymous]
    [HttpPost("cart/{token}")]
    [Consumes("text/plain")]
    [RequestSizeLimit(16 * 1024)]
    public async Task<IActionResult> Post(string token, [FromQuery] long seq, [FromQuery] string? lang, CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body);
        var text = await reader.ReadToEndAsync(ct);
        await mediator.Send(new PostCartCaption(token, text, seq, lang), ct);
        return Ok();
    }
}
