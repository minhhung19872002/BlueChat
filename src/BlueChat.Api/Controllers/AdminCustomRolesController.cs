using BlueChat.Api.Web;
using BlueChat.Application.Features.Admin;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Custom admin roles of the organisation (T-527).</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/custom-roles")]
public sealed class AdminCustomRolesController(IMediator mediator) : ControllerBase
{
    public sealed record RoleBody(string Name, string? Description, IReadOnlyList<string> Permissions);

    public sealed record AssignBody(IReadOnlyList<Guid> UserIds);

    [HttpGet]
    [RequirePermission(Permissions.RolesView)]
    public async Task<ApiResponse<CustomRolesDto>> List(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetCustomRoles(), ct));

    [HttpPost]
    [RequirePermission(Permissions.RolesEdit)]
    public async Task<ApiResponse<CustomRoleDto>> Create([FromBody] RoleBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveCustomRole(null, body.Name, body.Description, body.Permissions), ct));

    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.RolesEdit)]
    public async Task<ApiResponse<CustomRoleDto>> Update(Guid id, [FromBody] RoleBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveCustomRole(id, body.Name, body.Description, body.Permissions), ct));

    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.RolesEdit)]
    public async Task<ApiResponse<bool>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteCustomRole(id), ct);
        return ApiResponse.Ok(true);
    }

    [HttpPost("{id:guid}/members")]
    [RequirePermission(Permissions.RolesEdit)]
    public async Task<ApiResponse<CustomRoleDto>> Assign(Guid id, [FromBody] AssignBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AssignCustomRole(id, body.UserIds), ct));

    [HttpDelete("{id:guid}/members/{userId:guid}")]
    [RequirePermission(Permissions.RolesEdit)]
    public async Task<ApiResponse<CustomRoleDto>> Unassign(Guid id, Guid userId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UnassignCustomRole(id, userId), ct));
}
