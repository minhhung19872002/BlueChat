using BlueChat.Api.Web;
using BlueChat.Application.Features.Calls;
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
        IReadOnlyList<Guid>? PresenterIds, bool Public, Guid? TemplateId = null, Guid? DuplicateOf = null, bool Discoverable = false);

    [HttpPost("townhalls")]
    public async Task<ApiResponse<MeetingDto>> Create(CreateBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateTownHall(body.Title ?? "", body.DescriptionHtml, body.StartAt, body.EndAt, body.TimeZone ?? "",
            body.PresenterIds ?? [], body.Public, body.TemplateId, body.DuplicateOf, body.Discoverable), ct));

    /// <summary>The event's group chat for its organisers and presenters (T-497); made on first use.</summary>
    [HttpPost("meetings/{meetingId:guid}/event-chat")]
    public async Task<ApiResponse<EventChatDto>> EventChat(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new OpenEventChat(meetingId), ct));

    [HttpPost("meetings/{meetingId:guid}/townhall/start")]
    public async Task<ApiResponse<MeetingDto>> Start(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new StartTownHall(meetingId), ct));

    public sealed record RecordingBody(Guid? RecordingId);

    /// <summary>Publishes one of the town hall's recordings to the people it was open to, or takes it back (T-1044).</summary>
    [HttpPut("meetings/{meetingId:guid}/townhall/recording")]
    public async Task<ApiResponse<MeetingRecapDto>> PublishRecording(Guid meetingId, RecordingBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new PublishTownHallRecording(meetingId, body.RecordingId), ct));

    /// <summary>A ticket to watch the live town hall as an attendee (T-660), for its organisers and presenters.</summary>
    [HttpPost("meetings/{meetingId:guid}/townhall/preview")]
    public async Task<ApiResponse<CallTicketDto>> Preview(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new PreviewTownHall(meetingId), ct));

    /// <summary>The town hall's polls for one of its attendees (T-811); empty for anyone else.</summary>
    [HttpGet("meetings/{meetingId:guid}/townhall/polls")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Infrastructure.Chat.PollView>>> Polls(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Polls.GetTownHallPolls(meetingId), ct));

    [HttpPost("meetings/{meetingId:guid}/townhall/restart")]
    public async Task<ApiResponse<MeetingDto>> Restart(Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RestartTownHall(meetingId), ct));
}
