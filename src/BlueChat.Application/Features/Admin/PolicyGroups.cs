using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Admin;

/// <summary>A group of the organisation's directory (synced from BlueID, D86) and how many people are its direct members.</summary>
public sealed record DirectoryGroupDto(Guid Id, string DisplayName, string? Mail, int Members);

/// <summary>A policy assigned to a group, with its rank among the group assignments of its type (1 = highest).</summary>
public sealed record PolicyGroupAssignmentDto(Guid Id, PolicyType Type, Guid PolicyId, string PolicyName, Guid GroupId, string GroupName, int Rank, int Members);

/// <summary>Groups whose name or address contains the text (the picker of a group assignment).</summary>
public sealed record SearchDirectoryGroups(string Query, int Limit = 20) : IRequest<IReadOnlyList<DirectoryGroupDto>>;

public sealed record GetPolicyGroupAssignments(PolicyType? Type) : IRequest<IReadOnlyList<PolicyGroupAssignmentDto>>;

/// <summary>Assigns a policy to a group at a rank (none: the lowest). A group has one assignment per type: change it by removing it first.</summary>
public sealed record AssignPolicyToGroup(Guid PolicyId, Guid GroupId, int? Rank) : IRequest<PolicyGroupAssignmentDto>;

public sealed record RemovePolicyGroupAssignment(Guid Id) : IRequest;

public sealed class SearchDirectoryGroupsValidator : AbstractValidator<SearchDirectoryGroups>
{
    public SearchDirectoryGroupsValidator()
    {
        RuleFor(r => r.Query).NotNull().Must(q => q.Trim().Length <= 100 && !q.Contains('\0')).WithErrorCode("search_invalid");
        RuleFor(r => r.Limit).InclusiveBetween(1, 50);
    }
}

public sealed class AssignPolicyToGroupValidator : AbstractValidator<AssignPolicyToGroup>
{
    public AssignPolicyToGroupValidator() => RuleFor(r => r.Rank).GreaterThanOrEqualTo(1).When(r => r.Rank is not null).WithErrorCode("policy_rank_invalid");
}

public static class PolicyGroups
{
    /// <summary>Microsoft lists the app permission policy among those that cannot be assigned to groups ("Assign policies to users
    /// and groups", updated 2026-10-09); BlueChat follows.</summary>
    public static readonly PolicyType[] Unsupported = [PolicyType.AppPermission];

    internal static IQueryable<PolicyGroupAssignmentDto> Rows(BlueChatDbContext db, System.Linq.Expressions.Expression<Func<PolicyGroupAssignment, bool>> filter) =>
        from a in db.PolicyGroupAssignments.Where(filter)
        join p in db.Policies on a.PolicyId equals p.Id
        join g in db.DirectoryGroups on a.GroupId equals g.Id
        orderby a.Type, a.Rank
        select new PolicyGroupAssignmentDto(a.Id, a.Type, p.Id, p.Name, g.Id, g.DisplayName, a.Rank,
            db.DirectoryGroupMembers.Count(m => m.GroupId == g.Id));
}

public sealed class SearchDirectoryGroupsHandler(BlueChatDbContext db) : IRequestHandler<SearchDirectoryGroups, IReadOnlyList<DirectoryGroupDto>>
{
    public async Task<IReadOnlyList<DirectoryGroupDto>> Handle(SearchDirectoryGroups request, CancellationToken ct)
    {
        var pattern = LikePattern.Contains(request.Query.Trim());
        return await db.DirectoryGroups.AsNoTracking()
            .Where(g => EF.Functions.Like(BlueChatDbContext.Fold(g.DisplayName), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)
                || (g.Mail != null && EF.Functions.Like(BlueChatDbContext.Fold(g.Mail), BlueChatDbContext.Fold(pattern), LikePattern.EscapeCharacter)))
            .OrderBy(g => g.DisplayName).ThenBy(g => g.Id).Take(request.Limit)
            .Select(g => new DirectoryGroupDto(g.Id, g.DisplayName, g.Mail, db.DirectoryGroupMembers.Count(m => m.GroupId == g.Id)))
            .ToListAsync(ct);
    }
}

public sealed class GetPolicyGroupAssignmentsHandler(BlueChatDbContext db) : IRequestHandler<GetPolicyGroupAssignments, IReadOnlyList<PolicyGroupAssignmentDto>>
{
    public async Task<IReadOnlyList<PolicyGroupAssignmentDto>> Handle(GetPolicyGroupAssignments request, CancellationToken ct) =>
        await PolicyGroups.Rows(db, a => request.Type == null || a.Type == request.Type).ToListAsync(ct);
}

public sealed class AssignPolicyToGroupHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit)
    : IRequestHandler<AssignPolicyToGroup, PolicyGroupAssignmentDto>
{
    public async Task<PolicyGroupAssignmentDto> Handle(AssignPolicyToGroup request, CancellationToken ct)
    {
        var policy = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.PolicyId, ct) ?? throw AppException.NotFound("policy_not_found");
        if (PolicyGroups.Unsupported.Contains(policy.Type))
        {
            throw AppException.BadRequest("policy_group_type_unsupported");
        }

        var group = await db.DirectoryGroups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == request.GroupId, ct)
            ?? throw AppException.NotFound("directory_group_not_found");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "policy-groups", ct);
        if (await db.PolicyGroupAssignments.AnyAsync(a => a.GroupId == group.Id && a.Type == policy.Type, ct))
        {
            throw AppException.Conflict("policy_group_assigned");
        }

        var rank = await PolicyGroupRanks.InsertAsync(db, currentUser.TenantId, policy.Type, request.Rank, ct);
        var assignment = new PolicyGroupAssignment { PolicyId = policy.Id, GroupId = group.Id, Type = policy.Type, Rank = rank };
        db.PolicyGroupAssignments.Add(assignment);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("policy.group.assign", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "policy",
            EntityId: policy.Id.ToString(), NewValueJson: JsonSerializer.Serialize(new { group = group.Id, groupName = group.DisplayName, rank })), ct);
        await transaction.CommitAsync(ct);
        return await PolicyGroups.Rows(db, a => a.Id == assignment.Id).FirstAsync(ct);
    }
}

public sealed class RemovePolicyGroupAssignmentHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock)
    : IRequestHandler<RemovePolicyGroupAssignment>
{
    public async Task Handle(RemovePolicyGroupAssignment request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "policy-groups", ct);
        var assignment = await db.PolicyGroupAssignments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == request.Id, ct)
            ?? throw AppException.NotFound("policy_group_assignment_not_found");
        await PolicyGroupRanks.RemoveAsync(db, assignment, clock.GetUtcNow(), ct);
        await audit.WriteAsync(new AuditEntry("policy.group.unassign", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "policy",
            EntityId: assignment.PolicyId.ToString(), NewValueJson: JsonSerializer.Serialize(new { group = assignment.GroupId, rank = assignment.Rank })), ct);
        await transaction.CommitAsync(ct);
    }
}
