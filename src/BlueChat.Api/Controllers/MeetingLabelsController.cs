using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The organisation's sensitivity labels for meetings (T-607): everyone reads them; admins who edit policies make and delete them.</summary>
[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class MeetingLabelsController(IMediator mediator) : ControllerBase
{
    [HttpGet("meeting-labels")]
    [SelfGuarded("Everyone in the tenant sees its meeting labels; the tenant filter scopes the list.")]
    public async Task<ApiResponse<IReadOnlyList<MeetingLabelDto>>> List(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetMeetingLabels(), ct));

    /// <summary>The label a meeting's chat carries; null when none.</summary>
    [HttpGet("chats/{conversationId:guid}/meeting-label")]
    [SelfGuarded("The handler returns a label only for a meeting the caller organises, is invited to or is in the chat of.")]
    public async Task<ApiResponse<MeetingLabelDto?>> Applied(Guid conversationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetAppliedMeetingLabel(conversationId), ct));

    public sealed record LabelBody(string Name, string? Description, bool Default, MeetingLabelSettings? Settings);

    [HttpPost("admin/meeting-labels")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<MeetingLabelDto>> Create(LabelBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateMeetingLabel(body.Name ?? "", body.Description, body.Default, body.Settings ?? new()), ct));

    [HttpDelete("admin/meeting-labels/{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<object>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteMeetingLabel(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }
}
