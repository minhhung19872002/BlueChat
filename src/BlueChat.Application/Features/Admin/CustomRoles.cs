using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace BlueChat.Application.Features.Admin;

// Custom admin roles (T-527; Microsoft Tech Community "What's new in Microsoft Teams | October - December 2026", read 2026-12-14:
// "IT admins can create custom roles with granular permissions for managing Teams policies", so administrators get only the access
// they need). An administrator who manages roles makes a role from chosen permissions and gives it to people of the organisation.
// A role carries only permissions its maker holds (an administrator cannot hand out compliance editing they lack, BUG-079) and never
// managing roles or the platform. Changes are audited; a person's permissions follow within a minute (the identity cache).

public sealed record CustomRoleMemberDto(Guid UserId, string DisplayName, string? Email);

public sealed record CustomRoleDto(Guid Id, string Name, string? Description, IReadOnlyList<string> Permissions, IReadOnlyList<CustomRoleMemberDto> Members);

public sealed record CustomRolesDto(IReadOnlyList<CustomRoleDto> Roles, IReadOnlyList<string> Grantable);

public sealed record GetCustomRoles : IRequest<CustomRolesDto>;

public sealed record SaveCustomRole(Guid? Id, string Name, string? Description, IReadOnlyList<string> Permissions) : IRequest<CustomRoleDto>;

public sealed record DeleteCustomRole(Guid Id) : IRequest;

public sealed record AssignCustomRole(Guid Id, IReadOnlyList<Guid> UserIds) : IRequest<CustomRoleDto>;

public sealed record UnassignCustomRole(Guid Id, Guid UserId) : IRequest<CustomRoleDto>;

public sealed class SaveCustomRoleValidator : AbstractValidator<SaveCustomRole>
{
    public SaveCustomRoleValidator()
    {
        RuleFor(request => request.Name).NotEmpty().Must(name => name.Trim().Length is > 0 and <= CustomAdminRole.MaxName);
        RuleFor(request => request.Description).MaximumLength(CustomAdminRole.MaxDescription);
        RuleFor(request => request.Permissions).NotEmpty().Must(list => list.Count <= Permissions.Grantable.Count);
    }
}

public sealed class AssignCustomRoleValidator : AbstractValidator<AssignCustomRole>
{
    public AssignCustomRoleValidator() =>
        RuleFor(request => request.UserIds).NotNull().Must(ids => ids.Count is > 0 and <= 1000).WithErrorCode("custom_role_users_invalid");
}

internal static class CustomRoleViews
{
    public static IReadOnlyList<string> GrantableBy(ICurrentUser user) => Permissions.Grantable.Where(user.Permissions.Contains).ToList();

    public static async Task<CustomRoleDto> DtoAsync(BlueChatDbContext db, CustomAdminRole role, CancellationToken ct) =>
        (await DtosAsync(db, [role], ct)).Single();

    public static async Task<IReadOnlyList<CustomRoleDto>> DtosAsync(BlueChatDbContext db, IReadOnlyList<CustomAdminRole> roles, CancellationToken ct)
    {
        var ids = roles.Select(role => role.Id).ToList();
        var members = await db.CustomRoleAssignments.AsNoTracking().Where(a => ids.Contains(a.RoleId))
            .Join(db.Users, a => a.UserId, u => u.Id, (a, u) => new { a.RoleId, u.Id, u.DisplayName, u.Email }).ToListAsync(ct);
        return roles.Select(role => new CustomRoleDto(role.Id, role.Name, role.Description,
            Permissions.Grantable.Where(role.Permissions.Contains).ToList(),
            members.Where(m => m.RoleId == role.Id).OrderBy(m => m.DisplayName).Select(m => new CustomRoleMemberDto(m.Id, m.DisplayName, m.Email)).ToList())).ToList();
    }

    public static async Task AuditAsync(AuditWriter audit, ICurrentUser user, string action, Guid roleId, object detail, CancellationToken ct) =>
        await audit.WriteAsync(new AuditEntry(action, AuditResult.Success, user.TenantId, user.UserId, Entity: "custom_role", EntityId: roleId.ToString(),
            NewValueJson: JsonSerializer.Serialize(detail)), ct);
}

public sealed class GetCustomRolesHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetCustomRoles, CustomRolesDto>
{
    public async Task<CustomRolesDto> Handle(GetCustomRoles request, CancellationToken ct)
    {
        var roles = await db.CustomAdminRoles.AsNoTracking().OrderBy(role => role.Name).ToListAsync(ct);
        return new CustomRolesDto(await CustomRoleViews.DtosAsync(db, roles, ct), CustomRoleViews.GrantableBy(currentUser));
    }
}

public sealed class SaveCustomRoleHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, IMemoryCache cache) : IRequestHandler<SaveCustomRole, CustomRoleDto>
{
    public async Task<CustomRoleDto> Handle(SaveCustomRole request, CancellationToken ct)
    {
        var permissions = request.Permissions.Distinct(StringComparer.Ordinal).ToList();
        var grantable = CustomRoleViews.GrantableBy(currentUser);
        if (permissions.Any(permission => !grantable.Contains(permission)))
        {
            throw AppException.Forbidden("custom_role_permission_not_allowed");
        }

        var name = request.Name.Trim();
        var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var role = request.Id is { } id
            ? await db.CustomAdminRoles.FirstOrDefaultAsync(item => item.Id == id, ct) ?? throw AppException.NotFound("custom_role_not_found")
            : null;
        if (await db.CustomAdminRoles.AnyAsync(item => item.Name == name && item.Id != request.Id, ct))
        {
            throw AppException.Conflict("custom_role_name_taken");
        }

        if (role is null)
        {
            role = new CustomAdminRole { Name = name };
            db.CustomAdminRoles.Add(role);
        }

        var before = new { role.Name, role.Description, Permissions = role.Permissions.ToList() };
        role.Name = name;
        role.Description = description;
        role.Permissions = permissions;
        await db.SaveChangesAsync(ct);
        await CustomRoleViews.AuditAsync(audit, currentUser, request.Id is null ? "custom_role.create" : "custom_role.update", role.Id,
            new { before = request.Id is null ? null : before, after = new { name, description, permissions } }, ct);
        await transaction.CommitAsync(ct);
        IdentityCacheGeneration.Bump(cache);
        return await CustomRoleViews.DtoAsync(db, role, ct);
    }
}

public sealed class DeleteCustomRoleHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock, IMemoryCache cache) : IRequestHandler<DeleteCustomRole>
{
    public async Task Handle(DeleteCustomRole request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var role = await db.CustomAdminRoles.FirstOrDefaultAsync(item => item.Id == request.Id, ct) ?? throw AppException.NotFound("custom_role_not_found");
        var now = clock.GetUtcNow();
        role.DeletedAt = now;
        await db.CustomRoleAssignments.Where(a => a.RoleId == role.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.DeletedAt, now), ct);
        await db.SaveChangesAsync(ct);
        await CustomRoleViews.AuditAsync(audit, currentUser, "custom_role.delete", role.Id, new { role.Name }, ct);
        await transaction.CommitAsync(ct);
        IdentityCacheGeneration.Bump(cache);
    }
}

public sealed class AssignCustomRoleHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, IMemoryCache cache) : IRequestHandler<AssignCustomRole, CustomRoleDto>
{
    public async Task<CustomRoleDto> Handle(AssignCustomRole request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var role = await db.CustomAdminRoles.FirstOrDefaultAsync(item => item.Id == request.Id, ct) ?? throw AppException.NotFound("custom_role_not_found");
        // Handing out a role is handing out what it carries: only what the one assigning holds (BUG-079).
        var grantable = CustomRoleViews.GrantableBy(currentUser);
        if (role.Permissions.Any(permission => Permissions.Grantable.Contains(permission) && !grantable.Contains(permission)))
        {
            throw AppException.Forbidden("custom_role_permission_not_allowed");
        }

        var ids = request.UserIds.Distinct().ToList();
        var known = await db.Users.Where(u => ids.Contains(u.Id) && u.ExternalTenantId == null && !u.IsGuest && u.BotId == null && u.ApplicationClientId == null
            && u.Status == UserStatus.Active).Select(u => u.Id).ToListAsync(ct);
        if (known.Count != ids.Count)
        {
            throw AppException.BadRequest("custom_role_users_invalid");
        }

        var holding = await db.CustomRoleAssignments.Where(a => a.RoleId == role.Id && ids.Contains(a.UserId)).Select(a => a.UserId).ToListAsync(ct);
        db.CustomRoleAssignments.AddRange(ids.Except(holding).Select(userId => new CustomRoleAssignment { RoleId = role.Id, UserId = userId }));
        await db.SaveChangesAsync(ct);
        await CustomRoleViews.AuditAsync(audit, currentUser, "custom_role.assign", role.Id, new { users = ids }, ct);
        await transaction.CommitAsync(ct);
        IdentityCacheGeneration.Bump(cache);
        return await CustomRoleViews.DtoAsync(db, role, ct);
    }
}

public sealed class UnassignCustomRoleHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock, IMemoryCache cache) : IRequestHandler<UnassignCustomRole, CustomRoleDto>
{
    public async Task<CustomRoleDto> Handle(UnassignCustomRole request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var role = await db.CustomAdminRoles.FirstOrDefaultAsync(item => item.Id == request.Id, ct) ?? throw AppException.NotFound("custom_role_not_found");
        var now = clock.GetUtcNow();
        await db.CustomRoleAssignments.Where(a => a.RoleId == role.Id && a.UserId == request.UserId).ExecuteUpdateAsync(s => s.SetProperty(a => a.DeletedAt, now), ct);
        await CustomRoleViews.AuditAsync(audit, currentUser, "custom_role.unassign", role.Id, new { user = request.UserId }, ct);
        await transaction.CommitAsync(ct);
        IdentityCacheGeneration.Bump(cache);
        return await CustomRoleViews.DtoAsync(db, role, ct);
    }
}
