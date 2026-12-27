using System.Text.Json;
using FluentValidation;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Admin;

/// <summary>A team as admins see it (T-230): its size, owners (none: an ownerless team), state.</summary>
public sealed record AdminTeamDto(Guid Id, string Name, TeamVisibility Visibility, int Members, int Owners, int Channels, bool Archived,
    DateTimeOffset CreatedAt, DateTimeOffset? DeletedAt, int Guests = 0, int PrivateChannels = 0, int SharedChannels = 0,
    // When the team expiration policy deletes it (T-741, T-898); null without the policy.
    DateTimeOffset? ExpiresAt = null,
    // The name of its sensitivity label (T-918).
    string? Label = null,
    string? Description = null);

/// <summary>Every team of the organisation, by name; <c>Ownerless</c> only those without an owner; <c>Deleted</c> those deleted
/// in the last <see cref="AdminTeamRules.RestoreWithin"/> (they can be restored); <c>ExpiresWithinDays</c> only those expiring so soon.</summary>
public sealed record GetAdminTeams(string? Query, bool Ownerless, bool Deleted, int? ExpiresWithinDays = null) : IRequest<IReadOnlyList<AdminTeamDto>>;

public sealed record AdminGetTeamMembers(Guid TeamId) : IRequest<IReadOnlyList<TeamMemberDto>>;

public sealed record AdminSetTeamArchived(Guid TeamId, bool Archived) : IRequest;

public sealed record AdminDeleteTeam(Guid TeamId) : IRequest;

/// <summary>A team with its settings, for the admin's edit form (T-898).</summary>
public sealed record AdminGetTeam(Guid TeamId) : IRequest<TeamDto>;

/// <summary>
/// An admin edits a team from outside it (T-898; Microsoft Learn "Manage teams in the Microsoft Teams admin center", updated 2026-12-09,
/// read 2026-12-22: team name, description, privacy, member permissions, guest permissions).
/// </summary>
public sealed record AdminUpdateTeam(Guid TeamId, string Name, string? Description, TeamVisibility? Visibility, UpdateTeamSettings? Settings,
    Guid? LabelId = null) : IRequest<TeamDto>;

/// <summary>
/// "Add a new team" (T-907; the same page: "give the team a name and description, set whether you want to make it a private or public
/// team"). It is made for its owners: the admin is in it only when named among them.
/// </summary>
public sealed record AdminCreateTeam(string Name, string? Description, TeamVisibility Visibility, string FirstChannelName, IReadOnlyList<Guid> OwnerIds,
    Guid? LabelId = null) : IRequest<TeamDto>;

public sealed class AdminCreateTeamValidator : AbstractValidator<AdminCreateTeam>
{
    public AdminCreateTeamValidator()
    {
        TeamValidation.Name(this, request => request.Name);
        TeamValidation.Description(this, request => request.Description);
        // An org-wide team has everyone in it (D84): made in Teams, by an admin who is in it.
        RuleFor(request => request.Visibility).Must(v => v is TeamVisibility.Public or TeamVisibility.Private).WithErrorCode("team_visibility_invalid");
        RuleFor(request => request.FirstChannelName).Must(ChannelNames.IsValid).WithErrorCode("channel_name_invalid");
        TeamValidation.UserIds(this, request => request.OwnerIds, required: true);
    }
}

/// <summary>"Renew" an expiring team (T-898).</summary>
public sealed record AdminRenewTeam(Guid TeamId) : IRequest<TeamDto>;

public sealed record AdminRestoreTeam(Guid TeamId) : IRequest;

/// <summary>Adds someone to a team with a role, or changes their role (making an owner of an ownerless team, for one).</summary>
public sealed record AdminSetTeamMember(Guid TeamId, Guid UserId, TeamMemberRole Role) : IRequest<IReadOnlyList<TeamMemberDto>>;

public sealed record AdminRemoveTeamMember(Guid TeamId, Guid UserId) : IRequest;

public static class AdminTeamRules
{
    /// <summary>How long a deleted team can be brought back (Microsoft 365 keeps a deleted group 30 days).</summary>
    public static readonly TimeSpan RestoreWithin = TimeSpan.FromDays(30);
}

public sealed class GetAdminTeamsHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<GetAdminTeams, IReadOnlyList<AdminTeamDto>>
{
    public async Task<IReadOnlyList<AdminTeamDto>> Handle(GetAdminTeams request, CancellationToken ct)
    {
        var since = clock.GetUtcNow() - AdminTeamRules.RestoreWithin;
        // Deleted teams sit outside the usual filter: narrow to this organisation by hand.
        var teams = request.Deleted
            ? db.Teams.IgnoreQueryFilters().Where(t => t.TenantId == currentUser.TenantId && t.DeletedAt != null && t.DeletedAt > since)
            : db.Teams.AsQueryable();
        if (!string.IsNullOrWhiteSpace(request.Query))
        {
            var q = request.Query.Trim().ToLower();
            teams = teams.Where(t => t.Name.ToLower().Contains(q));
        }

        var (days, policySince) = await TeamExpiry.PolicyAsync(db, currentUser.TenantId, ct);
        var expiring = request.ExpiresWithinDays is { } within ? clock.GetUtcNow().AddDays(within) : (DateTimeOffset?)null;
        if (expiring is { } before)
        {
            if (days is null)
            {
                return [];
            }

            var startedBefore = before.AddDays(-days.Value);
            teams = teams.Where(t => (t.RenewedAt ?? t.CreatedAt) <= startedBefore);
        }

        var rows = await teams.AsNoTracking().Select(t => new
        {
            t.Id, t.Name, t.Description, t.Visibility, t.ArchivedAt, t.CreatedAt, t.DeletedAt, t.RenewedAt,
            Guests = db.TeamMembers.Count(m => m.TeamId == t.Id && m.Role == TeamMemberRole.Guest),
            Private = db.Channels.Count(c => c.TeamId == t.Id && c.Type == ChannelType.Private),
            Shared = db.Channels.Count(c => c.TeamId == t.Id && c.Type == ChannelType.Shared),
            Members = db.TeamMembers.Count(m => m.TeamId == t.Id),
            Owners = db.TeamMembers.Count(m => m.TeamId == t.Id && m.Role == TeamMemberRole.Owner),
            Channels = db.Channels.Count(c => c.TeamId == t.Id),
            Label = db.TeamLabels.Where(l => l.Id == t.LabelId).Select(l => l.Name).FirstOrDefault(),
        }).OrderBy(t => t.Name).Take(500).ToListAsync(ct);
        return rows.Where(t => !request.Ownerless || t.Owners == 0)
            .Select(t => new AdminTeamDto(t.Id, t.Name, t.Visibility, t.Members, t.Owners, t.Channels, t.ArchivedAt is not null, t.CreatedAt, t.DeletedAt,
                t.Guests, t.Private, t.Shared,
                t.DeletedAt is null ? TeamExpiry.ExpiresAt(new Team { Name = t.Name, CreatedAt = t.CreatedAt, RenewedAt = t.RenewedAt }, days, policySince) : null, t.Label, t.Description))
            .Where(t => expiring is null || t.ExpiresAt <= expiring).ToList();
    }
}

/// <summary>Runs a team command as an admin (the same rules as an owner, docs/00 D55) and audits it.</summary>
internal static class AdminTeamActions
{
    public static async Task<T> RunAsync<T>(TeamAccess access, AuditWriter audit, ICurrentUser user, string action, Guid teamId, object? details,
        Func<Task<T>> run, CancellationToken ct)
    {
        access.ActAsAdmin();
        var result = await run();
        await audit.WriteAsync(new AuditEntry(action, AuditResult.Success, user.TenantId, user.UserId, Entity: "team", EntityId: teamId.ToString(),
            NewValueJson: details is null ? null : JsonSerializer.Serialize(details)), ct);
        return result;
    }
}

public sealed class AdminGetTeamMembersHandler(TeamAccess access, IMediator mediator) : IRequestHandler<AdminGetTeamMembers, IReadOnlyList<TeamMemberDto>>
{
    public Task<IReadOnlyList<TeamMemberDto>> Handle(AdminGetTeamMembers request, CancellationToken ct)
    {
        access.ActAsAdmin();
        return mediator.Send(new GetTeamMembers(request.TeamId), ct);
    }
}

public sealed class AdminSetTeamArchivedHandler(TeamAccess access, AuditWriter audit, ICurrentUser user, IMediator mediator) : IRequestHandler<AdminSetTeamArchived>
{
    public Task Handle(AdminSetTeamArchived request, CancellationToken ct) =>
        AdminTeamActions.RunAsync(access, audit, user, request.Archived ? "team.archive" : "team.unarchive", request.TeamId, null,
            () => mediator.Send(new SetTeamArchived(request.TeamId, request.Archived), ct), ct);
}

public sealed class AdminGetTeamHandler(TeamAccess access) : IRequestHandler<AdminGetTeam, TeamDto>
{
    public async Task<TeamDto> Handle(AdminGetTeam request, CancellationToken ct)
    {
        access.ActAsAdmin();
        var (team, member) = await access.RequireOwnerAsync(request.TeamId, ct);
        // Without the join code: seeing a team here is not a way into it.
        return await access.ToDtoAsync(team, member.Role, ct) with { JoinCode = null };
    }
}

public sealed class AdminUpdateTeamHandler(BlueChatDbContext db, TeamAccess access, AuditWriter audit, ICurrentUser user, IMediator mediator, IMessageStore store,
    ChannelPostAccess posts) : IRequestHandler<AdminUpdateTeam, TeamDto>
{
    public async Task<TeamDto> Handle(AdminUpdateTeam request, CancellationToken ct)
    {
        var before = await SettingsAsync(request.TeamId, ct);
        var team = await UpdateAsync(request, ct);
        if (request.Settings is not null && before is not null && await SettingsAsync(request.TeamId, ct) is { } after)
        {
            await AnnounceAsync(request.TeamId, before, after, ct);
        }

        return team;
    }

    private async Task<TeamSettings?> SettingsAsync(Guid teamId, CancellationToken ct) =>
        await db.Teams.AsNoTracking().Where(t => t.Id == teamId).Select(t => t.Settings).FirstOrDefaultAsync(ct) is { } json ? TeamSettings.Parse(json) : null;

    /// <summary>
    /// T-919, the same page: "If you're performing actions against Teams-specific settings, your changes are tracked and attributed to you in
    /// the General channel of the team." Name, description, privacy, label and members are in the audit log only.
    /// </summary>
    private async Task AnnounceAsync(Guid teamId, TeamSettings before, TeamSettings after, CancellationToken ct)
    {
        var changes = typeof(TeamSettings).GetProperties().Where(p => p.PropertyType == typeof(bool) && p.CanWrite && !Equals(p.GetValue(before), p.GetValue(after)))
            .Select(p => $"{JsonNamingPolicy.CamelCase.ConvertName(p.Name)}={(p.GetValue(after) is true ? "on" : "off")}").ToList();
        if (changes.Count == 0
            || await db.Channels.AsNoTracking().Where(c => c.TeamId == teamId && c.IsGeneral).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct) is not { } channelId)
        {
            return;
        }

        var name = await db.Users.AsNoTracking().Where(u => u.Id == user.UserId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct);
        var post = new Conversation { Type = ConversationType.ChannelThread, TeamId = teamId, ChannelId = channelId };
        db.Conversations.Add(post);
        await db.SaveChangesAsync(ct);
        await store.StoreSystemAsync(post.Id, new SystemEvent(SystemEventTypes.TeamSettingsChanged, user.UserId, [], string.Join(',', changes), name), _ => Task.CompletedTask, ct);
        await posts.PublishAsync(teamId, channelId, post.Id, ct);
    }

    private Task<TeamDto> UpdateAsync(AdminUpdateTeam request, CancellationToken ct) =>
        AdminTeamActions.RunAsync(access, audit, user, "team.update", request.TeamId,
            new { name = request.Name, visibility = request.Visibility?.ToString(), settings = request.Settings, labelId = request.LabelId },
            async () =>
            {
                var team = await mediator.Send(new UpdateTeam(request.TeamId, request.Name, request.Description, request.Visibility, request.LabelId), ct);
                return (request.Settings is { } settings ? await mediator.Send(settings with { TeamId = request.TeamId }, ct) : team) with { JoinCode = null };
            }, ct);
}

public sealed class AdminCreateTeamHandler(BlueChatDbContext db, TeamAccess access, AuditWriter audit, ICurrentUser user,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<AdminCreateTeam, TeamDto>
{
    public async Task<TeamDto> Handle(AdminCreateTeam request, CancellationToken ct)
    {
        access.ActAsAdmin();
        // Owners are the organisation's own people: no guest, nobody of another organisation, no app.
        var owners = request.OwnerIds.Order().ToList();
        if (await db.Users.CountAsync(u => owners.Contains(u.Id) && u.Status == UserStatus.Active && !u.IsGuest && u.ExternalTenantId == null && u.BotId == null
            && u.ApplicationClientId == null, ct) != owners.Count)
        {
            throw AppException.NotFound("user_not_found");
        }

        var label = await TeamLabelRules.ForNewTeamAsync(db, request.LabelId, request.Visibility, (await policies.TeamsAsync(user.UserId, ct)).RequireTeamLabel, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var owner in owners)
        {
            // The same lock as when they create one themselves, so their ownership limit holds.
            await UserLock.AcquireAsync(db, user.TenantId, owner, "team-create", ct);
            if (await db.TeamMembers.CountAsync(m => m.UserId == owner && m.Role == TeamMemberRole.Owner, ct) >= TeamLimits.MaxOwnedTeams)
            {
                throw AppException.BadRequest("team_owner_full");
            }
        }

        await TeamLimits.RequireTeamRoomAsync(db, owners, ct);
        var team = new Team { Name = request.Name.Trim(), Description = CreateTeamHandler.Clean(request.Description),
            Visibility = TeamLabelRules.Privacy(label, request.Visibility), LabelId = label?.Id,
            Settings = (await TagManagementDto.OfAsync(db, user.TenantId, ct)).ForNewTeam().Serialize() };
        db.Teams.Add(team);
        foreach (var owner in owners)
        {
            db.TeamMembers.Add(new TeamMember { TeamId = team.Id, UserId = owner, Role = TeamMemberRole.Owner });
            if (owner != user.UserId)
            {
                access.Activity.Team(owner, team.Id, ActivityKind.AddedToTeam);
            }
        }

        db.Channels.Add(new Channel { TeamId = team.Id, Name = request.FirstChannelName.Trim(), IsGeneral = true, Description = team.Description });
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("team.create", AuditResult.Success, user.TenantId, user.UserId, Entity: "team", EntityId: team.Id.ToString(),
            NewValueJson: JsonSerializer.Serialize(new { name = team.Name, visibility = team.Visibility.ToString(), owners })), ct);
        if (label is not null)
        {
            await TeamLabelRules.AuditAsync(audit, user, team.Id, label, ct);
        }

        await transaction.CommitAsync(ct);
        await access.PublishAsync(team.Id, null, ct);
        return await access.ToDtoAsync(team, TeamMemberRole.Owner, ct) with { JoinCode = null };
    }
}

public sealed class AdminRenewTeamHandler(TeamAccess access, AuditWriter audit, ICurrentUser user, IMediator mediator) : IRequestHandler<AdminRenewTeam, TeamDto>
{
    public Task<TeamDto> Handle(AdminRenewTeam request, CancellationToken ct) =>
        AdminTeamActions.RunAsync(access, audit, user, "team.renew", request.TeamId, null,
            async () => await mediator.Send(new RenewTeam(request.TeamId), ct) with { JoinCode = null }, ct);
}

public sealed class AdminDeleteTeamHandler(TeamAccess access, AuditWriter audit, ICurrentUser user, IMediator mediator) : IRequestHandler<AdminDeleteTeam>
{
    public Task Handle(AdminDeleteTeam request, CancellationToken ct) =>
        AdminTeamActions.RunAsync(access, audit, user, "team.delete", request.TeamId, null,
            async () => { await mediator.Send(new DeleteTeam(request.TeamId), ct); return true; }, ct);
}

public sealed class AdminRestoreTeamHandler(BlueChatDbContext db, TeamAccess access, AuditWriter audit, ICurrentUser user, TimeProvider clock)
    : IRequestHandler<AdminRestoreTeam>
{
    public async Task Handle(AdminRestoreTeam request, CancellationToken ct)
    {
        var since = clock.GetUtcNow() - AdminTeamRules.RestoreWithin;
        var team = await db.Teams.IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.Id == request.TeamId && t.TenantId == user.TenantId && t.DeletedAt != null && t.DeletedAt > since, ct)
            ?? throw AppException.NotFound("team_not_found");
        TeamAccess.RequireOwnPeople(team);
        team.DeletedAt = null;
        // A team that expired starts a new lifetime when it comes back (T-741).
        team.RenewedAt = clock.GetUtcNow();
        team.ExpiryNoticeDays = null;
        await db.SaveChangesAsync(ct);
        await AdminTeamActions.RunAsync(access, audit, user, "team.restore", team.Id, null, async () =>
        {
            await access.PublishAsync(team.Id, null, ct); // its members get it back in their lists
            return true;
        }, ct);
    }
}

public sealed class AdminSetTeamMemberHandler(BlueChatDbContext db, TeamAccess access, AuditWriter audit, ICurrentUser user, IMediator mediator)
    : IRequestHandler<AdminSetTeamMember, IReadOnlyList<TeamMemberDto>>
{
    public async Task<IReadOnlyList<TeamMemberDto>> Handle(AdminSetTeamMember request, CancellationToken ct)
    {
        var member = await db.TeamMembers.AnyAsync(m => m.TeamId == request.TeamId && m.UserId == request.UserId, ct);
        return await AdminTeamActions.RunAsync(access, audit, user, member ? "team.member.role" : "team.member.add", request.TeamId,
            new { user = request.UserId, role = request.Role.ToString() },
            () => member ? mediator.Send(new ChangeTeamMemberRole(request.TeamId, request.UserId, request.Role), ct)
                : mediator.Send(new AddTeamMembers(request.TeamId, [request.UserId], request.Role), ct), ct);
    }
}

public sealed class AdminRemoveTeamMemberHandler(TeamAccess access, AuditWriter audit, ICurrentUser user, IMediator mediator) : IRequestHandler<AdminRemoveTeamMember>
{
    public Task Handle(AdminRemoveTeamMember request, CancellationToken ct) =>
        AdminTeamActions.RunAsync(access, audit, user, "team.member.remove", request.TeamId, new { user = request.UserId },
            async () => { await mediator.Send(new RemoveTeamMember(request.TeamId, request.UserId), ct); return true; }, ct);
}

/// <summary>A channel of a team as admins see it (T-230): private and shared ones too, and those deleted in the last 30 days.</summary>
public sealed record AdminChannelDto(Guid Id, string Name, string? Description, ChannelType Type, bool IsGeneral, int Members, int Owners,
    DateTimeOffset? DeletedAt);

public sealed record AdminGetTeamChannels(Guid TeamId) : IRequest<IReadOnlyList<AdminChannelDto>>;

public sealed record AdminUpdateChannel(Guid TeamId, Guid ChannelId, string Name, string? Description) : IRequest<AdminChannelDto>;

public sealed record AdminDeleteChannel(Guid TeamId, Guid ChannelId) : IRequest;

public sealed record AdminRestoreChannel(Guid TeamId, Guid ChannelId) : IRequest<AdminChannelDto>;

public sealed class AdminUpdateChannelValidator : AbstractValidator<AdminUpdateChannel>
{
    public AdminUpdateChannelValidator()
    {
        RuleFor(r => r.Name).Must(ChannelNames.IsValid).WithErrorCode("channel_name_invalid");
        TeamValidation.Description(this, r => r.Description);
    }
}

/// <summary>
/// Admins manage a team's channels from outside it, as Teams admin center's channel list does (T-230, docs/00 D76): every
/// channel with its people counts, renaming, deleting (not General) and restoring within 30 days; each change is audited.
/// Admins never read a private channel's messages from here.
/// </summary>
internal sealed class AdminChannels(BlueChatDbContext db, ICurrentUser user, TeamAccess access, AuditWriter audit, TimeProvider clock)
{
    public async Task RequireTeamAsync(Guid teamId, CancellationToken ct)
    {
        if (!await db.Teams.AnyAsync(t => t.Id == teamId, ct))
        {
            throw AppException.NotFound("team_not_found");
        }
    }

    public async Task<IReadOnlyList<AdminChannelDto>> ListAsync(Guid teamId, Guid? only, CancellationToken ct)
    {
        await RequireTeamAsync(teamId, ct);
        var holdFrom = clock.GetUtcNow() - TeamLimits.ChannelRestoreWindow;
        var teamMembers = await db.TeamMembers.CountAsync(m => m.TeamId == teamId, ct);
        var teamOwners = await db.TeamMembers.CountAsync(m => m.TeamId == teamId && m.Role == TeamMemberRole.Owner, ct);
        var rows = await ChannelRules.AllEver(db, user, teamId).AsNoTracking()
            .Where(c => (c.DeletedAt == null || c.DeletedAt > holdFrom) && (only == null || c.Id == only))
            .OrderByDescending(c => c.IsGeneral).ThenBy(c => c.Name)
            .Select(c => new
            {
                c.Id, c.Name, c.Description, c.Type, c.IsGeneral, c.DeletedAt,
                // The query reads deleted channels, which lifts the filters from these counts too: those who left are not counted (BUG-131).
                Members = db.ChannelMembers.Count(m => m.ChannelId == c.Id && m.TenantId == c.TenantId && m.DeletedAt == null),
                Owners = db.ChannelMembers.Count(m => m.ChannelId == c.Id && m.TenantId == c.TenantId && m.DeletedAt == null && m.Role == ChannelMemberRole.Owner),
            }).ToListAsync(ct);
        return rows.Select(c => c.Type == ChannelType.Standard
                ? new AdminChannelDto(c.Id, c.Name, c.Description, c.Type, c.IsGeneral, teamMembers, teamOwners, c.DeletedAt)
                : new AdminChannelDto(c.Id, c.Name, c.Description, c.Type, c.IsGeneral, c.Members, c.Owners, c.DeletedAt)).ToList();
    }

    public async Task<Channel> FindAsync(Guid teamId, Guid channelId, bool deleted, CancellationToken ct)
    {
        await RequireTeamAsync(teamId, ct);
        var holdFrom = clock.GetUtcNow() - TeamLimits.ChannelRestoreWindow;
        return await ChannelRules.AllEver(db, user, teamId).FirstOrDefaultAsync(c => c.Id == channelId
                   && (deleted ? c.DeletedAt != null && c.DeletedAt > holdFrom : c.DeletedAt == null), ct)
               ?? throw AppException.NotFound("channel_not_found");
    }

    public async Task<AdminChannelDto> FinishAsync(Channel channel, string action, object? details, CancellationToken ct)
    {
        await audit.WriteAsync(new AuditEntry(action, AuditResult.Success, user.TenantId, user.UserId, Entity: "channel", EntityId: channel.Id.ToString(),
            NewValueJson: JsonSerializer.Serialize(new { team = channel.TeamId, details })), ct);
        await access.PublishAsync(channel.TeamId, null, ct);
        return (await ListAsync(channel.TeamId, channel.Id, ct))[0];
    }
}

public sealed class AdminGetTeamChannelsHandler(BlueChatDbContext db, ICurrentUser user, TeamAccess access, AuditWriter audit, TimeProvider clock)
    : IRequestHandler<AdminGetTeamChannels, IReadOnlyList<AdminChannelDto>>
{
    public Task<IReadOnlyList<AdminChannelDto>> Handle(AdminGetTeamChannels request, CancellationToken ct) =>
        new AdminChannels(db, user, access, audit, clock).ListAsync(request.TeamId, null, ct);
}

public sealed class AdminUpdateChannelHandler(BlueChatDbContext db, ICurrentUser user, TeamAccess access, AuditWriter audit, TimeProvider clock)
    : IRequestHandler<AdminUpdateChannel, AdminChannelDto>
{
    public async Task<AdminChannelDto> Handle(AdminUpdateChannel request, CancellationToken ct)
    {
        var channels = new AdminChannels(db, user, access, audit, clock);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(request.TeamId, ct);
        var channel = await channels.FindAsync(request.TeamId, request.ChannelId, deleted: false, ct);
        var name = request.Name.Trim();
        if (channel.IsGeneral && name != channel.Name)
        {
            throw AppException.BadRequest("channel_general_fixed");
        }

        await ChannelRules.RequireFreeNameAsync(db, user, request.TeamId, name, channel.Id, clock.GetUtcNow(), ct);
        var old = channel.Name;
        channel.Name = name;
        channel.Description = CreateTeamHandler.Clean(request.Description);
        await ChannelRules.SaveAsync(db, ct);
        await transaction.CommitAsync(ct);
        return await channels.FinishAsync(channel, "channel.update", new { from = old, to = name }, ct);
    }
}

public sealed class AdminDeleteChannelHandler(BlueChatDbContext db, ICurrentUser user, TeamAccess access, AuditWriter audit, TimeProvider clock)
    : IRequestHandler<AdminDeleteChannel>
{
    public async Task Handle(AdminDeleteChannel request, CancellationToken ct)
    {
        var channels = new AdminChannels(db, user, access, audit, clock);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(request.TeamId, ct);
        var channel = await channels.FindAsync(request.TeamId, request.ChannelId, deleted: false, ct);
        if (channel.IsGeneral)
        {
            throw AppException.BadRequest("channel_general_fixed");
        }

        channel.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await channels.FinishAsync(channel, "channel.delete", null, ct);
    }
}

public sealed class AdminRestoreChannelHandler(BlueChatDbContext db, ICurrentUser user, TeamAccess access, AuditWriter audit, TimeProvider clock)
    : IRequestHandler<AdminRestoreChannel, AdminChannelDto>
{
    public async Task<AdminChannelDto> Handle(AdminRestoreChannel request, CancellationToken ct)
    {
        var channels = new AdminChannels(db, user, access, audit, clock);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await access.LockAsync(request.TeamId, ct);
        var channel = await channels.FindAsync(request.TeamId, request.ChannelId, deleted: true, ct);
        await ChannelRules.RequireFreeNameAsync(db, user, request.TeamId, channel.Name, channel.Id, clock.GetUtcNow(), ct);
        channel.DeletedAt = null;
        await ChannelRules.SaveAsync(db, ct);
        await transaction.CommitAsync(ct);
        return await channels.FinishAsync(channel, "channel.restore", null, ct);
    }
}

/// <summary>The people of a private or shared channel, for admins outside it (T-230).</summary>
public sealed record AdminGetChannelMembers(Guid TeamId, Guid ChannelId) : IRequest<IReadOnlyList<PrivateChannelMemberDto>>;

/// <summary>Adds someone to a private or shared channel with a role, or changes their role: an owner's rules apply.</summary>
public sealed record AdminSetChannelMember(Guid TeamId, Guid ChannelId, Guid UserId, ChannelMemberRole Role) : IRequest<IReadOnlyList<PrivateChannelMemberDto>>;

public sealed record AdminRemoveChannelMember(Guid TeamId, Guid ChannelId, Guid UserId) : IRequest;

public sealed class AdminSetChannelMemberValidator : AbstractValidator<AdminSetChannelMember>
{
    public AdminSetChannelMemberValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.UserId).NotEmpty();
        RuleFor(request => request.Role).IsInEnum().WithErrorCode("team_role_invalid");
    }
}

public sealed class AdminGetChannelMembersHandler(TeamAccess access, IMediator mediator) : IRequestHandler<AdminGetChannelMembers, IReadOnlyList<PrivateChannelMemberDto>>
{
    public Task<IReadOnlyList<PrivateChannelMemberDto>> Handle(AdminGetChannelMembers request, CancellationToken ct)
    {
        access.ActAsAdmin();
        return mediator.Send(new GetChannelMembers(request.TeamId, request.ChannelId), ct);
    }
}

public sealed class AdminSetChannelMemberHandler(BlueChatDbContext db, TeamAccess access, AuditWriter audit, ICurrentUser user, IMediator mediator)
    : IRequestHandler<AdminSetChannelMember, IReadOnlyList<PrivateChannelMemberDto>>
{
    public async Task<IReadOnlyList<PrivateChannelMemberDto>> Handle(AdminSetChannelMember request, CancellationToken ct)
    {
        var member = await db.ChannelMembers.AnyAsync(m => m.ChannelId == request.ChannelId && m.TeamId == request.TeamId && m.UserId == request.UserId, ct);
        return await AdminTeamActions.RunAsync(access, audit, user, member ? "channel.member.role" : "channel.member.add", request.TeamId,
            new { channel = request.ChannelId, user = request.UserId, role = request.Role.ToString() }, async () =>
            {
                if (!member)
                {
                    var added = await mediator.Send(new AddChannelMembers(request.TeamId, request.ChannelId, [request.UserId]), ct);
                    if (request.Role == ChannelMemberRole.Member)
                    {
                        return added;
                    }
                }

                return await mediator.Send(new SetChannelMemberRole(request.TeamId, request.ChannelId, request.UserId, request.Role), ct);
            }, ct);
    }
}

public sealed class AdminRemoveChannelMemberHandler(TeamAccess access, AuditWriter audit, ICurrentUser user, IMediator mediator) : IRequestHandler<AdminRemoveChannelMember>
{
    public Task Handle(AdminRemoveChannelMember request, CancellationToken ct) =>
        AdminTeamActions.RunAsync(access, audit, user, "channel.member.remove", request.TeamId, new { channel = request.ChannelId, user = request.UserId },
            async () => { await mediator.Send(new RemoveChannelMember(request.TeamId, request.ChannelId, request.UserId), ct); return true; }, ct);
}
