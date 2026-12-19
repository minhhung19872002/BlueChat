using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>Channel name rules from Microsoft Learn (learn.microsoft.com/en-us/microsoftteams/limits-specifications-teams,
/// "Channel names", updated 2026-11-09, read 2026-11-29): no <c>~ # % &amp; * { } + / \ : &lt; &gt; ? | ' " ,</c>, no "..",
/// no characters 0–1F or 80–9F, not the reserved words, not starting with "_" or ".", not ending with ".". The length
/// limit is BlueChat's own (Microsoft does not state one).</summary>
public static class ChannelNames
{
    private const string Forbidden = "~#%&*{}+/\\:<>?|'\",";

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "forms", "CON", "CONIN$", "CONOUT$", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8",
        "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "desktop.ini",
    };

    /// <summary>A name as the unique index on channel names compares them (<c>lower(name)</c>: case does not count, accents do).</summary>
    public static string Key(string name) => name.Trim().ToLowerInvariant();

    public static bool IsValid(string? name)
    {
        if (name is null)
        {
            return false;
        }

        var trimmed = name.Trim();
        return trimmed.Length is >= 1 and <= TeamLimits.MaxChannelName
            && !trimmed.Any(c => Forbidden.Contains(c) || c <= '\u001F' || c is >= '\u0080' and <= '\u009F')
            && !trimmed.Contains("..", StringComparison.Ordinal)
            && !trimmed.StartsWith('_') && !trimmed.StartsWith('.') && !trimmed.EndsWith('.')
            && !Reserved.Contains(trimmed)
            && !trimmed.Contains("_vti_", StringComparison.OrdinalIgnoreCase)
            && IsWellFormed(trimmed);
    }

    /// <summary>No unpaired UTF-16 surrogates (PostgreSQL text and JSON cannot carry them).</summary>
    private static bool IsWellFormed(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(value[i]))
            {
                return false;
            }
        }

        return true;
    }
}

public sealed record DeletedChannelDto(Guid Id, string Name, DateTimeOffset DeletedAt, DateTimeOffset RestoreUntil);

/// <summary>Creates a standard channel, or a private one (T-071) whose creator is its owner and whose first people
/// (<c>MemberIds</c>) must be members of the team: "The person who creates a private channel is the private channel owner";
/// "Anyone, including guests, can be added … as long as they're existing members of the team"
/// (learn.microsoft.com/en-us/microsoftteams/private-channels, updated 2026-10-07, read 2026-11-29).</summary>
/// <summary><c>OwnerId</c>: an organisation's application (Team.Manage.All) names the owner of a private or shared channel, a member of the team
/// (Graph channel-post: a private channel's members include an owner, learn.microsoft.com/graph/api/channel-post, updated 2026-04-22, read
/// 2026-12-13); the application itself is never one of its members.</summary>
public sealed record CreateChannel(Guid TeamId, string Name, string? Description, ChannelType Type = ChannelType.Standard,
    IReadOnlyList<Guid>? MemberIds = null, Guid? OwnerId = null) : IRequest<ChannelDto>;

/// <summary>Renames and describes a channel; <c>Layout</c> (when given) switches between posts and threads (T-077, T-078).
/// Microsoft: the layout is changed under "Edit channel" → "Conversation layout"
/// (support.microsoft.com/en-us/teams/teams-channels/choose-your-channel-layout-in-microsoft-teams, read 2026-11-29).</summary>
public sealed record UpdateChannel(Guid TeamId, Guid ChannelId, string Name, string? Description, ChannelLayout? Layout = null) : IRequest<ChannelDto>;

/// <summary>Deletes a channel. Microsoft: "Channels can be restored within 30 days, but no new channels can be created
/// with the same name as the deleted channel within that 30-day window" (create-a-standard-or-private-channel, read
/// 2026-11-29). The first channel cannot be deleted.</summary>
public sealed record DeleteChannel(Guid TeamId, Guid ChannelId) : IRequest;

public sealed record GetDeletedChannels(Guid TeamId) : IRequest<IReadOnlyList<DeletedChannelDto>>;

public sealed record RestoreChannel(Guid TeamId, Guid ChannelId) : IRequest<ChannelDto>;

public sealed class CreateChannelValidator : AbstractValidator<CreateChannel>
{
    public CreateChannelValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.Name).Must(ChannelNames.IsValid).WithErrorCode("channel_name_invalid");
        TeamValidation.Description(this, request => request.Description);
        RuleFor(request => request.Type).IsInEnum().WithErrorCode("channel_type_invalid");
        TeamValidation.UserIds(this, request => request.MemberIds, required: false);
        RuleFor(request => request.MemberIds).Must(ids => ids is not { Count: > 0 }).When(request => request.Type == ChannelType.Standard)
            .WithErrorCode("channel_members_invalid");
    }
}

public sealed class UpdateChannelValidator : AbstractValidator<UpdateChannel>
{
    public UpdateChannelValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.Name).Must(ChannelNames.IsValid).WithErrorCode("channel_name_invalid");
        TeamValidation.Description(this, request => request.Description);
        RuleFor(request => request.Layout).IsInEnum().When(request => request.Layout is not null).WithErrorCode("channel_layout_invalid");
    }
}

public sealed class DeleteChannelValidator : AbstractValidator<DeleteChannel>
{
    public DeleteChannelValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
    }
}

public sealed class GetDeletedChannelsValidator : AbstractValidator<GetDeletedChannels>
{
    public GetDeletedChannelsValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

public sealed class RestoreChannelValidator : AbstractValidator<RestoreChannel>
{
    public RestoreChannelValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
    }
}

/// <summary>Who may change channels, and the name checks that need the database.</summary>
internal static class ChannelRules
{
    public static async Task<Team> RequireAllowedAsync(TeamAccess access, Guid teamId, Func<TeamSettings, bool> membersAllowed, CancellationToken ct)
    {
        var (team, member) = await access.RequireMemberAsync(teamId, ct);
        var settings = TeamSettings.Parse(team.Settings);
        if (member.Role != TeamMemberRole.Owner && !membersAllowed(member.Role == TeamMemberRole.Guest ? settings.ForGuests() : settings))
        {
            throw AppException.Forbidden("team_permission_denied");
        }

        if (team.ArchivedAt is not null)
        {
            throw AppException.BadRequest("team_archived");
        }

        return team;
    }

    /// <summary>Channels of the team including deleted ones, for the lifetime limit and the 30-day name hold.</summary>
    public static IQueryable<Channel> AllEver(BlueChatDbContext db, ICurrentUser currentUser, Guid teamId) =>
        db.Channels.IgnoreQueryFilters().Where(channel => channel.TenantId == currentUser.TenantId && channel.TeamId == teamId);

    public static async Task RequireFreeNameAsync(BlueChatDbContext db, ICurrentUser currentUser, Guid teamId, string name, Guid? except,
        DateTimeOffset now, CancellationToken ct)
    {
        var holdFrom = now - TeamLimits.ChannelRestoreWindow;
        var lower = name.ToLowerInvariant();
        var taken = await AllEver(db, currentUser, teamId).AnyAsync(channel => channel.Id != except && channel.Name.ToLower() == lower
            && (channel.DeletedAt == null || channel.DeletedAt > holdFrom), ct);
        if (taken)
        {
            throw AppException.Conflict("channel_name_taken");
        }
    }

    public static ChannelDto ToDto(Channel channel, ChannelMemberRole? role = null) =>
        new(channel.Id, channel.Name, channel.Description, channel.IsGeneral, channel.SortOrder, Type: channel.Type, MyChannelRole: role, Layout: channel.Layout,
            Archived: channel.ArchivedAt is not null, Recommended: channel.Recommended);

    /// <summary>Who changes a channel. Standard: owners, and members when the owners allow it. Private (Learn's table): only
    /// the channel's owners edit it; its owners or a team owner delete and restore it; anyone else outside it does not see it.</summary>
    public static async Task<ChannelMemberRole?> RequireChangeAsync(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access, Channel channel,
        bool deleting, Func<TeamSettings, bool> membersAllowed, CancellationToken ct)
    {
        if (channel.Type == ChannelType.Standard)
        {
            await RequireAllowedAsync(access, channel.TeamId, membersAllowed, ct);
            return null;
        }

        // The owners of a shared channel need not be in the parent team.
        var team = await db.Teams.AsNoTracking().FirstOrDefaultAsync(item => item.Id == channel.TeamId, ct) ?? throw AppException.NotFound("team_not_found");
        var member = await db.TeamMembers.AsNoTracking().FirstOrDefaultAsync(item => item.TeamId == channel.TeamId && item.UserId == currentUser.UserId, ct);
        var role = await PrivateChannels.RoleAsync(db, channel.Id, currentUser.UserId, ct);
        if (member is null && role is null)
        {
            throw AppException.NotFound("team_not_found");
        }

        if (role is null && !(deleting && member?.Role == TeamMemberRole.Owner))
        {
            throw AppException.NotFound("channel_not_found");
        }

        if (role != ChannelMemberRole.Owner && !(deleting && member?.Role == TeamMemberRole.Owner))
        {
            throw AppException.Forbidden("channel_owner_required");
        }

        TeamAccess.RequireActive(team);
        return role;
    }

    /// <summary>The unique live-name index is the last word when two requests race past the checks.</summary>
    public static async Task SaveAsync(BlueChatDbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (IdentityResolver.IsUniqueViolation(exception))
        {
            throw AppException.Conflict("channel_name_taken");
        }
    }
}

public sealed class CreateChannelHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access, TimeProvider clock,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies, OrganisationAppCaller app) : IRequestHandler<CreateChannel, ChannelDto>
{
    public async Task<ChannelDto> Handle(CreateChannel request, CancellationToken ct)
    {
        // The application is not a member: a private or shared channel it creates belongs to the owner it names.
        var ownerId = currentUser.UserId;
        if (app.ManagesTeams && request.Type != ChannelType.Standard)
        {
            ownerId = request.OwnerId is { } named && await db.TeamMembers.AnyAsync(m => m.TeamId == request.TeamId && m.UserId == named
                && m.Role != TeamMemberRole.Guest, ct) ? named : throw AppException.BadRequest("channel_owner_required");
        }

        // The creator's teams policy: private and shared channels each can be turned off (T-235).
        if (request.Type != ChannelType.Standard)
        {
            var policy = await policies.TeamsAsync(ownerId, ct);
            if (request.Type == ChannelType.Private ? !policy.AllowPrivateChannelCreation : !policy.AllowSharedChannelCreation)
            {
                throw AppException.Forbidden(request.Type == ChannelType.Private ? "private_channel_creation_disabled" : "shared_channel_creation_disabled");
            }
        }

        var isPrivate = request.Type != ChannelType.Standard;
        // Microsoft Learn: "Only team owners can create a shared channel" (learn.microsoft.com/en-us/microsoftteams/shared-channels, read 2026-11-29).
        await ChannelRules.RequireAllowedAsync(access, request.TeamId, settings => request.Type switch
        {
            ChannelType.Private => settings.MembersCanCreatePrivateChannels,
            ChannelType.Shared => false,
            _ => settings.MembersCanCreateUpdateChannels,
        }, ct);
        var others = (request.MemberIds ?? []).Where(id => id != ownerId).Distinct().ToList();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(request.TeamId, ct);
        // Private channels take members of the team; shared channels anyone active in the organisation.
        if (others.Count > 0 && (request.Type == ChannelType.Private
                ? await db.TeamMembers.CountAsync(member => member.TeamId == request.TeamId && others.Contains(member.UserId), ct) != others.Count
                : await db.Users.CountAsync(user => others.Contains(user.Id) && user.Status == UserStatus.Active, ct) != others.Count))
        {
            throw AppException.BadRequest(request.Type == ChannelType.Private ? "channel_members_not_in_team" : "user_not_found");
        }

        var name = request.Name.Trim();
        await ChannelRules.RequireFreeNameAsync(db, currentUser, request.TeamId, name, null, clock.GetUtcNow(), ct);
        var ever = await ChannelRules.AllEver(db, currentUser, request.TeamId).Select(channel => channel.SortOrder).ToListAsync(ct);
        if (ever.Count >= TeamLimits.MaxChannelsEver)
        {
            throw AppException.BadRequest("team_channels_full");
        }

        var channel = new Channel { TeamId = request.TeamId, Name = name, Description = CreateTeamHandler.Clean(request.Description), SortOrder = ever.Max() + 1,
            Type = request.Type };
        db.Channels.Add(channel);
        if (isPrivate)
        {
            db.ChannelMembers.Add(new ChannelMember { ChannelId = channel.Id, TeamId = request.TeamId, UserId = ownerId, Role = ChannelMemberRole.Owner });
            foreach (var userId in others)
            {
                db.ChannelMembers.Add(new ChannelMember { ChannelId = channel.Id, TeamId = request.TeamId, UserId = userId });
            }
        }

        await ChannelRules.SaveAsync(db, ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(request.TeamId, null, ct);
        return ChannelRules.ToDto(channel, isPrivate ? ChannelMemberRole.Owner : null);
    }
}

public sealed class UpdateChannelHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access, TimeProvider clock)
    : IRequestHandler<UpdateChannel, ChannelDto>
{
    public async Task<ChannelDto> Handle(UpdateChannel request, CancellationToken ct)
    {
        var channel = await db.Channels.FirstOrDefaultAsync(item => item.Id == request.ChannelId && item.TeamId == request.TeamId, ct);
        if (channel is null || channel.Type == ChannelType.Standard)
        {
            await access.RequireMemberAsync(request.TeamId, ct);
        }

        if (channel is null)
        {
            throw AppException.NotFound("channel_not_found");
        }
        var role = await ChannelRules.RequireChangeAsync(db, currentUser, access, channel, deleting: false, settings => settings.MembersCanCreateUpdateChannels, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(request.TeamId, ct);
        var name = request.Name.Trim();
        await ChannelRules.RequireFreeNameAsync(db, currentUser, request.TeamId, name, channel.Id, clock.GetUtcNow(), ct);
        channel.Name = name;
        if (request.Layout is { } layout)
        {
            channel.Layout = layout;
        }

        channel.Description = CreateTeamHandler.Clean(request.Description);
        await ChannelRules.SaveAsync(db, ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(request.TeamId, null, ct);
        return ChannelRules.ToDto(channel, role);
    }
}

public sealed class DeleteChannelHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access, TimeProvider clock) : IRequestHandler<DeleteChannel>
{
    public async Task Handle(DeleteChannel request, CancellationToken ct)
    {
        var channel = await db.Channels.FirstOrDefaultAsync(item => item.Id == request.ChannelId && item.TeamId == request.TeamId, ct);
        if (channel is null || channel.Type == ChannelType.Standard)
        {
            await access.RequireMemberAsync(request.TeamId, ct);
        }

        if (channel is null)
        {
            throw AppException.NotFound("channel_not_found");
        }
        await ChannelRules.RequireChangeAsync(db, currentUser, access, channel, deleting: true, settings => settings.MembersCanDeleteRestoreChannels, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(request.TeamId, ct);
        if (channel.IsGeneral)
        {
            throw AppException.BadRequest("channel_general_fixed");
        }

        channel.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(request.TeamId, null, ct);
    }
}

public sealed class GetDeletedChannelsHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access, TimeProvider clock)
    : IRequestHandler<GetDeletedChannels, IReadOnlyList<DeletedChannelDto>>
{
    public async Task<IReadOnlyList<DeletedChannelDto>> Handle(GetDeletedChannels request, CancellationToken ct)
    {
        // The own people of a shared channel need not be in the team; they see their channels only (T-072).
        var member = await db.TeamMembers.AsNoTracking().FirstOrDefaultAsync(item => item.TeamId == request.TeamId && item.UserId == currentUser.UserId, ct);
        if (member is null && !await db.ChannelMembers.AnyAsync(item => item.TeamId == request.TeamId && item.UserId == currentUser.UserId, ct))
        {
            await access.RequireMemberAsync(request.TeamId, ct);
        }

        var holdFrom = clock.GetUtcNow() - TeamLimits.ChannelRestoreWindow;
        var teamOwner = member?.Role == TeamMemberRole.Owner;
        // Deleted private channels are listed for team owners and the channel's own people.
        return (await ChannelRules.AllEver(db, currentUser, request.TeamId).AsNoTracking()
                .Where(channel => channel.DeletedAt != null && channel.DeletedAt > holdFrom)
                .Where(channel => (channel.Type == ChannelType.Standard && member != null) || teamOwner
                    || db.ChannelMembers.Any(item => item.ChannelId == channel.Id && item.UserId == currentUser.UserId))
                .OrderByDescending(channel => channel.DeletedAt).ToListAsync(ct))
            .Select(channel => new DeletedChannelDto(channel.Id, channel.Name, channel.DeletedAt!.Value, channel.DeletedAt.Value + TeamLimits.ChannelRestoreWindow))
            .ToList();
    }
}

public sealed class RestoreChannelHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access, TimeProvider clock)
    : IRequestHandler<RestoreChannel, ChannelDto>
{
    public async Task<ChannelDto> Handle(RestoreChannel request, CancellationToken ct)
    {
        if (!await db.TeamMembers.AnyAsync(item => item.TeamId == request.TeamId && item.UserId == currentUser.UserId, ct)
            && !await db.ChannelMembers.AnyAsync(item => item.ChannelId == request.ChannelId && item.UserId == currentUser.UserId, ct))
        {
            await access.RequireMemberAsync(request.TeamId, ct);
        }

        var now = clock.GetUtcNow();
        var holdFrom = now - TeamLimits.ChannelRestoreWindow;
        var channel = await ChannelRules.AllEver(db, currentUser, request.TeamId)
            .FirstOrDefaultAsync(item => item.Id == request.ChannelId && item.DeletedAt != null && item.DeletedAt > holdFrom, ct)
            ?? throw AppException.NotFound("channel_not_found");
        var role = await ChannelRules.RequireChangeAsync(db, currentUser, access, channel, deleting: true, settings => settings.MembersCanDeleteRestoreChannels, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(request.TeamId, ct);
        await ChannelRules.RequireFreeNameAsync(db, currentUser, request.TeamId, channel.Name, channel.Id, now, ct);
        channel.DeletedAt = null;
        await ChannelRules.SaveAsync(db, ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(request.TeamId, null, ct);
        return ChannelRules.ToDto(channel, role);
    }
}
