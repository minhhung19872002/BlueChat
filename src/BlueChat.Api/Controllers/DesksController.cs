using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Desks (T-1047): everyone of the organisation sees them and reserves one for themselves; admins who edit policies set them up.</summary>
[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class DesksController(IMediator mediator) : ControllerBase
{
    public sealed record ReserveRequest(Guid DeskId, DateTimeOffset StartAt, DateTimeOffset EndAt);

    [HttpGet("desks")]
    [SelfGuarded("Members of the tenant see its desks; the handler refuses guests and the tenant filter scopes the list.")]
    public async Task<ApiResponse<IReadOnlyList<DeskDto>>> List([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        [FromQuery] Guid? reservationId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetDesks(from, to, reservationId), ct));

    [HttpGet("desk-reservations")]
    [SelfGuarded("Only the caller's own reservations.")]
    public async Task<ApiResponse<IReadOnlyList<DeskReservationDto>>> Mine([FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMyDeskReservations(from, to), ct));

    [HttpPost("desk-reservations")]
    [SelfGuarded("Members reserve for themselves; the handler refuses guests and desks of other tenants.")]
    public async Task<ApiResponse<DeskReservationDto>> Reserve(ReserveRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ReserveDesk(request.DeskId, request.StartAt, request.EndAt), ct));

    [HttpPut("desk-reservations/{id:guid}")]
    [SelfGuarded("Only the caller's own reservation.")]
    public async Task<ApiResponse<DeskReservationDto>> Change(Guid id, ReserveRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ChangeDeskReservation(id, request.DeskId, request.StartAt, request.EndAt), ct));

    [HttpDelete("desk-reservations/{id:guid}")]
    [SelfGuarded("Only the caller's own reservation.")]
    public async Task<ApiResponse<object>> Cancel(Guid id, CancellationToken ct)
    {
        await mediator.Send(new CancelDeskReservation(id), ct);
        return ApiResponse.Ok<object>(new { cancelled = true });
    }

    [HttpPost("admin/desks")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<DeskDto>> Add(DeskInput request, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new AddDesk(request), ct));

    [HttpPut("admin/desks/{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<DeskDto>> Update(Guid id, DeskInput request, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new UpdateDesk(id, request), ct));

    [HttpDelete("admin/desks/{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<object>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteDesk(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }
}
