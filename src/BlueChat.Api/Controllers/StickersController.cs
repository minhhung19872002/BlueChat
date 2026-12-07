using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The organisation's sticker library (docs/00 D82).</summary>
[ApiController]
[Route("api/v1/stickers")]
[SelfGuarded("Everyone in the tenant sees its stickers when the messaging policy allows them; adding checks the policy, deleting the adder or the admin permission, in the handlers.")]
public sealed class StickersController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<StickerLibraryDto>> List(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetStickers(), ct));

    /// <summary>The image is the request body (at most 512 KB); its type comes from its bytes.</summary>
    [HttpPost]
    [RequestSizeLimit(StickerRules.MaxBytes + 1024)]
    public async Task<ApiResponse<StickerDto>> Add([FromQuery] string name, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        return ApiResponse.Ok(await mediator.Send(new AddSticker(name, buffer.ToArray()), ct));
    }

    [HttpDelete("{id:guid}")]
    public async Task<ApiResponse<object>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteSticker(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    [HttpGet("{id:guid}/image")]
    public async Task<IActionResult> Image(Guid id, CancellationToken ct)
    {
        var image = await mediator.Send(new GetStickerImage(id), ct);
        Response.RegisterForDisposeAsync(image);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, max-age=86400";
        return File(image.Content, image.ContentType.StartsWith("image/", StringComparison.Ordinal) ? image.ContentType : "application/octet-stream");
    }
}
