using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Compliance;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Admin;

public sealed record RetentionPolicyDto(Guid Id, string Name, RetentionLocations Locations, RetentionAction Action, int Days, bool Enabled,
    IReadOnlyList<Guid>? UserIds = null, IReadOnlyList<Guid>? TeamIds = null, IReadOnlyList<HeldDto>? People = null, IReadOnlyList<HeldDto>? Teams = null);

/// <summary>A person or team under a hold (T-963) or a retention policy (T-965), by name.</summary>
public sealed record HeldDto(Guid Id, string Name);

/// <summary><c>KeptUntil</c>: what a released hold covered stays kept until then (T-964).</summary>
public sealed record LegalHoldDto(Guid Id, string Name, IReadOnlyList<Guid> UserIds, IReadOnlyList<Guid> TeamIds, DateTimeOffset CreatedAt, DateTimeOffset? ReleasedAt, DateTimeOffset? KeptUntil = null,
    IReadOnlyList<HeldDto>? People = null, IReadOnlyList<HeldDto>? Teams = null);

/// <summary>What the policies would remove now, per location (nothing is removed by asking).</summary>
public sealed record RetentionPreviewDto(int? ChatsAfterDays, int ChatMessages, int? ChannelsAfterDays, int ChannelMessages,
    int? ChatFilesAfterDays = null, int ChatFiles = 0, int? ChannelFilesAfterDays = null, int ChannelFiles = 0);

public sealed record GetRetentionPolicies : IRequest<IReadOnlyList<RetentionPolicyDto>>;

public sealed record SaveRetentionPolicy(Guid? Id, string Name, RetentionLocations Locations, RetentionAction Action, int Days, bool Enabled,
    IReadOnlyList<Guid>? UserIds = null, IReadOnlyList<Guid>? TeamIds = null)
    : IRequest<RetentionPolicyDto>;

public sealed record DeleteRetentionPolicy(Guid Id) : IRequest;

public sealed record PreviewRetention : IRequest<RetentionPreviewDto>;

public sealed record GetLegalHolds : IRequest<IReadOnlyList<LegalHoldDto>>;

/// <summary>Teams of the organisation by name, private ones too, for placing them on hold (T-251): names only, no content.</summary>
public sealed record FindTeamsForCompliance(string Query) : IRequest<IReadOnlyList<ComplianceTeamDto>>;

public sealed record ComplianceTeamDto(Guid Id, string Name, bool Archived);

public sealed record SaveLegalHold(Guid? Id, string Name, IReadOnlyList<Guid> UserIds, IReadOnlyList<Guid> TeamIds) : IRequest<LegalHoldDto>;

/// <summary>Ends a hold; its people and teams fall back under the retention policies after <see cref="RetentionRules.DelayHold"/> (T-964).</summary>
public sealed record ReleaseLegalHold(Guid Id) : IRequest<LegalHoldDto>;

public sealed class SaveRetentionPolicyValidator : AbstractValidator<SaveRetentionPolicy>
{
    public SaveRetentionPolicyValidator()
    {
        RuleFor(r => r.Name).Must(n => n is not null && n.Trim().Length is > 0 and <= 200).WithErrorCode("policy_name_invalid");
        RuleFor(r => r.Locations).Must(l => l != RetentionLocations.None
                && (l & ~(RetentionLocations.Chats | RetentionLocations.ChannelMessages | RetentionLocations.ChatFiles | RetentionLocations.ChannelFiles)) == 0)
            .WithErrorCode("retention_invalid");
        RuleFor(r => r.Action).IsInEnum();
        RuleFor(r => r.Days).InclusiveBetween(1, 36_500).WithErrorCode("retention_invalid");
        RuleFor(r => r).Must(r => (r.UserIds?.Count ?? 0) <= 1000 && (r.TeamIds?.Count ?? 0) <= 1000).WithErrorCode("retention_invalid");
    }
}

public sealed class SaveLegalHoldValidator : AbstractValidator<SaveLegalHold>
{
    public SaveLegalHoldValidator()
    {
        RuleFor(r => r.Name).Must(n => n is not null && n.Trim().Length is > 0 and <= 200).WithErrorCode("policy_name_invalid");
        RuleFor(r => r).Must(r => r.UserIds is not null && r.TeamIds is not null && r.UserIds.Count + r.TeamIds.Count is > 0 and <= 1000)
            .WithErrorCode("legal_hold_invalid");
    }
}

/// <summary>The names of people and teams by id.</summary>
internal sealed record ScopeNames(IReadOnlyDictionary<Guid, string> Users, IReadOnlyDictionary<Guid, string> TeamsById)
{
    public IReadOnlyList<HeldDto> People(IEnumerable<Guid>? ids) => [.. (ids ?? []).Select(id => new HeldDto(id, Users.GetValueOrDefault(id, id.ToString())))];

    public IReadOnlyList<HeldDto> Teams(IEnumerable<Guid>? ids) => [.. (ids ?? []).Select(id => new HeldDto(id, TeamsById.GetValueOrDefault(id, id.ToString())))];
}

internal static class ComplianceViews
{
    /// <summary>People who left and teams that were deleted are still covered, so they are named too.</summary>
    public static async Task<ScopeNames> NamesAsync(BlueChatDbContext db, Guid tenantId, IEnumerable<Guid> users, IEnumerable<Guid> teams, CancellationToken ct)
    {
        var (userIds, teamIds) = (users.Distinct().ToList(), teams.Distinct().ToList());
        return new ScopeNames(
            await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.TenantId == tenantId && userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct),
            await db.Teams.IgnoreQueryFilters().AsNoTracking().Where(t => t.TenantId == tenantId && teamIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, t => t.Name, ct));
    }

    public static RetentionPolicyDto Dto(RetentionPolicy p) => new(p.Id, p.Name, p.Locations, p.Action, p.Days, p.Enabled,
        RetentionRules.Users(p), RetentionRules.Teams(p));

    public static LegalHoldDto Dto(LegalHold h) => new(h.Id, h.Name, JsonSerializer.Deserialize<List<Guid>>(h.UserIds) ?? [],
        JsonSerializer.Deserialize<List<Guid>>(h.TeamIds) ?? [], h.CreatedAt, h.ReleasedAt, h.ReleasedAt + RetentionRules.DelayHold);

    public static AuditEntry Audit(ICurrentUser user, string action, string entity, Guid id, object value) =>
        new(action, AuditResult.Success, user.TenantId, user.UserId, Entity: entity, EntityId: id.ToString(), NewValueJson: JsonSerializer.Serialize(value));
}

public sealed class GetRetentionPoliciesHandler(BlueChatDbContext db, ICurrentUser user) : IRequestHandler<GetRetentionPolicies, IReadOnlyList<RetentionPolicyDto>>
{
    public async Task<IReadOnlyList<RetentionPolicyDto>> Handle(GetRetentionPolicies request, CancellationToken ct)
    {
        var policies = (await db.RetentionPolicies.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct)).Select(ComplianceViews.Dto).ToList();
        var names = await ComplianceViews.NamesAsync(db, user.TenantId, policies.SelectMany(p => p.UserIds ?? []), policies.SelectMany(p => p.TeamIds ?? []), ct);
        return policies.Select(p => p with { People = names.People(p.UserIds), Teams = names.Teams(p.TeamIds) }).ToList();
    }
}

public sealed class SaveRetentionPolicyHandler(BlueChatDbContext db, ICurrentUser user, AuditWriter audit) : IRequestHandler<SaveRetentionPolicy, RetentionPolicyDto>
{
    public async Task<RetentionPolicyDto> Handle(SaveRetentionPolicy request, CancellationToken ct)
    {
        RetentionPolicy policy;
        if (request.Id is { } id)
        {
            policy = await db.RetentionPolicies.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw AppException.NotFound("policy_not_found");
        }
        else
        {
            policy = new RetentionPolicy { Name = "" };
            db.RetentionPolicies.Add(policy);
        }

        var before = ComplianceViews.Dto(policy);
        policy.Name = request.Name.Trim();
        policy.Locations = request.Locations;
        policy.Action = request.Action;
        policy.Days = request.Days;
        policy.Enabled = request.Enabled;
        // Scope (T-250): people of this organisation for chats, its teams for channel messages; none of either is everyone.
        var users = (request.UserIds ?? []).Distinct().ToList();
        var teams = (request.TeamIds ?? []).Distinct().ToList();
        // Those already covered may have left or been deleted since: only new ones must exist.
        var newUsers = users.Except(before.UserIds ?? []).ToList();
        var newTeams = teams.Except(before.TeamIds ?? []).ToList();
        if (await db.Users.CountAsync(u => newUsers.Contains(u.Id), ct) != newUsers.Count || await db.Teams.CountAsync(t => newTeams.Contains(t.Id), ct) != newTeams.Count)
        {
            throw AppException.BadRequest("retention_invalid");
        }

        policy.UserIds = JsonSerializer.Serialize(users);
        policy.TeamIds = JsonSerializer.Serialize(teams);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        var dto = ComplianceViews.Dto(policy);
        await audit.WriteAsync(ComplianceViews.Audit(user, request.Id is null ? "retention.create" : "retention.update", "retention_policy", policy.Id, dto) with
        {
            OldValueJson = request.Id is null ? null : JsonSerializer.Serialize(before),
        }, ct);
        await transaction.CommitAsync(ct);
        return dto;
    }
}

public sealed class DeleteRetentionPolicyHandler(BlueChatDbContext db, ICurrentUser user, AuditWriter audit, TimeProvider clock) : IRequestHandler<DeleteRetentionPolicy>
{
    public async Task Handle(DeleteRetentionPolicy request, CancellationToken ct)
    {
        var policy = await db.RetentionPolicies.FirstOrDefaultAsync(p => p.Id == request.Id, ct) ?? throw AppException.NotFound("policy_not_found");
        policy.DeletedAt = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(ComplianceViews.Audit(user, "retention.delete", "retention_policy", policy.Id, ComplianceViews.Dto(policy)), ct);
        await transaction.CommitAsync(ct);
    }
}

public sealed class PreviewRetentionHandler(BlueChatDbContext db, ICurrentUser user, TimeProvider clock) : IRequestHandler<PreviewRetention, RetentionPreviewDto>
{
    /// <summary>What the next sweep would remove now, by location; the periods shown are the organisation-wide ones (T-250).</summary>
    public async Task<RetentionPreviewDto> Handle(PreviewRetention request, CancellationToken ct)
    {
        var policies = await db.RetentionPolicies.AsNoTracking().ToListAsync(ct);
        var (heldUsers, heldTeams) = RetentionRules.Held(await db.LegalHolds.AsNoTracking().ToListAsync(ct), clock.GetUtcNow());
        var now = clock.GetUtcNow();
        var counts = RetentionRules.All.ToDictionary(location => location, _ => 0);
        foreach (var job in await RetentionRules.PlanAsync(db, user.TenantId, policies, ct))
        {
            counts[job.Location] += RetentionRules.OfFiles(job.Location)
                ? await RetentionRules.FileCandidates(db, user.TenantId, job, heldUsers, heldTeams, now).CountAsync(ct)
                : await RetentionRules.Candidates(db, user.TenantId, job, heldUsers, heldTeams, now).CountAsync(ct);
        }

        var orgWide = policies.Where(RetentionRules.OrgWide).ToList();
        int? After(RetentionLocations location) => RetentionRules.RemoveAfterDays(orgWide, location);
        return new RetentionPreviewDto(After(RetentionLocations.Chats), counts[RetentionLocations.Chats],
            After(RetentionLocations.ChannelMessages), counts[RetentionLocations.ChannelMessages],
            After(RetentionLocations.ChatFiles), counts[RetentionLocations.ChatFiles], After(RetentionLocations.ChannelFiles), counts[RetentionLocations.ChannelFiles]);
    }
}

public sealed class GetLegalHoldsHandler(BlueChatDbContext db, ICurrentUser user) : IRequestHandler<GetLegalHolds, IReadOnlyList<LegalHoldDto>>
{
    public async Task<IReadOnlyList<LegalHoldDto>> Handle(GetLegalHolds request, CancellationToken ct)
    {
        var holds = (await db.LegalHolds.AsNoTracking().OrderByDescending(h => h.CreatedAt).ToListAsync(ct)).Select(ComplianceViews.Dto).ToList();
        var names = await ComplianceViews.NamesAsync(db, user.TenantId, holds.SelectMany(h => h.UserIds), holds.SelectMany(h => h.TeamIds), ct);
        return holds.Select(h => h with { People = names.People(h.UserIds), Teams = names.Teams(h.TeamIds) }).ToList();
    }
}

public sealed class SaveLegalHoldHandler(BlueChatDbContext db, ICurrentUser user, AuditWriter audit, TimeProvider clock) : IRequestHandler<SaveLegalHold, LegalHoldDto>
{
    public async Task<LegalHoldDto> Handle(SaveLegalHold request, CancellationToken ct)
    {
        var users = request.UserIds.Distinct().ToList();
        var teams = request.TeamIds.Distinct().ToList();
        var hold = request.Id is not { } id ? new LegalHold { Name = "" }
            : await db.LegalHolds.FirstOrDefaultAsync(h => h.Id == id && h.ReleasedAt == null, ct) ?? throw AppException.NotFound("legal_hold_not_found");
        var before = ComplianceViews.Dto(hold);
        // Those already held may have left or been deleted since: only new ones must exist.
        var newUsers = users.Except(before.UserIds).ToList();
        var newTeams = teams.Except(before.TeamIds).ToList();
        if (await db.Users.CountAsync(u => newUsers.Contains(u.Id), ct) != newUsers.Count || await db.Teams.CountAsync(t => newTeams.Contains(t.Id), ct) != newTeams.Count)
        {
            throw AppException.BadRequest("legal_hold_invalid");
        }

        if (request.Id is null)
        {
            db.LegalHolds.Add(hold);
        }

        // Whoever is taken off stays kept for a while, as if a hold of their own were released now (T-964).
        var offUsers = before.UserIds.Except(users).ToList();
        var offTeams = before.TeamIds.Except(teams).ToList();
        if (offUsers.Count + offTeams.Count > 0)
        {
            db.LegalHolds.Add(new LegalHold
            {
                Name = hold.Name, UserIds = JsonSerializer.Serialize(offUsers), TeamIds = JsonSerializer.Serialize(offTeams), ReleasedAt = clock.GetUtcNow(),
            });
        }

        hold.Name = request.Name.Trim();
        hold.UserIds = JsonSerializer.Serialize(users);
        hold.TeamIds = JsonSerializer.Serialize(teams);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        var dto = ComplianceViews.Dto(hold);
        await audit.WriteAsync(ComplianceViews.Audit(user, request.Id is null ? "legal_hold.create" : "legal_hold.update", "legal_hold", hold.Id, dto) with
        {
            OldValueJson = request.Id is null ? null : JsonSerializer.Serialize(before),
        }, ct);
        await transaction.CommitAsync(ct);
        return dto;
    }
}

public sealed class ReleaseLegalHoldHandler(BlueChatDbContext db, ICurrentUser user, AuditWriter audit, TimeProvider clock) : IRequestHandler<ReleaseLegalHold, LegalHoldDto>
{
    public async Task<LegalHoldDto> Handle(ReleaseLegalHold request, CancellationToken ct)
    {
        var hold = await db.LegalHolds.FirstOrDefaultAsync(h => h.Id == request.Id && h.ReleasedAt == null, ct) ?? throw AppException.NotFound("legal_hold_not_found");
        hold.ReleasedAt = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        var dto = ComplianceViews.Dto(hold);
        await audit.WriteAsync(ComplianceViews.Audit(user, "legal_hold.release", "legal_hold", hold.Id, dto), ct);
        await transaction.CommitAsync(ct);
        return dto;
    }
}

public sealed class FindTeamsForComplianceHandler(BlueChatDbContext db) : IRequestHandler<FindTeamsForCompliance, IReadOnlyList<ComplianceTeamDto>>
{
    public async Task<IReadOnlyList<ComplianceTeamDto>> Handle(FindTeamsForCompliance request, CancellationToken ct)
    {
        var query = request.Query.Trim().ToLower();
        if (query.Length is < 2 or > 100)
        {
            return [];
        }

        return await db.Teams.AsNoTracking().Where(t => t.Name.ToLower().Contains(query)).OrderBy(t => t.Name).Take(20)
            .Select(t => new ComplianceTeamDto(t.Id, t.Name, t.ArchivedAt != null)).ToListAsync(ct);
    }
}

