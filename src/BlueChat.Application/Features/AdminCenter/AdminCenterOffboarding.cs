using System.Text.Json;
using BlueChat.Application.Features.Admin;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace BlueChat.Application.Features.AdminCenter;

public sealed record AdminCenterUserRef(string Id, string DisplayName);

public sealed record AdminCenterStep(string Id, string TitleKey, string Title, string DescriptionKey, string Description, bool DefaultSelected, bool Destructive,
    IReadOnlyList<string> Requires, IReadOnlyList<string> Conflicts, IReadOnlyList<AdminCenterField> Parameters);

public sealed record AdminCenterStepsDto(IReadOnlyList<AdminCenterStep> Steps);

public sealed record AdminCenterStepRun(string Id, JsonElement? Parameters);

public sealed record AdminCenterStepResult(string Id, string Status, string? MessageKey = null, string? Message = null);

public sealed record AdminCenterOffboardingResultDto(IReadOnlyList<AdminCenterStepResult> Results, object? Operation);

public sealed record GetAdminCenterOffboarding(string Subject) : IRequest<AdminCenterStepsDto>;

public sealed record RunAdminCenterOffboarding(string Subject, IReadOnlyList<AdminCenterStepRun> Steps, bool DryRun, Guid? RequestId)
    : IRequest<AdminCenterOffboardingResultDto>;

/// <summary>
/// Someone leaves (contract 6, docs/00 D81): hand the teams they own to other people (their manager by default), and take them out of
/// every team. Both are quick, so they run at once (200, no operation). Messages and files they posted stay where they are.
/// </summary>
internal static class AdminCenterOffboardingSteps
{
    public const string Transfer = "transferTeamOwnership";
    public const string Remove = "removeFromTeams";
    public const string NewOwners = "newOwners";

    public static readonly TimeSpan RememberRequests = TimeSpan.FromHours(24);

    /// <summary>Memberships BlueChat decides: a collaboration group's people are changed in BlueID, whose own offboarding does it (D156).</summary>
    public static IQueryable<TeamMember> Own(BlueChatDbContext db) => db.TeamMembers.Where(m => !db.Teams.Any(t => t.Id == m.TeamId && t.BlueIdGroupId != null));

    public static AdminCenterStepResult Result(string id, string status, string? key = null, params object[] args) =>
        new(id, status, key, key is null ? null : AdminCenterTexts.Text(key, args));
}

public sealed class GetAdminCenterOffboardingHandler(BlueChatDbContext db) : IRequestHandler<GetAdminCenterOffboarding, AdminCenterStepsDto>
{
    public async Task<AdminCenterStepsDto> Handle(GetAdminCenterOffboarding request, CancellationToken ct)
    {
        // Someone who never used BlueChat has nothing here to hand over (P-CHAT-23); running steps for them is still user_not_found.
        if (await AdminCenterCards.FindAsync(db, request.Subject, ct) is not { } user)
        {
            return new AdminCenterStepsDto([]);
        }

        var owned = await AdminCenterOffboardingSteps.Own(db).CountAsync(m => m.UserId == user.Id && m.Role == TeamMemberRole.Owner, ct);
        var teams = await AdminCenterOffboardingSteps.Own(db).CountAsync(m => m.UserId == user.Id, ct);
        var manager = user.ManagerId is { } managerId
            ? await db.Users.AsNoTracking().Where(u => u.Id == managerId).Select(u => new AdminCenterUserRef(u.BlueIdUserId, u.DisplayName)).FirstOrDefaultAsync(ct)
            : null;
        return new AdminCenterStepsDto(
        [
            new(AdminCenterOffboardingSteps.Transfer, "admin_center.off.transfer", AdminCenterTexts.Text("admin_center.off.transfer"),
                "admin_center.off.transfer.help", AdminCenterTexts.Text("admin_center.off.transfer.help", owned), owned > 0, false, [], [],
                [new AdminCenterField(AdminCenterOffboardingSteps.NewOwners, "users", "admin_center.off.new_owners", AdminCenterTexts.Text("admin_center.off.new_owners"),
                    manager is null ? Array.Empty<AdminCenterUserRef>() : new[] { manager }, true)]),
            new(AdminCenterOffboardingSteps.Remove, "admin_center.off.remove", AdminCenterTexts.Text("admin_center.off.remove"),
                "admin_center.off.remove.help", AdminCenterTexts.Text("admin_center.off.remove.help", teams), teams > 0, false, [], [], []),
        ]);
    }
}

public sealed class RunAdminCenterOffboardingHandler(BlueChatDbContext db, IMediator mediator, IConnectionMultiplexer valkey)
    : IRequestHandler<RunAdminCenterOffboarding, AdminCenterOffboardingResultDto>
{
    public async Task<AdminCenterOffboardingResultDto> Handle(RunAdminCenterOffboarding request, CancellationToken ct)
    {
        var user = await AdminCenterCards.FindAsync(db, request.Subject, ct) ?? throw AppException.NotFound("user_not_found");
        if (request.Steps.FirstOrDefault(s => s.Id is not (AdminCenterOffboardingSteps.Transfer or AdminCenterOffboardingSteps.Remove)) is not null)
        {
            throw AppException.NotFound("step_not_found");
        }

        // The same request again within a day gives the same answer and changes nothing (contract 6.2).
        var key = request.RequestId is { } id && !request.DryRun ? $"bc:blueadmin:offboarding:{db.CurrentTenantId:N}:{id:N}" : null;
        var store = valkey.GetDatabase();
        if (key is not null && await store.StringGetAsync(key) is { IsNullOrEmpty: false } earlier)
        {
            return JsonSerializer.Deserialize<AdminCenterOffboardingResultDto>(earlier.ToString(), JsonSerializerOptions.Web)!;
        }

        var results = new List<AdminCenterStepResult>();
        // Hand over first, so the person is still an owner while the new owners are added.
        if (request.Steps.FirstOrDefault(s => s.Id == AdminCenterOffboardingSteps.Transfer) is { } transfer)
        {
            results.Add(await TransferAsync(user, transfer, request.DryRun, ct));
        }

        if (request.Steps.Any(s => s.Id == AdminCenterOffboardingSteps.Remove))
        {
            results.Add(await RemoveAsync(user, request.DryRun, ct));
        }

        var result = new AdminCenterOffboardingResultDto(results, null);
        if (key is not null)
        {
            await store.StringSetAsync(key, JsonSerializer.Serialize(result, JsonSerializerOptions.Web), AdminCenterOffboardingSteps.RememberRequests);
        }

        return result;
    }

    private async Task<AdminCenterStepResult> TransferAsync(UserCache user, AdminCenterStepRun step, bool dryRun, CancellationToken ct)
    {
        const string id = AdminCenterOffboardingSteps.Transfer;
        var subjects = new List<string>();
        if (step.Parameters is { ValueKind: JsonValueKind.Object } parameters && parameters.TryGetProperty(AdminCenterOffboardingSteps.NewOwners, out var list)
            && list.ValueKind == JsonValueKind.Array)
        {
            subjects.AddRange(list.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()
                : e.ValueKind == JsonValueKind.Object && e.TryGetProperty("id", out var sub) ? sub.GetString() : null).OfType<string>());
        }

        var teams = await AdminCenterOffboardingSteps.Own(db).AsNoTracking().Where(m => m.UserId == user.Id && m.Role == TeamMemberRole.Owner).Select(m => m.TeamId).ToListAsync(ct);
        if (teams.Count == 0)
        {
            return AdminCenterOffboardingSteps.Result(id, "SKIPPED", "admin_center.off.no_owned_teams");
        }

        var owners = await db.Users.AsNoTracking().Where(u => subjects.Contains(u.BlueIdUserId) && u.Status == UserStatus.Active && !u.IsGuest)
            .Select(u => u.Id).ToListAsync(ct);
        if (subjects.Count == 0 || owners.Count != subjects.Distinct().Count() || owners.Contains(user.Id))
        {
            return AdminCenterOffboardingSteps.Result(id, dryRun ? "WOULD_FAIL" : "FAILED", "admin_center.off.new_owners_invalid");
        }

        if (dryRun)
        {
            return AdminCenterOffboardingSteps.Result(id, "WOULD_SUCCEED", "admin_center.off.transfer.done", teams.Count);
        }

        var failed = 0;
        foreach (var team in teams)
        {
            try
            {
                foreach (var owner in owners)
                {
                    await mediator.Send(new AdminSetTeamMember(team, owner, TeamMemberRole.Owner), ct);
                }
            }
            catch (AppException)
            {
                failed++; // an archived team, for one: the others go on
            }
        }

        return failed == 0
            ? AdminCenterOffboardingSteps.Result(id, "SUCCEEDED", "admin_center.off.transfer.done", teams.Count)
            : AdminCenterOffboardingSteps.Result(id, "FAILED", "admin_center.off.transfer.partly", teams.Count - failed, teams.Count);
    }

    private async Task<AdminCenterStepResult> RemoveAsync(UserCache user, bool dryRun, CancellationToken ct)
    {
        const string id = AdminCenterOffboardingSteps.Remove;
        var teams = await AdminCenterOffboardingSteps.Own(db).AsNoTracking().Where(m => m.UserId == user.Id).Select(m => m.TeamId).ToListAsync(ct);
        if (teams.Count == 0)
        {
            return AdminCenterOffboardingSteps.Result(id, "SKIPPED", "admin_center.off.no_teams");
        }

        if (dryRun)
        {
            return AdminCenterOffboardingSteps.Result(id, "WOULD_SUCCEED", "admin_center.off.remove.done", teams.Count);
        }

        var failed = 0;
        foreach (var team in teams)
        {
            try
            {
                await mediator.Send(new AdminRemoveTeamMember(team, user.Id), ct);
            }
            catch (AppException)
            {
                failed++;
            }
        }

        return failed == 0
            ? AdminCenterOffboardingSteps.Result(id, "SUCCEEDED", "admin_center.off.remove.done", teams.Count)
            : AdminCenterOffboardingSteps.Result(id, "FAILED", "admin_center.off.remove.partly", teams.Count - failed, teams.Count);
    }
}
