using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>
/// Teams of the organisation as its own application reads them with the role <c>Team.Read.All</c> (BlueID application token, R7; T-215,
/// docs/00 D89) — Graph's application permissions Team.ReadBasic.All (<c>GET /teams</c> lists "all teams in an organization"),
/// Channel.ReadBasic.All (every channel, private and shared ones included) and TeamMember.Read.All / ChannelMember.Read.All. No person's
/// view: no role, order, preferences or join code; archived teams are listed and marked.
/// </summary>
public sealed record OrganisationChannelDto(Guid Id, string Name, string? Description, bool IsGeneral, ChannelType Type);

public sealed record OrganisationTeamDto(Guid Id, string Name, string? Description, TeamVisibility Visibility, bool Archived,
    IReadOnlyList<OrganisationChannelDto> Channels);

public sealed record GetOrganisationTeams : IRequest<IReadOnlyList<OrganisationTeamDto>>;

public sealed record GetOrganisationTeam(Guid TeamId) : IRequest<OrganisationTeamDto>;

public sealed record GetOrganisationTeamMembers(Guid TeamId) : IRequest<IReadOnlyList<TeamMemberDto>>;

/// <summary>Members of a private or shared channel (a standard channel's members are the team's).</summary>
public sealed record GetOrganisationChannelMembers(Guid TeamId, Guid ChannelId) : IRequest<IReadOnlyList<PrivateChannelMemberDto>>;

internal static class OrganisationTeamViews
{
    public static async Task<IReadOnlyList<OrganisationTeamDto>> LoadAsync(BlueChatDbContext db, Guid? teamId, CancellationToken ct)
    {
        var teams = await db.Teams.AsNoTracking().Where(team => teamId == null || team.Id == teamId)
            .OrderBy(team => team.Name).ThenBy(team => team.Id).ToListAsync(ct);
        var ids = teams.Select(team => team.Id).ToList();
        var channels = (await db.Channels.AsNoTracking().Where(channel => ids.Contains(channel.TeamId)).ToListAsync(ct))
            .ToLookup(channel => channel.TeamId);
        return teams.Select(team => new OrganisationTeamDto(team.Id, team.Name, team.Description, team.Visibility, team.ArchivedAt is not null,
            channels[team.Id].OrderByDescending(channel => channel.IsGeneral).ThenBy(channel => channel.SortOrder).ThenBy(channel => channel.Id)
                .Select(channel => new OrganisationChannelDto(channel.Id, channel.Name, channel.Description, channel.IsGeneral, channel.Type)).ToList())).ToList();
    }

    public static async Task RequireTeamAsync(BlueChatDbContext db, Guid teamId, CancellationToken ct)
    {
        if (!await db.Teams.AnyAsync(team => team.Id == teamId, ct))
        {
            throw AppException.NotFound("team_not_found");
        }
    }
}

public sealed class GetOrganisationTeamsHandler(BlueChatDbContext db) : IRequestHandler<GetOrganisationTeams, IReadOnlyList<OrganisationTeamDto>>
{
    public Task<IReadOnlyList<OrganisationTeamDto>> Handle(GetOrganisationTeams request, CancellationToken ct) => OrganisationTeamViews.LoadAsync(db, null, ct);
}

public sealed class GetOrganisationTeamHandler(BlueChatDbContext db) : IRequestHandler<GetOrganisationTeam, OrganisationTeamDto>
{
    public async Task<OrganisationTeamDto> Handle(GetOrganisationTeam request, CancellationToken ct) =>
        (await OrganisationTeamViews.LoadAsync(db, request.TeamId, ct)).SingleOrDefault() ?? throw AppException.NotFound("team_not_found");
}

public sealed class GetOrganisationTeamMembersHandler(BlueChatDbContext db) : IRequestHandler<GetOrganisationTeamMembers, IReadOnlyList<TeamMemberDto>>
{
    public async Task<IReadOnlyList<TeamMemberDto>> Handle(GetOrganisationTeamMembers request, CancellationToken ct)
    {
        await OrganisationTeamViews.RequireTeamAsync(db, request.TeamId, ct);
        return await (from member in db.TeamMembers.AsNoTracking()
                      join user in db.Users.AsNoTracking() on member.UserId equals user.Id
                      where member.TeamId == request.TeamId
                      orderby member.Role, user.DisplayName, user.Id
                      select new TeamMemberDto(user.Id, user.DisplayName, user.Email, member.Role)).ToListAsync(ct);
    }
}

public sealed class GetOrganisationChannelMembersHandler(BlueChatDbContext db)
    : IRequestHandler<GetOrganisationChannelMembers, IReadOnlyList<PrivateChannelMemberDto>>
{
    public async Task<IReadOnlyList<PrivateChannelMemberDto>> Handle(GetOrganisationChannelMembers request, CancellationToken ct)
    {
        if (!await db.Channels.AnyAsync(c => c.Id == request.ChannelId && c.TeamId == request.TeamId && c.Type != ChannelType.Standard, ct))
        {
            throw AppException.NotFound("channel_not_found");
        }

        return await (from member in db.ChannelMembers.AsNoTracking()
                      join user in db.Users.AsNoTracking() on member.UserId equals user.Id
                      where member.ChannelId == request.ChannelId
                      orderby member.Role, user.DisplayName, user.Id
                      select new PrivateChannelMemberDto(user.Id, user.DisplayName, user.Email, member.Role, user.ExternalTenantId != null)).ToListAsync(ct);
    }
}
