using System.Globalization;
using System.Net;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Activity;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Mail;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Application.Features.Teams;

/// <summary>
/// Team expiration (T-741). Microsoft Learn "Microsoft 365 group expiration policy" (updated 2026-03-13): "The group lifetime is specified in
/// days and can be set to 180, 365 or to a custom value"; "The custom value has to be at least 30 days"; "expiration is turned off by
/// default"; owners are told "30 days before", "15 days before expiration" and "the day before"; "Groups that are actively in use are renewed
/// automatically around 35 days before the group expires"; an expired group "is 'soft-deleted' which means it can still be recovered for up to
/// 30 days" ("This includes archived teams"). Microsoft Learn "Team expiration and renewal" (updated 2026-10-07): "any team that has at least
/// one channel visit from any team member before its expiration date is automatically renewed"; owners "select Renew now in team settings".
/// The policy covers every team of the organisation (BlueChat has no "selected groups" choice). Turning it on never makes a team expire
/// sooner than 35 days later (BlueChat's own rule, so no team disappears the day the policy starts).
/// </summary>
public static class TeamExpiry
{
    public const int MinimumDays = 30;
    public const int MaximumDays = 3650;
    public static readonly TimeSpan AutoRenewWithin = TimeSpan.FromDays(35);
    public static readonly int[] NoticeDays = [30, 15, 1];

    public static DateTimeOffset? ExpiresAt(Team team, int? lifetimeDays, DateTimeOffset? since)
    {
        // A collaboration group has its own lifetime in BlueID (D156).
        if (lifetimeDays is not { } days || team.BlueIdGroupId is not null)
        {
            return null;
        }

        var due = (team.RenewedAt ?? team.CreatedAt) + TimeSpan.FromDays(days);
        var floor = (since ?? team.CreatedAt) + AutoRenewWithin;
        return due > floor ? due : floor;
    }

    public static async Task<(int? Days, DateTimeOffset? Since)> PolicyAsync(BlueChatDbContext db, Guid tenantId, CancellationToken ct) =>
        await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(tenant => tenant.Id == tenantId)
            .Select(tenant => new ValueTuple<int?, DateTimeOffset?>(tenant.TeamLifetimeDays, tenant.TeamLifetimeSince)).FirstOrDefaultAsync(ct);

    /// <summary>A member opened one of the team's channels: a team within 35 days of expiry is renewed.</summary>
    public static async Task RenewOnVisitAsync(BlueChatDbContext db, Guid tenantId, Guid teamId, DateTimeOffset now, CancellationToken ct)
    {
        var (days, since) = await PolicyAsync(db, tenantId, ct);
        if (days is null)
        {
            return;
        }

        var team = await db.Teams.FirstOrDefaultAsync(item => item.Id == teamId, ct);
        if (team is not null && ExpiresAt(team, days, since) - now <= AutoRenewWithin)
        {
            team.RenewedAt = now;
            team.ExpiryNoticeDays = null;
            await db.SaveChangesAsync(ct);
        }
    }
}

public sealed record TeamExpirationPolicyDto(int? LifetimeDays);

public sealed record GetTeamExpirationPolicy : IRequest<TeamExpirationPolicyDto>;

public sealed record SetTeamExpirationPolicy(int? LifetimeDays) : IRequest<TeamExpirationPolicyDto>;

public sealed class SetTeamExpirationPolicyValidator : AbstractValidator<SetTeamExpirationPolicy>
{
    public SetTeamExpirationPolicyValidator() => RuleFor(request => request.LifetimeDays).InclusiveBetween(TeamExpiry.MinimumDays, TeamExpiry.MaximumDays)
        .When(request => request.LifetimeDays is not null);
}

public sealed class GetTeamExpirationPolicyHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetTeamExpirationPolicy, TeamExpirationPolicyDto>
{
    public async Task<TeamExpirationPolicyDto> Handle(GetTeamExpirationPolicy request, CancellationToken ct) =>
        new((await TeamExpiry.PolicyAsync(db, currentUser.TenantId, ct)).Days);
}

public sealed class SetTeamExpirationPolicyHandler(BlueChatDbContext db, ICurrentUser currentUser, AuditWriter audit, TimeProvider clock)
    : IRequestHandler<SetTeamExpirationPolicy, TeamExpirationPolicyDto>
{
    public async Task<TeamExpirationPolicyDto> Handle(SetTeamExpirationPolicy request, CancellationToken ct)
    {
        var tenant = await db.Tenants.IgnoreQueryFilters().SingleAsync(item => item.Id == currentUser.TenantId, ct);
        var before = tenant.TeamLifetimeDays;
        if (before != request.LifetimeDays)
        {
            tenant.TeamLifetimeSince = request.LifetimeDays is null ? null : tenant.TeamLifetimeSince ?? clock.GetUtcNow();
            tenant.TeamLifetimeDays = request.LifetimeDays;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(new AuditEntry("teams.expiration", AuditResult.Success, currentUser.TenantId, currentUser.UserId, Entity: "tenant",
                EntityId: tenant.Id.ToString(), OldValueJson: JsonSerializer.Serialize(new { lifetimeDays = before }),
                NewValueJson: JsonSerializer.Serialize(new { lifetimeDays = request.LifetimeDays })), ct);
        }

        return new TeamExpirationPolicyDto(tenant.TeamLifetimeDays);
    }
}

/// <summary>"Renew now" (T-741): an owner starts the team's lifetime again.</summary>
public sealed record RenewTeam(Guid TeamId) : IRequest<TeamDto>;

public sealed class RenewTeamValidator : AbstractValidator<RenewTeam>
{
    public RenewTeamValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

public sealed class RenewTeamHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access, TimeProvider clock) : IRequestHandler<RenewTeam, TeamDto>
{
    public async Task<TeamDto> Handle(RenewTeam request, CancellationToken ct)
    {
        var (team, member) = await access.RequireOwnerAsync(request.TeamId, ct);
        if ((await TeamExpiry.PolicyAsync(db, currentUser.TenantId, ct)).Days is null)
        {
            throw AppException.BadRequest("team_expiration_off");
        }

        var tracked = await db.Teams.SingleAsync(item => item.Id == team.Id, ct);
        tracked.RenewedAt = clock.GetUtcNow();
        tracked.ExpiryNoticeDays = null;
        await db.SaveChangesAsync(ct);
        await access.PublishAsync(team.Id, null, ct);
        return await access.ToDtoAsync(tracked, member.Role, ct);
    }
}

/// <summary>
/// Tells owners of teams about to expire (30, 15 and 1 days ahead) and soft deletes the teams whose lifetime ran out; admins restore them
/// within 30 days. Teams are claimed with SKIP LOCKED, so several API nodes can run it.
/// </summary>
public sealed class TeamExpirySweep(BlueChatDbContext db, IServiceScopeFactory scopes, TimeProvider clock)
{
    public const int BatchSize = 100;

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var tenants = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(tenant => tenant.DeletedAt == null && tenant.TeamLifetimeDays != null)
            .Select(tenant => new { tenant.Id, Days = tenant.TeamLifetimeDays!.Value, tenant.TeamLifetimeSince }).ToListAsync(ct);
        var handled = 0;
        foreach (var tenant in tenants)
        {
            // Only teams that may need something now: at most 30 days before the earliest possible expiry.
            var edge = now - TimeSpan.FromDays(tenant.Days - TeamExpiry.NoticeDays[0]);
            var candidates = await db.Teams.IgnoreQueryFilters().AsNoTracking()
                .Where(team => team.TenantId == tenant.Id && team.DeletedAt == null && team.BlueIdGroupId == null && (team.RenewedAt ?? team.CreatedAt) <= edge)
                .OrderBy(team => team.RenewedAt ?? team.CreatedAt).Select(team => team.Id).Take(BatchSize).ToListAsync(ct);
            foreach (var teamId in candidates)
            {
                await using var scope = scopes.CreateAsyncScope();
                var one = scope.ServiceProvider.GetRequiredService<TeamExpiryStep>();
                handled += await one.RunAsync(tenant.Id, teamId, tenant.Days, tenant.TeamLifetimeSince, now, ct) ? 1 : 0;
            }
        }

        return handled;
    }
}

/// <summary>One team of <see cref="TeamExpirySweep"/>, in its own scope (the job acts as one of the team's people).</summary>
public sealed class TeamExpiryStep(BlueChatDbContext db, JobIdentity identity, ActivityFeed activity, IUserEventPublisher events, AuditWriter audit,
    BcSettings settings, TimeProvider clock, ILogger<TeamExpiryStep> log)
{
    public async Task<bool> RunAsync(Guid tenantId, Guid teamId, int days, DateTimeOffset? since, DateTimeOffset now, CancellationToken ct)
    {
        var people = await db.TeamMembers.IgnoreQueryFilters().AsNoTracking().Where(member => member.TenantId == tenantId && member.TeamId == teamId && member.DeletedAt == null)
            .Select(member => new { member.UserId, member.Role }).ToListAsync(ct);
        var owners = people.Where(member => member.Role == TeamMemberRole.Owner).Select(member => member.UserId).ToList();
        var actor = owners.Concat(people.Select(member => member.UserId)).Cast<Guid?>().FirstOrDefault();
        if (actor is { } acting && await identity.ActAsAsync(tenantId, acting, ct) != ResolveFailure.None)
        {
            actor = null;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var team = (await db.Teams.FromSql($"""
                SELECT * FROM team.teams WHERE id = {teamId} AND tenant_id = {tenantId} AND deleted_at IS NULL FOR UPDATE SKIP LOCKED
                """).IgnoreQueryFilters().ToListAsync(ct)).FirstOrDefault();
        if (team is null || TeamExpiry.ExpiresAt(team, days, since) is not { } expires)
        {
            return false;
        }

        var changed = false;
        if (expires <= now)
        {
            // "If the team owner doesn't renew the team and there's no further activity", it is soft deleted.
            team.DeletedAt = now;
            changed = true;
        }
        else
        {
            var left = (int)Math.Ceiling((expires - now).TotalDays);
            var due = TeamExpiry.NoticeDays.Where(notice => left <= notice).DefaultIfEmpty(0).Min();
            if (due > 0 && (team.ExpiryNoticeDays is null || due < team.ExpiryNoticeDays) && actor is not null)
            {
                team.ExpiryNoticeDays = due;
                foreach (var owner in owners)
                {
                    activity.TeamExpiring(owner, team.Id, left);
                }

                changed = true;
            }
        }

        if (!changed)
        {
            return false;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        if (team.DeletedAt is not null)
        {
            await audit.WriteAsync(new AuditEntry("team.expired", AuditResult.Success, tenantId, Actor: "system", Entity: "team", EntityId: team.Id.ToString()), ct);
            var payload = JsonSerializer.SerializeToElement(new { teamId = team.Id });
            await events.PublishManyAsync(people.Select(member => new UserEvent(Guid.CreateVersion7(), tenantId, member.UserId, "team.changed", payload, now)).ToList(), ct);
        }
        else
        {
            await activity.PublishAsync(ct);
            await MailAsync(tenantId, team, owners, expires, ct);
        }

        return true;
    }

    /// <summary>"If the group was created via Teams, the group owner will receive an email and a notification to renew through the activity section."
    /// (Microsoft Learn "Microsoft 365 group expiration policy", updated 2026-03-13, read 2026-12-27.) A mail that does not go is logged: the
    /// notification is there.</summary>
    private async Task MailAsync(Guid tenantId, Team team, List<Guid> owners, DateTimeOffset expires, CancellationToken ct)
    {
        if (settings.Smtp is null)
        {
            return;
        }

        var people = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(user => user.TenantId == tenantId && owners.Contains(user.Id)
                && user.DeletedAt == null && user.Status == UserStatus.Active && user.Email != null && user.Email != "")
            .Select(user => new
            {
                user.Id, user.Email,
                Settings = db.UserSettings.IgnoreQueryFilters().Where(item => item.TenantId == tenantId && item.UserId == user.Id && item.DeletedAt == null)
                    .Select(item => item.Settings).FirstOrDefault(),
            }).ToListAsync(ct);
        var usual = await db.Tenants.IgnoreQueryFilters().AsNoTracking().Where(tenant => tenant.Id == tenantId).Select(tenant => tenant.DefaultLocale).FirstOrDefaultAsync(ct) ?? "en";
        var url = $"{settings.WebUrl}/teams?team={team.Id}";
        foreach (var owner in people)
        {
            var culture = CultureInfo.GetCultureInfo(MissedDigest.Language(owner.Settings) ?? usual);
            string Say(string key) => string.Format(culture, JsonStringLocalizerFactory.Get(key, culture), team.Name, expires.ToString("D", culture));
            var body = Say("team.expiryMail.body");
            try
            {
                await new SmtpSender(settings.Smtp, clock).SendAsync(new MailMessage(owner.Email!, Say("team.expiryMail.subject"), $"{body}\r\n\r\n{url}\r\n",
                    $"<!doctype html><html><body style=\"font-family:system-ui,sans-serif\"><p>{WebUtility.HtmlEncode(body)}</p>"
                    + $"<p><a href=\"{WebUtility.HtmlEncode(url)}\">{WebUtility.HtmlEncode(Say("team.expiryMail.open"))}</a></p></body></html>"), ct);
            }
            catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.LogWarning(error, "The expiry mail for team {Team} was not sent to {Owner}", team.Id, owner.Id);
            }
        }
    }
}

/// <summary>Runs <see cref="TeamExpirySweep"/> every half hour in the API process.</summary>
public sealed class TeamExpiryWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<TeamExpiryWorker> log) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<TeamExpirySweep>().RunAsync(stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Team expiry pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
