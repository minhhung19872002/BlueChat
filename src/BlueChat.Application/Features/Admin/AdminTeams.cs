using System.Text.Json;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Admin;

/// <summary>A team as admins see it (T-230): its size, owners (none: an ownerless team), state.</summary>
public sealed record AdminTeamDto(Guid Id, string Name, TeamVisibility Visibility, int Members, int Owners, int Channels, bool Archived,
    DateTimeOffset CreatedAt, DateTimeOffset? DeletedAt);

/// <summary>Every team of the organisation, by name; <c>Ownerless</c> only those without an owner; <c>Deleted</c> those deleted
/// in the last <see cref="AdminTeamRules.RestoreWithin"/> (they can be restored).</summary>
public sealed record GetAdminTeams(string? Query, bool Ownerless, bool Deleted) : IRequest<IReadOnlyList<AdminTeamDto>>;

public sealed record AdminGetTeamMembers(Guid TeamId) : IRequest<IReadOnlyList<TeamMemberDto>>;

public sealed record AdminSetTeamArchived(Guid TeamId, bool Archived) : IRequest;

public sealed record AdminDeleteTeam(Guid TeamId) : IRequest;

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

        var rows = await teams.AsNoTracking().Select(t => new
        {
            t.Id, t.Name, t.Visibility, t.ArchivedAt, t.CreatedAt, t.DeletedAt,
            Members = db.TeamMembers.Count(m => m.TeamId == t.Id),
            Owners = db.TeamMembers.Count(m => m.TeamId == t.Id && m.Role == TeamMemberRole.Owner),
            Channels = db.Channels.Count(c => c.TeamId == t.Id),
        }).OrderBy(t => t.Name).Take(500).ToListAsync(ct);
        return rows.Where(t => !request.Ownerless || t.Owners == 0)
            .Select(t => new AdminTeamDto(t.Id, t.Name, t.Visibility, t.Members, t.Owners, t.Channels, t.ArchivedAt is not null, t.CreatedAt, t.DeletedAt)).ToList();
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
        team.DeletedAt = null;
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
