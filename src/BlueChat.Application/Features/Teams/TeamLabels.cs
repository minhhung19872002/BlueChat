using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>
/// A sensitivity label for teams (T-918; Microsoft Learn "Sensitivity labels for Microsoft Teams", updated 2026-07-21, and "Use sensitivity
/// labels to protect collaborative workspaces", updated 2026-12-08, both read 2026-12-22): it sets the team's privacy and locks it, may keep
/// guests out, may hide a private team from discovery, may keep the messages of its
/// channels from being forwarded (T-980), and says which other teams its shared channels may be shared with.
/// </summary>
public sealed record TeamLabelDto(Guid Id, string Name, string? Description, TeamVisibility? Privacy, bool AllowGuests, bool Discoverable, TeamLabelSharing Sharing,
    bool Default = false, bool AllowForwarding = true)
{
    public static TeamLabelDto Of(TeamLabel label) =>
        new(label.Id, label.Name, label.Description, label.Privacy, label.AllowGuests, label.Discoverable, label.Sharing, label.IsDefault, label.AllowForwarding);
}

public sealed record GetTeamLabels : IRequest<IReadOnlyList<TeamLabelDto>>;

public sealed record CreateTeamLabel(string Name, string? Description, TeamVisibility? Privacy, bool AllowGuests, bool Discoverable, TeamLabelSharing Sharing,
    bool Default = false, bool AllowForwarding = true) : IRequest<TeamLabelDto>;

/// <summary>Changes a label and every team that carries it (T-923; "wait at least 24 hours for the changes to replicate to all containers that have
/// the label applied" — here at once). Guests already in a team stay: "The new setting applies to new users but not to existing users."</summary>
public sealed record UpdateTeamLabel(Guid Id, CreateTeamLabel Label) : IRequest<TeamLabelDto>;

public sealed record DeleteTeamLabel(Guid Id) : IRequest;

public sealed class CreateTeamLabelValidator : AbstractValidator<CreateTeamLabel>
{
    public CreateTeamLabelValidator()
    {
        RuleFor(r => r.Name).Must(name => name is not null && name.Trim() == name && name.Length is > 0 and <= 64).WithErrorCode("meeting_label_name_invalid");
        RuleFor(r => r.Description).MaximumLength(256);
        RuleFor(r => r.Privacy).Must(p => p is null or TeamVisibility.Public or TeamVisibility.Private).WithErrorCode("team_visibility_invalid");
        RuleFor(r => r.Sharing).IsInEnum();
    }
}

public sealed class UpdateTeamLabelValidator : AbstractValidator<UpdateTeamLabel>
{
    public UpdateTeamLabelValidator() => RuleFor(r => r.Label).NotNull().SetValidator(new CreateTeamLabelValidator());
}

public static class TeamLabelRules
{
    public const int MaxPerTenant = 10;

    public static async Task<TeamLabel?> OfAsync(BlueChatDbContext db, Team team, CancellationToken ct) =>
        team.LabelId is { } id ? await db.TeamLabels.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct) : null;

    public static async Task<TeamLabel> RequireAsync(BlueChatDbContext db, Guid id, CancellationToken ct) =>
        await db.TeamLabels.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct) ?? throw AppException.NotFound("team_label_not_found");

    /// <summary>The label of a new team (T-923): the one asked for, none for an empty id, the organisation's default when nothing was said.
    /// A label that sets the privacy cannot go on an org-wide team, so such a default is not put on one and none is required of it.</summary>
    public static async Task<TeamLabel?> ForNewTeamAsync(BlueChatDbContext db, Guid? asked, TeamVisibility visibility, bool required, CancellationToken ct)
    {
        var fitting = db.TeamLabels.AsNoTracking().Where(l => visibility != TeamVisibility.OrgWide || l.Privacy == null);
        var label = asked is not { } id ? await fitting.FirstOrDefaultAsync(l => l.IsDefault, ct) : id == Guid.Empty ? null : await RequireAsync(db, id, ct);
        return label is null && required && await fitting.AnyAsync(ct) ? throw AppException.BadRequest("team_label_required") : label;
    }

    /// <summary>Whether a team's label may be taken off or changed for another (T-923): "If a team has any shared channels … that label can't be
    /// removed or replaced with a different label"; and a required label is not taken off.</summary>
    public static async Task RequireReplaceableAsync(BlueChatDbContext db, Team team, TeamLabel? next, bool required, CancellationToken ct)
    {
        if (next is null && required)
        {
            throw AppException.BadRequest("team_label_required");
        }

        if (await db.Channels.AnyAsync(c => c.TeamId == team.Id && c.Type == ChannelType.Shared, ct))
        {
            throw AppException.BadRequest("team_label_shared_channels");
        }
    }

    /// <summary>The privacy of a team with the label: the label's own when it sets one. An org-wide team keeps its own privacy.</summary>
    public static TeamVisibility Privacy(TeamLabel? label, TeamVisibility asked) => label?.Privacy is not { } set ? asked
        : asked == TeamVisibility.OrgWide ? throw AppException.BadRequest("team_label_org_wide") : set;

    /// <summary>"People outside your organization can't be added to the team." Guests already in it stay.</summary>
    public static void RequireGuestsAllowed(TeamLabel? label, bool anyGuest)
    {
        if (anyGuest && label is { AllowGuests: false })
        {
            throw AppException.BadRequest("team_label_no_guests");
        }
    }

    /// <summary>The host team's label says which teams its shared channels are shared with; people invited one by one are not affected.</summary>
    /// <param name="target">The invited team; null for one of another organisation that has not been named yet.</param>
    public static async Task RequireMayShareAsync(BlueChatDbContext db, Team host, Team? target, bool external, CancellationToken ct)
    {
        var allowed = await OfAsync(db, host, ct) is not { } label || label.Sharing switch
        {
            TeamLabelSharing.InternalOnly => !external,
            TeamLabelSharing.SameLabelOnly => !external && target?.LabelId == label.Id,
            TeamLabelSharing.PrivateTeamOnly => target is null || target.Visibility == TeamVisibility.Private,
            _ => true,
        };
        if (!allowed)
        {
            throw AppException.BadRequest("team_label_sharing");
        }
    }

    /// <summary>"Only the last option can potentially remove previously invited teams": shares with teams that are not private end.</summary>
    /// <returns>The organisation's own teams that lost a channel.</returns>
    public static async Task<List<Guid>> EndSharesAsync(BlueChatDbContext db, Team host, TeamLabel label, DateTimeOffset now, CancellationToken ct)
    {
        if (label.Sharing != TeamLabelSharing.PrivateTeamOnly)
        {
            return [];
        }

        var shares = await db.ChannelShares.Where(s => s.TeamId == host.Id
            && db.Teams.Any(t => t.Id == s.SharedWithTeamId && t.Visibility != TeamVisibility.Private)).ToListAsync(ct);
        shares.ForEach(share => share.DeletedAt = now);
        // Read across: the partner organisation's team is not in this tenant.
        var external = await db.ChannelExternalShares.Where(s => s.TeamId == host.Id && s.PartnerTeamId != null
            && db.Teams.IgnoreQueryFilters().Any(t => t.TenantId == s.PartnerTenantId && t.Id == s.PartnerTeamId && t.Visibility != TeamVisibility.Private)).ToListAsync(ct);
        external.ForEach(share => share.DeletedAt = now);
        var ended = external.Select(share => (Guid?)share.Id).ToList();
        await db.ChannelMembers.Where(m => m.ExternalShareId != null && ended.Contains(m.ExternalShareId))
            .ExecuteUpdateAsync(set => set.SetProperty(m => m.DeletedAt, now), ct);
        return shares.Select(share => share.SharedWithTeamId).Distinct().ToList();
    }

    /// <summary>Applying, changing and removing a team's label is in the audit log.</summary>
    public static Task AuditAsync(AuditWriter audit, ICurrentUser user, Guid teamId, TeamLabel? label, CancellationToken ct) =>
        audit.WriteAsync(new AuditEntry(label is null ? "team.label.remove" : "team.label.apply", AuditResult.Success, user.TenantId, user.UserId,
            Entity: "team", EntityId: teamId.ToString(), NewValueJson: label is null ? null : JsonSerializer.Serialize(new { id = label.Id, name = label.Name })), ct);
}

public sealed class GetTeamLabelsHandler(BlueChatDbContext db) : IRequestHandler<GetTeamLabels, IReadOnlyList<TeamLabelDto>>
{
    public async Task<IReadOnlyList<TeamLabelDto>> Handle(GetTeamLabels request, CancellationToken ct) =>
        (await db.TeamLabels.AsNoTracking().OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).ToListAsync(ct)).Select(TeamLabelDto.Of).ToList();
}

public sealed class CreateTeamLabelHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit) : IRequestHandler<CreateTeamLabel, TeamLabelDto>
{
    public async Task<TeamLabelDto> Handle(CreateTeamLabel request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One tenant's additions run one at a time, so the limit and the unique name hold.
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "team-label", ct);
        if (await db.TeamLabels.CountAsync(ct) >= TeamLabelRules.MaxPerTenant)
        {
            throw AppException.BadRequest("team_labels_full");
        }

        if (await db.TeamLabels.AnyAsync(l => l.Name == request.Name, ct))
        {
            throw AppException.Conflict("team_label_name_taken");
        }

        if (request.Default)
        {
            await db.TeamLabels.Where(l => l.IsDefault).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsDefault, false), ct);
        }

        var label = new TeamLabel
        {
            Name = request.Name, Description = CreateTeamHandler.Clean(request.Description), Privacy = request.Privacy, AllowGuests = request.AllowGuests,
            Discoverable = request.Discoverable, Sharing = request.Sharing, IsDefault = request.Default,
            AllowForwarding = request.AllowForwarding,
        };
        db.TeamLabels.Add(label);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("team.label.create", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "team_label",
            EntityId: label.Id.ToString(), NewValueJson: JsonSerializer.Serialize(TeamLabelDto.Of(label))), ct);
        await transaction.CommitAsync(ct);
        return TeamLabelDto.Of(label);
    }
}

public sealed class UpdateTeamLabelHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TeamAccess access, TimeProvider clock)
    : IRequestHandler<UpdateTeamLabel, TeamLabelDto>
{
    public async Task<TeamLabelDto> Handle(UpdateTeamLabel request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "team-label", ct);
        var label = await db.TeamLabels.FirstOrDefaultAsync(l => l.Id == request.Id, ct) ?? throw AppException.NotFound("team_label_not_found");
        var asked = request.Label;
        if (await db.TeamLabels.AnyAsync(l => l.Name == asked.Name && l.Id != label.Id, ct))
        {
            throw AppException.Conflict("team_label_name_taken");
        }

        if (asked.Privacy is not null && await db.Teams.AnyAsync(t => t.LabelId == label.Id && t.Visibility == TeamVisibility.OrgWide, ct))
        {
            throw AppException.BadRequest("team_label_org_wide");
        }

        if (asked.Default && !label.IsDefault)
        {
            await db.TeamLabels.Where(l => l.IsDefault).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsDefault, false), ct);
        }

        var before = JsonSerializer.Serialize(TeamLabelDto.Of(label));
        (label.Name, label.Description, label.Privacy) = (asked.Name, CreateTeamHandler.Clean(asked.Description), asked.Privacy);
        (label.AllowGuests, label.Discoverable, label.Sharing, label.IsDefault) = (asked.AllowGuests, asked.Discoverable, asked.Sharing, asked.Default);
        label.AllowForwarding = asked.AllowForwarding;
        await db.SaveChangesAsync(ct);
        if (label.Privacy is { } set)
        {
            // Deleted teams too: one that comes back has its label's privacy.
            await db.Teams.IgnoreQueryFilters()
                .Where(t => t.TenantId == currentUser.TenantId && t.LabelId == label.Id && t.Visibility != set && t.Visibility != TeamVisibility.OrgWide && t.BlueIdGroupId == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Visibility, set), ct);
        }

        var carriers = await db.Teams.AsNoTracking().Where(t => t.LabelId == label.Id).ToListAsync(ct);
        var changed = carriers.Select(t => t.Id).ToHashSet();
        if (label.Sharing == TeamLabelSharing.PrivateTeamOnly)
        {
            var hosts = await db.Channels.Where(c => c.Type == ChannelType.Shared && changed.Contains(c.TeamId)).Select(c => c.TeamId).Distinct().ToListAsync(ct);
            foreach (var host in carriers.Where(t => hosts.Contains(t.Id)))
            {
                changed.UnionWith(await TeamLabelRules.EndSharesAsync(db, host, label, clock.GetUtcNow(), ct));
            }

            await db.SaveChangesAsync(ct);
        }

        await audit.WriteAsync(new AuditEntry("team.label.update", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "team_label",
            EntityId: label.Id.ToString(), OldValueJson: before, NewValueJson: JsonSerializer.Serialize(TeamLabelDto.Of(label))), ct);
        await transaction.CommitAsync(ct);
        foreach (var teamId in changed)
        {
            await access.PublishAsync(teamId, null, ct);
        }

        return TeamLabelDto.Of(label);
    }
}

public sealed class DeleteTeamLabelHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock) : IRequestHandler<DeleteTeamLabel>
{
    public async Task Handle(DeleteTeamLabel request, CancellationToken ct)
    {
        var label = await db.TeamLabels.FirstOrDefaultAsync(l => l.Id == request.Id, ct) ?? throw AppException.NotFound("team_label_not_found");
        // Teams that carry it keep their privacy; their owners may change it again.
        label.DeletedAt = clock.GetUtcNow();
        label.IsDefault = false;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("team.label.delete", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "team_label",
            EntityId: label.Id.ToString(), NewValueJson: JsonSerializer.Serialize(new { name = label.Name })), ct);
    }
}
