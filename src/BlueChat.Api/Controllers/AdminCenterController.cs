using BlueChat.Api.Web;
using BlueChat.Application.Features.AdminCenter;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>
/// BlueAdmin's product admin contract 1.0 (BlueAdmin docs/05, docs/00 D81): BlueChat's everyday administration as BlueAdmin shows it.
/// Answers use the contract's envelope and carry the BlueAdmin-Contract header.
/// </summary>
[ApiController]
[Authorize]
[Route("blueadmin/v1")]
public sealed class AdminCenterController(IMediator mediator) : ControllerBase
{
    /// <summary>The home page card: figures and things to do (contract 4).</summary>
    [HttpGet("summary")]
    [AdminCenterAccess(Permissions.ReportsView, App = true)]
    public async Task<AdminCenterResponse<AdminCenterSummaryDto>> Summary(CancellationToken ct) =>
        ApiResponse.AdminCenter(await mediator.Send(new GetAdminCenterSummary(), ct));

    /// <summary>The service's state by component (contract 13).</summary>
    [HttpGet("health")]
    [AdminCenterAccess(Permissions.ReportsView, App = true)]
    public async Task<AdminCenterResponse<AdminCenterHealthDto>> Health(CancellationToken ct) =>
        ApiResponse.AdminCenter(await mediator.Send(new GetAdminCenterHealth(), ct));

    /// <summary>Deep links into BlueChat's own admin centre (contract 12).</summary>
    [HttpGet("links")]
    [AdminCenterAccess(Permissions.ReportsView)]
    public async Task<AdminCenterResponse<AdminCenterLinksDto>> Links(CancellationToken ct) =>
        ApiResponse.AdminCenter(await mediator.Send(new GetAdminCenterLinks(), ct));
}
