using BlueChat.Api.Web;
using BlueChat.Application.Features.Presence;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Presence (spec 8.5): reading people's presence in the organisation, and the caller's own.</summary>
[ApiController]
[Route("api/v1/presence")]
[SelfGuarded("Reading is limited to people of the caller's tenant; every change is to the caller's own presence. An organisation's application token (Presence.Read.All) reaches only the read (OrganisationApps).")]
public sealed class PresenceController(IMediator mediator) : ControllerBase
{
    public sealed record HeartbeatBody(string DeviceId, bool Active, string? Platform = null);

    public sealed record StatusBody(PresenceAvailability? Status, DateTimeOffset? Until);

    public sealed record MessageBody(string? Message, DateTimeOffset? Until, bool ShowWhenMessaging);

    public sealed record OutOfOfficeBody(DateTimeOffset? Start, DateTimeOffset? End, string? Message);

    public sealed record WorkLocationBody(WorkLocation? Location, DateTimeOffset? Until);

    public sealed record WorkPlanBody(IReadOnlyList<WorkLocation?>? Days, string? TimeZone, bool? ShareLocation = null);

    public sealed record WorkHoursBody(int? StartMinute, int? EndMinute, int? Days, string? TimeZone, IReadOnlyList<int>? ByDay = null);

    public sealed record PriorityBody(IReadOnlyList<Guid>? UserIds);

    /// <summary>Asking also subscribes the caller to changes for a couple of minutes ("presence.changed" events).</summary>
    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<PresenceDto>>> Get([FromQuery] string ids, CancellationToken ct)
    {
        var parsed = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => Guid.TryParse(value, out var id) ? id : Guid.Empty).ToList();
        return ApiResponse.Ok(await mediator.Send(new GetPresence(parsed.Contains(Guid.Empty) ? [] : parsed, OrganisationApps.IsApp(User)), ct));
    }

    [HttpGet("me")]
    public async Task<ApiResponse<MyPresenceDto>> Me(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetMyPresence(), ct));

    [HttpPost("heartbeat")]
    public async Task<ApiResponse<PresenceDto>> Heartbeat(HeartbeatBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new PresenceHeartbeat(body.DeviceId, body.Active, body.Platform), ct));

    [HttpPut("status")]
    public async Task<ApiResponse<MyPresenceDto>> Status(StatusBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetPresenceStatus(body.Status, body.Until), ct));

    [HttpPut("message")]
    public async Task<ApiResponse<MyPresenceDto>> Message(MessageBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetPresenceMessage(body.Message, body.Until, body.ShowWhenMessaging), ct));

    [HttpPut("out-of-office")]
    public async Task<ApiResponse<MyPresenceDto>> OutOfOffice(OutOfOfficeBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetOutOfOffice(body.Start, body.End, body.Message), ct));

    /// <summary>Where the caller works today (T-476): Office or Remote until the end of their day, null to clear.</summary>
    [HttpPut("work-location")]
    public async Task<ApiResponse<MyPresenceDto>> WorkLocation(WorkLocationBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetWorkLocation(body.Location, body.Until), ct));

    /// <summary>My usual week of work locations (T-479): seven days, Sunday first, in my time zone; null days to clear.</summary>
    [HttpPut("work-plan")]
    public async Task<ApiResponse<MyPresenceDto>> WorkPlan(WorkPlanBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetWorkPlan(body.Days, body.TimeZone, body.ShareLocation), ct));

    /// <summary>My work hours (T-482): start and end minute, the days (Sunday bit 0) and my time zone; null days to clear.</summary>
    [HttpPut("work-hours")]
    public async Task<ApiResponse<MyPresenceDto>> WorkHours(WorkHoursBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetWorkHours(body.StartMinute, body.EndMinute, body.Days, body.TimeZone, body.ByDay), ct));

    [HttpPut("priority")]
    public async Task<ApiResponse<MyPresenceDto>> Priority(PriorityBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetPriorityAccess(body.UserIds ?? []), ct));
}
