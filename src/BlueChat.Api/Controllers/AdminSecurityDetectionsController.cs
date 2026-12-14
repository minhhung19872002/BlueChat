using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>What the protections caught (T-525): the administrators' security detections report.</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/security-detections")]
public sealed class AdminSecurityDetectionsController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    [RequirePermission(Permissions.ComplianceView)]
    public async Task<ApiResponse<SecurityDetectionsDto>> List([FromQuery] SecurityDetectionKind? kind, [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetSecurityDetections(kind, from, to), ct));
}
