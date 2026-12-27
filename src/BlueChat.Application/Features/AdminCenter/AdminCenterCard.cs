using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BlueChat.Application.Features.Admin;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.AdminCenter;

public sealed record AdminCenterOption(string Value, string LabelKey, string Label);

public sealed record AdminCenterConstraints(IReadOnlyList<AdminCenterOption>? Options = null, long? Min = null, long? Max = null);

public sealed record AdminCenterListItem(string Id, string Label, string? Detail = null);

/// <summary>A field descriptor of the contract (3.3): BlueAdmin draws the field from it. <c>Required</c>: a change to null is refused
/// (P-CHAT-21).</summary>
public sealed record AdminCenterField(string Key, string Type, string LabelKey, string Label, object? Value, bool Editable, string? Group = null,
    AdminCenterConstraints? Constraints = null, string? DescriptionKey = null, string? Description = null, IReadOnlyList<string>? Tags = null,
    bool Required = false);

public sealed record AdminCenterGroup(string Key, string LabelKey, string Label);

public sealed record AdminCenterStatusDto(string State, string LabelKey, string Label);

public sealed record AdminCenterCardDto(string Product, string Etag, string TitleKey, string Title, AdminCenterStatusDto Status, IReadOnlyList<AdminCenterGroup> Groups,
    IReadOnlyList<AdminCenterField> Fields, IReadOnlyList<AdminCenterLink> Links);

public sealed record AdminCenterProvisioningDto(string State, DateTimeOffset? Since, string? DetailKey, string? Detail);

/// <summary>A person's BlueChat card (contract 5.1). <paramref name="CanEdit"/>: the caller may change policies (and is no support session).</summary>
public sealed record GetAdminCenterCard(string Subject, bool CanEdit) : IRequest<AdminCenterCardDto>;

/// <summary>Changes the editable fields of a card, all or none (contract 3.4, 5.2).</summary>
public sealed record PatchAdminCenterCard(string Subject, string? IfMatch, JsonElement Values) : IRequest<AdminCenterCardDto>;

public sealed record GetAdminCenterProvisioning(string Subject) : IRequest<AdminCenterProvisioningDto>;

/// <summary>
/// What BlueAdmin shows of BlueChat for one person (docs/00 D81): the messaging and meeting policies assigned to them (editable, as in
/// BlueChat's own admin centre: an assigned policy, or the organisation's default), what their meeting policy allows (recording, screen
/// sharing, read only), and the teams they own (read only). BlueChat knows a person from their first sign-in: before it the card is
/// PENDING (BlueChat cannot ask BlueID's directory about one person, so an unknown subject is not told apart from someone yet to sign in).
/// </summary>
internal static class AdminCenterCards
{
    public static readonly PolicyType[] Editable = [PolicyType.Messaging, PolicyType.Meeting];

    public const string Default = "default";

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public static string FieldOf(PolicyType type) => type == PolicyType.Messaging ? "messagingPolicy" : "meetingPolicy";

    public static readonly string[] ReadOnly = ["meetingRecording", "meetingScreenSharing", "ownedTeams"];

    public static async Task<UserCache?> FindAsync(BlueChatDbContext db, string subject, CancellationToken ct) =>
        await db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => u.TenantId == db.CurrentTenantId && u.BlueIdUserId == subject).FirstOrDefaultAsync(ct);

    public static AdminCenterStatusDto Status(UserCache? user)
    {
        var state = user is null ? "PENDING" : user.DeletedAt is not null ? "DELETED" : user.Status != UserStatus.Active ? "DISABLED" : "PROVISIONED";
        var key = "admin_center.card.state." + state.ToLowerInvariant();
        return new AdminCenterStatusDto(state, key, AdminCenterTexts.Text(key));
    }

    /// <summary>The policies assigned to the person, by type (none: the organisation's default applies).</summary>
    public static async Task<Dictionary<PolicyType, Guid>> AssignedAsync(BlueChatDbContext db, Guid userId, CancellationToken ct) =>
        await db.PolicyAssignments.AsNoTracking().Where(a => a.UserId == userId && Editable.Contains(a.Type)).ToDictionaryAsync(a => a.Type, a => a.PolicyId, ct);

    public static string Etag(Dictionary<PolicyType, Guid> assigned)
    {
        var text = string.Join(';', Editable.Select(t => $"{t}:{(assigned.TryGetValue(t, out var id) ? id.ToString("N") : Default)}"));
        return "\"" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..20] + "\"";
    }

    public static async Task<AdminCenterCardDto> BuildAsync(BlueChatDbContext db, IMediator mediator, string webUrl, string subject, bool canEdit, CancellationToken ct)
    {
        var user = await FindAsync(db, subject, ct);
        var status = Status(user);
        const string titleKey = "admin_center.card.title";
        var links = new List<AdminCenterLink>
        {
            new("admin_center", "admin_center.link.admin_center", AdminCenterTexts.Text("admin_center.link.admin_center"), webUrl + "/admin"),
        };
        if (user is null || status.State != "PROVISIONED")
        {
            return new AdminCenterCardDto(AdminCenterTexts.Product, Etag([]), titleKey, AdminCenterTexts.Text(titleKey), status, [], [], links);
        }

        var assigned = await AssignedAsync(db, user.Id, ct);
        var policies = await db.Policies.AsNoTracking().Where(p => Editable.Contains(p.Type)).OrderBy(p => p.Name).ToListAsync(ct);
        var effective = await mediator.Send(new GetEffectivePolicies(user.Id), ct);
        var meeting = effective.Single(e => e.Type == PolicyType.Meeting).Settings.Deserialize<MeetingPolicySettings>(WebJson) ?? new MeetingPolicySettings();
        var owned = await (from m in db.TeamMembers join t in db.Teams on m.TeamId equals t.Id
                           where m.UserId == user.Id && m.Role == TeamMemberRole.Owner orderby t.Name
                           select new { t.Id, t.Name, Members = db.TeamMembers.Count(x => x.TeamId == t.Id) }).AsNoTracking().ToListAsync(ct);

        var fields = new List<AdminCenterField>();
        foreach (var type in Editable)
        {
            var fallback = policies.FirstOrDefault(p => p.Type == type && p.IsDefault);
            var defaultLabel = fallback is null ? AdminCenterTexts.Text("admin_center.card.policy_platform")
                : AdminCenterTexts.Text("admin_center.card.policy_default", fallback.Name);
            var options = new List<AdminCenterOption> { new(Default, "admin_center.card.policy_default", defaultLabel) };
            options.AddRange(policies.Where(p => p.Type == type).Select(p => new AdminCenterOption(p.Id.ToString(), "", p.Name)));
            var key = "admin_center.card." + (type == PolicyType.Messaging ? "messaging_policy" : "meeting_policy");
            fields.Add(new AdminCenterField(FieldOf(type), "enum", key, AdminCenterTexts.Text(key),
                assigned.TryGetValue(type, out var id) ? id.ToString() : Default, canEdit, "policies", new AdminCenterConstraints(options),
                key + ".help", AdminCenterTexts.Text(key + ".help"), Required: true));
        }

        fields.Add(new AdminCenterField("meetingRecording", "bool", "admin_center.card.recording", AdminCenterTexts.Text("admin_center.card.recording"),
            meeting.AllowCloudRecording, false, "meetings"));
        fields.Add(new AdminCenterField("meetingScreenSharing", "enum", "admin_center.card.screen_sharing", AdminCenterTexts.Text("admin_center.card.screen_sharing"),
            meeting.ScreenSharingMode.ToString(), false, "meetings", new AdminCenterConstraints(Enum.GetValues<ScreenSharingMode>()
                .Select(m => new AdminCenterOption(m.ToString(), "admin_center.card.screen." + m, AdminCenterTexts.Text("admin_center.card.screen." + m))).ToList())));
        fields.Add(new AdminCenterField("ownedTeams", "list", "admin_center.card.owned_teams", AdminCenterTexts.Text("admin_center.card.owned_teams"),
            owned.Select(t => new AdminCenterListItem(t.Id.ToString(), t.Name, AdminCenterTexts.Text("admin_center.card.team_members", t.Members))).ToList(),
            false, "teams"));

        string[] groups = ["policies", "meetings", "teams"];
        return new AdminCenterCardDto(AdminCenterTexts.Product, Etag(assigned), titleKey, AdminCenterTexts.Text(titleKey), status,
            groups.Select(g => new AdminCenterGroup(g, "admin_center.card.group." + g, AdminCenterTexts.Text("admin_center.card.group." + g))).ToList(), fields, links);
    }
}

public sealed class GetAdminCenterCardHandler(BlueChatDbContext db, IMediator mediator, BlueChat.Infrastructure.Configuration.BcSettings settings)
    : IRequestHandler<GetAdminCenterCard, AdminCenterCardDto>
{
    public Task<AdminCenterCardDto> Handle(GetAdminCenterCard request, CancellationToken ct) =>
        AdminCenterCards.BuildAsync(db, mediator, settings.WebUrl, request.Subject, request.CanEdit, ct);
}

public sealed class PatchAdminCenterCardHandler(BlueChatDbContext db, IMediator mediator, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock,
    BlueChat.Infrastructure.Configuration.BcSettings settings) : IRequestHandler<PatchAdminCenterCard, AdminCenterCardDto>
{
    public async Task<AdminCenterCardDto> Handle(PatchAdminCenterCard request, CancellationToken ct)
    {
        var user = await AdminCenterCards.FindAsync(db, request.Subject, ct);
        if (user is null || user.DeletedAt is not null)
        {
            throw AppException.NotFound("user_not_found");
        }

        if (string.IsNullOrEmpty(request.IfMatch))
        {
            throw new AppException(412, "if_match_required");
        }

        var assigned = await AdminCenterCards.AssignedAsync(db, user.Id, ct);
        if (request.IfMatch != AdminCenterCards.Etag(assigned))
        {
            throw new AppException(412, "etag_mismatch");
        }

        // Every key is checked before anything changes (contract 3.4: all or none).
        var failures = new List<ValidationFailure>();
        var changes = new Dictionary<PolicyType, Guid?>();
        if (request.Values.ValueKind != JsonValueKind.Object)
        {
            failures.Add(new ValidationFailure("values", "") { ErrorCode = "field_invalid" });
        }
        else
        {
            var policies = await db.Policies.AsNoTracking().Where(p => AdminCenterCards.Editable.Contains(p.Type)).Select(p => new { p.Id, p.Type }).ToListAsync(ct);
            foreach (var property in request.Values.EnumerateObject())
            {
                var type = AdminCenterCards.Editable.Cast<PolicyType?>().FirstOrDefault(t => AdminCenterCards.FieldOf(t!.Value) == property.Name);
                if (type is null)
                {
                    var code = AdminCenterCards.ReadOnly.Contains(property.Name) ? "field_read_only" : "field_unknown";
                    failures.Add(new ValidationFailure(property.Name, "") { ErrorCode = code });
                    continue;
                }

                var text = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                if (text == AdminCenterCards.Default)
                {
                    changes[type.Value] = null;
                }
                else if (Guid.TryParse(text, out var id) && policies.Any(p => p.Id == id && p.Type == type))
                {
                    changes[type.Value] = id;
                }
                else
                {
                    failures.Add(new ValidationFailure(property.Name, "") { ErrorCode = property.Value.ValueKind == JsonValueKind.Null ? "field_required" : "field_invalid" });
                }
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var (type, policyId) in changes)
        {
            if ((assigned.TryGetValue(type, out var current) ? current : (Guid?)null) == policyId)
            {
                continue;
            }

            await db.PolicyAssignments.Where(a => a.Type == type && a.UserId == user.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.DeletedAt, now), ct);
            if (policyId is { } id)
            {
                db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = id, UserId = user.Id, Type = type });
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(new AuditEntry("policy.assign", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "policy",
                    EntityId: id.ToString(), NewValueJson: JsonSerializer.Serialize(new { users = new[] { user.Id }, via = "blueadmin" })), ct);
            }
            else
            {
                await audit.WriteAsync(new AuditEntry("policy.unassign", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "policy_assignment",
                    EntityId: user.Id.ToString(), NewValueJson: JsonSerializer.Serialize(new { type = type.ToString(), via = "blueadmin" })), ct);
            }
        }

        await transaction.CommitAsync(ct);
        return await AdminCenterCards.BuildAsync(db, mediator, settings.WebUrl, request.Subject, canEdit: true, ct);
    }
}

public sealed class GetAdminCenterProvisioningHandler(BlueChatDbContext db) : IRequestHandler<GetAdminCenterProvisioning, AdminCenterProvisioningDto>
{
    public async Task<AdminCenterProvisioningDto> Handle(GetAdminCenterProvisioning request, CancellationToken ct)
    {
        var user = await AdminCenterCards.FindAsync(db, request.Subject, ct);
        var state = AdminCenterCards.Status(user).State;
        var detailKey = state == "PENDING" ? "admin_center.prov.first_sign_in" : null;
        return new AdminCenterProvisioningDto(state, user?.CreatedAt, detailKey, detailKey is null ? null : AdminCenterTexts.Text(detailKey));
    }
}
