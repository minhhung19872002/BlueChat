using BlueChat.Api.Web;
using BlueChat.Application.Features.Admin;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Every team of the organisation for admins (spec §10.2, T-230, docs/00 D55).</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/teams")]
public sealed class AdminTeamsController(IMediator mediator) : ControllerBase
{
    public sealed record ArchivedBody(bool Archived);

    public sealed record RoleBody(TeamMemberRole Role);

    [HttpGet]
    [RequirePermission(Permissions.TeamsView)]
    public async Task<ApiResponse<IReadOnlyList<AdminTeamDto>>> List([FromQuery] string? q, [FromQuery] bool ownerless = false, [FromQuery] bool deleted = false,
        CancellationToken ct = default) => ApiResponse.Ok(await mediator.Send(new GetAdminTeams(q, ownerless, deleted), ct));

    [HttpGet("{teamId:guid}/members")]
    [RequirePermission(Permissions.TeamsView)]
    public async Task<ApiResponse<IReadOnlyList<TeamMemberDto>>> Members(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AdminGetTeamMembers(teamId), ct));

    [HttpPut("{teamId:guid}/archived")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<bool>> Archive(Guid teamId, ArchivedBody body, CancellationToken ct)
    {
        await mediator.Send(new AdminSetTeamArchived(teamId, body.Archived), ct);
        return ApiResponse.Ok(true);
    }

    [HttpDelete("{teamId:guid}")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<bool>> Delete(Guid teamId, CancellationToken ct)
    {
        await mediator.Send(new AdminDeleteTeam(teamId), ct);
        return ApiResponse.Ok(true);
    }

    [HttpPost("{teamId:guid}/restore")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<bool>> Restore(Guid teamId, CancellationToken ct)
    {
        await mediator.Send(new AdminRestoreTeam(teamId), ct);
        return ApiResponse.Ok(true);
    }

    [HttpPut("{teamId:guid}/members/{userId:guid}")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<IReadOnlyList<TeamMemberDto>>> SetMember(Guid teamId, Guid userId, RoleBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AdminSetTeamMember(teamId, userId, body.Role), ct));

    [HttpDelete("{teamId:guid}/members/{userId:guid}")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<bool>> RemoveMember(Guid teamId, Guid userId, CancellationToken ct)
    {
        await mediator.Send(new AdminRemoveTeamMember(teamId, userId), ct);
        return ApiResponse.Ok(true);
    }
}
