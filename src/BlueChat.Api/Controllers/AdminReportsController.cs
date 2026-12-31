using BlueChat.Api.Web;
using BlueChat.Application.Features.Admin;
using BlueChat.Application.Features.Calls;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Reports for admins (spec §10.2): usage (T-241, docs/00 D54), call quality (T-242, docs/00 D53).</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/reports")]
public sealed class AdminReportsController(IMediator mediator) : ControllerBase
{
    /// <summary>Who used BlueChat and how over a period (T-241).</summary>
    [HttpGet("usage")]
    [RequirePermission(Permissions.ReportsView)]
    public async Task<ApiResponse<UsageReportDto>> Usage([FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetUsageReport(from, to), ct));

    [HttpGet("usage/export")]
    [RequirePermission(Permissions.ReportsView)]
    public async Task<IActionResult> UsageExport([FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct) =>
        File(System.Text.Encoding.UTF8.GetBytes(await mediator.Send(new ExportUsageReport(from, to), ct)), "text/csv; charset=utf-8", "usage.csv");

    /// <summary>How each team was used over the last 7, 30, 90 or 180 days (T-905).</summary>
    [HttpGet("team-usage")]
    [RequirePermission(Permissions.ReportsView)]
    public async Task<ApiResponse<TeamUsageReportDto>> TeamUsage([FromQuery] int days = 30, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetTeamUsageReport(days), ct));

    /// <summary>One team's use day by day over the same periods (T-933).</summary>
    [HttpGet("team-usage/{teamId:guid}/trend")]
    [RequirePermission(Permissions.ReportsView)]
    public async Task<ApiResponse<IReadOnlyList<TeamUsageDayDto>>> TeamUsageTrend(Guid teamId, [FromQuery] int days = 30, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetTeamUsageTrend(teamId, days), ct));

    [HttpGet("team-usage/export")]
    [RequirePermission(Permissions.ReportsView)]
    public async Task<IActionResult> TeamUsageExport([FromQuery] int days = 30, CancellationToken ct = default) =>
        File(System.Text.Encoding.UTF8.GetBytes(await mediator.Send(new ExportTeamUsageReport(days), ct)), "text/csv; charset=utf-8", "team-usage.csv");

    [HttpGet("call-quality")]
    [RequirePermission(Permissions.ReportsView)]
    public async Task<ApiResponse<CallQualitySummaryDto>> CallQuality([FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetCallQualitySummary(from, to), ct));

    [HttpGet("call-quality/calls/{callId:guid}")]
    [RequirePermission(Permissions.ReportsView)]
    public async Task<ApiResponse<IReadOnlyList<CallQualityReportDto>>> CallQualityOfCall(Guid callId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetCallQualityOfCall(callId), ct));

    /// <summary>Meetings and calls in progress, or completed in the last 30 days (T-1039).</summary>
    [HttpGet("calls")]
    [RequirePermission(Permissions.ReportsView)]
    public async Task<ApiResponse<MonitoredCallsDto>> Calls([FromQuery] MonitoredCallsFilter filter, [FromQuery] bool inProgress = false,
        [FromQuery] DateTimeOffset? before = null, [FromQuery] int limit = 50, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetMonitoredCalls(inProgress, filter, before, limit), ct));

    [HttpGet("calls/export")]
    [RequirePermission(Permissions.ReportsView)]
    public async Task<IActionResult> CallsExport([FromQuery] MonitoredCallsFilter filter, CancellationToken ct) =>
        File(System.Text.Encoding.UTF8.GetBytes(await mediator.Send(new ExportMonitoredCalls(filter), ct)), "text/csv; charset=utf-8", "calls.csv");

    /// <summary>One of them: who was in it, when, and what went wrong for whom.</summary>
    [HttpGet("calls/{callId:guid}")]
    [RequirePermission(Permissions.ReportsView)]
    public async Task<ApiResponse<MonitoredCallDetailDto>> Call(Guid callId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMonitoredCall(callId), ct));

    /// <summary>The tenant's networks and buildings, so call quality reads by building (T-242, docs/00 D53).</summary>
    [HttpGet("building-data")]
    [RequirePermission(Permissions.ReportsView)]
    public async Task<ApiResponse<IReadOnlyList<NetworkSiteDto>>> BuildingData(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetBuildingData(), ct));

    /// <summary>Replace them with a building data file (comma or TAB separated, no header); with problems nothing is stored.</summary>
    [HttpPut("building-data")]
    [RequirePermission(Permissions.TenantEdit)]
    [RequestSizeLimit(2 * Application.Features.Admin.BuildingData.MaxBytes)]
    public async Task<ApiResponse<BuildingDataResultDto>> UploadBuildingData(BuildingDataBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UploadBuildingData(body.Content), ct));

    public sealed record BuildingDataBody(string Content);
}
