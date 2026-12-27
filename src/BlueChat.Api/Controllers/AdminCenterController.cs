using BlueChat.Api.Web;
using BlueChat.Application.Features.AdminCenter;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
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
public sealed class AdminCenterController(IMediator mediator, ICurrentUser me) : ControllerBase
{
    /// <summary>A person's BlueChat card (contract 5.1); editable when the caller may change policies.</summary>
    [HttpGet("users/{sub}/card")]
    [AdminCenterAccess(Permissions.PoliciesView)]
    public async Task<AdminCenterResponse<AdminCenterCardDto>> Card(string sub, CancellationToken ct)
    {
        var canEdit = me.Has(Permissions.PoliciesEdit) && AdminCenter.Caller(HttpContext) is { IsSupport: false };
        var card = await mediator.Send(new GetAdminCenterCard(sub, canEdit), ct);
        Response.Headers.ETag = card.Etag;
        return ApiResponse.AdminCenter(card);
    }

    /// <summary>Changes a card's editable fields with If-Match, all or none (contract 3.4, 5.2).</summary>
    [HttpPatch("users/{sub}/card")]
    [AdminCenterAccess(Permissions.PoliciesEdit, Write = true)]
    public async Task<AdminCenterResponse<AdminCenterCardDto>> PatchCard(string sub, CardPatchBody body, CancellationToken ct)
    {
        var card = await mediator.Send(new PatchAdminCenterCard(sub, Request.Headers.IfMatch.FirstOrDefault(), body.Values), ct);
        Response.Headers.ETag = card.Etag;
        return ApiResponse.AdminCenter(card);
    }

    public sealed record CardPatchBody(System.Text.Json.JsonElement Values);

    /// <summary>BlueChat's part of a BlueID collaboration group: its team (contract 5.4, P-CHAT-24).</summary>
    [HttpGet("groups/{id}")]
    [AdminCenterAccess(Permissions.TeamsView)]
    public async Task<AdminCenterResponse<AdminCenterGroupDto>> Group(string id, CancellationToken ct) =>
        ApiResponse.AdminCenter(await mediator.Send(new GetAdminCenterGroup(id), ct));

    /// <summary>The usage reports BlueChat offers (contract 10.1).</summary>
    [HttpGet("reports")]
    [AdminCenterAccess(Permissions.ReportsView, App = true)]
    public async Task<AdminCenterResponse<AdminCenterReportsDto>> Reports(CancellationToken ct) =>
        ApiResponse.AdminCenter(await mediator.Send(new GetAdminCenterReports(), ct));

    /// <summary>One report over a period, paged; with Accept: text/csv the whole period as CSV (contract 10.2).</summary>
    [HttpGet("reports/{name}")]
    [AdminCenterAccess(Permissions.ReportsView, App = true)]
    public async Task<IActionResult> Report(string name, [FromQuery] string? period, [FromQuery] int? top, [FromQuery] string? cursor, [FromQuery] string? groupBy, CancellationToken ct)
    {
        if (Request.GetTypedHeaders().Accept.Any(a => a.MediaType.Equals("text/csv", StringComparison.OrdinalIgnoreCase)))
        {
            var csv = await mediator.Send(new ExportAdminCenterReport(name, period, groupBy), ct);
            return File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", $"{name}-{period ?? "D30"}.csv");
        }

        return Ok(ApiResponse.AdminCenter(await mediator.Send(new GetAdminCenterReport(name, period, top, cursor, groupBy), ct)));
    }

    /// <summary>Organisation-wide settings (contract 9): the organisation's default guest and meeting policies, retention shown.</summary>
    [HttpGet("settings")]
    [AdminCenterAccess(Permissions.PoliciesView, App = true)]
    public async Task<AdminCenterResponse<AdminCenterSettingsDto>> Settings(CancellationToken ct)
    {
        var canEdit = AdminCenter.Caller(HttpContext) is { IsApp: false, IsSupport: false } && me.Has(Permissions.PoliciesEdit);
        var settings = await mediator.Send(new GetAdminCenterSettings(canEdit), ct);
        Response.Headers.ETag = settings.Etag;
        return ApiResponse.AdminCenter(settings);
    }

    /// <summary>Changes settings with If-Match, all or none (contract 3.4, 9).</summary>
    [HttpPatch("settings")]
    [AdminCenterAccess(Permissions.PoliciesEdit, Write = true)]
    public async Task<AdminCenterResponse<AdminCenterSettingsDto>> PatchSettings(CardPatchBody body, CancellationToken ct)
    {
        var settings = await mediator.Send(new PatchAdminCenterSettings(Request.Headers.IfMatch.FirstOrDefault(), body.Values), ct);
        Response.Headers.ETag = settings.Etag;
        return ApiResponse.AdminCenter(settings);
    }

    /// <summary>DNS records BlueChat needs for a domain (contract 7): none, BlueChat is reached at its own address whatever the domain.</summary>
    [HttpGet("domains/{domain}/records")]
    [AdminCenterAccess(Permissions.PoliciesView, App = true)]
    public AdminCenterResponse<DomainRecordsDto> DomainRecords(string domain) => ApiResponse.AdminCenter(new DomainRecordsDto([]));

    public sealed record DomainRecordsDto(IReadOnlyList<object> Items);

    /// <summary>The organisation's audit log for BlueAdmin's combined search (contract 11).</summary>
    [HttpGet("audit")]
    [AdminCenterAccess(Permissions.AuditView, App = true)]
    public async Task<AdminCenterResponse<AdminCenterAuditDto>> Audit([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] string? actor,
        [FromQuery] string? action, [FromQuery] string? target, [FromQuery] string? q, [FromQuery] int? top, [FromQuery] string? cursor, CancellationToken ct) =>
        ApiResponse.AdminCenter(await mediator.Send(new GetAdminCenterAudit(from, to, actor, action, target, q, top, cursor), ct));

    /// <summary>Feedback people sent from the app (contract 11.1, P-CHAT-14); senders only when they allowed contact.</summary>
    [HttpGet("feedback")]
    [AdminCenterAccess(Permissions.ReportsView, App = true)]
    public async Task<AdminCenterResponse<AdminCenterFeedbackDto>> Feedback([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] string? kind,
        [FromQuery] int? top, [FromQuery] string? cursor, CancellationToken ct) =>
        ApiResponse.AdminCenter(await mediator.Send(new GetAdminCenterFeedback(from, to, kind, top, cursor), ct));

    /// <summary>What BlueChat does when someone leaves (contract 6.1).</summary>
    [HttpGet("users/{sub}/offboarding")]
    [AdminCenterAccess(Permissions.TeamsEdit)]
    public async Task<AdminCenterResponse<AdminCenterStepsDto>> Offboarding(string sub, CancellationToken ct) =>
        ApiResponse.AdminCenter(await mediator.Send(new GetAdminCenterOffboarding(sub), ct));

    /// <summary>Runs (or with dryRun only checks) the chosen steps; quick, so always 200 without an operation (contract 6.2).</summary>
    [HttpPost("users/{sub}/offboarding")]
    [AdminCenterAccess(Permissions.TeamsEdit, Write = true)]
    public async Task<AdminCenterResponse<AdminCenterOffboardingResultDto>> RunOffboarding(string sub, OffboardingBody body, CancellationToken ct) =>
        ApiResponse.AdminCenter(await mediator.Send(new RunAdminCenterOffboarding(sub, body.Steps ?? [], body.DryRun, body.RequestId), ct));

    public sealed record OffboardingBody(IReadOnlyList<AdminCenterStepRun>? Steps, bool DryRun, Guid? RequestId);

    /// <summary>Long operations (contract 8): BlueChat runs none, every step finishes within the request.</summary>
    [HttpGet("operations/{id}")]
    [AdminCenterAccess(Permissions.TeamsEdit)]
    public IActionResult Operation(string id) => Problems.Result(HttpContext, System.Net.HttpStatusCode.NotFound, "operation_not_found");

    /// <summary>Whether BlueChat knows the person yet (contract 5.3).</summary>
    [HttpGet("users/{sub}/provisioning")]
    [AdminCenterAccess(Permissions.PoliciesView)]
    public async Task<AdminCenterResponse<AdminCenterProvisioningDto>> Provisioning(string sub, CancellationToken ct) =>
        ApiResponse.AdminCenter(await mediator.Send(new GetAdminCenterProvisioning(sub), ct));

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
