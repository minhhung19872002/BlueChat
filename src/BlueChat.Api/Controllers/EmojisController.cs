using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The organisation's custom emojis (T-062).</summary>
[ApiController]
[Route("api/v1/emojis")]
[SelfGuarded("Everyone in the tenant sees its emojis; adding and deleting check the messaging policy (and the admin permission) in the handlers.")]
public sealed class EmojisController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<CustomEmojiLibraryDto>> List(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetCustomEmojis(), ct));

    /// <summary>The image is the request body (at most 256 KB); its type comes from its bytes.</summary>
    [HttpPost]
    [RequestSizeLimit(CustomEmojiRules.MaxBytes + 1024)]
    public async Task<ApiResponse<CustomEmojiDto>> Add([FromQuery] string name, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        return ApiResponse.Ok(await mediator.Send(new AddCustomEmoji(name, buffer.ToArray()), ct));
    }

    [HttpDelete("{id:guid}")]
    public async Task<ApiResponse<object>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteCustomEmoji(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    [HttpGet("{id:guid}/image")]
    public async Task<IActionResult> Image(Guid id, CancellationToken ct)
    {
        var image = await mediator.Send(new GetCustomEmojiImage(id), ct);
        Response.RegisterForDisposeAsync(image);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, max-age=86400";
        return File(image.Content, image.ContentType.StartsWith("image/", StringComparison.Ordinal) ? image.ContentType : "application/octet-stream");
    }
}
