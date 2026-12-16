using BlueChat.Api.Web;
using BlueChat.Application.Features.Admin;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/admin/audit")]
public sealed class AdminAuditController(IMediator mediator) : ControllerBase
{
    /// <summary>Walks the audit hash chain and reports the first altered row, if any.</summary>
    [HttpGet("verify")]
    [RequirePermission(Permissions.AuditView)]
    public async Task<ApiResponse<AuditVerification>> Verify(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new VerifyAuditChain(), ct));

    /// <summary>The organisation's audit rows, newest first (T-243); page with <c>before</c> (the last row's id).</summary>
    [HttpGet]
    [RequirePermission(Permissions.AuditView)]
    public async Task<ApiResponse<IReadOnlyList<AuditRowDto>>> List([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] string? action,
        [FromQuery] Guid? userId, [FromQuery] long? before, [FromQuery] int limit = 100, [FromQuery] string? keyword = null, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetAuditLog(from, to, action, userId, before, limit, keyword), ct));

    /// <summary>The same rows as a CSV download.</summary>
    [HttpGet("export")]
    [RequirePermission(Permissions.AuditView)]
    public async Task<IActionResult> Export([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] string? action,
        [FromQuery] Guid? userId, [FromQuery] string? keyword, CancellationToken ct) =>
        File(System.Text.Encoding.UTF8.GetBytes(await mediator.Send(new ExportAuditLog(from, to, action, userId, keyword), ct)), "text/csv; charset=utf-8", "audit-log.csv");
}
