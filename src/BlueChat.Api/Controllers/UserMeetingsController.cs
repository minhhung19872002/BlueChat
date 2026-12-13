using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>
/// An organisation's application scheduling meetings for one of its people (role Meetings.ReadWrite.All, Graph
/// <c>/users/{userId}/onlineMeetings</c>; T-215, docs/00 D89): create, read, change and cancel the meetings that person organises.
/// </summary>
[ApiController]
[Route("api/v1/users/{userId:guid}/meetings")]
[SelfGuarded("Only an organisation's application token with Meetings.ReadWrite.All reaches it (OrganisationApps); the request acts as the organiser named in the path, a person of that organisation, whose own meeting rules apply.")]
public sealed class UserMeetingsController(IMediator mediator) : ControllerBase
{
    [HttpPost]
    public async Task<ApiResponse<CreatedMeetingDto>> Create(Guid userId, MeetingsController.MeetingBody body, CancellationToken ct)
    {
        await ActAsync(userId, ct);
        return ApiResponse.Ok(await mediator.Send(new CreateMeeting(body.Title ?? "", body.DescriptionHtml, body.StartAt, body.EndAt, body.TimeZone ?? "",
            body.Recurrence, body.Invitees ?? [], body.TeamId, body.ChannelId), ct));
    }

    [HttpGet("{meetingId:guid}")]
    public async Task<ApiResponse<MeetingDto>> Get(Guid userId, Guid meetingId, CancellationToken ct)
    {
        await ActAsync(userId, ct);
        return ApiResponse.Ok(Organised(userId, await mediator.Send(new GetMeeting(meetingId), ct)));
    }

    [HttpPut("{meetingId:guid}")]
    public async Task<ApiResponse<MeetingDto>> Update(Guid userId, Guid meetingId, MeetingsController.MeetingBody body, CancellationToken ct)
    {
        await ActAsync(userId, ct);
        Organised(userId, await mediator.Send(new GetMeeting(meetingId), ct));
        return ApiResponse.Ok(await mediator.Send(new UpdateMeeting(meetingId, body.Title ?? "", body.DescriptionHtml, body.StartAt, body.EndAt,
            body.TimeZone ?? "", body.Recurrence, body.Invitees ?? []), ct));
    }

    /// <summary>Graph's DELETE of an online meeting: the meeting is cancelled and its invitees told.</summary>
    [HttpDelete("{meetingId:guid}")]
    public async Task<ApiResponse<MeetingDto>> Cancel(Guid userId, Guid meetingId, CancellationToken ct)
    {
        await ActAsync(userId, ct);
        Organised(userId, await mediator.Send(new GetMeeting(meetingId), ct));
        return ApiResponse.Ok(await mediator.Send(new CancelMeeting(meetingId), ct));
    }

    private async Task ActAsync(Guid userId, CancellationToken ct)
    {
        if (!OrganisationApps.IsApp(User))
        {
            throw AppException.Forbidden("insufficient_scope");
        }

        await mediator.Send(new ActAsMeetingOrganiser(userId), ct);
    }

    /// <summary>Only meetings the person organises: one they are merely invited to is not theirs to read or change here.</summary>
    private static MeetingDto Organised(Guid userId, MeetingDto meeting) =>
        meeting.OrganizerId == userId ? meeting : throw AppException.NotFound("meeting_not_found");
}
