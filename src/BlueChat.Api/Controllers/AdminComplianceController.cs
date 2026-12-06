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
    public sealed record RetentionBody(string Name, RetentionLocations Locations, RetentionAction Action, int Days, bool Enabled = true);

    public sealed record HoldBody(string Name, IReadOnlyList<Guid>? UserIds, IReadOnlyList<Guid>? TeamIds);

    [HttpGet("retention")]
    [RequirePermission(Permissions.ComplianceView)]
    public async Task<ApiResponse<IReadOnlyList<RetentionPolicyDto>>> Retention(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetRetentionPolicies(), ct));

    [HttpGet("retention/preview")]
    [RequirePermission(Permissions.ComplianceView)]
    public async Task<ApiResponse<RetentionPreviewDto>> Preview(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new PreviewRetention(), ct));

    [HttpPost("retention")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<RetentionPolicyDto>> CreateRetention(RetentionBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveRetentionPolicy(null, body.Name ?? "", body.Locations, body.Action, body.Days, body.Enabled), ct));

    [HttpPut("retention/{id:guid}")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<RetentionPolicyDto>> UpdateRetention(Guid id, RetentionBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SaveRetentionPolicy(id, body.Name ?? "", body.Locations, body.Action, body.Days, body.Enabled), ct));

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
