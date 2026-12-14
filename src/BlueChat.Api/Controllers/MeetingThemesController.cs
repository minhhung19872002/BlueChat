using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The organisation's meeting themes (T-606): everyone reads them; admins who edit policies make and delete them.</summary>
[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class MeetingThemesController(IMediator mediator) : ControllerBase
{
    [HttpGet("meeting-themes")]
    [SelfGuarded("Everyone in the tenant sees its meeting themes; the tenant filter scopes the list.")]
    public async Task<ApiResponse<IReadOnlyList<MeetingThemeDto>>> List(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetMeetingThemes(), ct));

    /// <summary>The theme a meeting's chat shows on its pre-join screen, lobby and call; null when none.</summary>
    [HttpGet("chats/{conversationId:guid}/meeting-theme")]
    [SelfGuarded("The handler returns a theme only for a meeting the caller organises, is invited to or is in the chat of.")]
    public async Task<ApiResponse<MeetingThemeDto?>> Applied(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetAppliedMeetingTheme(conversationId), ct));

    [HttpGet("meeting-themes/{id:guid}/{kind}")]
    [SelfGuarded("Only the caller's tenant's images; the tenant filter scopes the theme.")]
    public async Task<IActionResult> Image(Guid id, string kind, CancellationToken ct)
    {
        var image = await mediator.Send(new GetMeetingThemeImage(id, Kind(kind)), ct);
        Response.RegisterForDisposeAsync(image);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "private, max-age=3600";
        return File(image.Content, image.ContentType.StartsWith("image/", StringComparison.Ordinal) ? image.ContentType : "application/octet-stream");
    }

    public sealed record ThemeBody(string Name, string Color);

    [HttpPost("admin/meeting-themes")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<MeetingThemeDto>> Create(ThemeBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateMeetingTheme(body.Name ?? "", body.Color ?? ""), ct));

    /// <summary>The image is the request body (at most 1 MB; empty takes it away); its type comes from its bytes.</summary>
    [HttpPut("admin/meeting-themes/{id:guid}/{kind}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    [RequestSizeLimit(MeetingThemeRules.MaxImageBytes + 1024)]
    public async Task<ApiResponse<MeetingThemeDto>> SetImage(Guid id, string kind, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        return ApiResponse.Ok(await mediator.Send(new SetMeetingThemeImage(id, Kind(kind), buffer.ToArray()), ct));
    }

    [HttpDelete("admin/meeting-themes/{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<object>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteMeetingTheme(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    private static MeetingThemeImage Kind(string kind) => kind switch
    {
        "logo" => MeetingThemeImage.Logo,
        "image" => MeetingThemeImage.Image,
        _ => throw AppException.NotFound("meeting_theme_not_found"),
    };
}
