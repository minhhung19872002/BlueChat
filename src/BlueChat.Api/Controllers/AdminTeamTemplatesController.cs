using BlueChat.Api.Web;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The tenant's own team templates (T-051). Everyone lists them through <c>GET /api/v1/teams/templates</c>.</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/team-templates")]
public sealed class AdminTeamTemplatesController(IMediator mediator) : ControllerBase
{
    public sealed record TemplateBody(string Name, string? Description, TeamVisibility Visibility, TeamSettings? Settings, IReadOnlyList<TemplateChannel> Channels);

    public sealed record FromTeamBody(string Name, string? Description);

    [HttpPost]
    [RequirePermission(Permissions.TeamTemplatesEdit)]
    public async Task<ApiResponse<TeamTemplateDto>> Create([FromBody] TemplateBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveTeamTemplate(null, body.Name, body.Description, body.Visibility, body.Settings, body.Channels), ct));

    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.TeamTemplatesEdit)]
    public async Task<ApiResponse<TeamTemplateDto>> Update(Guid id, [FromBody] TemplateBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveTeamTemplate(id, body.Name, body.Description, body.Visibility, body.Settings, body.Channels), ct));

    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.TeamTemplatesEdit)]
    public async Task<ApiResponse<object>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteTeamTemplate(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    [HttpPost("from-team/{teamId:guid}")]
    [RequirePermission(Permissions.TeamTemplatesEdit)]
    public async Task<ApiResponse<TeamTemplateDto>> FromTeam(Guid teamId, [FromBody] FromTeamBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveTeamTemplateFromTeam(teamId, body.Name, body.Description), ct));
}
