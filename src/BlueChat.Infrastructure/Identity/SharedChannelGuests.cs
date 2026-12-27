using System.Security.Claims;
using System.Text.RegularExpressions;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Identity;

/// <summary>
/// Cross-tenant shared channels (T-073, docs/00 D92): a person of another organisation works in the host organisation's shared channel with
/// their own BlueID account. Their client names the host in <see cref="Header"/>; the request then acts as their stand-in there (a channel
/// member), only on the channel's posts, and only while both organisations allow direct connect (BlueID contract 4.6). The channel and
/// everything in it stay in the host organisation.
/// </summary>
public static partial class SharedChannelGuests
{
    public const string Header = "X-BlueChat-Host";

    /// <summary>The channel's posts, replies, reactions and read position — nothing else of the host organisation.</summary>
    [GeneratedRegex(@"^/api/v1/teams/[0-9a-fA-F-]{36}/channels/[0-9a-fA-F-]{36}/posts(/[^/]+)*/?$")]
    private static partial Regex Paths();

    /// <summary>The channel's people, to read (names of who wrote what).</summary>
    [GeneratedRegex(@"^/api/v1/teams/[0-9a-fA-F-]{36}/channels/[0-9a-fA-F-]{36}/members/?$")]
    private static partial Regex Members();

    /// <summary>The channel's files (T-073): its list; uploading one for the channel (tus create, offset, append — the controller
    /// refuses any other target); reading a file, which its own rules limit to what the person may see.</summary>
    [GeneratedRegex(@"^/api/v1/teams/[0-9a-fA-F-]{36}/channels/[0-9a-fA-F-]{36}/files/?$")]
    private static partial Regex ChannelFiles();

    [GeneratedRegex(@"^/api/v1/files(/[0-9a-fA-F-]{36}(/content)?)?/?$")]
    private static partial Regex Files();

    /// <summary>A meeting of the channel, once joined from its post: the room's ticket (the media node does the rest) and the
    /// connection's quality reports — not ending, inviting or moderating.</summary>
    [GeneratedRegex(@"^/api/v1/calls/[0-9a-fA-F-]{36}/(ticket|quality|decline)/?$")]
    private static partial Regex Calls();

    /// <summary>The chat of a meeting they are in (T-1015) or accepted (T-1018): read and write there.</summary>
    [GeneratedRegex(@"^/api/v1/(calls|meetings)/[0-9a-fA-F-]{36}/outsider-chat/?$")]
    private static partial Regex CallChat();

    /// <summary>The live town hall they are in (T-1020): rewinding it.</summary>
    [GeneratedRegex(@"^/api/v1/calls/[0-9a-fA-F-]{36}/rewind(/[0-9]{1,6}/[A-Za-z0-9_.-]{1,130})?/?$")]
    private static partial Regex Rewind();

    [GeneratedRegex(@"^/api/v1/calls/[0-9a-fA-F-]{36}/?$")]
    private static partial Regex Call();

    /// <summary>A scheduled meeting they are invited to (T-239): read it, answer it, and start or join its call in its chat.</summary>
    [GeneratedRegex(@"^/api/v1/meetings/[0-9a-fA-F-]{36}/?$")]
    private static partial Regex Meeting();

    [GeneratedRegex(@"^/api/v1/meetings/[0-9a-fA-F-]{36}/response/?$")]
    private static partial Regex MeetingResponse();

    [GeneratedRegex(@"^/api/v1/chats/[0-9a-fA-F-]{36}/calls/?$")]
    private static partial Regex ChatCall();

    /// <summary>A call's own routes, and a scheduled meeting's: also open to a person of an external chat or meeting (external access, not
    /// direct connect, T-239).</summary>
    public static bool IsCallPath(string method, PathString path) => path.Value is { } value
        && ((HttpMethods.IsPost(method) && (Calls().IsMatch(value) || MeetingResponse().IsMatch(value) || ChatCall().IsMatch(value) || CallChat().IsMatch(value)))
            || (HttpMethods.IsGet(method) && (Call().IsMatch(value) || Rewind().IsMatch(value) || Meeting().IsMatch(value) || CallChat().IsMatch(value))));

    /// <summary>The invited owner of a team of their organisation answers the invite, choosing one of their teams there.</summary>
    [GeneratedRegex(@"^/api/v1/teams/[0-9a-fA-F-]{36}/channels/[0-9a-fA-F-]{36}/external-shares/[0-9a-fA-F-]{36}/(accept|decline)/?$")]
    private static partial Regex ShareAnswers();

    /// <summary>Their own activity there (mentions and replies in the channel): read it and mark it read.</summary>
    [GeneratedRegex(@"^/api/v1/activity(/[0-9a-fA-F-]{36}/(read|unread)|/channels/[0-9a-fA-F-]{36}/read)?/?$")]
    private static partial Regex Activity();

    public static bool Allows(string method, PathString path) => path.Value is { } value
        && ((Paths().IsMatch(value) && !value.Contains("/files", StringComparison.Ordinal)) || (HttpMethods.IsGet(method) && Members().IsMatch(value))
            || (Activity().IsMatch(value) && (HttpMethods.IsGet(method) ? value.TrimEnd('/') == "/api/v1/activity" : HttpMethods.IsPost(method)))
            || (HttpMethods.IsGet(method) && ChannelFiles().IsMatch(value))
            || IsCallPath(method, path)
            || (HttpMethods.IsPost(method) && ShareAnswers().IsMatch(value))
            || (Files().IsMatch(value) && FileMethodAllowed(method, value.TrimEnd('/'))));

    private static bool FileMethodAllowed(string method, string path) =>
        path == "/api/v1/files" ? HttpMethods.IsPost(method) || HttpMethods.IsOptions(method)
        : path.EndsWith("/content", StringComparison.Ordinal) ? HttpMethods.IsGet(method)
        : HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsPatch(method);

    /// <summary>Stand-ins among <paramref name="userIds"/> and the person each stands for: their own account in their own organisation.</summary>
    public static async Task<IReadOnlyDictionary<Guid, (Guid TenantId, Guid UserId)>> HomesAsync(BlueChatDbContext db, IReadOnlyCollection<Guid> userIds,
        CancellationToken ct)
    {
        var standIns = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => userIds.Contains(u.Id) && u.ExternalTenantId != null)
            .Select(u => new { u.Id, u.BlueIdUserId, Home = u.ExternalTenantId!.Value }).ToListAsync(ct);
        if (standIns.Count == 0)
        {
            return new Dictionary<Guid, (Guid, Guid)>();
        }

        var subjects = standIns.Select(s => s.BlueIdUserId).ToList();
        var homes = standIns.Select(s => s.Home).Distinct().ToList();
        var people = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .Where(u => homes.Contains(u.TenantId) && subjects.Contains(u.BlueIdUserId) && u.ExternalTenantId == null && u.DeletedAt == null)
            .Select(u => new { u.Id, u.TenantId, u.BlueIdUserId }).ToListAsync(ct);
        return standIns.Select(s => (s.Id, Person: people.FirstOrDefault(p => p.TenantId == s.Home && p.BlueIdUserId == s.BlueIdUserId)))
            .Where(pair => pair.Person is not null).ToDictionary(pair => pair.Id, pair => (pair.Person!.TenantId, pair.Person.Id));
    }

    public static Guid? Host(HttpContext ctx) => ctx.Request.Headers[Header].FirstOrDefault() is { } value && Guid.TryParse(value, out var host) ? host : null;
}

public sealed class SharedChannelGuestIdentity(BlueChatDbContext db, ExternalAccess access, JobIdentity identity, Tenancy.ITenantContext tenantContext,
    TimeProvider clock)
{
    /// <param name="call">The request is one of a call's own routes: external access (chat, T-239) is enough there; everything else of a
    /// shared channel needs direct connect.</param>
    public async Task<bool> ResolveAsync(ClaimsPrincipal principal, Guid hostTenantId, bool call, CancellationToken ct)
    {
        var sub = principal.FindFirstValue(BlueIdClaims.Subject);
        var tid = principal.FindFirstValue(BlueIdClaims.Tenant);
        if (sub is null || tid is null || !BlueIdClaims.IsUserToken(principal) || BlueIdClaims.IsGuest(principal))
        {
            return false;
        }

        var tenants = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
            .Where(t => (t.Id == hostTenantId || t.BlueIdTenantId == tid) && t.DeletedAt == null && t.Status == TenantStatus.Active)
            .Select(t => new { t.Id, t.BlueIdTenantId }).ToListAsync(ct);
        var host = tenants.FirstOrDefault(t => t.Id == hostTenantId);
        var home = tenants.FirstOrDefault(t => t.BlueIdTenantId == tid);
        if (host is null || home is null || host.Id == home.Id)
        {
            return false;
        }

        var between = await access.BetweenAsync(host.BlueIdTenantId, tid, ct);
        if (between?.DirectInbound != true && !(call && between?.ExternalInbound == true))
        {
            return false;
        }

        // Channels shared with their teams at home follow the teams they are in now (T-073); this unit of work is the host's.
        tenantContext.Set(host.Id, null);
        var standIn = await ExternalTeamShares.SyncAsync(db, host.Id, home.Id, sub, clock.GetUtcNow(), ct);
        return standIn is { } id && await identity.ActAsAsync(host.Id, id, ct) == ResolveFailure.None;
    }
}
