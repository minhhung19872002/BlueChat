using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>People of other organisations this one blocks (T-899: Teams admin center > Users > External access).</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/external-access")]
public sealed class AdminExternalAccessController(IMediator mediator) : ControllerBase
{
    public sealed record BlockedUsersBody(bool Enabled, IReadOnlyList<string>? Addresses);

    [HttpGet("blocked-users")]
    [RequirePermission(Permissions.PoliciesView)]
    public async Task<ApiResponse<BlockedExternalUsersDto>> BlockedUsers(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetBlockedExternalUsers(), ct));

    [HttpPut("blocked-users")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<BlockedExternalUsersDto>> SetBlockedUsers(BlockedUsersBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetBlockedExternalUsers(body.Enabled, body.Addresses ?? []), ct));
}
