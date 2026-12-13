using BlueChat.Api.Web;
using BlueChat.Application.Features.Me;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

[ApiController]
[Route("api/v1/me")]
[SelfGuarded("Reads and writes only the caller's own profile and settings.")]
public sealed class MeController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<MeDto>> Get(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetMe(), ct));

    [HttpGet("settings")]
    public async Task<ApiResponse<UserSettingsDto>> GetSettings(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMySettings(), ct));

    [HttpPut("settings")]
    public async Task<ApiResponse<UserSettingsDto>> PutSettings(UserSettingsDto settings, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateMySettings(settings), ct));

    /// <summary>Channel posts the caller follows (T-047, the "Followed threads" quick view).</summary>
    [HttpGet("followed-posts")]
    public async Task<ApiResponse<IReadOnlyList<BlueChat.Application.Features.Teams.FollowedPostDto>>> FollowedPosts([FromQuery] int limit = 50, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new BlueChat.Application.Features.Teams.GetFollowedPosts(limit), ct));

    [HttpGet("notifying-apps")]
    public async Task<ApiResponse<IReadOnlyList<NotifyingAppDto>>> NotifyingApps(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetNotifyingApps(), ct));

    public sealed record SpeedDialBody(IReadOnlyList<Guid> UserIds);

    [HttpGet("speed-dial")]
    public async Task<ApiResponse<IReadOnlyList<SpeedDialEntry>>> GetSpeedDial(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetSpeedDial(), ct));

    [HttpPut("speed-dial")]
    public async Task<ApiResponse<IReadOnlyList<SpeedDialEntry>>> PutSpeedDial(SpeedDialBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetSpeedDial(body.UserIds ?? []), ct));

    /// <summary>Feedback for the organisation's administrators (P-CHAT-14); the sender is kept only when they allow contact.</summary>
    [HttpPost("feedback")]
    public async Task<ApiResponse<SendFeedbackResult>> SendFeedback(SendFeedback body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(body, ct));
}
