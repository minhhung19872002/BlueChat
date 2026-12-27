using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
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

    /// <summary>"Can edit" or "Can delegate" (T-560): a meeting on the owner's calendar, organised by them; in a channel the owner is in
    /// (T-833: "delegates will also be able to schedule channel meetings on behalf of others", Message Center MC1509796).</summary>
    [HttpPost("{ownerId:guid}/meetings")]
    public async Task<ApiResponse<CreatedMeetingDto>> Create(Guid ownerId, MeetingsController.MeetingBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateMeetingFor(ownerId, new CreateMeeting(body.Title ?? "", body.DescriptionHtml, body.StartAt, body.EndAt,
            body.TimeZone ?? "", body.Recurrence, body.Invitees ?? [], body.TeamId, body.ChannelId, AgendaHtml: body.AgendaHtml, Location: body.Location,
            AllDay: body.AllDay ?? false, InviteChannel: body.InviteChannel)), ct));

    public sealed record MeetingChangeBody(string? Title, DateTimeOffset StartAt, DateTimeOffset EndAt, string? DescriptionHtml = null,
        IReadOnlyList<Guid>? AddUserIds = null, IReadOnlyList<Guid>? RemoveUserIds = null);

    /// <summary>"Can edit" (T-564): the title and time of a meeting the owner organises.</summary>
    [HttpPut("{ownerId:guid}/meetings/{meetingId:guid}")]
    public async Task<ApiResponse<MeetingDto>> Update(Guid ownerId, Guid meetingId, MeetingChangeBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateMeetingFor(ownerId, meetingId, body.Title ?? "", body.StartAt, body.EndAt, body.DescriptionHtml, body.AddUserIds, body.RemoveUserIds), ct));

    [HttpPost("{ownerId:guid}/meetings/{meetingId:guid}/cancel")]
    public async Task<ApiResponse<MeetingDto>> Cancel(Guid ownerId, Guid meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CancelMeetingFor(ownerId, meetingId), ct));

    /// <summary>"Can delegate" only: answer the owner's invitation for them.</summary>
    [HttpPost("{ownerId:guid}/meetings/{meetingId:guid}/response")]
    public async Task<ApiResponse<MeetingDto>> Respond(Guid ownerId, Guid meetingId, MeetingsController.ResponseBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RespondToMeetingFor(ownerId, new RespondToMeeting(meetingId, body.Response, body.Note, body.OccurrenceStart, Proposal: body.Proposal)), ct));

    [HttpGet("{ownerId:guid}/events")]
    public async Task<ApiResponse<IReadOnlyList<SharedEventDto>>> Events(Guid ownerId, [FromQuery] DateTimeOffset from, [FromQuery] DateTimeOffset to,
        CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetSharedCalendar(ownerId, from, to), ct));
}
