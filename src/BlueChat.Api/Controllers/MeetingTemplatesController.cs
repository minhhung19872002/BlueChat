using System.Text.Json.Nodes;
using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The organisation's meeting templates (T-608): everyone schedules with them; admins who edit policies make and delete them.</summary>
[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class MeetingTemplatesController(IMediator mediator) : ControllerBase
{
    [HttpGet("meeting-templates")]
    [SelfGuarded("Everyone in the tenant sees the templates their meeting policy shows; all of them only with policies.view (checked in the handler).")]
    public async Task<ApiResponse<IReadOnlyList<MeetingTemplateDto>>> List([FromQuery] bool all, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMeetingTemplates(all), ct));

    [HttpGet("meetings/{meetingId:guid}/template")]
    [SelfGuarded("MeetingAccess: only people who may see the meeting.")]
    public async Task<ApiResponse<MeetingTemplateDto?>> OfMeeting(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMeetingTemplateOf(meetingId), ct));

    public sealed record TemplateBody(string Name, string? Description, JsonObject? Values, IReadOnlyList<string>? Locked, IReadOnlyList<string>? Hidden);

    public sealed record PersonalBody(string Name, string? Description, JsonObject? Values);

    /// <summary>My own templates (T-753).</summary>
    [HttpPost("meeting-templates/personal")]
    [SelfGuarded("A person's own templates only (owner checked in the handler).")]
    public async Task<ApiResponse<MeetingTemplateDto>> CreatePersonal(PersonalBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SavePersonalMeetingTemplate(null, body.Name ?? "", body.Description, body.Values ?? []), ct));

    [HttpPut("meeting-templates/personal/{id:guid}")]
    [SelfGuarded("A person's own templates only (owner checked in the handler).")]
    public async Task<ApiResponse<MeetingTemplateDto>> UpdatePersonal(Guid id, PersonalBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SavePersonalMeetingTemplate(id, body.Name ?? "", body.Description, body.Values ?? []), ct));

    [HttpDelete("meeting-templates/personal/{id:guid}")]
    [SelfGuarded("A person's own templates only (owner checked in the handler).")]
    public async Task<ApiResponse<object>> DeletePersonal(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeletePersonalMeetingTemplate(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    [HttpPost("admin/meeting-templates")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<MeetingTemplateDto>> Create(TemplateBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateMeetingTemplate(body.Name ?? "", body.Description, body.Values ?? [], body.Locked ?? [], body.Hidden ?? []), ct));

    [HttpDelete("admin/meeting-templates/{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<object>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteMeetingTemplate(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }
}
