using BlueChat.Api.Web;
using BlueChat.Application.Features.Calls;
using BlueChat.Infrastructure.Calls;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Calls in chats (T-130–T-133, docs/00 D34).</summary>
[ApiController]
[Route("api/v1")]
[SelfGuarded("Every call belongs to a chat: the handlers require a current member of that chat.")]
public sealed class CallsController(IMediator mediator) : ControllerBase
{
    public sealed record StartBody(bool Video);

    [HttpPost("chats/{conversationId:guid}/calls")]
    public async Task<ApiResponse<CallDto>> Start(Guid conversationId, StartBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new StartCall(conversationId, body.Video), ct));

    /// <summary>Call history (T-138), newest first; page with <c>before</c> (the last row's startedAt).</summary>
    [HttpGet("calls")]
    public async Task<ApiResponse<IReadOnlyList<CallHistoryEntry>>> History([FromQuery] DateTimeOffset? before, [FromQuery] int limit = 50,
        CancellationToken ct = default) => ApiResponse.Ok(await mediator.Send(new GetCallHistory(before, limit), ct));

    [HttpGet("calls/{callId:guid}")]
    public async Task<ApiResponse<CallDto>> Get(Guid callId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetCall(callId), ct));

    [HttpPost("calls/{callId:guid}/ticket")]
    public async Task<ApiResponse<CallTicketDto>> Ticket(Guid callId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetCallTicket(callId), ct));

    public sealed record InviteBody(Guid UserId);

    [HttpPost("calls/{callId:guid}/participants")]
    public async Task<ApiResponse<CallDto>> Invite(Guid callId, InviteBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new InviteToCall(callId, body.UserId), ct));

    public sealed record LobbyBody(IReadOnlyList<Guid>? UserIds, bool Admit);

    /// <summary>A meeting's lobby (T-151): let people in (no ids: everyone waiting) or turn them away.</summary>
    [HttpPost("calls/{callId:guid}/lobby")]
    public async Task<ApiResponse<CallDto>> Lobby(Guid callId, LobbyBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AnswerLobby(callId, body.UserIds ?? [], body.Admit), ct));

    public sealed record ModerateBody(ModerationAction Action, IReadOnlyList<Guid>? UserIds);

    /// <summary>Mute people (none named: everyone but me) or remove them from a meeting's room (T-164, T-165).</summary>
    [HttpPost("calls/{callId:guid}/moderate")]
    public async Task<ApiResponse<CallDto>> Moderate(Guid callId, ModerateBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ModerateCall(callId, body.Action, body.UserIds ?? []), ct));

    public sealed record RoleBody(BlueChat.Domain.CallRole Role);

    /// <summary>Make someone a presenter or an attendee during the meeting (T-152).</summary>
    [HttpPut("calls/{callId:guid}/participants/{userId:guid}/role")]
    public async Task<ApiResponse<CallDto>> Role(Guid callId, Guid userId, RoleBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetCallRole(callId, userId, body.Role), ct));

    /// <summary>A meeting room's attendance (T-176), for its organiser.</summary>
    [HttpGet("calls/{callId:guid}/attendance")]
    public async Task<ApiResponse<AttendanceReportDto>> Attendance(Guid callId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetAttendance(callId), ct));

    /// <summary>The same as CSV to download (T-176).</summary>
    [HttpGet("calls/{callId:guid}/attendance.csv")]
    public async Task<IActionResult> AttendanceCsv(Guid callId, CancellationToken ct)
    {
        var report = await mediator.Send(new GetAttendance(callId), ct);
        var name = $"attendance-{report.StartedAt.UtcDateTime:yyyy-MM-dd-HHmm}.csv";
        return File(System.Text.Encoding.UTF8.GetBytes(GetAttendanceHandler.Csv(report)), "text/csv; charset=utf-8", name);
    }

    /// <summary>End the meeting for everyone (T-165).</summary>
    [HttpPost("calls/{callId:guid}/end")]
    public async Task<ApiResponse<CallDto>> End(Guid callId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new EndCallForEveryone(callId), ct));

    [HttpPost("calls/{callId:guid}/decline")]
    public async Task<ApiResponse<CallDto>> Decline(Guid callId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new DeclineCall(callId), ct));

    /// <summary>The public key media nodes check call tickets with (JWKS, RFC 7517); no secret in it.</summary>
    [AllowAnonymous]
    [HttpGet("calls/ticket-keys")]
    public async Task<IActionResult> TicketKeys([FromServices] CallTicketKeys keys)
    {
        Response.Headers.CacheControl = "public, max-age=300";
        return new JsonResult(await keys.JwksAsync());
    }
}
