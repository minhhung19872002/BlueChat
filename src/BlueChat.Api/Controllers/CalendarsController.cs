using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Calendars people in my organisation share with me (T-557).</summary>
[ApiController]
[Route("api/v1/calendars")]
[SelfGuarded("Only calendars whose owner shares them with the caller, at the level they chose (GetSharedCalendarHandler).")]
public sealed class CalendarsController(IMediator mediator) : ControllerBase
{
    [HttpGet("shared-with-me")]
    public async Task<ApiResponse<IReadOnlyList<SharedCalendarDto>>> SharedWithMe(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetCalendarsSharedWithMe(), ct));

    [HttpGet("{ownerId:guid}")]
    public async Task<ApiResponse<SharedCalendarDto>> Get(Guid ownerId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetSharedCalendarInfo(ownerId), ct));

    [HttpGet("{ownerId:guid}/events")]
    public async Task<ApiResponse<IReadOnlyList<SharedEventDto>>> Events(Guid ownerId, [FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to,
        CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetSharedCalendar(ownerId, from, to), ct));
}
