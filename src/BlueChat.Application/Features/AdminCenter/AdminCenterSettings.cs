using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlueChat.Application.Features.Admin;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using FluentValidation.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.AdminCenter;

public sealed record AdminCenterSettingsDto(string Product, string Etag, IReadOnlyList<AdminCenterGroup> Sections, IReadOnlyList<AdminCenterField> Fields,
    IReadOnlyList<AdminCenterLink> Links);

public sealed record GetAdminCenterSettings(bool CanEdit) : IRequest<AdminCenterSettingsDto>;

public sealed record PatchAdminCenterSettings(string? IfMatch, JsonElement Values) : IRequest<AdminCenterSettingsDto>;

/// <summary>
/// Organisation-wide settings for BlueAdmin (contract 9, docs/00 D81). BlueChat keeps them in the organisation's default policies, so
/// a change here is a change of that policy (audited as <c>policy.update</c>, or <c>policy.create</c> when there was none yet) and
/// reaches everyone who has no policy of their own. Message retention and external access are shown, not changed, here.
/// </summary>
internal static class AdminCenterSettingsBook
{
    /// <summary>An editable field: the policy type it lives in and the key of that policy's settings.</summary>
    public sealed record Editable(string Key, string Type, string Group, PolicyType Policy, string Setting, bool Security, long? Min = null, long? Max = null);

    public static readonly IReadOnlyList<Editable> Fields =
    [
        new("guestAccess", "bool", "guests", PolicyType.Guest, "allowGuestAccess", true),
        new("meetingRecording", "bool", "meetings", PolicyType.Meeting, "allowCloudRecording", false),
        new("recordingExpirationDays", "int", "meetings", PolicyType.Meeting, "newMeetingRecordingExpirationDays", false, -1, 99_999),
        new("anonymousJoin", "bool", "meetings", PolicyType.Meeting, "allowAnonymousUsersToJoinMeeting", true),
    ];

    public static readonly string[] ReadOnly = ["externalAccess", "messageRetentionDays"];

    public static async Task<Dictionary<PolicyType, Policy?>> DefaultsAsync(BlueChatDbContext db, CancellationToken ct)
    {
        var types = Fields.Select(f => f.Policy).Distinct().ToList();
        var defaults = await db.Policies.AsNoTracking().Where(p => p.IsDefault && types.Contains(p.Type)).ToListAsync(ct);
        return types.ToDictionary(t => t, t => defaults.FirstOrDefault(p => p.Type == t));
    }

    /// <summary>The shortest period after which an organisation-wide, enabled policy deletes chat messages; null: kept.</summary>
    public static async Task<int?> RetentionDaysAsync(BlueChatDbContext db, CancellationToken ct) =>
        await db.RetentionPolicies.AsNoTracking()
            .Where(r => r.Enabled && r.Action == RetentionAction.Delete && (r.Locations & RetentionLocations.Chats) != 0 && r.UserIds == "[]" && r.TeamIds == "[]")
            .OrderBy(r => r.Days).Select(r => (int?)r.Days).FirstOrDefaultAsync(ct);

    public static string Etag(Dictionary<PolicyType, Policy?> defaults) =>
        "\"" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("|",
            defaults.OrderBy(d => d.Key).Select(d => $"{d.Key}:{d.Value?.Id}:{d.Value?.Settings}")))))[..32] + "\"";

    public static async Task<AdminCenterSettingsDto> BuildAsync(BlueChatDbContext db, BcSettings settings, bool canEdit, CancellationToken ct)
    {
        var defaults = await DefaultsAsync(db, ct);
        var effective = defaults.ToDictionary(d => d.Key, d => PolicySettingsSchemas.Effective(d.Key, d.Value?.Settings));
        AdminCenterField Field(Editable f)
        {
            var value = effective[f.Policy].GetProperty(f.Setting);
            var label = "admin_center.set." + f.Key;
            return new AdminCenterField(f.Key, f.Type, label, AdminCenterTexts.Text(label), f.Type == "bool" ? value.GetBoolean() : value.GetInt32(), canEdit, f.Group,
                f.Min is null ? null : new AdminCenterConstraints(Min: f.Min, Max: f.Max), label + ".help", AdminCenterTexts.Text(label + ".help"),
                f.Security ? ["security"] : null, Required: true);
        }

        var fields = Fields.Select(Field).ToList();
        const string off = "BLOCKED";
        fields.Insert(0, new AdminCenterField("externalAccess", "enum", "admin_center.set.externalAccess", AdminCenterTexts.Text("admin_center.set.externalAccess"), off, false,
            "guests", new AdminCenterConstraints([new AdminCenterOption(off, "admin_center.set.externalAccess.blocked", AdminCenterTexts.Text("admin_center.set.externalAccess.blocked"))]),
            "admin_center.set.externalAccess.help", AdminCenterTexts.Text("admin_center.set.externalAccess.help"), ["security"]));
        fields.Add(new AdminCenterField("messageRetentionDays", "int", "admin_center.set.messageRetentionDays", AdminCenterTexts.Text("admin_center.set.messageRetentionDays"),
            await RetentionDaysAsync(db, ct), false, "retention", null, "admin_center.set.messageRetentionDays.help",
            AdminCenterTexts.Text("admin_center.set.messageRetentionDays.help")));
        string[] groups = ["guests", "meetings", "retention"];
        return new AdminCenterSettingsDto("CHAT", Etag(defaults),
            groups.Select(g => new AdminCenterGroup(g, "admin_center.set.group." + g, AdminCenterTexts.Text("admin_center.set.group." + g))).ToList(), fields,
            [new AdminCenterLink("admin_center", "admin_center.link.admin_center", AdminCenterTexts.Text("admin_center.link.admin_center"), settings.WebUrl.TrimEnd('/') + "/admin")]);
    }
}

public sealed class GetAdminCenterSettingsHandler(BlueChatDbContext db, BcSettings settings) : IRequestHandler<GetAdminCenterSettings, AdminCenterSettingsDto>
{
    public Task<AdminCenterSettingsDto> Handle(GetAdminCenterSettings request, CancellationToken ct) => AdminCenterSettingsBook.BuildAsync(db, settings, request.CanEdit, ct);
}

public sealed class PatchAdminCenterSettingsHandler(BlueChatDbContext db, BcSettings settings, IMediator mediator) : IRequestHandler<PatchAdminCenterSettings, AdminCenterSettingsDto>
{
    public async Task<AdminCenterSettingsDto> Handle(PatchAdminCenterSettings request, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.IfMatch))
        {
            throw new AppException(412, "if_match_required");
        }

        var defaults = await AdminCenterSettingsBook.DefaultsAsync(db, ct);
        if (request.IfMatch != AdminCenterSettingsBook.Etag(defaults))
        {
            throw new AppException(412, "etag_mismatch");
        }

        // Every key is checked before anything changes (contract 3.4: all or none).
        var failures = new List<ValidationFailure>();
        var changes = new Dictionary<PolicyType, JsonObject>();
        if (request.Values.ValueKind != JsonValueKind.Object)
        {
            failures.Add(new ValidationFailure("values", "") { ErrorCode = "field_invalid" });
        }
        else
        {
            foreach (var property in request.Values.EnumerateObject())
            {
                var field = AdminCenterSettingsBook.Fields.FirstOrDefault(f => f.Key == property.Name);
                if (field is null)
                {
                    failures.Add(new ValidationFailure(property.Name, "")
                        { ErrorCode = AdminCenterSettingsBook.ReadOnly.Contains(property.Name) ? "field_read_only" : "field_unknown" });
                    continue;
                }

                var value = property.Value;
                JsonNode? node = field.Type switch
                {
                    "bool" when value.ValueKind is JsonValueKind.True or JsonValueKind.False => JsonValue.Create(value.GetBoolean()),
                    "int" when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= field.Min && number <= field.Max
                        && !(field.Key == "recordingExpirationDays" && number == 0) => JsonValue.Create(number),
                    _ => null,
                };
                if (node is null)
                {
                    failures.Add(new ValidationFailure(property.Name, "") { ErrorCode = value.ValueKind == JsonValueKind.Null ? "field_required" : "field_invalid" });
                    continue;
                }

                if (!changes.TryGetValue(field.Policy, out var stored))
                {
                    stored = defaults[field.Policy] is { } policy ? JsonNode.Parse(policy.Settings)!.AsObject() : new JsonObject();
                    changes[field.Policy] = stored;
                }

                stored[field.Setting] = node;
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        foreach (var (type, stored) in changes)
        {
            var policy = defaults[type];
            using var json = JsonDocument.Parse(stored.ToJsonString());
            // No policy of the type yet: the first one becomes the organisation's default.
            await mediator.Send(new SavePolicy(policy?.Id, type, policy?.Name ?? AdminCenterTexts.Text("admin_center.set.default_policy_name"), json.RootElement.Clone()), ct);
        }

        return await AdminCenterSettingsBook.BuildAsync(db, settings, true, ct);
    }
}
