using BlueChat.Api.Web;
using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Messages people reported as suspicious (T-324): the compliance officers' queue.</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/message-reports")]
public sealed class AdminMessageReportsController(IMediator mediator) : ControllerBase
{
    public sealed record ReviewBody(MessageReportStatus Status, string? Note);

    [HttpGet]
    [RequirePermission(Permissions.ComplianceView)]
    public async Task<ApiResponse<IReadOnlyList<MessageReportDto>>> List([FromQuery] MessageReportStatus? status, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMessageReports(status), ct));

    [HttpPost("{id:guid}/review")]
    [RequirePermission(Permissions.ComplianceEdit)]
    public async Task<ApiResponse<MessageReportDto>> Review(Guid id, [FromBody] ReviewBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ReviewMessageReport(id, body.Status, body.Note), ct));
}
