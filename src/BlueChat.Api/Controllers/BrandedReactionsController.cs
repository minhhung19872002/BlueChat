using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The organisation's branded meeting reactions (T-341): everyone reads them; admins who edit policies add and delete them.</summary>
[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class BrandedReactionsController(IMediator mediator) : ControllerBase
{
    [HttpGet("meeting-reactions")]
    [SelfGuarded("Everyone in the tenant sees its branded reactions; the tenant filter scopes the list.")]
    public async Task<ApiResponse<IReadOnlyList<BrandedReactionDto>>> List(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetBrandedReactions(), ct));

    [HttpGet("meeting-reactions/{id:guid}/image")]
    [SelfGuarded("Only the caller's tenant's images; the handler checks the tenant.")]
    public async Task<IActionResult> Image(Guid id, CancellationToken ct)
    {
        var image = await mediator.Send(new GetBrandedReactionImage(id), ct);
        Response.RegisterForDisposeAsync(image);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, max-age=86400";
        return File(image.Content, image.ContentType.StartsWith("image/", StringComparison.Ordinal) ? image.ContentType : "application/octet-stream");
    }

    /// <summary>The image is the request body (at most 256 KB); its type comes from its bytes.</summary>
    [HttpPost("admin/meeting-reactions")]
    [RequirePermission(Permissions.PoliciesEdit)]
    [RequestSizeLimit(BrandedReactionRules.MaxBytes + 1024)]
    public async Task<ApiResponse<BrandedReactionDto>> Add([FromQuery] string name, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        return ApiResponse.Ok(await mediator.Send(new AddBrandedReaction(name, buffer.ToArray()), ct));
    }

    [HttpDelete("admin/meeting-reactions/{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<object>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteBrandedReaction(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }
}
