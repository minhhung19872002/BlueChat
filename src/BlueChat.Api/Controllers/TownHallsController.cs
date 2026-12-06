using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Town halls (T-189, T-190, docs/00 D61): schedule one and start it.</summary>
[ApiController]
[Route("api/v1")]
[SelfGuarded("Anyone signed in schedules a town hall (as a meeting); starting it is for its organisers (MeetingAccess, Organizers).")]
public sealed class TownHallsController(IMediator mediator) : ControllerBase
{
    public sealed record CreateBody(string Title, string? DescriptionHtml, DateTimeOffset StartAt, DateTimeOffset EndAt, string TimeZone,
        IReadOnlyList<Guid>? PresenterIds, bool Public);

    [HttpPost("townhalls")]
    public async Task<ApiResponse<MeetingDto>> Create(CreateBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateTownHall(body.Title ?? "", body.DescriptionHtml, body.StartAt, body.EndAt, body.TimeZone ?? "",
            body.PresenterIds ?? [], body.Public), ct));

    [HttpPost("meetings/{meetingId:guid}/townhall/start")]
    public async Task<ApiResponse<MeetingDto>> Start(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new StartTownHall(meetingId), ct));
}
