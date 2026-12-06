using BlueChat.Api.Web;
using BlueChat.Application.Features.Admin;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Retention policies and legal holds (spec §10.3, T-250, T-251, docs/00 D57).</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/compliance")]
public sealed class AdminComplianceController(IMediator mediator) : ControllerBase
{
    public sealed record RetentionBody(string Name, RetentionLocations Locations, RetentionAction Action, int Days, bool Enabled = true,
        IReadOnlyList<Guid>? UserIds = null, IReadOnlyList<Guid>? TeamIds = null);

    public sealed record HoldBody(string Name, IReadOnlyList<Guid>? UserIds, IReadOnlyList<Guid>? TeamIds);

    /// <summary>Teams by name, to place on hold (T-251).</summary>
    [HttpGet("teams")]
    [RequirePermission(Permissions.ComplianceView)]
    public async Task<ApiResponse<IReadOnlyList<ComplianceTeamDto>>> Teams([FromQuery] string? q, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new FindTeamsForCompliance(q ?? ""), ct));

    [HttpGet("retention")]
    [RequirePermission(Permissions.ComplianceView)]
    public async Task<ApiResponse<IReadOnlyList<RetentionPolicyDto>>> Retention(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetRetentionPolicies(), ct));

    [HttpGet("retention/preview")]
    [RequirePermission(Permissions.ComplianceView)]
    public async Task<ApiResponse<RetentionPreviewDto>> Preview(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new PreviewRetention(), ct));

    [HttpPost("retention")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<RetentionPolicyDto>> CreateRetention(RetentionBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveRetentionPolicy(null, body.Name ?? "", body.Locations, body.Action, body.Days, body.Enabled, body.UserIds, body.TeamIds), ct));

    [HttpPut("retention/{id:guid}")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<RetentionPolicyDto>> UpdateRetention(Guid id, RetentionBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveRetentionPolicy(id, body.Name ?? "", body.Locations, body.Action, body.Days, body.Enabled, body.UserIds, body.TeamIds), ct));

    [HttpDelete("retention/{id:guid}")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<bool>> DeleteRetention(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteRetentionPolicy(id), ct);
        return ApiResponse.Ok(true);
    }

    /// <summary>eDiscovery (T-252): count and the newest 100 hits.</summary>
    [HttpPost("ediscovery/search")]
    [RequirePermission(Permissions.EDiscovery)]
    public async Task<ApiResponse<EDiscoveryResultDto>> Search(EDiscoveryQuery body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SearchEDiscovery(body), ct));

    /// <summary>eDiscovery export: a ZIP with messages.jsonl and a manifest of SHA-256 digests.</summary>
    [HttpPost("ediscovery/export")]
    [RequirePermission(Permissions.EDiscovery)]
    public async Task<IActionResult> Export(EDiscoveryQuery body, CancellationToken ct) =>
        File(await mediator.Send(new ExportEDiscovery(body), ct), "application/zip", "ediscovery.zip");

    public sealed record SegmentBody(string Name, IReadOnlyList<Guid>? UserIds);

    public sealed record BarrierBody(Guid SegmentA, Guid SegmentB);

    public sealed record DlpBody(string Name, SensitiveInfoTypes Types, IReadOnlyList<string>? Keywords, RetentionLocations Locations, bool Enabled = true,
        bool AllowOverride = false);

    /// <summary>Information barriers (T-253): segments and the barriers between them.</summary>
    [HttpGet("barriers")]
    [RequirePermission(Permissions.ComplianceView)]
    public async Task<ApiResponse<BarriersDto>> Barriers(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetBarriers(), ct));

    [HttpPost("segments")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<SegmentDto>> CreateSegment(SegmentBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveSegment(null, body.Name ?? "", body.UserIds ?? []), ct));

    [HttpPut("segments/{id:guid}")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<SegmentDto>> UpdateSegment(Guid id, SegmentBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveSegment(id, body.Name ?? "", body.UserIds ?? []), ct));

    [HttpDelete("segments/{id:guid}")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<bool>> DeleteSegment(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteSegment(id), ct);
        return ApiResponse.Ok(true);
    }

    [HttpPost("barriers")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<BarrierDto>> CreateBarrier(BarrierBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddBarrier(body.SegmentA, body.SegmentB), ct));

    [HttpDelete("barriers/{id:guid}")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<bool>> DeleteBarrier(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteBarrier(id), ct);
        return ApiResponse.Ok(true);
    }

    /// <summary>Data loss prevention (T-254).</summary>
    [HttpGet("dlp")]
    [RequirePermission(Permissions.ComplianceView)]
    public async Task<ApiResponse<IReadOnlyList<DlpPolicyDto>>> Dlp(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetDlpPolicies(), ct));

    [HttpPost("dlp")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<DlpPolicyDto>> CreateDlp(DlpBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveDlpPolicy(null, body.Name ?? "", body.Types, body.Keywords ?? [], body.Locations, body.Enabled, body.AllowOverride), ct));

    [HttpPut("dlp/{id:guid}")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<DlpPolicyDto>> UpdateDlp(Guid id, DlpBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveDlpPolicy(id, body.Name ?? "", body.Types, body.Keywords ?? [], body.Locations, body.Enabled, body.AllowOverride), ct));

    [HttpDelete("dlp/{id:guid}")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<bool>> DeleteDlp(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteDlpPolicy(id), ct);
        return ApiResponse.Ok(true);
    }

    [HttpGet("holds")]
    [RequirePermission(Permissions.ComplianceView)]
    public async Task<ApiResponse<IReadOnlyList<LegalHoldDto>>> Holds(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetLegalHolds(), ct));

    [HttpPost("holds")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<LegalHoldDto>> CreateHold(HoldBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveLegalHold(null, body.Name ?? "", body.UserIds ?? [], body.TeamIds ?? []), ct));

    [HttpPut("holds/{id:guid}")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<LegalHoldDto>> UpdateHold(Guid id, HoldBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveLegalHold(id, body.Name ?? "", body.UserIds ?? [], body.TeamIds ?? []), ct));

    [HttpPost("holds/{id:guid}/release")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<LegalHoldDto>> Release(Guid id, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new ReleaseLegalHold(id), ct));
}
