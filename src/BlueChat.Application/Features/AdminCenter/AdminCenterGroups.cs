using BlueChat.Application.Features.Teams;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.AdminCenter;

/// <summary>BlueChat's part of a collaboration group. <c>State</c>: PENDING (its team is not made yet), PROVISIONED, or CLOSED (the group was
/// deleted, its team is kept out of sight).</summary>
public sealed record AdminCenterGroupDto(string Id, bool Collaboration, string State, string? Url);

/// <summary>The part of one BlueID group (contract 5.4, docs/00 D156); a group BlueChat has no part of is not found.</summary>
public sealed record GetAdminCenterGroup(string GroupId) : IRequest<AdminCenterGroupDto>;

public sealed class GetAdminCenterGroupHandler(BlueChatDbContext db, BcSettings settings) : IRequestHandler<GetAdminCenterGroup, AdminCenterGroupDto>
{
    public async Task<AdminCenterGroupDto> Handle(GetAdminCenterGroup request, CancellationToken ct)
    {
        // A closed team is a deleted one, outside the usual filter: narrow to this organisation by hand.
        var team = await db.Teams.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.TenantId == db.CurrentTenantId && t.BlueIdGroupId == request.GroupId).Select(t => new { t.Id, t.DeletedAt }).FirstOrDefaultAsync(ct);
        if (team is { DeletedAt: null })
        {
            return new AdminCenterGroupDto(request.GroupId, true, "PROVISIONED", $"{settings.WebUrl}/teams?team={team.Id}");
        }

        // A group that came back opens its team again with the next pass.
        if (await db.DirectoryGroups.AnyAsync(g => g.BlueIdGroupId == request.GroupId && g.Type == GroupTeams.GroupType, ct))
        {
            return new AdminCenterGroupDto(request.GroupId, true, "PENDING", null);
        }

        return team is null ? throw AppException.NotFound("group_not_found") : new AdminCenterGroupDto(request.GroupId, true, "CLOSED", null);
    }
}
