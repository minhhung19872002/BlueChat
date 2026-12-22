using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>
/// Who manages tags across the organisation (T-895). Microsoft Learn "Manage tags in Microsoft Teams" (updated 2026-10-07, read
/// 2026-12-22): "Team owners, members, and guests", "Team owners and members" (the Microsoft default), "Team owners" or "Not enabled";
/// "Team owners can change who can manage tags" lets each team decide otherwise, and off, the organisation's choice holds in every team.
/// </summary>
public sealed record TagManagementDto(TagManagers Managers, bool OwnersCanChange)
{
    public bool Enabled => Managers != TagManagers.Disabled;

    /// <summary>Teams cannot choose for themselves.</summary>
    public bool Locked => !OwnersCanChange || !Enabled;

    /// <summary>The team's settings with the tag rights that hold in it.</summary>
    public TeamSettings Apply(TeamSettings settings) => Locked
        ? settings with
        {
            MembersCanManageTags = Managers is TagManagers.OwnersAndMembers or TagManagers.OwnersMembersAndGuests,
            GuestsCanManageTags = Managers == TagManagers.OwnersMembersAndGuests,
        }
        : settings;

    /// <summary>A new team starts from the organisation's choice.</summary>
    public TeamSettings ForNewTeam() => new()
    {
        MembersCanManageTags = Managers is TagManagers.OwnersAndMembers or TagManagers.OwnersMembersAndGuests,
        GuestsCanManageTags = Managers == TagManagers.OwnersMembersAndGuests,
    };

    public static async Task<TagManagementDto> OfAsync(BlueChatDbContext db, Guid tenantId, CancellationToken ct) =>
        await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(tenant => tenant.Id == tenantId)
            .Select(tenant => new TagManagementDto(tenant.TagManagers, !tenant.TagManagersFixed)).SingleAsync(ct);
}

public sealed record GetTagManagement : IRequest<TagManagementDto>;

public sealed record SetTagManagement(TagManagers Managers, bool OwnersCanChange) : IRequest<TagManagementDto>;

public sealed class SetTagManagementValidator : AbstractValidator<SetTagManagement>
{
    public SetTagManagementValidator() => RuleFor(request => request.Managers).IsInEnum();
}

public sealed class GetTagManagementHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetTagManagement, TagManagementDto>
{
    public Task<TagManagementDto> Handle(GetTagManagement request, CancellationToken ct) => TagManagementDto.OfAsync(db, currentUser.TenantId, ct);
}

public sealed class SetTagManagementHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit) : IRequestHandler<SetTagManagement, TagManagementDto>
{
    public async Task<TagManagementDto> Handle(SetTagManagement request, CancellationToken ct)
    {
        var tenant = await db.Tenants.IgnoreQueryFilters().SingleAsync(item => item.Id == currentUser.TenantId, ct);
        var before = new TagManagementDto(tenant.TagManagers, !tenant.TagManagersFixed);
        var after = new TagManagementDto(request.Managers, request.OwnersCanChange);
        if (before != after)
        {
            tenant.TagManagers = request.Managers;
            tenant.TagManagersFixed = !request.OwnersCanChange;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("teams.tagging", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "tenant",
                EntityId: tenant.Id.ToString(), OldValueJson: JsonSerializer.Serialize(new { managers = before.Managers.ToString(), before.OwnersCanChange }),
                NewValueJson: JsonSerializer.Serialize(new { managers = after.Managers.ToString(), after.OwnersCanChange })), ct);
        }

        return after;
    }
}
