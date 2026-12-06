using BlueChat.Api.Web;
using BlueChat.Application.Features.Calls;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Reports for admins (spec §10.2): call quality (T-242, docs/00 D53).</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/reports")]
public sealed class AdminReportsController(IMediator mediator) : ControllerBase
{
    [HttpGet("call-quality")]
    [RequirePermission(Permissions.ReportsView)]
    public async Task<ApiResponse<CallQualitySummaryDto>> CallQuality([FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetCallQualitySummary(from, to), ct));

    [HttpGet("call-quality/calls/{callId:guid}")]
    [RequirePermission(Permissions.ReportsView)]
    public async Task<ApiResponse<IReadOnlyList<CallQualityReportDto>>> CallQualityOfCall(Guid callId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetCallQualityOfCall(callId), ct));
}
