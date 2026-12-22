using BlueChat.Api.Web;
using BlueChat.Application.Features.Admin;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

/// <summary>Every team of the organisation for admins (spec §10.2, T-230, docs/00 D55).</summary>
[ApiController]
[Authorize]
[Route("api/v1/admin/teams")]
public sealed class AdminTeamsController(IMediator mediator) : ControllerBase
{
    public sealed record ArchivedBody(bool Archived);

    public sealed record RoleBody(TeamMemberRole Role);

    [HttpGet]
    [RequirePermission(Permissions.TeamsView)]
    public async Task<ApiResponse<IReadOnlyList<AdminTeamDto>>> List([FromQuery] string? q, [FromQuery] bool ownerless = false, [FromQuery] bool deleted = false,
        [FromQuery] int? expiresWithinDays = null, CancellationToken ct = default) =>
        ApiResponse.Ok(await mediator.Send(new GetAdminTeams(q, ownerless, deleted, expiresWithinDays is { } days ? Math.Clamp(days, 1, 365) : null), ct));

    public sealed record ExpirationBody(int? LifetimeDays);

    /// <summary>The team expiration policy (T-741): lifetime in days, null when off.</summary>
    [HttpGet("expiration")]
    [RequirePermission(Permissions.TeamsView)]
    public async Task<ApiResponse<TeamExpirationPolicyDto>> Expiration(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetTeamExpirationPolicy(), ct));

    [HttpPut("expiration")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<TeamExpirationPolicyDto>> SetExpiration(ExpirationBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetTeamExpirationPolicy(body.LifetimeDays), ct));

    /// <summary>Who manages tags in the organisation's teams (T-895).</summary>
    [HttpGet("tagging")]
    [RequirePermission(Permissions.TeamsView)]
    public async Task<ApiResponse<TagManagementDto>> Tagging(CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new GetTagManagement(), ct));

    public sealed record TaggingBody(TagManagers Managers, bool OwnersCanChange);

    [HttpPut("tagging")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<TagManagementDto>> SetTagging(TaggingBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SetTagManagement(body.Managers, body.OwnersCanChange), ct));

    /// <summary>A team with its settings, to edit it (T-898).</summary>
    [HttpGet("{teamId:guid}")]
    [RequirePermission(Permissions.TeamsView)]
    public async Task<ApiResponse<TeamDto>> Get(Guid teamId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new AdminGetTeam(teamId), ct));

    public sealed record NewTeamBody(string Name, string? Description, TeamVisibility Visibility, string FirstChannelName, IReadOnlyList<Guid>? OwnerIds,
        Guid? LabelId = null);

    /// <summary>Adds a team for its owners (T-907); the admin is not in it unless named.</summary>
    [HttpPost]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<TeamDto>> Create(NewTeamBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AdminCreateTeam(body.Name, body.Description, body.Visibility, body.FirstChannelName, body.OwnerIds ?? [], body.LabelId), ct));

    public sealed record TeamBody(string Name, string? Description, TeamVisibility? Visibility = null, UpdateTeamSettings? Settings = null, Guid? LabelId = null);

    [HttpPut("{teamId:guid}")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<TeamDto>> Update(Guid teamId, TeamBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AdminUpdateTeam(teamId, body.Name, body.Description, body.Visibility, body.Settings, body.LabelId), ct));

    [HttpPost("{teamId:guid}/renew")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<TeamDto>> Renew(Guid teamId, CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new AdminRenewTeam(teamId), ct));

    [HttpGet("{teamId:guid}/members")]
    [RequirePermission(Permissions.TeamsView)]
    public async Task<ApiResponse<IReadOnlyList<TeamMemberDto>>> Members(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AdminGetTeamMembers(teamId), ct));

    [HttpPut("{teamId:guid}/archived")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<bool>> Archive(Guid teamId, ArchivedBody body, CancellationToken ct)
    {
        await mediator.Send(new AdminSetTeamArchived(teamId, body.Archived), ct);
        return ApiResponse.Ok(true);
    }

    [HttpDelete("{teamId:guid}")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<bool>> Delete(Guid teamId, CancellationToken ct)
    {
        await mediator.Send(new AdminDeleteTeam(teamId), ct);
        return ApiResponse.Ok(true);
    }

    [HttpPost("{teamId:guid}/restore")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<bool>> Restore(Guid teamId, CancellationToken ct)
    {
        await mediator.Send(new AdminRestoreTeam(teamId), ct);
        return ApiResponse.Ok(true);
    }

    [HttpPut("{teamId:guid}/members/{userId:guid}")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<IReadOnlyList<TeamMemberDto>>> SetMember(Guid teamId, Guid userId, RoleBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AdminSetTeamMember(teamId, userId, body.Role), ct));

    public sealed record ChannelBody(string Name, string? Description);

    public sealed record ChannelRoleBody(ChannelMemberRole Role);

    [HttpGet("{teamId:guid}/channels/{channelId:guid}/members")]
    [RequirePermission(Permissions.TeamsView)]
    public async Task<ApiResponse<IReadOnlyList<PrivateChannelMemberDto>>> ChannelMembers(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AdminGetChannelMembers(teamId, channelId), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}/members/{userId:guid}")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<IReadOnlyList<PrivateChannelMemberDto>>> SetChannelMember(Guid teamId, Guid channelId, Guid userId, ChannelRoleBody body,
        CancellationToken ct) => ApiResponse.Ok(await mediator.Send(new AdminSetChannelMember(teamId, channelId, userId, body.Role), ct));

    [HttpDelete("{teamId:guid}/channels/{channelId:guid}/members/{userId:guid}")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<bool>> RemoveChannelMember(Guid teamId, Guid channelId, Guid userId, CancellationToken ct)
    {
        await mediator.Send(new AdminRemoveChannelMember(teamId, channelId, userId), ct);
        return ApiResponse.Ok(true);
    }

    [HttpGet("{teamId:guid}/channels")]
    [RequirePermission(Permissions.TeamsView)]
    public async Task<ApiResponse<IReadOnlyList<AdminChannelDto>>> Channels(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AdminGetTeamChannels(teamId), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<AdminChannelDto>> UpdateChannel(Guid teamId, Guid channelId, ChannelBody body, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AdminUpdateChannel(teamId, channelId, body.Name, body.Description), ct));

    [HttpDelete("{teamId:guid}/channels/{channelId:guid}")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<bool>> DeleteChannel(Guid teamId, Guid channelId, CancellationToken ct)
    {
        await mediator.Send(new AdminDeleteChannel(teamId, channelId), ct);
        return ApiResponse.Ok(true);
    }

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/restore")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<AdminChannelDto>> RestoreChannel(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AdminRestoreChannel(teamId, channelId), ct));

    [HttpDelete("{teamId:guid}/members/{userId:guid}")]
    [RequirePermission(Permissions.TeamsEdit)]
    public async Task<ApiResponse<bool>> RemoveMember(Guid teamId, Guid userId, CancellationToken ct)
    {
        await mediator.Send(new AdminRemoveTeamMember(teamId, userId), ct);
        return ApiResponse.Ok(true);
    }
}
