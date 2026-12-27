using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Activity;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>Limits from Microsoft Learn (learn.microsoft.com/en-us/microsoftteams/limits-specifications-teams, updated
/// 2026-11-09, read 2026-11-29): 25 000 members and 100 owners per team, 1 000 channels over the life of a team including
/// deleted ones, deleted channels restorable for 30 days; "you can own up to 250 teams per account"
/// (support.microsoft.com/en-us/office/create-a-team-from-scratch-174adf5f-846b-4780-b765-de1a0a737e2b, read 2026-11-29).
/// Name lengths are BlueChat's own: Microsoft does not state them.</summary>
public static class TeamLimits
{
    public const int MaxMembers = 25_000;
    public const int MaxOwners = 100;
    public const int MaxOwnedTeams = 250;
    public const int MaxChannelsEver = 1_000;
    public const int MaxTeamName = 256;
    public const int MaxChannelName = 50;
    public const int MaxDescription = 1_024;
    public const int MaxMembersPerRequest = 200;
    public static readonly TimeSpan ChannelRestoreWindow = TimeSpan.FromDays(30);

    /// <summary>Teams one person can be a member of (Learn "Limits and specifications for Microsoft Teams", read 2026-12-13: "Number of
    /// teams a user can be a member of | 1,000"; T-332).</summary>
    public const int MaxTeamsPerPerson = 1_000;

    /// <summary>Teams the person owns now. A deleted team keeps its member rows and cannot be restored, so it takes no place (BUG-363).</summary>
    public static Task<int> OwnedAsync(BlueChatDbContext db, Guid userId, CancellationToken ct) =>
        db.TeamMembers.CountAsync(m => m.UserId == userId && m.Role == TeamMemberRole.Owner && db.Teams.Any(team => team.Id == m.TeamId), ct);

    /// <summary>Those of <paramref name="userIds"/> already in <see cref="MaxTeamsPerPerson"/> teams.</summary>
    public static async Task<HashSet<Guid>> AtTeamLimitAsync(BlueChatDbContext db, IReadOnlyCollection<Guid> userIds, CancellationToken ct) =>
        (await db.TeamMembers.IgnoreQueryFilters().Where(m => userIds.Contains(m.UserId) && m.DeletedAt == null
                && db.Teams.Any(team => team.Id == m.TeamId && team.DeletedAt == null)).GroupBy(m => m.UserId)
            .Where(g => g.Count() >= MaxTeamsPerPerson).Select(g => g.Key).ToListAsync(ct)).ToHashSet();

    /// <summary>Refuses adding anyone of <paramref name="userIds"/> who is in <see cref="MaxTeamsPerPerson"/> teams already.</summary>
    public static async Task RequireTeamRoomAsync(BlueChatDbContext db, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        if ((await AtTeamLimitAsync(db, userIds, ct)).Count > 0)
        {
            throw AppException.Conflict("teams_per_person_full");
        }
    }
}

/// <summary>What owners allow members. Microsoft: "As a team owner, you can turn on or turn off the ability for members to
/// create channels" and "Team owners decide which team members can delete channels"
/// (support.microsoft.com/en-us/office/create-a-standard-or-private-channel-in-microsoft-teams-fda0b75e-5b90-4fb8-8857-7e102b014525,
/// read 2026-11-29). Both start on.</summary>
public sealed record TeamSettings
{
    public bool MembersCanCreateUpdateChannels { get; init; } = true;

    public bool MembersCanDeleteRestoreChannels { get; init; } = true;

    /// <summary>Microsoft Learn: "By default, any team owner or team member can create a private channel. Guests can't
    /// create them" (learn.microsoft.com/en-us/microsoftteams/private-channels, updated 2026-10-07, read 2026-11-29).</summary>
    public bool MembersCanCreatePrivateChannels { get; init; } = true;

    /// <summary>Microsoft Learn: "Team owners and team members (if they have permissions) can manually create and assign tags";
    /// the default "is set to both team owners and members" (learn.microsoft.com/en-us/microsoftteams/manage-tags, updated
    /// 2026-10-07, read 2026-11-29).</summary>
    public bool MembersCanManageTags { get; init; } = true;

    /// <summary>Members "create, update, and remove tabs" (T-085); on by default like the other member rights.</summary>
    public bool MembersCanManageTabs { get; init; } = true;

    /// <summary>Members add and remove apps (bots) in the team. Microsoft Support "Team owner, member, and guest capabilities"
    /// gives owners and members, not guests, "Add apps (such as tabs, bots, or connectors)"
    /// (support.microsoft.com/en-us/office/team-owner-member-and-guest-capabilities-in-teams-d03fdf5b-1a6e-48e4-8e07-b13e1350ec7b,
    /// read 2026-12-12); Graph teamMemberSettings: "allowAddRemoveApps: If set to true, members can add and remove apps"
    /// (learn.microsoft.com/en-us/graph/api/resources/teammembersettings, updated 2024-11-23, read 2026-12-12). On by default.</summary>
    public bool MembersCanAddRemoveApps { get; init; } = true;

    /// <summary>Members (and guests) edit, and delete or restore, their own messages in the team's channels. Graph
    /// teamMessagingSettings: "allowUserEditMessages: If set to true, users can edit their messages", "allowUserDeleteMessages: If set
    /// to true, users can delete their messages" (learn.microsoft.com/en-us/graph/api/resources/teammessagingsettings, updated
    /// 2024-11-21, read 2026-12-13). No default is given; both start on, as before. Owners, who set them, are not limited; the
    /// messaging policy still applies to everyone.</summary>
    public bool MembersCanEditMessages { get; init; } = true;

    public bool MembersCanDeleteMessages { get; init; } = true;

    /// <summary>@team and @channel in channel posts (T-061). Microsoft Support: "A team owner must first enable these
    /// features" (support.microsoft.com/en-us/teams/notifications-settings/use-mentions-to-get-someone-s-attention-in-microsoft-teams,
    /// read 2026-11-30), so members may not until an owner allows it; owners always may (docs/00 D22).</summary>
    public bool MembersCanMentionTeam { get; init; }

    public bool MembersCanMentionChannel { get; init; }

    /// <summary>Guest permissions (T-060, docs/00 D67): "Allow guests to create and update channels", "Allow guests to delete
    /// channels" (Microsoft Support "Change team settings", read 2026-12-06); off until an owner turns them on. Guests never
    /// create private channels ("Guests can't create them") or tabs.</summary>
    public bool GuestsCanCreateUpdateChannels { get; init; }

    public bool GuestsCanDeleteChannels { get; init; }

    /// <summary>"Team owners, members, and guests" manage tags (T-895); off unless the organisation or an owner chose it.</summary>
    public bool GuestsCanManageTags { get; init; }

    /// <summary>What a guest may do, as the member rights the channel rules read.</summary>
    public TeamSettings ForGuests() => this with
    {
        MembersCanCreateUpdateChannels = GuestsCanCreateUpdateChannels, MembersCanDeleteRestoreChannels = GuestsCanDeleteChannels,
        MembersCanCreatePrivateChannels = false, MembersCanManageTags = GuestsCanManageTags, MembersCanManageTabs = false, MembersCanAddRemoveApps = false,
    };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static TeamSettings Parse(string json) =>
        string.IsNullOrWhiteSpace(json) ? new TeamSettings() : JsonSerializer.Deserialize<TeamSettings>(json, Json) ?? new TeamSettings();

    public string Serialize() => JsonSerializer.Serialize(this, Json);
}

/// <summary><c>Hidden</c> and <c>PinnedOrder</c> are the caller's own list state (T-075); <c>MyChannelRole</c> is the caller's
/// role in a private channel (T-071).</summary>
public sealed record ChannelDto(Guid Id, string Name, string? Description, bool IsGeneral, int SortOrder, bool Hidden = false, int? PinnedOrder = null,
    ChannelType Type = ChannelType.Standard, ChannelMemberRole? MyChannelRole = null, ChannelLayout Layout = ChannelLayout.Posts, Guid? HostTeamId = null,
    ChannelNotificationsDto? Notifications = null, DateTimeOffset? LastActivityAt = null,
    /// <summary>A meeting started in one of the channel's posts is going on now (T-326): the list shows it.</summary>
    bool MeetingLive = false,
    /// <summary>When the caller last opened the channel (T-471); null if never.</summary>
    DateTimeOffset? LastVisitedAt = null,
    /// <summary>The channel is archived and read only (T-738).</summary>
    bool Archived = false,
    /// <summary>Team owners recommend it (T-740).</summary>
    bool Recommended = false,
    /// <summary>In the caller's list of teams (T-954): something from others since their last visit, and an unread mention of them or
    /// their tag.</summary>
    bool Unread = false, bool Mentioned = false);

/// <summary>The caller's notification settings for a channel (T-082).</summary>
public sealed record ChannelNotificationsDto(bool NewPosts, bool Banner, bool IncludeThreadReplies, bool Muted = false, bool TagMentions = true,
    /* Every new post is followed, without activity entries (T-981). */ bool FollowNewPosts = false);

/// <summary><c>Archived</c>: the team is read only (T-066). <c>JoinCode</c> is shown to owners only (T-057). <c>ImageKey</c>
/// changes whenever the team image does, so clients reload it (T-064); null without an image.</summary>
public sealed record TeamDto(Guid Id, string Name, string? Description, TeamVisibility Visibility, TeamMemberRole MyRole,
    TeamSettings Settings, IReadOnlyList<ChannelDto> Channels, bool Archived, string? JoinCode = null, string? ImageKey = null, bool SharedOnly = false,
    /// <summary>When the team expires under the organisation's expiration policy (T-741); null when expiration is off.</summary>
    DateTimeOffset? ExpiresAt = null,
    /// <summary>Tags are on in the organisation, and whether its choice of who manages them holds in every team (T-895).</summary>
    bool TagsEnabled = true, bool TagsLocked = false,
    /// <summary>The team's sensitivity label (T-918); null without one.</summary>
    TeamLabelDto? Label = null,
    /// <summary>A BlueID collaboration group decides the team's name, privacy and people (docs/00 D156).</summary>
    bool ManagedByGroup = false);

public sealed record TeamMemberDto(Guid UserId, string DisplayName, string? Email, TeamMemberRole Role);

/// <summary><c>Private</c> (T-812): a private team found with "Discover private teams": joining it asks its owners.</summary>
public sealed record PublicTeamDto(Guid Id, string Name, string? Description, int MemberCount, bool Private = false);

public sealed record GetMyTeams : IRequest<IReadOnlyList<TeamDto>>;

public sealed record GetTeam(Guid TeamId) : IRequest<TeamDto>;

/// <summary>Creates a team with its first channel; the creator is its owner. Microsoft: "As the creator of the team, you're
/// the owner"; the first channel needs a name and "can't be archived or deleted" (create-a-team-from-scratch, read
/// 2026-11-29).</summary>
/// <summary><c>TemplateId</c> (T-051): the team also gets that template's settings and standard channels.</summary>
public sealed record CreateTeam(string Name, string? Description, TeamVisibility Visibility, string FirstChannelName,
    IReadOnlyList<Guid>? MemberIds, Guid? TemplateId = null, Guid? LabelId = null) : IRequest<TeamDto>;

/// <param name="Visibility">Public or private (T-898); null leaves it. An org-wide team stays one, and no team becomes one.</param>
/// <param name="LabelId">The team's sensitivity label (T-918): null leaves it, an empty id takes it off.</param>
public sealed record UpdateTeam(Guid TeamId, string Name, string? Description, TeamVisibility? Visibility = null, Guid? LabelId = null) : IRequest<TeamDto>;

public sealed record UpdateTeamSettings(Guid TeamId, bool MembersCanCreateUpdateChannels, bool MembersCanDeleteRestoreChannels,
    bool? MembersCanCreatePrivateChannels = null, bool? MembersCanManageTags = null, bool? MembersCanMentionTeam = null,
    bool? MembersCanMentionChannel = null, bool? MembersCanManageTabs = null, bool? GuestsCanCreateUpdateChannels = null,
    bool? GuestsCanDeleteChannels = null, bool? MembersCanAddRemoveApps = null, bool? MembersCanEditMessages = null,
    bool? MembersCanDeleteMessages = null, bool? GuestsCanManageTags = null) : IRequest<TeamDto>;

public sealed record GetTeamMembers(Guid TeamId) : IRequest<IReadOnlyList<TeamMemberDto>>;

public sealed record AddTeamMembers(Guid TeamId, IReadOnlyList<Guid> UserIds, TeamMemberRole Role) : IRequest<IReadOnlyList<TeamMemberDto>>;

public sealed record ChangeTeamMemberRole(Guid TeamId, Guid UserId, TeamMemberRole Role) : IRequest<IReadOnlyList<TeamMemberDto>>;

public sealed record RemoveTeamMember(Guid TeamId, Guid UserId) : IRequest;

/// <summary>Leaves a team. The last owner cannot leave: they first make someone else an owner.</summary>
public sealed record LeaveTeam(Guid TeamId) : IRequest;

/// <summary>Archives (read only) or reactivates a team. Microsoft: "Team owners can archive a team"; "All of the team
/// activity is frozen once the team is archived" — no new posts or replies, no channel changes, no settings changes — while
/// owners "can still add or remove members, update roles, and … restore an archived team"
/// (support.microsoft.com/en-us/office/archive-or-restore-a-team-in-microsoft-teams-dc161cfd-b328-440f-974b-5da5bd98b5a7,
/// read 2026-11-29).</summary>
public sealed record SetTeamArchived(Guid TeamId, bool Archived) : IRequest<TeamDto>;

/// <summary>Deletes a team (soft delete): it disappears for everyone with its channels and posts. Microsoft keeps a deleted
/// team restorable by an administrator for 30 days (learn.microsoft.com/en-us/microsoftteams/archive-or-delete-a-team,
/// updated 2026-10-07, read 2026-11-29); BlueChat's administrator restore comes with the admin centre (Phase 11).</summary>
public sealed record DeleteTeam(Guid TeamId) : IRequest;

/// <summary>Makes a new team code (or replaces the old one: Microsoft's "Reset"), or removes it when <c>Generate</c> is
/// false. Microsoft: owners "Generate" and "Copy" the code; "You can use the code as many times as you want"
/// (support.microsoft.com/en-us/office/create-a-link-or-a-code-for-joining-a-team-11b0de3b-9288-4cb4-bc49-795e7028296f,
/// read 2026-11-29). Removing a code is BlueChat's own addition.</summary>
public sealed record SetTeamCode(Guid TeamId, bool Generate) : IRequest<TeamDto>;

/// <summary>Joins the team that has this code as a member, private or public: "they can join directly—you won't receive a
/// join request"; "guests can't join a team by using a code" (same page).</summary>
public sealed record JoinTeamWithCode(string Code) : IRequest<TeamCodeJoinDto>;

/// <summary>What a team code did: joined a public team (<see cref="Team"/>), or asked a private team's owners to approve (T-056).</summary>
public sealed record TeamCodeJoinDto(TeamDto? Team, Guid? RequestedTeamId, string? RequestedTeamName);

/// <summary>A member's request to add someone, waiting for an owner (T-056).</summary>
public sealed record TeamJoinRequestDto(Guid UserId, string DisplayName, string? Email, Guid RequestedBy, string RequestedByName, DateTimeOffset RequestedAt);

/// <summary>Microsoft: owners add members; others "can submit a request and the team owner can then accept or deny it"
/// (support.microsoft.com/en-us/office/add-members-to-a-team-in-microsoft-teams-aff2249d-b456-4bc3-81e7-52327b6b38e9,
/// read 2026-11-29). Asking again for someone already asked for is a no-op.</summary>
public sealed record RequestTeamMembers(Guid TeamId, IReadOnlyList<Guid> UserIds) : IRequest<IReadOnlyList<TeamJoinRequestDto>>;

/// <summary>Open requests of a team; owners see them all, members their own.</summary>
public sealed record GetTeamJoinRequests(Guid TeamId) : IRequest<IReadOnlyList<TeamJoinRequestDto>>;

/// <summary>An owner accepts (the person becomes a member) or denies a request.</summary>
public sealed record AnswerTeamJoinRequest(Guid TeamId, Guid UserId, bool Accept) : IRequest<IReadOnlyList<TeamJoinRequestDto>>;

/// <summary>Public teams of the tenant the caller is not in, optionally filtered by name (accents and case ignored).</summary>
public sealed record SearchPublicTeams(string? Query) : IRequest<IReadOnlyList<PublicTeamDto>>;

/// <summary>Joins a public team as a member: "a community or topic that anyone in the org can join".</summary>
public sealed record JoinPublicTeam(Guid TeamId) : IRequest<TeamDto>;

/// <summary>What a link to a team shows someone (T-056): its name and kind, and whether they are in it or have asked to be.</summary>
public sealed record TeamLinkDto(Guid Id, string Name, string? Description, TeamVisibility Visibility, bool Member, bool Requested);

/// <summary>Opening a link to a team (T-056). Anyone in the organisation who has the link sees the team's name; an archived team's
/// link only works for its members.</summary>
public sealed record GetTeamLink(Guid TeamId) : IRequest<TeamLinkDto>;

/// <summary>Joining through a link (T-056): Microsoft Support (use-a-link-or-code-to-join-a-team, read 2026-12-07): "If the team is
/// private, you'll see a screen where you can request access. The team owner must approve your request." "No approvals are needed
/// to join public teams." "Currently, guests can't join a team by using a link or code."</summary>
public sealed record JoinTeamWithLink(Guid TeamId) : IRequest<TeamCodeJoinDto>;

internal static class TeamValidation
{
    public static void Name<T>(AbstractValidator<T> validator, Func<T, string> name) =>
        validator.RuleFor(request => name(request)).NotNull()
            .Must(value => value.Trim().Length is >= 1 and <= TeamLimits.MaxTeamName && !value.Any(char.IsControl))
            .WithErrorCode("team_name_invalid");

    public static void Description<T>(AbstractValidator<T> validator, Func<T, string?> description) =>
        validator.RuleFor(request => description(request))
            .Must(value => value is null || (value.Trim().Length <= TeamLimits.MaxDescription && !value.Contains('\0')))
            .WithErrorCode("team_description_invalid");

    public static void UserIds<T>(AbstractValidator<T> validator, Func<T, IReadOnlyList<Guid>?> ids, bool required) =>
        validator.RuleFor(request => ids(request))
            .Must(list => list is null ? !required
                : list.Count is >= 0 and <= TeamLimits.MaxMembersPerRequest && (!required || list.Count > 0)
                    && list.All(id => id != Guid.Empty) && list.Distinct().Count() == list.Count)
            .WithErrorCode("team_members_invalid");
}

public sealed class GetTeamValidator : AbstractValidator<GetTeam>
{
    public GetTeamValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

public sealed class CreateTeamValidator : AbstractValidator<CreateTeam>
{
    public CreateTeamValidator()
    {
        TeamValidation.Name(this, request => request.Name);
        TeamValidation.Description(this, request => request.Description);
        RuleFor(request => request.Visibility).IsInEnum().WithErrorCode("team_visibility_invalid");
        RuleFor(request => request.FirstChannelName).Must(ChannelNames.IsValid).WithErrorCode("channel_name_invalid");
        TeamValidation.UserIds(this, request => request.MemberIds, required: false);
    }
}

public sealed class UpdateTeamValidator : AbstractValidator<UpdateTeam>
{
    public UpdateTeamValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        TeamValidation.Name(this, request => request.Name);
        TeamValidation.Description(this, request => request.Description);
        RuleFor(request => request.Visibility).IsInEnum();
    }
}

public sealed class UpdateTeamSettingsValidator : AbstractValidator<UpdateTeamSettings>
{
    public UpdateTeamSettingsValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

public sealed class GetTeamMembersValidator : AbstractValidator<GetTeamMembers>
{
    public GetTeamMembersValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

public sealed class AddTeamMembersValidator : AbstractValidator<AddTeamMembers>
{
    public AddTeamMembersValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        TeamValidation.UserIds(this, request => request.UserIds, required: true);
        // Guests come from BlueID guest accounts (docs/00 Z1, B4), not from a role chosen here.
        RuleFor(request => request.Role).Must(role => role is TeamMemberRole.Owner or TeamMemberRole.Member).WithErrorCode("team_role_invalid");
    }
}

public sealed class ChangeTeamMemberRoleValidator : AbstractValidator<ChangeTeamMemberRole>
{
    public ChangeTeamMemberRoleValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.UserId).NotEmpty();
        RuleFor(request => request.Role).Must(role => role is TeamMemberRole.Owner or TeamMemberRole.Member).WithErrorCode("team_role_invalid");
    }
}

public sealed class RemoveTeamMemberValidator : AbstractValidator<RemoveTeamMember>
{
    public RemoveTeamMemberValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.UserId).NotEmpty();
    }
}

public sealed class SetTeamArchivedValidator : AbstractValidator<SetTeamArchived>
{
    public SetTeamArchivedValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

public sealed class DeleteTeamValidator : AbstractValidator<DeleteTeam>
{
    public DeleteTeamValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

public sealed class SetTeamCodeValidator : AbstractValidator<SetTeamCode>
{
    public SetTeamCodeValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

public sealed class JoinTeamWithCodeValidator : AbstractValidator<JoinTeamWithCode>
{
    public JoinTeamWithCodeValidator() => RuleFor(request => request.Code).NotNull()
        .Must(code => TeamCodes.Normalise(code) is { Length: TeamCodes.Length }).WithErrorCode("team_code_invalid");
}

public sealed class RequestTeamMembersValidator : AbstractValidator<RequestTeamMembers>
{
    public RequestTeamMembersValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        TeamValidation.UserIds(this, request => request.UserIds, required: true);
    }
}

public sealed class GetTeamJoinRequestsValidator : AbstractValidator<GetTeamJoinRequests>
{
    public GetTeamJoinRequestsValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

public sealed class AnswerTeamJoinRequestValidator : AbstractValidator<AnswerTeamJoinRequest>
{
    public AnswerTeamJoinRequestValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.UserId).NotEmpty();
    }
}

public sealed class LeaveTeamValidator : AbstractValidator<LeaveTeam>
{
    public LeaveTeamValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

public sealed class SearchPublicTeamsValidator : AbstractValidator<SearchPublicTeams>
{
    public SearchPublicTeamsValidator() => RuleFor(request => request.Query)
        .Must(query => query is null || (query.Trim().Length <= 100 && !query.Contains('\0'))).WithErrorCode("search_invalid");
}

public sealed class JoinPublicTeamValidator : AbstractValidator<JoinPublicTeam>
{
    public JoinPublicTeamValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

/// <summary>Membership checks, the per-team lock and the realtime notice shared by the team and channel handlers.</summary>
public sealed class TeamAccess(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock, ActivityFeed activity,
    OrganisationAppCaller app)
{
    /// <summary>Which of these people are guest accounts (BlueID acct = guest): they are guests in any team.</summary>
    public static async Task<HashSet<Guid>> GuestsAmongAsync(BlueChatDbContext db, IEnumerable<Guid> userIds, CancellationToken ct)
    {
        var ids = userIds.ToList();
        return [.. await db.Users.Where(u => ids.Contains(u.Id) && u.IsGuest).Select(u => u.Id).ToListAsync(ct)];
    }

    /// <summary>Changes to one team's members and channels run one at a time, so owner counts, limits and names hold.</summary>
    public Task LockAsync(Guid teamId, CancellationToken ct) => UserLock.AcquireAsync(db, currentUser.TenantId, teamId, "team", ct);

    /// <summary>
    /// Set by the admin endpoints (permission <c>chat.admin.teams.edit</c> already checked, T-230, docs/00 D55): for this
    /// request the caller manages any team of the organisation as its owner would, through the same rules.
    /// </summary>
    private bool _admin;

    /// <summary>An admin, or an organisation's application with Team.Manage.All: an owner of every team without being a member.</summary>
    public bool ActingAsAdmin => _admin || app.ManagesTeams;

    public void ActAsAdmin() => _admin = true;

    /// <summary>The caller's membership; a team the caller is not in is reported as missing (no existence leak).</summary>
    public async Task<(Team Team, TeamMember Member)> RequireMemberAsync(Guid teamId, CancellationToken ct)
    {
        var member = await db.TeamMembers.FirstOrDefaultAsync(item => item.TeamId == teamId && item.UserId == currentUser.UserId, ct);
        var team = await db.Teams.FirstOrDefaultAsync(item => item.Id == teamId, ct) ?? throw AppException.NotFound("team_not_found");
        if (member is null)
        {
            // An admin who is not in the team acts as an owner (an untracked row: nothing about them is saved).
            return ActingAsAdmin ? (team, new TeamMember { TeamId = teamId, UserId = currentUser.UserId, Role = TeamMemberRole.Owner })
                : throw AppException.NotFound("team_not_found");
        }

        return (team, member);
    }

    public async Task<(Team Team, TeamMember Member)> RequireOwnerAsync(Guid teamId, CancellationToken ct)
    {
        var (team, member) = await RequireMemberAsync(teamId, ct);
        if (member.Role != TeamMemberRole.Owner)
        {
            throw AppException.Forbidden("team_owner_required");
        }

        return (team, member);
    }

    /// <summary>Tells every current member (and anyone just removed) that the team changed; clients reload it.</summary>
    /// <summary>The activity feed of this unit of work; <see cref="PublishAsync"/> sends what it gathered.</summary>
    public ActivityFeed Activity => activity;

    public async Task PublishAsync(Guid teamId, IEnumerable<Guid>? alsoNotify, CancellationToken ct)
    {
        await activity.PublishAsync(ct);
        var recipients = await db.TeamMembers.Where(member => member.TeamId == teamId).Select(member => member.UserId).ToListAsync(ct);
        // People who see the team only through its shared channels (T-072): their own people and the teams they are or were
        // shared with, removed rows included, so a list that loses the channel is told too. The event carries only the id.
        recipients.AddRange(await db.ChannelMembers.IgnoreQueryFilters().Where(member => member.TenantId == currentUser.TenantId && member.TeamId == teamId)
            .Select(member => member.UserId).ToListAsync(ct));
        recipients.AddRange(await db.ChannelShares.IgnoreQueryFilters().Where(share => share.TenantId == currentUser.TenantId && share.TeamId == teamId)
            .SelectMany(share => db.TeamMembers.Where(member => member.TeamId == share.SharedWithTeamId).Select(member => member.UserId)).ToListAsync(ct));
        recipients.AddRange(alsoNotify ?? []);
        var payload = JsonSerializer.SerializeToElement(new { teamId });
        var now = clock.GetUtcNow();
        await events.PublishManyAsync(recipients.Distinct()
            .Select(userId => new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, userId, "team.changed", payload, now)).ToList(), ct);
    }

    public async Task<TeamDto> ToDtoAsync(Team team, TeamMemberRole myRole, CancellationToken ct)
    {
        var preferences = await ChannelPreferences.OfAsync(db, currentUser.UserId, [team.Id], ct);
        var roles = await PrivateChannels.MyRolesAsync(db, currentUser.UserId, [team.Id], ct);
        // Private channels are listed only for their own members (T-071).
        var channels = (await ChannelReaders.Readable(db, currentUser.UserId).AsNoTracking().Where(channel => channel.TeamId == team.Id)
            .OrderByDescending(channel => channel.IsGeneral).ThenBy(channel => channel.SortOrder).ToListAsync(ct))
            .Select(channel => ChannelPreferences.ToDto(channel, preferences, roles)).ToList();
        var (lifetime, since) = await TeamExpiry.PolicyAsync(db, currentUser.TenantId, ct);
        var tagging = await TagManagementDto.OfAsync(db, currentUser.TenantId, ct);
        return new TeamDto(team.Id, team.Name, team.Description, team.Visibility, myRole, tagging.Apply(TeamSettings.Parse(team.Settings)), channels, team.ArchivedAt is not null,
            myRole == TeamMemberRole.Owner ? team.JoinCode : null, team.AvatarKey, ExpiresAt: TeamExpiry.ExpiresAt(team, lifetime, since),
            TagsEnabled: tagging.Enabled, TagsLocked: tagging.Locked,
            Label: await TeamLabelRules.OfAsync(db, team, ct) is { } label ? TeamLabelDto.Of(label) : null, ManagedByGroup: GroupTeams.IsManaged(team));
    }

    public async Task<IReadOnlyList<TeamMemberDto>> MembersAsync(Guid teamId, CancellationToken ct) =>
        await (from member in db.TeamMembers.AsNoTracking()
               join user in db.Users.AsNoTracking() on member.UserId equals user.Id
               where member.TeamId == teamId
               orderby member.Role, user.DisplayName, user.Id
               select new TeamMemberDto(user.Id, user.DisplayName, user.Email, member.Role)).ToListAsync(ct);

    /// <summary>An archived team is read only (T-066).</summary>
    public static void RequireActive(Team team)
    {
        if (team.ArchivedAt is not null)
        {
            throw AppException.BadRequest("team_archived");
        }
    }

    /// <summary>The people, name and privacy of a collaboration group's team are changed in the group (docs/00 D156).</summary>
    public static void RequireOwnPeople(Team team)
    {
        if (GroupTeams.IsManaged(team))
        {
            throw AppException.Conflict("team_managed_by_group");
        }
    }

    /// <summary>Closes the person's member rows in the team's channel posts (docs/00 D19); the caller saves.</summary>
    public Task CloseChannelPostsAsync(Guid teamId, Guid userId, DateTimeOffset now, CancellationToken ct) =>
        db.ConversationMembers.Where(member => member.UserId == userId && member.LeftAt == null
                && db.Conversations.Any(conversation => conversation.Id == member.ConversationId && conversation.TeamId == teamId))
            .ExecuteUpdateAsync(setters => setters.SetProperty(member => member.LeftAt, now), ct);

    /// <summary>Active people of the tenant among <paramref name="userIds"/>; any other id makes the request fail.</summary>
    public async Task RequireActiveUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var active = await db.Users.CountAsync(user => userIds.Contains(user.Id) && user.Status == UserStatus.Active && user.ApplicationClientId == null
            // Known here only for a chat (docs/00 D88, D91): never in a team.
            && user.ExternalTenantId == null && user.BotId == null, ct);
        if (active != userIds.Count)
        {
            throw AppException.NotFound("user_not_found");
        }
    }
}

public sealed class GetMyTeamsHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<GetMyTeams, IReadOnlyList<TeamDto>>
{
    public async Task<IReadOnlyList<TeamDto>> Handle(GetMyTeams request, CancellationToken ct)
    {
        var mine = (await (from member in db.TeamMembers.AsNoTracking()
                          join team in db.Teams.AsNoTracking() on member.TeamId equals team.Id
                          where member.UserId == currentUser.UserId
                          // The person's own order first (T-075), then by name.
                          orderby member.SortOrder == null, member.SortOrder, team.Name, team.Id
                          select new { team, member.Role }).ToListAsync(ct)).ToList();
        var readable = await ChannelReaders.Readable(db, currentUser.UserId).AsNoTracking().ToListAsync(ct);
        var mineIds = mine.Select(item => item.team.Id).ToHashSet();
        var direct = (await db.ChannelMembers.AsNoTracking().Where(member => member.UserId == currentUser.UserId).Select(member => member.ChannelId).ToListAsync(ct)).ToHashSet();
        // A shared channel someone reads only through one of their teams shows in that team's list, as in Microsoft Teams
        // ("shared channels appear in the team they're shared with"); everything else under its own team.
        var throughShare = readable.Where(channel => channel.Type == ChannelType.Shared && !direct.Contains(channel.Id) && !mineIds.Contains(channel.TeamId)).ToList();
        var throughShareIds = throughShare.Select(channel => channel.Id).ToList();
        var received = (await db.ChannelShares.AsNoTracking().Where(share => throughShareIds.Contains(share.ChannelId) && share.Status == ChannelShareStatus.Active
                && mineIds.Contains(share.SharedWithTeamId)).Select(share => new { share.ChannelId, share.SharedWithTeamId }).ToListAsync(ct))
            .ToLookup(share => share.SharedWithTeamId, share => throughShare.Single(channel => channel.Id == share.ChannelId));
        var own = readable.Except(throughShare).ToList();

        // Teams the caller is only in through a shared channel's own people (T-072) come after, with just those channels.
        var sharedOnly = await db.Teams.AsNoTracking().Where(team => own.Select(channel => channel.TeamId).Contains(team.Id) && !mineIds.Contains(team.Id))
            .OrderBy(team => team.Name).ThenBy(team => team.Id).ToListAsync(ct);
        mine.AddRange(sharedOnly.Select(team => new { team, Role = TeamMemberRole.Member }));
        var allTeamIds = mine.Select(item => item.team.Id).Concat(throughShare.Select(channel => channel.TeamId)).Distinct().ToList();
        var preferences = await ChannelPreferences.OfAsync(db, currentUser.UserId, allTeamIds, ct);
        var roles = await PrivateChannels.MyRolesAsync(db, currentUser.UserId, allTeamIds, ct);
        var channels = own.ToLookup(channel => channel.TeamId);
        // When each channel last had a post or a reply, for lists sorted by recent activity (T-015 "Channels only").
        var readableIds = readable.Select(channel => channel.Id).ToList();
        var activity = await db.Conversations.AsNoTracking().Where(post => post.ChannelId != null && readableIds.Contains(post.ChannelId.Value) && post.LastMessageAt != null)
            .GroupBy(post => post.ChannelId!.Value).Select(group => new { group.Key, Last = group.Max(post => post.LastMessageAt) }).ToDictionaryAsync(item => item.Key, item => item.Last, ct);
        // Channels with a meeting going on in one of their posts (T-326; Microsoft Support "What's new in Microsoft Teams", March 2026,
        // read 2026-12-13: a live meeting indicator lets people see and join active channel meetings).
        var live = (await (from call in db.Calls.AsNoTracking()
                           join post in db.Conversations.AsNoTracking() on call.ConversationId equals post.Id
                           where call.State != CallState.Ended && post.ChannelId != null && readableIds.Contains(post.ChannelId.Value)
                           select post.ChannelId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        // Only channels with something after the last visit are looked into (T-954).
        var unread = await ChannelUnread.OfAsync(db, currentUser.UserId, readableIds.Where(id => activity.GetValueOrDefault(id) is { } last
            && !(preferences.GetValueOrDefault(id)?.LastVisitedAt >= last)).ToList(), ct);
        var mentioned = await ChannelUnread.MentionsAsync(db, currentUser.UserId, clock.GetUtcNow(), ct);
        var (lifetime, since) = await TeamExpiry.PolicyAsync(db, currentUser.TenantId, ct);
        var tagging = await TagManagementDto.OfAsync(db, currentUser.TenantId, ct);
        var labels = (await db.TeamLabels.AsNoTracking().ToListAsync(ct)).ToDictionary(label => label.Id, TeamLabelDto.Of);
        ChannelDto Dto(Channel channel) => ChannelPreferences.ToDto(channel, preferences, roles) with
        {
            LastActivityAt = activity.GetValueOrDefault(channel.Id), MeetingLive = live.Contains(channel.Id),
            Unread = unread.Contains(channel.Id), Mentioned = mentioned.Contains(channel.Id),
        };
        return mine.Select(item => new TeamDto(item.team.Id, item.team.Name, item.team.Description, item.team.Visibility, item.Role,
            tagging.Apply(TeamSettings.Parse(item.team.Settings)),
            channels[item.team.Id].OrderByDescending(channel => channel.IsGeneral).ThenBy(channel => channel.SortOrder)
                .Select(Dto)
                .Concat(received[item.team.Id].OrderBy(channel => channel.Name).ThenBy(channel => channel.Id)
                    .Select(channel => Dto(channel) with { HostTeamId = channel.TeamId }))
                .ToList(),
            item.team.ArchivedAt is not null, item.Role == TeamMemberRole.Owner ? item.team.JoinCode : null, item.team.AvatarKey,
            !mineIds.Contains(item.team.Id), mineIds.Contains(item.team.Id) ? TeamExpiry.ExpiresAt(item.team, lifetime, since) : null,
            tagging.Enabled, tagging.Locked, item.team.LabelId is { } labelId ? labels.GetValueOrDefault(labelId) : null, GroupTeams.IsManaged(item.team))).ToList();
    }
}

public sealed class GetTeamHandler(TeamAccess access) : IRequestHandler<GetTeam, TeamDto>
{
    public async Task<TeamDto> Handle(GetTeam request, CancellationToken ct)
    {
        var (team, member) = await access.RequireMemberAsync(request.TeamId, ct);
        return await access.ToDtoAsync(team, member.Role, ct);
    }
}

public sealed class CreateTeamHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies, TeamAccess access,
    BlueChat.Infrastructure.Audit.AuditWriter audit, OrgWideTeams orgWide)
    : IRequestHandler<CreateTeam, TeamDto>
{
    public async Task<TeamDto> Handle(CreateTeam request, CancellationToken ct)
    {
        await BlueChat.Application.Features.People.GuestRules.RequireMemberAsync(db, currentUser, ct);
        if (!(await policies.TeamsAsync(currentUser.UserId, ct)).AllowCreateTeams)
        {
            throw AppException.Forbidden("policy_denied");
        }

        // An org-wide team holds everyone of the organisation (D84): only an admin makes one, at most five, up to 10 000 people.
        var orgWideTeam = request.Visibility == TeamVisibility.OrgWide;
        if (orgWideTeam)
        {
            if (!currentUser.Has(Permissions.TeamsEdit))
            {
                throw AppException.Forbidden("org_wide_admin_only");
            }

            if (!(await policies.TeamsAsync(currentUser.UserId, ct)).AllowOrgWideTeamCreation)
            {
                throw AppException.Forbidden("policy_denied");
            }

            if (await OrgWideTeams.People(db).CountAsync(ct) > OrgWideTeams.MaxPeople)
            {
                throw AppException.BadRequest("org_wide_too_large");
            }
        }

        var others = (request.MemberIds ?? []).Where(id => id != currentUser.UserId).Distinct().ToList();
        await access.RequireActiveUsersAsync(others, ct);
        var template = request.TemplateId is { } templateId ? await TeamTemplateStore.RequireAsync(db, templateId, ct) : null;
        if (request.TemplateId is { } chosen && (await policies.TeamsAsync(currentUser.UserId, ct)).HiddenTeamTemplates.Contains(chosen))
        {
            throw AppException.Forbidden("team_template_hidden");
        }

        var label = await TeamLabelRules.ForNewTeamAsync(db, request.LabelId, request.Visibility,
            (await policies.TeamsAsync(currentUser.UserId, ct)).RequireTeamLabel, ct);
        var visibility = TeamLabelRules.Privacy(label, request.Visibility);
        var guests = await TeamAccess.GuestsAmongAsync(db, others, ct);
        TeamLabelRules.RequireGuestsAllowed(label, guests.Count > 0);

        // One person's team creations run one at a time, so the ownership limit holds.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "team-create", ct);
        if (await TeamLimits.OwnedAsync(db, currentUser.UserId, ct) >= TeamLimits.MaxOwnedTeams)
        {
            throw AppException.BadRequest("teams_owned_full");
        }

        if (orgWideTeam)
        {
            // The organisation's org-wide teams are counted under one lock, so two admins cannot both make the sixth.
            await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "org-wide-teams", ct);
            if (await db.Teams.CountAsync(team => team.Visibility == TeamVisibility.OrgWide, ct) >= OrgWideTeams.MaxPerTenant)
            {
                throw AppException.BadRequest("org_wide_teams_full");
            }
        }

        var team = new Team { Name = request.Name.Trim(), Description = Clean(request.Description), Visibility = visibility, LabelId = label?.Id,
            Settings = (template?.Settings ?? (await TagManagementDto.OfAsync(db, currentUser.TenantId, ct)).ForNewTeam()).Serialize() };
        await TeamLimits.RequireTeamRoomAsync(db, [currentUser.UserId, .. others], ct);
        db.Teams.Add(team);
        db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = currentUser.UserId, Role = TeamMemberRole.Owner });
        foreach (var userId in others)
        {
            db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = userId, Role = guests.Contains(userId) ? TeamMemberRole.Guest : TeamMemberRole.Member });
            access.Activity.Team(userId, team.Id, ActivityKind.AddedToTeam);
        }

        db.Channels.Add(new Channel { TeamId = team.Id, Name = request.FirstChannelName.Trim(), IsGeneral = true, Description = team.Description });
        var names = new HashSet<string>(StringComparer.Ordinal) { ChannelNames.Key(request.FirstChannelName) };
        foreach (var channel in template?.Channels ?? [])
        {
            // A template channel named like the first channel is that channel.
            if (names.Add(ChannelNames.Key(channel.Name)))
            {
                db.Channels.Add(new Channel { TeamId = team.Id, Name = channel.Name, Description = channel.Description, SortOrder = names.Count - 1 });
            }
        }

        await db.SaveChangesAsync(ct);
        if (orgWideTeam)
        {
            await orgWide.SyncAsync(currentUser.TenantId, team.Id, ct);
        }

        // Teams made and removed are in the organisation's audit log (BlueAdmin's log reads it, docs/00 D81).
        await audit.WriteAsync(new BlueChat.Infrastructure.Audit.AuditEntry("team.create", AuditResult.Success, currentUser.TenantId, currentUser.UserId,
            Entity: "team", EntityId: team.Id.ToString(), NewValueJson: System.Text.Json.JsonSerializer.Serialize(new { name = team.Name })), ct);
        if (label is not null)
        {
            await TeamLabelRules.AuditAsync(audit, currentUser, team.Id, label, ct);
        }

        await transaction.CommitAsync(ct);
        await access.PublishAsync(team.Id, null, ct);
        return await access.ToDtoAsync(team, TeamMemberRole.Owner, ct);
    }

    internal static string? Clean(string? description) => string.IsNullOrWhiteSpace(description) ? null : description.Trim();
}

public sealed class UpdateTeamHandler(BlueChatDbContext db, TeamAccess access, ICurrentUser currentUser, BlueChat.Infrastructure.Audit.AuditWriter audit,
    TimeProvider clock, IPolicyResolver policies) : IRequestHandler<UpdateTeam, TeamDto>
{
    public async Task<TeamDto> Handle(UpdateTeam request, CancellationToken ct)
    {
        var (team, member) = await access.RequireOwnerAsync(request.TeamId, ct);
        TeamAccess.RequireActive(team);
        var before = await TeamLabelRules.OfAsync(db, team, ct);
        var label = request.LabelId is not { } labelId ? before : labelId == Guid.Empty ? null : await TeamLabelRules.RequireAsync(db, labelId, ct);
        var labelled = label?.Id != before?.Id;
        if (labelled && before is not null)
        {
            await TeamLabelRules.RequireReplaceableAsync(db, team, label, (await policies.TeamsAsync(currentUser.UserId, ct)).RequireTeamLabel, ct);
        }

        var asked = request.Visibility;
        if (label?.Privacy is { } set)
        {
            // Applying the label "replaces any previous privacy setting"; while it is on, the privacy stays the label's.
            TeamLabelRules.Privacy(label, team.Visibility);
            if (!labelled && asked is { } other && other != set)
            {
                throw AppException.BadRequest("team_label_privacy_locked");
            }

            asked = set;
        }

        if (request.Name.Trim() != team.Name || (asked is { } privacy && privacy != team.Visibility))
        {
            TeamAccess.RequireOwnPeople(team);
        }

        if (asked is { } visibility && visibility != team.Visibility)
        {
            if (visibility == TeamVisibility.OrgWide || team.Visibility == TeamVisibility.OrgWide)
            {
                throw AppException.BadRequest("team_visibility_fixed");
            }

            team.Visibility = visibility;
        }

        team.Name = request.Name.Trim();
        team.Description = CreateTeamHandler.Clean(request.Description);
        team.LabelId = label?.Id;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var lost = labelled && label is not null ? await TeamLabelRules.EndSharesAsync(db, team, label, clock.GetUtcNow(), ct) : [];
        await db.SaveChangesAsync(ct);
        if (labelled)
        {
            await TeamLabelRules.AuditAsync(audit, currentUser, team.Id, label, ct);
        }

        await transaction.CommitAsync(ct);
        await access.PublishAsync(team.Id, null, ct);
        foreach (var teamId in lost)
        {
            await access.PublishAsync(teamId, null, ct);
        }

        return await access.ToDtoAsync(team, member.Role, ct);
    }
}

public sealed class UpdateTeamSettingsHandler(BlueChatDbContext db, TeamAccess access, ICurrentUser currentUser) : IRequestHandler<UpdateTeamSettings, TeamDto>
{
    public async Task<TeamDto> Handle(UpdateTeamSettings request, CancellationToken ct)
    {
        var (team, member) = await access.RequireOwnerAsync(request.TeamId, ct);
        TeamAccess.RequireActive(team);
        // Where the organisation decides who manages tags (T-895), the team keeps its own choice for when it may choose again.
        var tagsLocked = (await TagManagementDto.OfAsync(db, currentUser.TenantId, ct)).Locked;
        team.Settings = (TeamSettings.Parse(team.Settings) with
        {
            MembersCanCreateUpdateChannels = request.MembersCanCreateUpdateChannels,
            MembersCanDeleteRestoreChannels = request.MembersCanDeleteRestoreChannels,
            MembersCanCreatePrivateChannels = request.MembersCanCreatePrivateChannels ?? TeamSettings.Parse(team.Settings).MembersCanCreatePrivateChannels,
            MembersCanManageTags = (tagsLocked ? null : request.MembersCanManageTags) ?? TeamSettings.Parse(team.Settings).MembersCanManageTags,
            MembersCanMentionTeam = request.MembersCanMentionTeam ?? TeamSettings.Parse(team.Settings).MembersCanMentionTeam,
            MembersCanMentionChannel = request.MembersCanMentionChannel ?? TeamSettings.Parse(team.Settings).MembersCanMentionChannel,
            MembersCanManageTabs = request.MembersCanManageTabs ?? TeamSettings.Parse(team.Settings).MembersCanManageTabs,
            GuestsCanCreateUpdateChannels = request.GuestsCanCreateUpdateChannels ?? TeamSettings.Parse(team.Settings).GuestsCanCreateUpdateChannels,
            GuestsCanManageTags = (tagsLocked ? null : request.GuestsCanManageTags) ?? TeamSettings.Parse(team.Settings).GuestsCanManageTags,
            GuestsCanDeleteChannels = request.GuestsCanDeleteChannels ?? TeamSettings.Parse(team.Settings).GuestsCanDeleteChannels,
            MembersCanAddRemoveApps = request.MembersCanAddRemoveApps ?? TeamSettings.Parse(team.Settings).MembersCanAddRemoveApps,
            MembersCanEditMessages = request.MembersCanEditMessages ?? TeamSettings.Parse(team.Settings).MembersCanEditMessages,
            MembersCanDeleteMessages = request.MembersCanDeleteMessages ?? TeamSettings.Parse(team.Settings).MembersCanDeleteMessages,
        }).Serialize();
        await db.SaveChangesAsync(ct);
        await access.PublishAsync(team.Id, null, ct);
        return await access.ToDtoAsync(team, member.Role, ct);
    }
}

public sealed class GetTeamMembersHandler(TeamAccess access) : IRequestHandler<GetTeamMembers, IReadOnlyList<TeamMemberDto>>
{
    public async Task<IReadOnlyList<TeamMemberDto>> Handle(GetTeamMembers request, CancellationToken ct)
    {
        await access.RequireMemberAsync(request.TeamId, ct);
        return await access.MembersAsync(request.TeamId, ct);
    }
}

public sealed class AddTeamMembersHandler(BlueChatDbContext db, TeamAccess access) : IRequestHandler<AddTeamMembers, IReadOnlyList<TeamMemberDto>>
{
    public async Task<IReadOnlyList<TeamMemberDto>> Handle(AddTeamMembers request, CancellationToken ct)
    {
        // Microsoft: owners add members; others "submit a request" (T-056, not in this slice).
        var (team, _) = await access.RequireOwnerAsync(request.TeamId, ct);
        TeamAccess.RequireOwnPeople(team);
        await access.RequireActiveUsersAsync(request.UserIds.ToList(), ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(request.TeamId, ct);
        var members = await db.TeamMembers.Where(member => member.TeamId == request.TeamId).Select(member => new { member.UserId, member.Role }).ToListAsync(ct);
        if (members.Any(member => request.UserIds.Contains(member.UserId)))
        {
            throw AppException.Conflict("already_team_member");
        }

        if (members.Count + request.UserIds.Count > TeamLimits.MaxMembers)
        {
            throw AppException.BadRequest("team_full");
        }

        if (request.Role == TeamMemberRole.Owner && members.Count(member => member.Role == TeamMemberRole.Owner) + request.UserIds.Count > TeamLimits.MaxOwners)
        {
            throw AppException.BadRequest("team_owners_full");
        }

        await TeamLimits.RequireTeamRoomAsync(db, request.UserIds, ct);
        // A guest account is a guest in every team, whatever role was asked (BUG-071).
        var guests = await TeamAccess.GuestsAmongAsync(db, request.UserIds, ct);
        TeamLabelRules.RequireGuestsAllowed(await TeamLabelRules.OfAsync(db, team, ct), guests.Count > 0);
        foreach (var userId in request.UserIds)
        {
            db.TeamMembers.Add(new TeamMember { TeamId = request.TeamId, UserId = userId, Role = guests.Contains(userId) ? TeamMemberRole.Guest : request.Role });
            access.Activity.Team(userId, request.TeamId, ActivityKind.AddedToTeam);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(request.TeamId, null, ct);
        return await access.MembersAsync(request.TeamId, ct);
    }
}

public sealed class ChangeTeamMemberRoleHandler(BlueChatDbContext db, TeamAccess access, ICurrentUser currentUser, BlueChat.Infrastructure.Audit.AuditWriter audit)
    : IRequestHandler<ChangeTeamMemberRole, IReadOnlyList<TeamMemberDto>>
{
    public async Task<IReadOnlyList<TeamMemberDto>> Handle(ChangeTeamMemberRole request, CancellationToken ct)
    {
        TeamAccess.RequireOwnPeople((await access.RequireOwnerAsync(request.TeamId, ct)).Team);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(request.TeamId, ct);
        var target = await db.TeamMembers.FirstOrDefaultAsync(member => member.TeamId == request.TeamId && member.UserId == request.UserId, ct)
            ?? throw AppException.NotFound("team_member_not_found");
        if (target.Role == TeamMemberRole.Guest)
        {
            throw AppException.BadRequest("team_role_invalid");
        }

        var owners = await db.TeamMembers.CountAsync(member => member.TeamId == request.TeamId && member.Role == TeamMemberRole.Owner, ct);
        if (target.Role == TeamMemberRole.Owner && request.Role != TeamMemberRole.Owner && owners == 1)
        {
            throw AppException.BadRequest("team_last_owner");
        }

        if (target.Role != TeamMemberRole.Owner && request.Role == TeamMemberRole.Owner && owners >= TeamLimits.MaxOwners)
        {
            throw AppException.BadRequest("team_owners_full");
        }

        if (target.Role != TeamMemberRole.Owner && request.Role == TeamMemberRole.Owner)
        {
            access.Activity.Team(target.UserId, request.TeamId, ActivityKind.MadeTeamOwner);
        }

        var before = target.Role;
        target.Role = request.Role;
        await db.SaveChangesAsync(ct);
        if (!access.ActingAsAdmin && before != request.Role)
        {
            // Owners appointed by owners are in the audit log too (an admin's change is audited by the admin command).
            await audit.WriteAsync(new BlueChat.Infrastructure.Audit.AuditEntry("team.member.role", AuditResult.Success, currentUser.TenantId, currentUser.UserId,
                Entity: "team", EntityId: request.TeamId.ToString(),
                NewValueJson: JsonSerializer.Serialize(new { user = request.UserId, role = request.Role.ToString() })), ct);
        }

        await transaction.CommitAsync(ct);
        await access.PublishAsync(request.TeamId, null, ct);
        return await access.MembersAsync(request.TeamId, ct);
    }
}

public sealed class RemoveTeamMemberHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access, TimeProvider clock) : IRequestHandler<RemoveTeamMember>
{
    public async Task Handle(RemoveTeamMember request, CancellationToken ct)
    {
        if (request.UserId == currentUser.UserId)
        {
            throw AppException.BadRequest("remove_self_invalid");
        }

        TeamAccess.RequireOwnPeople((await access.RequireOwnerAsync(request.TeamId, ct)).Team);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(request.TeamId, ct);
        var target = await db.TeamMembers.FirstOrDefaultAsync(member => member.TeamId == request.TeamId && member.UserId == request.UserId, ct)
            ?? throw AppException.NotFound("team_member_not_found");
        target.DeletedAt = clock.GetUtcNow();
        await PrivateChannels.LeaveAllAsync(db, request.TeamId, request.UserId, target.DeletedAt.Value, ct);
        await TeamTags.UntagAsync(db, request.TeamId, request.UserId, target.DeletedAt.Value, ct);
        await access.CloseChannelPostsAsync(request.TeamId, request.UserId, target.DeletedAt.Value, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(request.TeamId, [request.UserId], ct);
    }
}

public sealed class LeaveTeamHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access, TimeProvider clock) : IRequestHandler<LeaveTeam>
{
    public async Task Handle(LeaveTeam request, CancellationToken ct)
    {
        TeamAccess.RequireOwnPeople((await access.RequireMemberAsync(request.TeamId, ct)).Team);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(request.TeamId, ct);
        var member = await db.TeamMembers.FirstOrDefaultAsync(item => item.TeamId == request.TeamId && item.UserId == currentUser.UserId, ct)
            ?? throw AppException.NotFound("team_not_found");
        // Learn "Create an org-wide team": members cannot leave an org-wide team.
        if (await db.Teams.AnyAsync(team => team.Id == request.TeamId && team.Visibility == TeamVisibility.OrgWide, ct))
        {
            throw AppException.BadRequest("org_wide_leave_invalid");
        }

        if (member.Role == TeamMemberRole.Owner
            && await db.TeamMembers.CountAsync(item => item.TeamId == request.TeamId && item.Role == TeamMemberRole.Owner, ct) == 1)
        {
            throw AppException.BadRequest("team_last_owner");
        }

        member.DeletedAt = clock.GetUtcNow();
        await PrivateChannels.LeaveAllAsync(db, request.TeamId, currentUser.UserId, member.DeletedAt.Value, ct);
        await TeamTags.UntagAsync(db, request.TeamId, currentUser.UserId, member.DeletedAt.Value, ct);
        await access.CloseChannelPostsAsync(request.TeamId, currentUser.UserId, member.DeletedAt.Value, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(request.TeamId, [currentUser.UserId], ct);
    }
}

public sealed class SetTeamArchivedHandler(BlueChatDbContext db, TeamAccess access, TimeProvider clock) : IRequestHandler<SetTeamArchived, TeamDto>
{
    public async Task<TeamDto> Handle(SetTeamArchived request, CancellationToken ct)
    {
        var (team, member) = await access.RequireOwnerAsync(request.TeamId, ct);
        if ((team.ArchivedAt is not null) != request.Archived)
        {
            team.ArchivedAt = request.Archived ? clock.GetUtcNow() : null;
            if (request.Archived)
            {
                // Learn: when the parent team is archived, "sharing with teams other than the parent team will be removed".
                await db.ChannelShares.Where(share => share.TeamId == team.Id)
                    .ExecuteUpdateAsync(setters => setters.SetProperty(share => share.DeletedAt, team.ArchivedAt), ct);
            }

            await db.SaveChangesAsync(ct);
            await access.PublishAsync(team.Id, null, ct);
        }

        return await access.ToDtoAsync(team, member.Role, ct);
    }
}

public sealed class DeleteTeamHandler(BlueChatDbContext db, TeamAccess access, TimeProvider clock, ICurrentUser currentUser,
    BlueChat.Infrastructure.Audit.AuditWriter audit) : IRequestHandler<DeleteTeam>
{
    public async Task Handle(DeleteTeam request, CancellationToken ct)
    {
        var (team, _) = await access.RequireOwnerAsync(request.TeamId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(team.Id, ct);
        TeamAccess.RequireOwnPeople(team);
        // Everyone who was in the team hears of it, before the rows that list them disappear from view.
        var members = await db.TeamMembers.Where(member => member.TeamId == team.Id).Select(member => member.UserId).ToListAsync(ct);
        team.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        if (!access.ActingAsAdmin)
        {
            // An admin's deletion is audited by the admin command.
            await audit.WriteAsync(new BlueChat.Infrastructure.Audit.AuditEntry("team.delete", AuditResult.Success, currentUser.TenantId, currentUser.UserId,
                Entity: "team", EntityId: team.Id.ToString()), ct);
        }

        await transaction.CommitAsync(ct);
        await access.PublishAsync(team.Id, members, ct);
    }
}

/// <summary>Team codes: 8 characters from an alphabet without look-alikes (no 0/O, 1/I/L), so a code read aloud or typed
/// from a screen works; about 7 × 10^11 codes. Format and length are BlueChat's own (Microsoft does not state them).</summary>
public static class TeamCodes
{
    public const int Length = 8;
    private const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    public static string New() => string.Create(Length, 0, (span, _) =>
    {
        for (var i = 0; i < span.Length; i++)
        {
            span[i] = Alphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }
    });

    /// <summary>Upper case without spaces or dashes; null for anything that cannot be a code.</summary>
    public static string? Normalise(string? code)
    {
        if (code is null || code.Length > 32)
        {
            return null;
        }

        var cleaned = new string(code.Where(c => c is not (' ' or '-')).Select(char.ToUpperInvariant).ToArray());
        return cleaned.Length == Length && cleaned.All(Alphabet.Contains) ? cleaned : null;
    }
}

public sealed class SetTeamCodeHandler(BlueChatDbContext db, TeamAccess access) : IRequestHandler<SetTeamCode, TeamDto>
{
    public async Task<TeamDto> Handle(SetTeamCode request, CancellationToken ct)
    {
        var (team, member) = await access.RequireOwnerAsync(request.TeamId, ct);
        TeamAccess.RequireActive(team);
        TeamAccess.RequireOwnPeople(team);
        for (var attempt = 0; ; attempt++)
        {
            team.JoinCode = request.Generate ? TeamCodes.New() : null;
            try
            {
                await db.SaveChangesAsync(ct);
                break;
            }
            catch (DbUpdateException exception) when (IdentityResolver.IsUniqueViolation(exception) && attempt < 3)
            {
                // Another team of the organisation drew the same code; draw again.
            }
        }

        return await access.ToDtoAsync(team, member.Role, ct);
    }
}

public sealed class JoinTeamWithCodeHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access) : IRequestHandler<JoinTeamWithCode, TeamCodeJoinDto>
{
    public async Task<TeamCodeJoinDto> Handle(JoinTeamWithCode request, CancellationToken ct)
    {
        await TeamJoining.RequireNotGuestAsync(db, currentUser, "team_code_guest", ct);
        var code = TeamCodes.Normalise(request.Code)!;
        // A wrong code and an archived team's code read the same, so codes cannot be probed for their state.
        var team = await db.Teams.FirstOrDefaultAsync(item => item.JoinCode == code && item.ArchivedAt == null, ct)
            ?? throw AppException.NotFound("team_code_not_found");
        return await TeamJoining.JoinOrRequestAsync(db, currentUser, access, team, ct);
    }
}

public sealed class GetTeamLinkHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetTeamLink, TeamLinkDto>
{
    public async Task<TeamLinkDto> Handle(GetTeamLink request, CancellationToken ct)
    {
        var team = await db.Teams.AsNoTracking().FirstOrDefaultAsync(item => item.Id == request.TeamId, ct)
            ?? throw AppException.NotFound("team_not_found");
        var member = await db.TeamMembers.AnyAsync(item => item.TeamId == team.Id && item.UserId == currentUser.UserId, ct);
        if (team.ArchivedAt is not null && !member)
        {
            throw AppException.NotFound("team_not_found");
        }

        var requested = !member && await db.TeamJoinRequests.AnyAsync(item => item.TeamId == team.Id && item.UserId == currentUser.UserId, ct);
        return new TeamLinkDto(team.Id, team.Name, team.Description, team.Visibility, member, requested);
    }
}

public sealed class JoinTeamWithLinkHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access) : IRequestHandler<JoinTeamWithLink, TeamCodeJoinDto>
{
    public async Task<TeamCodeJoinDto> Handle(JoinTeamWithLink request, CancellationToken ct)
    {
        await TeamJoining.RequireNotGuestAsync(db, currentUser, "team_link_guest", ct);
        var team = await db.Teams.FirstOrDefaultAsync(item => item.Id == request.TeamId && item.ArchivedAt == null, ct)
            ?? throw AppException.NotFound("team_not_found");
        return await TeamJoining.JoinOrRequestAsync(db, currentUser, access, team, ct);
    }
}

/// <summary>Joining by code or by link (T-056/T-057): a public team takes the person in at once; for a private one the owners get
/// a request to approve (Microsoft Support, use-a-link-or-code-to-join-a-team, read 2026-12-06/07). Guests join neither way.</summary>
internal static class TeamJoining
{
    public static async Task RequireNotGuestAsync(BlueChatDbContext db, ICurrentUser currentUser, string code, CancellationToken ct)
    {
        if (await db.Users.AnyAsync(user => user.Id == currentUser.UserId && user.IsGuest, ct))
        {
            throw AppException.Forbidden(code);
        }
    }

    public static async Task<TeamCodeJoinDto> JoinOrRequestAsync(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access, Team team, CancellationToken ct)
    {
        TeamAccess.RequireOwnPeople(team);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(team.Id, ct);
        var members = await db.TeamMembers.Where(member => member.TeamId == team.Id).Select(member => member.UserId).ToListAsync(ct);
        if (members.Contains(currentUser.UserId))
        {
            throw AppException.Conflict("already_team_member");
        }

        if (members.Count >= TeamLimits.MaxMembers)
        {
            throw AppException.BadRequest("team_full");
        }

        // Microsoft Support (use-a-link-or-code-to-join-a-team, read 2026-12-06): "When a code is used to join a private team, the team
        // owner(s) will receive a notification asking them to approve or reject the request." "No approvals are needed to join public teams."
        if (team.Visibility == TeamVisibility.Private)
        {
            if (!await db.TeamJoinRequests.AnyAsync(item => item.TeamId == team.Id && item.UserId == currentUser.UserId, ct))
            {
                db.TeamJoinRequests.Add(new TeamJoinRequest { TeamId = team.Id, UserId = currentUser.UserId, RequestedBy = currentUser.UserId });
                var owners = await db.TeamMembers.Where(item => item.TeamId == team.Id && item.Role == TeamMemberRole.Owner).Select(item => item.UserId).ToListAsync(ct);
                foreach (var owner in owners)
                {
                    access.Activity.Team(owner, team.Id, ActivityKind.TeamJoinRequest);
                }

                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
            await access.PublishAsync(team.Id, null, ct);
            return new TeamCodeJoinDto(null, team.Id, team.Name);
        }

        await TeamLimits.RequireTeamRoomAsync(db, [currentUser.UserId], ct);
        db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = currentUser.UserId, Role = TeamMemberRole.Member });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(team.Id, null, ct);
        return new TeamCodeJoinDto(await access.ToDtoAsync(team, TeamMemberRole.Member, ct), null, null);
    }
}

internal static class JoinRequests
{
    public static async Task<IReadOnlyList<TeamJoinRequestDto>> ListAsync(BlueChatDbContext db, Guid teamId, Guid? requestedBy, CancellationToken ct) =>
        await (from request in db.TeamJoinRequests.AsNoTracking()
               join user in db.Users.AsNoTracking() on request.UserId equals user.Id
               join asker in db.Users.AsNoTracking() on request.RequestedBy equals asker.Id
               where request.TeamId == teamId && (requestedBy == null || request.RequestedBy == requestedBy)
               orderby request.CreatedAt, request.Id
               select new TeamJoinRequestDto(user.Id, user.DisplayName, user.Email, asker.Id, asker.DisplayName, request.CreatedAt)).ToListAsync(ct);
}

public sealed class RequestTeamMembersHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access)
    : IRequestHandler<RequestTeamMembers, IReadOnlyList<TeamJoinRequestDto>>
{
    public async Task<IReadOnlyList<TeamJoinRequestDto>> Handle(RequestTeamMembers request, CancellationToken ct)
    {
        var (team, member) = await access.RequireMemberAsync(request.TeamId, ct);
        TeamAccess.RequireOwnPeople(team);
        if (member.Role != TeamMemberRole.Member)
        {
            // Owners add people directly; guests do not add anyone.
            throw AppException.BadRequest(member.Role == TeamMemberRole.Owner ? "team_owner_adds_directly" : "team_permission_denied");
        }

        await access.RequireActiveUsersAsync(request.UserIds.ToList(), ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(team.Id, ct);
        var members = await db.TeamMembers.Where(item => item.TeamId == team.Id && request.UserIds.Contains(item.UserId)).AnyAsync(ct);
        if (members)
        {
            throw AppException.Conflict("already_team_member");
        }

        var open = await db.TeamJoinRequests.Where(item => item.TeamId == team.Id && request.UserIds.Contains(item.UserId)).Select(item => item.UserId).ToListAsync(ct);
        var added = request.UserIds.Except(open).ToList();
        foreach (var userId in added)
        {
            db.TeamJoinRequests.Add(new TeamJoinRequest { TeamId = team.Id, UserId = userId, RequestedBy = currentUser.UserId });
        }

        // The owners hear of new requests in their activity (one entry per request made, however many people it names).
        if (added.Count > 0)
        {
            var owners = await db.TeamMembers.Where(item => item.TeamId == team.Id && item.Role == TeamMemberRole.Owner).Select(item => item.UserId).ToListAsync(ct);
            foreach (var owner in owners)
            {
                access.Activity.Team(owner, team.Id, ActivityKind.TeamJoinRequest);
            }
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(team.Id, null, ct);
        return await JoinRequests.ListAsync(db, team.Id, currentUser.UserId, ct);
    }
}

public sealed class GetTeamJoinRequestsHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access)
    : IRequestHandler<GetTeamJoinRequests, IReadOnlyList<TeamJoinRequestDto>>
{
    public async Task<IReadOnlyList<TeamJoinRequestDto>> Handle(GetTeamJoinRequests request, CancellationToken ct)
    {
        var (team, member) = await access.RequireMemberAsync(request.TeamId, ct);
        return await JoinRequests.ListAsync(db, team.Id, member.Role == TeamMemberRole.Owner ? null : currentUser.UserId, ct);
    }
}

public sealed class AnswerTeamJoinRequestHandler(BlueChatDbContext db, TeamAccess access, TimeProvider clock)
    : IRequestHandler<AnswerTeamJoinRequest, IReadOnlyList<TeamJoinRequestDto>>
{
    public async Task<IReadOnlyList<TeamJoinRequestDto>> Handle(AnswerTeamJoinRequest request, CancellationToken ct)
    {
        var (team, _) = await access.RequireOwnerAsync(request.TeamId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(team.Id, ct);
        var pending = await db.TeamJoinRequests.FirstOrDefaultAsync(item => item.TeamId == team.Id && item.UserId == request.UserId, ct)
            ?? throw AppException.NotFound("team_request_not_found");
        pending.DeletedAt = clock.GetUtcNow();
        if (request.Accept)
        {
            TeamAccess.RequireOwnPeople(team);
            // The person may have left the organisation, or been added meanwhile.
            await access.RequireActiveUsersAsync([request.UserId], ct);
            var count = await db.TeamMembers.CountAsync(item => item.TeamId == team.Id, ct);
            if (!await db.TeamMembers.AnyAsync(item => item.TeamId == team.Id && item.UserId == request.UserId, ct))
            {
                if (count >= TeamLimits.MaxMembers)
                {
                    throw AppException.BadRequest("team_full");
                }

                await TeamLimits.RequireTeamRoomAsync(db, [request.UserId], ct);
                var guest = (await TeamAccess.GuestsAmongAsync(db, [request.UserId], ct)).Count > 0;
                TeamLabelRules.RequireGuestsAllowed(await TeamLabelRules.OfAsync(db, team, ct), guest);
                db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = request.UserId, Role = guest ? TeamMemberRole.Guest : TeamMemberRole.Member });
                access.Activity.Team(request.UserId, team.Id, ActivityKind.AddedToTeam);
            }
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(team.Id, [request.UserId], ct);
        return await JoinRequests.ListAsync(db, team.Id, null, ct);
    }
}

public sealed class SearchPublicTeamsHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies)
    : IRequestHandler<SearchPublicTeams, IReadOnlyList<PublicTeamDto>>
{
    public async Task<IReadOnlyList<PublicTeamDto>> Handle(SearchPublicTeams request, CancellationToken ct)
    {
        // Guests do not discover public teams (they are added by an owner).
        if (await BlueChat.Application.Features.People.GuestRules.IsGuestAsync(db, currentUser, ct))
        {
            return [];
        }

        // With "Discover private teams" (T-812) private ones are found too, to request to join.
        var discover = (await policies.TeamsAsync(currentUser.UserId, ct)).EnablePrivateTeamDiscovery;
        var teams = db.Teams.AsNoTracking().Where(team => (team.Visibility == TeamVisibility.Public || discover && team.Visibility == TeamVisibility.Private)
            && team.ArchivedAt == null && team.BlueIdGroupId == null // joining one is joining its group
            // A label may keep its private teams out of discovery (T-918).
            && (team.Visibility == TeamVisibility.Public || !db.TeamLabels.Any(label => label.Id == team.LabelId && !label.Discoverable))
            && !db.TeamMembers.Any(member => member.TeamId == team.Id && member.UserId == currentUser.UserId));
        var query = request.Query?.Trim() ?? "";
        if (query.Length > 0)
        {
            var pattern = LikePattern.Contains(query);
            teams = teams.Where(team => EF.Functions.Like(BlueChatDbContext.Fold(team.Name), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter));
        }

        return await teams.OrderBy(team => team.Name).ThenBy(team => team.Id).Take(50)
            .Select(team => new PublicTeamDto(team.Id, team.Name, team.Description, db.TeamMembers.Count(member => member.TeamId == team.Id),
                team.Visibility == TeamVisibility.Private))
            .ToListAsync(ct);
    }
}

public sealed class JoinPublicTeamHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access) : IRequestHandler<JoinPublicTeam, TeamDto>
{
    public async Task<TeamDto> Handle(JoinPublicTeam request, CancellationToken ct)
    {
        await BlueChat.Application.Features.People.GuestRules.RequireMemberAsync(db, currentUser, ct);
        // Private teams are reported as missing to people outside them.
        var team = await db.Teams.FirstOrDefaultAsync(item => item.Id == request.TeamId && item.Visibility == TeamVisibility.Public && item.ArchivedAt == null, ct)
            ?? throw AppException.NotFound("team_not_found");
        TeamAccess.RequireOwnPeople(team);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(team.Id, ct);
        var members = await db.TeamMembers.Where(member => member.TeamId == team.Id).Select(member => member.UserId).ToListAsync(ct);
        if (members.Contains(currentUser.UserId))
        {
            throw AppException.Conflict("already_team_member");
        }

        if (members.Count >= TeamLimits.MaxMembers)
        {
            throw AppException.BadRequest("team_full");
        }

        await TeamLimits.RequireTeamRoomAsync(db, [currentUser.UserId], ct);
        db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = currentUser.UserId, Role = TeamMemberRole.Member });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(team.Id, null, ct);
        return await access.ToDtoAsync(team, TeamMemberRole.Member, ct);
    }
}
