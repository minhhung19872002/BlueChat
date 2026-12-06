using System.Text.Json;
using BlueChat.Api.Web;
using BlueChat.Application.Features.Admin;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Policies of the organisation (spec §10.2, T-231–T-238, docs/00 D51): settings per type, the default, who has which.</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/policies")]
public sealed class AdminPoliciesController(IMediator mediator) : ControllerBase
{
    public sealed record PolicyBody(PolicyType Type, string Name, JsonElement Settings);

    public sealed record UsersBody(IReadOnlyList<Guid> UserIds);

    [HttpGet]
    [RequirePermission(Permissions.PoliciesView)]
    public async Task<ApiResponse<IReadOnlyList<PolicyDto>>> List([FromQuery] PolicyType? type, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetPolicies(type), ct));

    [HttpPost]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<PolicyDto>> Create(PolicyBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SavePolicy(null, body.Type, body.Name ?? "", body.Settings), ct));

    [HttpPut("{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<PolicyDto>> Update(Guid id, PolicyBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SavePolicy(id, body.Type, body.Name ?? "", body.Settings), ct));

    [HttpPut("{id:guid}/default")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<PolicyDto>> MakeDefault(Guid id, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new SetDefaultPolicy(id), ct));

    [HttpDelete("{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<bool>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeletePolicy(id), ct);
        return ApiResponse.Ok(true);
    }

    [HttpPost("{id:guid}/assignments")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<PolicyDto>> Assign(Guid id, UsersBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AssignPolicy(id, body.UserIds ?? []), ct));

    [HttpDelete("assignments/{type}/{userId:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<bool>> Unassign(PolicyType type, Guid userId, CancellationToken ct)
    {
        await mediator.Send(new UnassignPolicy(type, userId), ct);
        return ApiResponse.Ok(true);
    }

    /// <summary>Someone's effective policies, every setting filled in.</summary>
    [HttpGet("users/{userId:guid}")]
    [RequirePermission(Permissions.PoliciesView)]
    public async Task<ApiResponse<IReadOnlyList<EffectivePolicyDto>>> Effective(Guid userId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetEffectivePolicies(userId), ct));
}
