using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using BlueID.AspNetCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace BlueChat.Infrastructure.Identity;

/// <summary>
/// Revocations of contract 7.5 shared by every API and Gateway node through Valkey (the package's default is one process's
/// memory). Users and sessions are kept for the retention (longer than any access token); a tenant until it resumes.
/// </summary>
public sealed class ValkeyRevocations(IConnectionMultiplexer valkey, IOptions<BlueIdOptions> options) : IBlueIdRevocations
{
    private static RedisKey User(string sub) => "bc:revoked:user:" + sub;

    private static RedisKey Session(string sid) => "bc:revoked:sid:" + sid;

    private static RedisKey Tenant(string tid) => "bc:revoked:tenant:" + tid;

    private static string Value(string reason, DateTimeOffset toe) => toe.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) + "|" + reason;

    private TimeSpan Retention => options.Value.RevocationRetention;

    public async Task RevokeUserAsync(string tid, string sub, DateTimeOffset toe, string reason, CancellationToken ct)
    {
        var db = valkey.GetDatabase();
        // Keep the latest time of event: a token issued before it is refused.
        var current = Parse(await db.StringGetAsync(User(sub)));
        if (current is null || current.Toe <= toe)
        {
            await db.StringSetAsync(User(sub), Value(reason, toe), Retention);
        }
    }

    public async Task RevokeSessionsAsync(IEnumerable<string> sids, DateTimeOffset toe, string reason, CancellationToken ct)
    {
        var db = valkey.GetDatabase();
        foreach (var sid in sids)
        {
            await db.StringSetAsync(Session(sid), Value(reason, toe), Retention);
        }
    }

    public Task SuspendTenantAsync(string tid, DateTimeOffset toe, CancellationToken ct) =>
        valkey.GetDatabase().StringSetAsync(Tenant(tid), Value("tenant_suspended", toe));

    public Task ResumeTenantAsync(string tid, CancellationToken ct) => valkey.GetDatabase().KeyDeleteAsync(Tenant(tid));

    public async Task<Revocation?> CheckAsync(ClaimsPrincipal token, CancellationToken ct)
    {
        var tid = token.FindFirst("tid")?.Value;
        var sid = token.FindFirst("sid")?.Value;
        var sub = token.FindFirst("sub")?.Value;
        var values = await valkey.GetDatabase().StringGetAsync([
            tid is null ? "bc:revoked:none" : Tenant(tid),
            sid is null ? "bc:revoked:none" : Session(sid),
            sub is null ? "bc:revoked:none" : User(sub),
        ]);
        if (Parse(values[0]) is { } tenant)
        {
            return tenant;
        }

        if (Parse(values[1]) is { } session)
        {
            return session;
        }

        // Contract 7.5: tokens issued at or before the event's time of event are refused.
        return Parse(values[2]) is { } user && long.TryParse(token.FindFirst("iat")?.Value, CultureInfo.InvariantCulture, out var iat)
               && DateTimeOffset.FromUnixTimeSeconds(iat) <= user.Toe
            ? user
            : null;
    }

    private static Revocation? Parse(RedisValue value)
    {
        if (value.IsNullOrEmpty)
        {
            return null;
        }

        var text = value.ToString();
        var bar = text.IndexOf('|', StringComparison.Ordinal);
        return bar > 0 && long.TryParse(text.AsSpan(0, bar), CultureInfo.InvariantCulture, out var seconds)
            ? new Revocation(text[(bar + 1)..], DateTimeOffset.FromUnixTimeSeconds(seconds))
            : null;
    }
}

/// <summary>Event de-duplication (jti, 7 days) and the last bid_seq per subject (contract 7.1), shared by the API nodes.</summary>
public sealed class ValkeyEventStore(IConnectionMultiplexer valkey) : IBlueIdEventStore
{
    private static readonly TimeSpan JtiRetention = TimeSpan.FromDays(7);

    public Task<bool> SeenAsync(string jti, CancellationToken ct) => valkey.GetDatabase().KeyExistsAsync("bc:blueid:jti:" + jti);

    public async Task<long> LastSeqAsync(string subjectType, string subjectId, CancellationToken ct) =>
        (long?)await valkey.GetDatabase().StringGetAsync($"bc:blueid:seq:{subjectType}:{subjectId}") ?? 0;

    public async Task MarkAsync(string jti, string subjectType, string subjectId, long seq, CancellationToken ct)
    {
        var db = valkey.GetDatabase();
        await db.StringSetAsync("bc:blueid:jti:" + jti, "1", JtiRetention);
        // Only ever forward: an older sequence number arriving late does not move it back.
        await db.ScriptEvaluateAsync(
            "local v = tonumber(redis.call('GET', KEYS[1]) or '0') if tonumber(ARGV[1]) > v then redis.call('SET', KEYS[1], ARGV[1]) end return 0",
            [(RedisKey)$"bc:blueid:seq:{subjectType}:{subjectId}"], [seq]);
    }
}

/// <summary>
/// BlueChat's reaction to BlueID security events (contract 7.2, 7.5), after the package recorded the revocation: the user
/// copy and tenant follow BlueID's state, web sessions of the person end, and open WebSocket connections close.
/// Idempotent: BlueID delivers at least once.
/// </summary>
public sealed class BlueChatEventHandler(BlueChatDbContext db, SessionRecords sessions, IConnectionMultiplexer valkey, TimeProvider clock,
    DirectorySync directory, AppTabTokens tabTokens, ExternalAccess externalAccess, ILogger<BlueChatEventHandler> log) : IBlueIdEventHandler
{
    public async Task HandleAsync(BlueIdEvent e, CancellationToken ct)
    {
        await ReactAsync(e, ct);
        // Every change of a person (created, renamed, moved, locked, deleted…) or of a group reaches the directory copy (D83, D86).
        if ((e.Type.StartsWith("user.", StringComparison.Ordinal) && e.Type is not "user.sessions_revoked" and not "user.credentials_changed")
            || e.Type.StartsWith("group.", StringComparison.Ordinal)
            // Contract 1.89: guests may or may not see what is in the organisation's collaboration groups any more.
            || e.Type is "tenant.collaboration_groups_changed")
        {
            await directory.SyncTenantAsync(e.TenantId, ct);
        }
    }

    private async Task ReactAsync(BlueIdEvent e, CancellationToken ct)
    {
        switch (e.Type)
        {
            case "user.disabled":
                await EndUserAsync(e, UserStatus.Locked, "account_locked", ct);
                break;
            case "user.deleted":
                await EndUserAsync(e, UserStatus.Deleted, "account_deleted", ct);
                break;
            case "user.enabled":
            case "user.restored":
                await SetUserStatusAsync(e, UserStatus.Active, ct);
                break;
            case "user.credentials_changed" when Text(e.Payload, "kind") == "password":
                await EndUserAsync(e, status: null, "password_changed", ct);
                break;
            case "user.sessions_revoked":
                if (e.Payload.ValueKind == JsonValueKind.Object && e.Payload.TryGetProperty("sessionIds", out var ids) && ids.ValueKind == JsonValueKind.Array)
                {
                    var user = await UserAsync(e, ct);
                    foreach (var sid in ids.EnumerateArray().Select(id => id.GetString()).OfType<string>())
                    {
                        await sessions.EndBlueIdSessionAsync(sid);
                        if (user is not null)
                        {
                            await ConnectionKicks.PublishAsync(valkey, new UserControl(user.TenantId, user.Id, "session_revoked", sid));
                        }
                    }
                }
                else
                {
                    await EndUserAsync(e, status: null, "sessions_revoked", ct);
                }

                break;
            case "tenant.suspended":
                await SetTenantStatusAsync(e, TenantStatus.Suspended, kick: true, ct);
                break;
            case "tenant.resumed":
                await SetTenantStatusAsync(e, TenantStatus.Active, kick: false, ct);
                break;
            case "app.preauthorization_changed" when Text(e.Payload, "clientId") is { } clientId:
                // Contract 9.1: tab tokens this node keeps for the app go (others expire within 15 minutes).
                tabTokens.Forget(clientId);
                break;
            case "tenant.cross_tenant_changed":
                // Contract 4.6: what organisations allow each other is read again (D88).
                externalAccess.Forget();
                break;
            case "tenant.deleted":
                // Contract 7.2 (1.18): every piece of the tenant's data goes; TenantPurgeWorker does it in the background.
                await SetTenantStatusAsync(e, TenantStatus.Deleting, kick: true, ct);
                break;
        }
    }

    private async Task EndUserAsync(BlueIdEvent e, UserStatus? status, string reason, CancellationToken ct)
    {
        await sessions.EndUserSessionsAsync(e.TenantId, e.SubjectId);
        var user = await UserAsync(e, ct);
        if (user is null)
        {
            return;
        }

        if (status is { } next && user.Status != next)
        {
            user.Status = next;
            user.UpdatedFromBlueIdAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }

        await ConnectionKicks.PublishAsync(valkey, new UserControl(user.TenantId, user.Id, reason));
        log.LogInformation("BlueID ended access of user {UserId}: {Reason}", user.Id, reason);
    }

    private async Task SetUserStatusAsync(BlueIdEvent e, UserStatus status, CancellationToken ct)
    {
        if (await UserAsync(e, ct) is { } user && user.Status != status)
        {
            user.Status = status;
            user.UpdatedFromBlueIdAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task SetTenantStatusAsync(BlueIdEvent e, TenantStatus status, bool kick, CancellationToken ct)
    {
        var tenant = await db.Tenants.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.BlueIdTenantId == e.TenantId && t.DeletedAt == null, ct);
        if (tenant is null)
        {
            return;
        }

        // A tenant being deleted never comes back (no tenant.resumed follows tenant.deleted).
        if (tenant.Status != status && tenant.Status != TenantStatus.Deleting)
        {
            tenant.Status = status;
            await db.SaveChangesAsync(ct);
        }

        if (kick)
        {
            await ConnectionKicks.PublishAsync(valkey, new UserControl(tenant.Id, Guid.Empty, "tenant_suspended"));
        }
    }

    private async Task<UserCache?> UserAsync(BlueIdEvent e, CancellationToken ct)
    {
        var tenantId = await db.Tenants.IgnoreQueryFilters().Where(t => t.BlueIdTenantId == e.TenantId && t.DeletedAt == null)
            .Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        return tenantId is null
            ? null
            : await db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.TenantId == tenantId && u.BlueIdUserId == e.SubjectId && u.DeletedAt == null, ct);
    }

    private static string? Text(JsonElement payload, string name) =>
        payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>Contract 7.7: what BlueChat holds for a BlueID tenant (BlueID's platform operators ask before deleting one).</summary>
public sealed class BlueChatTenantStatus(BlueChatDbContext db) : IBlueIdTenantStatusProvider
{
    public async Task<BlueIdTenantStatus> GetAsync(string tenantId, CancellationToken ct)
    {
        var tenant = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.BlueIdTenantId == tenantId && t.DeletedAt == null && t.Status != TenantStatus.Deleting)
            .Select(t => (Guid?)t.Id).FirstOrDefaultAsync(ct);
        if (tenant is null)
        {
            return new BlueIdTenantStatus(false);
        }

        var users = await db.Users.IgnoreQueryFilters().LongCountAsync(u => u.TenantId == tenant && u.DeletedAt == null && u.Status == UserStatus.Active, ct);
        var bytes = await db.Files.IgnoreQueryFilters().Where(f => f.TenantId == tenant && f.DeletedAt == null).SumAsync(f => (long?)f.Size, ct) ?? 0;
        return new BlueIdTenantStatus(true, users, bytes);
    }
}
