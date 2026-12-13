using BlueChat.Api.Web;
using BlueChat.Application.Features.Activity;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The caller's activity feed (spec 8.4).</summary>
[ApiController]
[Route("api/v1/activity")]
[SelfGuarded("Every operation reads or changes only the caller's own feed, filtered to what they may still read.")]
public sealed class ActivityController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<ActivityItemDto>>> List([FromQuery] ActivityFilter filter = ActivityFilter.All,
        [FromQuery] DateTimeOffset? before = null, [FromQuery] int limit = 50, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetActivity(filter, before, limit), ct));

    [HttpGet("badge")]
    public async Task<ApiResponse<object>> Badge(CancellationToken ct) => ApiResponse.Ok<object>(new { count = await mediator.Send(new GetActivityBadge(), ct) });

    [HttpGet("teams-badge")]
    public async Task<ApiResponse<object>> TeamsBadge(CancellationToken ct) => ApiResponse.Ok<object>(new { count = await mediator.Send(new GetTeamsBadge(), ct) });

    /// <summary>Every channel read at once (T-319): the Teams list's "Mark all as read" and Shift+Enter.</summary>
    [HttpPost("channels/read-all")]
    public async Task<ApiResponse<object>> ChannelsReadAll(CancellationToken ct)
    {
        await mediator.Send(new MarkAllChannelActivityRead(), ct);
        return ApiResponse.Ok<object>(new { read = true });
    }

    [HttpPost("channels/{channelId:guid}/read")]
    public async Task<ApiResponse<object>> ChannelRead(Guid channelId, CancellationToken ct)
    {
        await mediator.Send(new MarkChannelActivityRead(channelId), ct);
        return ApiResponse.Ok<object>(new { read = true });
    }

    [HttpPost("seen")]
    public async Task<ApiResponse<object>> Seen(CancellationToken ct)
    {
        await mediator.Send(new MarkActivitySeen(), ct);
        return ApiResponse.Ok<object>(new { seen = true });
    }

    [HttpPost("read-all")]
    public async Task<ApiResponse<object>> ReadAll(CancellationToken ct)
    {
        await mediator.Send(new MarkAllActivityRead(), ct);
        return ApiResponse.Ok<object>(new { read = true });
    }

    [HttpPost("{id:guid}/read")]
    public async Task<ApiResponse<object>> Read(Guid id, CancellationToken ct)
    {
        await mediator.Send(new MarkActivityRead(id, true), ct);
        return ApiResponse.Ok<object>(new { read = true });
    }

    [HttpPost("{id:guid}/unread")]
    public async Task<ApiResponse<object>> Unread(Guid id, CancellationToken ct)
    {
        await mediator.Send(new MarkActivityRead(id, false), ct);
        return ApiResponse.Ok<object>(new { read = false });
    }
}
