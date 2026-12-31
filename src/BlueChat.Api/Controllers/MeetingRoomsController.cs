using BlueChat.Api.Web;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The organisation's meeting rooms (T-511): everyone sees them and whether they are free; admins who edit policies add and
/// delete them; a meeting's organisers book one.</summary>
[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class MeetingRoomsController(IMediator mediator) : ControllerBase
{
    public sealed record RoomRequest(string Name, string? Building, int? Capacity);

    public sealed record BookRequest(Guid? RoomId);

    public sealed record ReleaseRequest(int? AfterMinutes);

    public sealed record CheckInRequest(DateTimeOffset StartAt);

    [HttpGet("meeting-rooms")]
    [SelfGuarded("Everyone in the tenant sees its rooms; the tenant filter scopes the list and the bookings.")]
    public async Task<ApiResponse<IReadOnlyList<BookableRoomDto>>> List([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
        [FromQuery] Guid? meetingId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetBookableRooms(from, to, meetingId), ct));

    [HttpPost("admin/meeting-rooms")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<BookableRoomDto>> Add(RoomRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddBookableRoom(request.Name, request.Building, request.Capacity), ct));

    /// <summary>Whether, and when, the room is released if nobody of a meeting checks in (T-1049).</summary>
    [HttpPut("admin/meeting-rooms/{id:guid}/release")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<BookableRoomDto>> Release(Guid id, ReleaseRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetRoomRelease(id, request.AfterMinutes), ct));

    [HttpDelete("admin/meeting-rooms/{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<object>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteBookableRoom(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    [HttpPut("meetings/{meetingId:guid}/room")]
    [SelfGuarded("The handler lets only the meeting's organisers book its room.")]
    public async Task<ApiResponse<MeetingDto>> Book(Guid meetingId, BookRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetMeetingRoom(meetingId, request.RoomId), ct));

    [HttpPost("meetings/{meetingId:guid}/room/check-in")]
    [SelfGuarded("The handler lets only the meeting's people check in to its room.")]
    public async Task<ApiResponse<MeetingDto>> CheckIn(Guid meetingId, CheckInRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CheckInToRoom(meetingId, request.StartAt), ct));
}
