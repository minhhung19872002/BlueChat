using BlueChat.Api.Web;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace BlueChat.Api.Controllers;

[ApiController]
[Route("api/v1/teams")]
[SelfGuarded("Every operation checks the caller's team membership and role in the team handlers.")]
public sealed class TeamsController(IMediator mediator) : ControllerBase
{
    [HttpGet]
    public async Task<ApiResponse<IReadOnlyList<TeamDto>>> Mine(CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetMyTeams(), ct));

    [HttpPost]
    public async Task<ApiResponse<TeamDto>> Create(CreateTeamRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateTeam(request.Name, request.Description,
            request.Visibility ?? TeamVisibility.Private, request.FirstChannelName, request.MemberIds), ct));

    [HttpGet("public")]
    public async Task<ApiResponse<IReadOnlyList<PublicTeamDto>>> SearchPublic([FromQuery] string? q, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new SearchPublicTeams(q), ct));

    [HttpGet("{teamId:guid}")]
    public async Task<ApiResponse<TeamDto>> Get(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetTeam(teamId), ct));

    [HttpPut("{teamId:guid}")]
    public async Task<ApiResponse<TeamDto>> Update(Guid teamId, UpdateTeamRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateTeam(teamId, request.Name, request.Description), ct));

    [HttpPut("{teamId:guid}/settings")]
    public async Task<ApiResponse<TeamDto>> UpdateSettings(Guid teamId, TeamSettingsRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateTeamSettings(teamId, request.MembersCanCreateUpdateChannels, request.MembersCanDeleteRestoreChannels), ct));

    [HttpPost("{teamId:guid}/join")]
    public async Task<ApiResponse<TeamDto>> Join(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new JoinPublicTeam(teamId), ct));

    [HttpPost("{teamId:guid}/leave")]
    public async Task<ApiResponse<object>> Leave(Guid teamId, CancellationToken ct)
    {
        await mediator.Send(new LeaveTeam(teamId), ct);
        return ApiResponse.Ok<object>(new { left = true });
    }

    [HttpGet("{teamId:guid}/members")]
    public async Task<ApiResponse<IReadOnlyList<TeamMemberDto>>> Members(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetTeamMembers(teamId), ct));

    [HttpPost("{teamId:guid}/members")]
    public async Task<ApiResponse<IReadOnlyList<TeamMemberDto>>> AddMembers(Guid teamId, AddTeamMembersRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new AddTeamMembers(teamId, request.UserIds ?? [], request.Role ?? TeamMemberRole.Member), ct));

    [HttpPut("{teamId:guid}/members/{userId:guid}")]
    public async Task<ApiResponse<IReadOnlyList<TeamMemberDto>>> ChangeRole(Guid teamId, Guid userId, TeamRoleRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new ChangeTeamMemberRole(teamId, userId, request.Role), ct));

    [HttpDelete("{teamId:guid}/members/{userId:guid}")]
    public async Task<ApiResponse<object>> RemoveMember(Guid teamId, Guid userId, CancellationToken ct)
    {
        await mediator.Send(new RemoveTeamMember(teamId, userId), ct);
        return ApiResponse.Ok<object>(new { removed = true });
    }

    [HttpPost("{teamId:guid}/channels")]
    public async Task<ApiResponse<ChannelDto>> CreateChannel(Guid teamId, ChannelRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new CreateChannel(teamId, request.Name, request.Description), ct));

    [HttpGet("{teamId:guid}/channels/deleted")]
    public async Task<ApiResponse<IReadOnlyList<DeletedChannelDto>>> DeletedChannels(Guid teamId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new GetDeletedChannels(teamId), ct));

    [HttpPut("{teamId:guid}/channels/{channelId:guid}")]
    public async Task<ApiResponse<ChannelDto>> UpdateChannel(Guid teamId, Guid channelId, ChannelRequest request, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new UpdateChannel(teamId, channelId, request.Name, request.Description), ct));

    [HttpDelete("{teamId:guid}/channels/{channelId:guid}")]
    public async Task<ApiResponse<object>> DeleteChannel(Guid teamId, Guid channelId, CancellationToken ct)
    {
        await mediator.Send(new DeleteChannel(teamId, channelId), ct);
        return ApiResponse.Ok<object>(new { deleted = true });
    }

    [HttpPost("{teamId:guid}/channels/{channelId:guid}/restore")]
    public async Task<ApiResponse<ChannelDto>> RestoreChannel(Guid teamId, Guid channelId, CancellationToken ct) =>
        ApiResponse.Ok(await mediator.Send(new RestoreChannel(teamId, channelId), ct));
}

public sealed record CreateTeamRequest(string Name, string? Description, TeamVisibility? Visibility, string FirstChannelName, IReadOnlyList<Guid>? MemberIds);

public sealed record UpdateTeamRequest(string Name, string? Description);

public sealed record TeamSettingsRequest(bool MembersCanCreateUpdateChannels, bool MembersCanDeleteRestoreChannels);

public sealed record AddTeamMembersRequest(IReadOnlyList<Guid>? UserIds, TeamMemberRole? Role);

public sealed record TeamRoleRequest(TeamMemberRole Role);

public sealed record ChannelRequest(string Name, string? Description);
