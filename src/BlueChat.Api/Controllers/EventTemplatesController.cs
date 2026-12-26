using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>One's own event templates (T-862): saved from a webinar or a town hall (T-920) one organises, used when creating a new one.</summary>
[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class EventTemplatesController(IMediator mediator) : ControllerBase
{
    public sealed record SaveBody(string Name, string? Description, Guid? ReplaceId = null);

    [HttpGet("me/event-templates")]
    [SelfGuarded("Only the caller's own templates; the handler filters by owner.")]
    public async Task<ApiResponse<IReadOnlyList<EventTemplateDto>>> List(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMyEventTemplates(), ct));

    [HttpPost("meetings/{meetingId:guid}/webinar/template")]
    [HttpPost("meetings/{meetingId:guid}/townhall/template")]
    [SelfGuarded("Only the event's organiser; the handler requires it (MeetingAccess).")]
    public async Task<ApiResponse<EventTemplateDto>> Save(Guid meetingId, SaveBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveEventAsTemplate(meetingId, body.Name ?? "", body.Description, body.ReplaceId), ct));

    [HttpDelete("me/event-templates/{id:guid}")]
    [SelfGuarded("Only the caller's own templates; the handler filters by owner.")]
    public async Task<ApiResponse<object>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteEventTemplate(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }
}
