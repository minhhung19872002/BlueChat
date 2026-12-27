using BlueChat.Api.Web;
using BlueChat.Application.Features.Calls;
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
            body.Recurrence, body.Invitees ?? [], body.TeamId, body.ChannelId, AgendaHtml: body.AgendaHtml, Location: body.Location, AllDay: body.AllDay ?? false,
            InviteChannel: body.InviteChannel), ct));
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
            body.TimeZone ?? "", body.Recurrence, body.Invitees ?? [], body.AgendaHtml, body.AgendaVersion, body.Location, body.AllDay), ct));
    }

    /// <summary>Graph's DELETE of an online meeting: the meeting is cancelled and its invitees told.</summary>
    [HttpDelete("{meetingId:guid}")]
    public async Task<ApiResponse<MeetingDto>> Cancel(Guid userId, Guid meetingId, CancellationToken ct)
    {
        await ActAsync(userId, ct);
        Organised(userId, await mediator.Send(new GetMeeting(meetingId), ct));
        return ApiResponse.Ok(await mediator.Send(new CancelMeeting(meetingId), ct));
    }

    /// <summary>
    /// The meeting's attendance reports, one per time it met (Graph "List meetingAttendanceReports", learn.microsoft.com/graph/api/
    /// meetingattendancereport-list, read 2026-12-13: <c>GET /users/{userId}/onlineMeetings/{meetingId}/attendanceReports</c>, application
    /// OnlineMeetingArtifact.Read.All; "the attendance reports of an online meeting. Each time an online meeting ends, an attendance report
    /// is generated for that session").
    /// </summary>
    [HttpGet("{meetingId:guid}/attendance-reports")]
    public async Task<ApiResponse<IReadOnlyList<MeetingRoomDto>>> AttendanceReports(Guid userId, Guid meetingId, CancellationToken ct)
    {
        await ActAsync(userId, ct);
        Organised(userId, await mediator.Send(new GetMeeting(meetingId), ct));
        return ApiResponse.Ok(await mediator.Send(new GetMeetingRooms(meetingId), ct));
    }

    /// <summary>One report with its attendance records (Graph meetingattendancereport-get with <c>$expand=attendanceRecords</c>).</summary>
    [HttpGet("{meetingId:guid}/attendance-reports/{reportId:guid}")]
    public async Task<ApiResponse<AttendanceReportDto>> AttendanceReport(Guid userId, Guid meetingId, Guid reportId, CancellationToken ct)
    {
        await ActAsync(userId, ct);
        Organised(userId, await mediator.Send(new GetMeeting(meetingId), ct));
        var report = await mediator.Send(new GetAttendance(reportId), ct);
        return ApiResponse.Ok(report.MeetingId == meetingId ? report : throw AppException.NotFound("meeting_not_found"));
    }

    /// <summary>
    /// The meeting's ready recordings (Graph "List recordings", learn.microsoft.com/graph/api/onlinemeeting-list-recordings, read 2026-12-13:
    /// <c>GET /users/{userId}/onlineMeetings/{meetingId}/recordings</c>, application OnlineMeetingRecording.Read.All, here part of
    /// Meetings.ReadWrite.All), and one recording with its stream files (Graph <c>…/recordings/{id}</c> and <c>/content</c>).
    /// </summary>
    [HttpGet("{meetingId:guid}/recordings")]
    public async Task<ApiResponse<IReadOnlyList<RecordingDto>>> Recordings(Guid userId, Guid meetingId, CancellationToken ct)
    {
        await ActAsync(userId, ct);
        var meeting = Organised(userId, await mediator.Send(new GetMeeting(meetingId), ct));
        return ApiResponse.Ok(await mediator.Send(new GetChatRecordings(meeting.ConversationId), ct));
    }

    [HttpGet("{meetingId:guid}/recordings/{recordingId:guid}")]
    public async Task<ApiResponse<RecordingDto>> Recording(Guid userId, Guid meetingId, Guid recordingId, CancellationToken ct) =>
        ApiResponse.Ok(await OfMeetingAsync(userId, meetingId, recordingId, ct));

    [HttpGet("{meetingId:guid}/recordings/{recordingId:guid}/files/{file}")]
    public async Task<IActionResult> RecordingFile(Guid userId, Guid meetingId, Guid recordingId, string file,
        [FromServices] BlueChat.Infrastructure.Storage.IObjectStore store, CancellationToken ct)
    {
        await OfMeetingAsync(userId, meetingId, recordingId, ct);
        return await RecordingFiles.ServeAsync(this, mediator, store, recordingId, file, ct);
    }

    private async Task<RecordingDto> OfMeetingAsync(Guid userId, Guid meetingId, Guid recordingId, CancellationToken ct)
    {
        await ActAsync(userId, ct);
        var meeting = Organised(userId, await mediator.Send(new GetMeeting(meetingId), ct));
        var recording = await mediator.Send(new GetRecording(recordingId), ct);
        return recording.ConversationId == meeting.ConversationId ? recording : throw AppException.NotFound("recording_not_found");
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
