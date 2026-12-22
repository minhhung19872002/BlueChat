using System.Text.Json;
using System.Text.Json.Serialization;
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

/// <summary>A policy as admins see it: its stored keys (only those that differ from the platform values) and how many people have it.</summary>
public sealed record PolicyDto(Guid Id, PolicyType Type, string Name, bool IsDefault, JsonElement Settings, int Assigned);

/// <summary>Someone's policy of one type: the one assigned to them, else the one of their highest-ranked group (D86), else the
/// organisation's default, else the platform values. <c>Source</c> is <c>direct</c>, <c>group</c> or <c>default</c>.</summary>
public sealed record EffectivePolicyDto(PolicyType Type, Guid? PolicyId, string? PolicyName, bool Assigned, JsonElement Settings,
    string Source = "default", string? GroupName = null);

public sealed record GetPolicies(PolicyType? Type) : IRequest<IReadOnlyList<PolicyDto>>;

public sealed record SavePolicy(Guid? Id, PolicyType Type, string Name, JsonElement Settings) : IRequest<PolicyDto>;

public sealed record SetDefaultPolicy(Guid Id) : IRequest<PolicyDto>;

public sealed record DeletePolicy(Guid Id) : IRequest;

/// <summary>Gives these people this policy (replacing the one of the same type they had).</summary>
public sealed record AssignPolicy(Guid Id, IReadOnlyList<Guid> UserIds) : IRequest<PolicyDto>;

/// <summary>Takes a person's assigned policy of a type away: the organisation default applies again.</summary>
public sealed record UnassignPolicy(PolicyType Type, Guid UserId) : IRequest;

public sealed record GetEffectivePolicies(Guid UserId) : IRequest<IReadOnlyList<EffectivePolicyDto>>;

/// <summary>
/// The policy types BlueChat applies (spec §10.2, docs/00 D51) and their settings records: a policy's settings must read as
/// that record with no unknown key, and pass its range checks. Other types have no settings yet and are refused.
/// </summary>
public static class PolicySettingsSchemas
{
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static readonly IReadOnlyDictionary<PolicyType, Type> Types = new Dictionary<PolicyType, Type>
    {
        [PolicyType.Messaging] = typeof(MessagingPolicySettings),
        [PolicyType.Teams] = typeof(TeamsPolicySettings),
        [PolicyType.Meeting] = typeof(MeetingPolicySettings),
        [PolicyType.Calling] = typeof(CallingPolicySettings),
        [PolicyType.LiveEvents] = typeof(EventsPolicySettings),
        [PolicyType.Guest] = typeof(GuestPolicySettings),
        [PolicyType.AppPermission] = typeof(AppPermissionPolicySettings),
        [PolicyType.AppSetup] = typeof(AppSetupPolicySettings),
        [PolicyType.ExternalAccess] = typeof(ExternalAccessPolicySettings),
    };

    /// <summary>The settings as stored (the keys given, as given), or a 400 naming the problem.</summary>
    public static string Check(PolicyType type, JsonElement settings)
    {
        if (!Types.TryGetValue(type, out var record))
        {
            throw AppException.BadRequest("policy_type_unsupported");
        }

        if (settings.ValueKind != JsonValueKind.Object)
        {
            throw AppException.BadRequest("policy_settings_invalid");
        }

        object parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(settings.GetRawText(), record, Strict) ?? throw AppException.BadRequest("policy_settings_invalid");
        }
        catch (JsonException)
        {
            throw AppException.BadRequest("policy_settings_invalid");
        }

        var inRange = parsed switch
        {
            MessagingPolicySettings m => m.MaxChatFileMegabytes is >= 1 and <= 250_000
                && m.BlockedFileExtensions.Count <= MessagingPolicySettings.MaxBlockedFileExtensions && m.BlockedFileExtensions.All(MessagingPolicySettings.IsExtension),
            TeamsPolicySettings t => t.WebsiteTabDomains.Count <= 200 && t.WebsiteTabDomains.All(d => d.Length is > 0 and <= 253)
                && t.HiddenTeamTemplates.Count <= TeamsPolicySettings.MaxHiddenTeamTemplates && t.HiddenTeamTemplates.Distinct().Count() == t.HiddenTeamTemplates.Count,
            MeetingPolicySettings m => m.NewMeetingRecordingExpirationDays is -1 or (>= 1 and <= 99_999)
                && m.MediaBitRateKb is null or (>= MeetingPolicySettings.MinMediaBitRateKb and <= MeetingPolicySettings.MaxMediaBitRateKb)
                && m.WatermarkForCameraVideoOpacity is >= MeetingPolicySettings.MinWatermarkOpacity and <= MeetingPolicySettings.MaxWatermarkOpacity
                && m.WatermarkForScreenSharingOpacity is >= MeetingPolicySettings.MinWatermarkOpacity and <= MeetingPolicySettings.MaxWatermarkOpacity
                && Enum.IsDefined(m.WatermarkForCameraVideoPattern) && Enum.IsDefined(m.WatermarkForScreenSharingPattern)
                && (m.PreMeetingConsentMessage?.Length ?? 0) <= MeetingPolicySettings.MaxConsentMessage
                && m.HiddenMeetingTemplates.Count <= MeetingPolicySettings.MaxHiddenMeetingTemplates
                && m.HiddenMeetingTemplates.Distinct().Count() == m.HiddenMeetingTemplates.Count
                && m.MeetingInviteLanguages.Count <= 2 && m.MeetingInviteLanguages.All(MeetingPolicySettings.InviteLanguages.Contains)
                && m.MeetingInviteLanguages.Distinct().Count() == m.MeetingInviteLanguages.Count,
            CallingPolicySettings c => c.CallRecordingExpirationDays is -1 or (>= 1 and <= 99_999),
            AppPermissionPolicySettings a => a.BlockedApps.Count <= 500 && a.BlockedApps.All(AppPermissionPolicySettings.IsKnown),
            AppSetupPolicySettings s => RailApps.Valid(s.PinnedApps) && s.InstalledBots.Count <= AppSetupPolicySettings.MaxInstalledBots
                && s.InstalledBots.Distinct().Count() == s.InstalledBots.Count,
            ExternalAccessPolicySettings e => Enum.IsDefined(e.CommunicationWithExternalOrgs)
                && ExternalAccessPolicySettings.AreDomains(e.AllowedExternalDomains) && ExternalAccessPolicySettings.AreDomains(e.BlockedExternalDomains),
            _ => true,
        };
        return inRange ? settings.GetRawText() : throw AppException.BadRequest("policy_settings_invalid");
    }

    /// <summary>The effective settings of a type with every key filled in (platform values where the policy says nothing).</summary>
    public static JsonElement Effective(PolicyType type, string? stored)
    {
        var record = Types[type];
        var value = string.IsNullOrWhiteSpace(stored) ? Activator.CreateInstance(record)! : JsonSerializer.Deserialize(stored, record, Strict)!;
        return JsonSerializer.SerializeToElement(value, record, Web);
    }
}

public sealed class SavePolicyValidator : AbstractValidator<SavePolicy>
{
    public SavePolicyValidator() => RuleFor(r => r.Name).Must(n => n is not null && n.Trim().Length is > 0 and <= 200).WithErrorCode("policy_name_invalid");
}

public sealed class AssignPolicyValidator : AbstractValidator<AssignPolicy>
{
    public AssignPolicyValidator() => RuleFor(r => r.UserIds).NotNull().Must(ids => ids.Count is > 0 and <= 1000).WithErrorCode("policy_users_invalid");
}

internal static class PolicyViews
{
    public static async Task<PolicyDto> DtoAsync(BlueChatDbContext db, Policy policy, CancellationToken ct)
    {
        using var settings = JsonDocument.Parse(policy.Settings);
        var assigned = await db.PolicyAssignments.CountAsync(a => a.PolicyId == policy.Id, ct);
        return new PolicyDto(policy.Id, policy.Type, policy.Name, policy.IsDefault, settings.RootElement.Clone(), assigned);
    }

    public static AuditEntry Audit(ICurrentUser user, string action, Policy policy, string? oldValue = null) =>
        new(action, AuditResult.Success, user.TenantId, user.UserId, Entity: "policy", EntityId: policy.Id.ToString(), OldValueJson: oldValue,
            NewValueJson: JsonSerializer.Serialize(new { policy.Type, policy.Name, policy.IsDefault, Settings = JsonDocument.Parse(policy.Settings).RootElement }));
}

public sealed class GetPoliciesHandler(BlueChatDbContext db) : IRequestHandler<GetPolicies, IReadOnlyList<PolicyDto>>
{
    public async Task<IReadOnlyList<PolicyDto>> Handle(GetPolicies request, CancellationToken ct)
    {
        var policies = await db.Policies.AsNoTracking().Where(p => request.Type == null || p.Type == request.Type)
            .OrderBy(p => p.Type).ThenByDescending(p => p.IsDefault).ThenBy(p => p.Name).ToListAsync(ct);
        var counts = await db.PolicyAssignments.AsNoTracking().GroupBy(a => a.PolicyId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return policies.Select(p =>
        {
            using var settings = JsonDocument.Parse(p.Settings);
            return new PolicyDto(p.Id, p.Type, p.Name, p.IsDefault, settings.RootElement.Clone(), counts.GetValueOrDefault(p.Id));
        }).ToList();
    }
}

public sealed class SavePolicyHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit) : IRequestHandler<SavePolicy, PolicyDto>
{
    public async Task<PolicyDto> Handle(SavePolicy request, CancellationToken ct)
    {
        var settings = PolicySettingsSchemas.Check(request.Type, request.Settings);
        Policy policy;
        string? old = null;
        if (request.Id is { } id)
        {
            policy = await db.Policies.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw AppException.NotFound("policy_not_found");
            if (policy.Type != request.Type)
            {
                throw AppException.BadRequest("policy_type_unsupported"); // a policy keeps its type
            }

            old = JsonSerializer.Serialize(new { policy.Type, policy.Name, policy.IsDefault, Settings = JsonDocument.Parse(policy.Settings).RootElement });
            policy.Name = request.Name.Trim();
            policy.Settings = settings;
        }
        else
        {
            // The first policy of a type becomes the organisation's default.
            var first = !await db.Policies.AnyAsync(p => p.Type == request.Type, ct);
            policy = new Policy { Type = request.Type, Name = request.Name.Trim(), Settings = settings, IsDefault = first };
            db.Policies.Add(policy);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            throw AppException.Conflict("policy_name_taken");
        }

        await audit.WriteAsync(PolicyViews.Audit(currentUser, request.Id is null ? "policy.create" : "policy.update", policy, old), ct);
        await transaction.CommitAsync(ct);
        return await PolicyViews.DtoAsync(db, policy, ct);
    }
}

public sealed class SetDefaultPolicyHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit) : IRequestHandler<SetDefaultPolicy, PolicyDto>
{
    public async Task<PolicyDto> Handle(SetDefaultPolicy request, CancellationToken ct)
    {
        var policy = await db.Policies.FirstOrDefaultAsync(p => p.Id == request.Id, ct) ?? throw AppException.NotFound("policy_not_found");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One default per type: the old one stops being it first (a partial unique index holds it).
        await db.Policies.Where(p => p.Type == policy.Type && p.IsDefault && p.Id != policy.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDefault, false), ct);
        policy.IsDefault = true;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(PolicyViews.Audit(currentUser, "policy.default", policy), ct);
        await transaction.CommitAsync(ct);
        return await PolicyViews.DtoAsync(db, policy, ct);
    }
}

public sealed class DeletePolicyHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock) : IRequestHandler<DeletePolicy>
{
    public async Task Handle(DeletePolicy request, CancellationToken ct)
    {
        var policy = await db.Policies.FirstOrDefaultAsync(p => p.Id == request.Id, ct) ?? throw AppException.NotFound("policy_not_found");
        if (policy.IsDefault)
        {
            throw AppException.Conflict("policy_is_default"); // another must become the default first
        }

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // People who had it fall back to the organisation's default.
        await db.PolicyAssignments.Where(a => a.PolicyId == policy.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.DeletedAt, now), ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.TenantId, "policy-groups", ct);
        await PolicyGroupRanks.RemovePolicyAsync(db, currentUser.TenantId, policy.Id, now, ct);
        policy.DeletedAt = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(PolicyViews.Audit(currentUser, "policy.delete", policy), ct);
        await transaction.CommitAsync(ct);
    }
}

public sealed class AssignPolicyHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock) : IRequestHandler<AssignPolicy, PolicyDto>
{
    public async Task<PolicyDto> Handle(AssignPolicy request, CancellationToken ct)
    {
        var policy = await db.Policies.FirstOrDefaultAsync(p => p.Id == request.Id, ct) ?? throw AppException.NotFound("policy_not_found");
        var ids = request.UserIds.Distinct().ToList();
        var known = await db.Users.Where(u => ids.Contains(u.Id) && u.ExternalTenantId == null && u.BotId == null && u.ApplicationClientId == null).Select(u => u.Id).ToListAsync(ct);
        if (known.Count != ids.Count)
        {
            throw AppException.BadRequest("policy_users_invalid");
        }

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One assigned policy per type and person: the earlier one of this type goes.
        await db.PolicyAssignments.Where(a => a.Type == policy.Type && ids.Contains(a.UserId))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.DeletedAt, now), ct);
        db.PolicyAssignments.AddRange(ids.Select(userId => new PolicyAssignment { PolicyId = policy.Id, UserId = userId, Type = policy.Type }));
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("policy.assign", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "policy",
            EntityId: policy.Id.ToString(), NewValueJson: JsonSerializer.Serialize(new { users = ids })), ct);
        await transaction.CommitAsync(ct);
        return await PolicyViews.DtoAsync(db, policy, ct);
    }
}

public sealed class UnassignPolicyHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock) : IRequestHandler<UnassignPolicy>
{
    public async Task Handle(UnassignPolicy request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var removed = await db.PolicyAssignments.Where(a => a.Type == request.Type && a.UserId == request.UserId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.DeletedAt, clock.GetUtcNow()), ct);
        if (removed == 0)
        {
            throw AppException.NotFound("policy_assignment_not_found");
        }

        await audit.WriteAsync(new AuditEntry("policy.unassign", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "policy_assignment",
            EntityId: request.UserId.ToString(), NewValueJson: JsonSerializer.Serialize(new { type = request.Type.ToString() })), ct);
        await transaction.CommitAsync(ct);
    }
}

public sealed class GetEffectivePoliciesHandler(BlueChatDbContext db) : IRequestHandler<GetEffectivePolicies, IReadOnlyList<EffectivePolicyDto>>
{
    public async Task<IReadOnlyList<EffectivePolicyDto>> Handle(GetEffectivePolicies request, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(u => u.Id == request.UserId, ct))
        {
            throw AppException.NotFound("user_not_found");
        }

        var assigned = await (from a in db.PolicyAssignments join p in db.Policies on a.PolicyId equals p.Id where a.UserId == request.UserId select p)
            .AsNoTracking().ToListAsync(ct);
        var defaults = await db.Policies.AsNoTracking().Where(p => p.IsDefault).ToListAsync(ct);
        var viaGroups = await (
            from a in db.PolicyGroupAssignments
            join m in db.DirectoryGroupMembers on a.GroupId equals m.GroupId
            join p in db.Policies on a.PolicyId equals p.Id
            join g in db.DirectoryGroups on a.GroupId equals g.Id
            where m.UserId == request.UserId && p.Type == a.Type
            orderby a.Rank
            select new { Policy = p, Group = g.DisplayName }).AsNoTracking().ToListAsync(ct);
        return PolicySettingsSchemas.Types.Keys.Select(type =>
        {
            var mine = assigned.FirstOrDefault(p => p.Type == type);
            var group = mine is null ? viaGroups.FirstOrDefault(v => v.Policy.Type == type) : null;
            var policy = mine ?? group?.Policy ?? defaults.FirstOrDefault(p => p.Type == type);
            return new EffectivePolicyDto(type, policy?.Id, policy?.Name, mine is not null, PolicySettingsSchemas.Effective(type, policy?.Settings),
                mine is not null ? "direct" : group is not null ? "group" : "default", group?.Group);
        }).ToList();
    }
}
