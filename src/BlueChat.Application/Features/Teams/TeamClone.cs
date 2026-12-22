using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>Creates a team from another team (T-052), choosing what to copy. Microsoft Graph "team: clone"
/// (learn.microsoft.com/en-us/graph/api/team-clone, updated 2026-05-19, read 2026-11-29): parts "apps, tabs, settings,
/// channels, members"; channels copy "the channel structure (but not the messages in the channel)"; members "Copies the
/// members and owners"; visibility left out is "copied from the original team"; not for org-wide teams. BlueChat copies
/// settings, standard channels (names and descriptions; private channels are not copied) and members; apps and tabs come
/// with Phase 10. The caller must own the source team and becomes an owner of the copy.</summary>
public sealed record CreateTeamFromTeam(Guid SourceTeamId, string Name, string? Description, TeamVisibility? Visibility, bool CopyChannels,
    bool CopySettings, bool CopyMembers, Guid? LabelId = null) : IRequest<TeamDto>;

public sealed class CreateTeamFromTeamValidator : AbstractValidator<CreateTeamFromTeam>
{
    public CreateTeamFromTeamValidator()
    {
        RuleFor(request => request.SourceTeamId).NotEmpty();
        TeamValidation.Name(this, request => request.Name);
        TeamValidation.Description(this, request => request.Description);
        RuleFor(request => request.Visibility).Must(visibility => visibility is null or TeamVisibility.Public or TeamVisibility.Private)
            .WithErrorCode("team_visibility_invalid");
    }
}

public sealed class CreateTeamFromTeamHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, TeamAccess access)
    : IRequestHandler<CreateTeamFromTeam, TeamDto>
{
    public async Task<TeamDto> Handle(CreateTeamFromTeam request, CancellationToken ct)
    {
        var policy = await policies.TeamsAsync(currentUser.UserId, ct);
        if (!policy.AllowCreateTeams)
        {
            throw AppException.Forbidden("policy_denied");
        }

        var (source, _) = await access.RequireOwnerAsync(request.SourceTeamId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "team-create", ct);
        if (await db.TeamMembers.CountAsync(member => member.UserId == currentUser.UserId && member.Role == TeamMemberRole.Owner, ct) >= TeamLimits.MaxOwnedTeams)
        {
            throw AppException.BadRequest("teams_owned_full");
        }

        // The copy carries the source's label (T-918), so copying a team is no way around it.
        // A source without one makes a new team like any other: the label chosen, or the default (T-923).
        var label = await TeamLabelRules.OfAsync(db, source, ct)
            ?? await TeamLabelRules.ForNewTeamAsync(db, request.LabelId, request.Visibility ?? source.Visibility, policy.RequireTeamLabel, ct);
        var team = new Team
        {
            Name = request.Name.Trim(), Description = CreateTeamHandler.Clean(request.Description), LabelId = label?.Id,
            Visibility = TeamLabelRules.Privacy(label, request.Visibility ?? source.Visibility),
            Settings = request.CopySettings ? source.Settings : new TeamSettings().Serialize(),
        };
        await TeamLimits.RequireTeamRoomAsync(db, [currentUser.UserId], ct);
        db.Teams.Add(team);
        db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = currentUser.UserId, Role = TeamMemberRole.Owner });
        if (request.CopyMembers)
        {
            var people = await db.TeamMembers.AsNoTracking().Where(member => member.TeamId == source.Id && member.UserId != currentUser.UserId)
                .Join(db.Users.Where(user => user.Status == UserStatus.Active), member => member.UserId, user => user.Id, (member, _) => member).ToListAsync(ct);
            // Someone already in 1,000 teams is left out of the copy (T-332).
            var full = await TeamLimits.AtTeamLimitAsync(db, people.Select(person => person.UserId).ToList(), ct);
            foreach (var person in people.Where(person => !full.Contains(person.UserId) && (label is not { AllowGuests: false } || person.Role != TeamMemberRole.Guest)))
            {
                db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = person.UserId, Role = person.Role });
                access.Activity.Team(person.UserId, team.Id, ActivityKind.AddedToTeam);
            }
        }

        var channels = await db.Channels.AsNoTracking().Where(channel => channel.TeamId == source.Id && channel.Type == ChannelType.Standard)
            .OrderByDescending(channel => channel.IsGeneral).ThenBy(channel => channel.SortOrder).ToListAsync(ct);
        var order = 0;
        foreach (var channel in channels.Where(channel => channel.IsGeneral || request.CopyChannels))
        {
            // The first channel is always there; it keeps the source's first-channel name.
            db.Channels.Add(new Channel
            {
                TeamId = team.Id, Name = channel.Name, Description = channel.IsGeneral ? team.Description : channel.Description, IsGeneral = channel.IsGeneral,
                SortOrder = order++, Layout = channel.Layout,
            });
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(team.Id, null, ct);
        return await access.ToDtoAsync(team, TeamMemberRole.Owner, ct);
    }
}
