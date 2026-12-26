using BlueChat.Api.Web;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>The organisation's sensitivity labels for teams (T-918): everyone reads them; admins who edit policies make, change and delete them.</summary>
[ApiController]
[Authorize]
[Route("api/v1")]
public sealed class TeamLabelsController(IMediator mediator) : ControllerBase
{
    [HttpGet("team-labels")]
    [SelfGuarded("Everyone in the tenant sees its team labels; the tenant filter scopes the list.")]
    public async Task<ApiResponse<IReadOnlyList<TeamLabelDto>>> List(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetTeamLabels(), ct));

    public sealed record LabelBody(string Name, string? Description, TeamVisibility? Privacy, bool AllowGuests = true, bool Discoverable = true,
        TeamLabelSharing Sharing = TeamLabelSharing.Any, bool Default = false, bool AllowForwarding = true)
    {
        internal CreateTeamLabel ToRequest() => new(Name ?? "", Description, Privacy, AllowGuests, Discoverable, Sharing, Default, AllowForwarding);
    }

    [HttpPost("admin/team-labels")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<TeamLabelDto>> Create(LabelBody body, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(body.ToRequest(), ct));

    /// <summary>Changes a label; the teams that carry it follow at once.</summary>
    [HttpPut("admin/team-labels/{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<TeamLabelDto>> Update(Guid id, LabelBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateTeamLabel(id, body.ToRequest()), ct));

    [HttpDelete("admin/team-labels/{id:guid}")]
    [RequirePermission(Permissions.PoliciesEdit)]
    public async Task<ApiResponse<object>> Delete(Guid id, CancellationToken ct)
    {
        await mediator.Send(new DeleteTeamLabel(id), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }
}
