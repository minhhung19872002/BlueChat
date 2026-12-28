using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>Tags of a team (T-065), from Microsoft Learn (learn.microsoft.com/en-us/microsoftteams/manage-tags, updated
/// 2026-10-07, read 2026-11-29): "A team can have up to 200 tags, up to 200 team members can be assigned to a tag, and up to
/// 25 tags in the same team be assigned to a single user"; tags are assigned "to people on a team". The name length (50) is
/// BlueChat's own: Learn gives 25 only for suggested tags.</summary>
public static class TeamTags
{
    public const int MaxTags = 200;
    public const int MaxMembersPerTag = 200;
    public const int MaxTagsPerPerson = 25;
    public const int MaxName = 50;

    /// <summary>"Each tag needs a name, optional description" (Microsoft Support "Use tags to @mention groups", read 2026-12-22); the
    /// length is BlueChat's own.</summary>
    public const int MaxDescription = 200;

    /// <summary>Removes someone who leaves or is removed from the team from its tags; the caller saves.</summary>
    public static Task UntagAsync(BlueChatDbContext db, Guid teamId, Guid userId, DateTimeOffset now, CancellationToken ct) =>
        db.TeamTagMembers.Where(item => item.TeamId == teamId && item.UserId == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.DeletedAt, now), ct);
}

public sealed record TeamTagDto(Guid Id, string Name, IReadOnlyList<TeamMemberDto> Members, string? Description = null);

public sealed record GetTeamTags(Guid TeamId) : IRequest<IReadOnlyList<TeamTagDto>>;

public sealed record CreateTeamTag(Guid TeamId, string Name, IReadOnlyList<Guid> UserIds, string? Description = null) : IRequest<TeamTagDto>;

/// <summary>Renames a tag, sets its description and exactly who has it.</summary>
public sealed record UpdateTeamTag(Guid TeamId, Guid TagId, string Name, IReadOnlyList<Guid> UserIds, string? Description = null) : IRequest<TeamTagDto>;

public sealed record DeleteTeamTag(Guid TeamId, Guid TagId) : IRequest;

internal static class TagValidation
{
    public static void Rules<T>(AbstractValidator<T> validator, Func<T, string> name, Func<T, IReadOnlyList<Guid>> users)
    {
        validator.RuleFor(request => name(request)).NotNull()
            .Must(value => value.Trim().Length is >= 1 and <= TeamTags.MaxName && !value.Any(char.IsControl) && !value.Contains('@'))
            .WithErrorCode("tag_name_invalid");
        validator.RuleFor(request => users(request)).NotNull()
            .Must(ids => ids.Count is >= 1 and <= TeamTags.MaxMembersPerTag && ids.All(id => id != Guid.Empty) && ids.Distinct().Count() == ids.Count)
            .WithErrorCode("tag_members_invalid");
    }
}

public sealed class GetTeamTagsValidator : AbstractValidator<GetTeamTags>
{
    public GetTeamTagsValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

public sealed class CreateTeamTagValidator : AbstractValidator<CreateTeamTag>
{
    public CreateTeamTagValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        TagValidation.Rules(this, request => request.Name, request => request.UserIds);
        RuleFor(request => request.Description).MaximumLength(TeamTags.MaxDescription).WithErrorCode("tag_description_invalid");
    }
}

public sealed class UpdateTeamTagValidator : AbstractValidator<UpdateTeamTag>
{
    public UpdateTeamTagValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.TagId).NotEmpty();
        TagValidation.Rules(this, request => request.Name, request => request.UserIds);
        RuleFor(request => request.Description).MaximumLength(TeamTags.MaxDescription).WithErrorCode("tag_description_invalid");
    }
}

public sealed class DeleteTeamTagValidator : AbstractValidator<DeleteTeamTag>
{
    public DeleteTeamTagValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.TagId).NotEmpty();
    }
}

/// <summary>Tag rights and the checks shared by the tag handlers.</summary>
public sealed class TeamTagAccess(BlueChatDbContext db, TeamAccess teams, ICurrentUser currentUser)
{
    public async Task<Team> RequireManagerAsync(Guid teamId, CancellationToken ct)
    {
        var (team, member) = await teams.RequireMemberAsync(teamId, ct);
        var tagging = await TagManagementDto.OfAsync(db, currentUser.TenantId, ct);
        if (!tagging.Enabled)
        {
            throw AppException.Forbidden("tags_disabled");
        }

        var settings = tagging.Apply(TeamSettings.Parse(team.Settings));
        if (member.Role != TeamMemberRole.Owner && !(member.Role == TeamMemberRole.Guest ? settings.GuestsCanManageTags : settings.MembersCanManageTags))
        {
            throw AppException.Forbidden("team_permission_denied");
        }

        TeamAccess.RequireActive(team);
        return team;
    }

    public async Task RequireFreeNameAsync(Guid teamId, string name, Guid? except, CancellationToken ct)
    {
        var lower = name.ToLowerInvariant();
        if (await db.TeamTags.AnyAsync(tag => tag.TeamId == teamId && tag.Id != except && tag.Name.ToLower() == lower, ct))
        {
            throw AppException.Conflict("tag_name_taken");
        }
    }

    /// <summary>Everyone must be a member of the team, and nobody may end up with more than 25 tags in it.</summary>
    public async Task RequirePeopleAsync(Guid teamId, Guid? tagId, IReadOnlyList<Guid> userIds, CancellationToken ct)
    {
        if (await db.TeamMembers.CountAsync(member => member.TeamId == teamId && userIds.Contains(member.UserId), ct) != userIds.Count)
        {
            throw AppException.BadRequest("tag_members_not_in_team");
        }

        var counts = await db.TeamTagMembers.Where(item => item.TeamId == teamId && userIds.Contains(item.UserId) && item.TagId != tagId)
            .GroupBy(item => item.UserId).Select(group => group.Count()).ToListAsync(ct);
        if (counts.Any(count => count >= TeamTags.MaxTagsPerPerson))
        {
            throw AppException.BadRequest("tags_per_person_full");
        }
    }

    /// <summary>A tag that brings people into channels (T-1033) is given only by an owner of each of them: managing tags, which members may
    /// have, must not open a private channel.</summary>
    public async Task RequireChannelOwnerAsync(Guid tagId, CancellationToken ct)
    {
        if (!teams.ActingAsAdmin && await db.Channels.AnyAsync(channel => channel.Type != ChannelType.Standard && channel.AutoAddTags.Contains(tagId)
            && !db.ChannelMembers.Any(item => item.ChannelId == channel.Id && item.UserId == currentUser.UserId && item.Role == ChannelMemberRole.Owner), ct))
        {
            throw AppException.Forbidden("tag_opens_channel");
        }
    }

    public async Task<TeamTagDto> ToDtoAsync(TeamTag tag, CancellationToken ct)
    {
        var members = await (from item in db.TeamTagMembers.AsNoTracking()
                             join user in db.Users.AsNoTracking() on item.UserId equals user.Id
                             join member in db.TeamMembers.AsNoTracking() on new { item.TeamId, item.UserId } equals new { member.TeamId, member.UserId }
                             where item.TagId == tag.Id
                             orderby user.DisplayName, user.Id
                             select new TeamMemberDto(user.Id, user.DisplayName, user.Email, member.Role)).ToListAsync(ct);
        return new TeamTagDto(tag.Id, tag.Name, members, tag.Description);
    }
}

public sealed class GetTeamTagsHandler(BlueChatDbContext db, TeamAccess teams, TeamTagAccess tags, ICurrentUser currentUser) : IRequestHandler<GetTeamTags, IReadOnlyList<TeamTagDto>>
{
    public async Task<IReadOnlyList<TeamTagDto>> Handle(GetTeamTags request, CancellationToken ct)
    {
        await teams.RequireMemberAsync(request.TeamId, ct);
        // Tags turned off for the organisation (T-895): kept, but nobody sees or mentions them.
        if (!(await TagManagementDto.OfAsync(db, currentUser.TenantId, ct)).Enabled)
        {
            return [];
        }

        var list = new List<TeamTagDto>();
        foreach (var tag in await db.TeamTags.AsNoTracking().Where(tag => tag.TeamId == request.TeamId).OrderBy(tag => tag.Name).ThenBy(tag => tag.Id).ToListAsync(ct))
        {
            list.Add(await tags.ToDtoAsync(tag, ct));
        }

        return list;
    }
}

public sealed class CreateTeamTagHandler(BlueChatDbContext db, TeamAccess teams, TeamTagAccess tags) : IRequestHandler<CreateTeamTag, TeamTagDto>
{
    public async Task<TeamTagDto> Handle(CreateTeamTag request, CancellationToken ct)
    {
        var team = await tags.RequireManagerAsync(request.TeamId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await teams.LockAsync(team.Id, ct);
        if (await db.TeamTags.CountAsync(tag => tag.TeamId == team.Id, ct) >= TeamTags.MaxTags)
        {
            throw AppException.BadRequest("team_tags_full");
        }

        var name = request.Name.Trim();
        await tags.RequireFreeNameAsync(team.Id, name, null, ct);
        await tags.RequirePeopleAsync(team.Id, null, request.UserIds, ct);
        var tag = new TeamTag { TeamId = team.Id, Name = name, Description = CreateTeamHandler.Clean(request.Description) };
        db.TeamTags.Add(tag);
        foreach (var userId in request.UserIds)
        {
            db.TeamTagMembers.Add(new TeamTagMember { TagId = tag.Id, TeamId = team.Id, UserId = userId });
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
        return await tags.ToDtoAsync(tag, ct);
    }
}

public sealed class UpdateTeamTagHandler(BlueChatDbContext db, TeamAccess teams, TeamTagAccess tags, TimeProvider clock) : IRequestHandler<UpdateTeamTag, TeamTagDto>
{
    public async Task<TeamTagDto> Handle(UpdateTeamTag request, CancellationToken ct)
    {
        var team = await tags.RequireManagerAsync(request.TeamId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await teams.LockAsync(team.Id, ct);
        var tag = await db.TeamTags.FirstOrDefaultAsync(item => item.Id == request.TagId && item.TeamId == team.Id, ct) ?? throw AppException.NotFound("tag_not_found");
        var name = request.Name.Trim();
        await tags.RequireFreeNameAsync(team.Id, name, tag.Id, ct);
        await tags.RequirePeopleAsync(team.Id, tag.Id, request.UserIds, ct);
        tag.Name = name;
        tag.Description = CreateTeamHandler.Clean(request.Description);
        var current = await db.TeamTagMembers.Where(item => item.TagId == tag.Id).ToListAsync(ct);
        var now = clock.GetUtcNow();
        foreach (var gone in current.Where(item => !request.UserIds.Contains(item.UserId)))
        {
            gone.DeletedAt = now;
        }

        var coming = request.UserIds.Where(id => current.All(item => item.UserId != id)).ToList();
        if (coming.Count > 0)
        {
            await tags.RequireChannelOwnerAsync(tag.Id, ct);
        }

        foreach (var userId in coming)
        {
            db.TeamTagMembers.Add(new TeamTagMember { TagId = tag.Id, TeamId = team.Id, UserId = userId });
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
        return await tags.ToDtoAsync(tag, ct);
    }
}

public sealed class DeleteTeamTagHandler(BlueChatDbContext db, TeamAccess teams, TeamTagAccess tags, TimeProvider clock) : IRequestHandler<DeleteTeamTag>
{
    public async Task Handle(DeleteTeamTag request, CancellationToken ct)
    {
        var team = await tags.RequireManagerAsync(request.TeamId, ct);
        var tag = await db.TeamTags.FirstOrDefaultAsync(item => item.Id == request.TagId && item.TeamId == team.Id, ct) ?? throw AppException.NotFound("tag_not_found");
        var now = clock.GetUtcNow();
        tag.DeletedAt = now;
        await db.TeamTagMembers.Where(item => item.TagId == tag.Id).ExecuteUpdateAsync(setters => setters.SetProperty(item => item.DeletedAt, now), ct);
        await db.SaveChangesAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
    }
}
