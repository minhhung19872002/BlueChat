using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace BlueChat.TestSupport;

/// <summary>
/// TEST ONLY. A small issuer standing in for BlueID (contract 1.18) in integration tests, the Gateway tests and the
/// manual E2E stack (tools/TestBlueIdRunner): discovery and JWKS; access tokens minted directly (<see cref="Token"/>); and
/// the web's sign-in as BlueChat's BFF does it — authorization code + PKCE S256, private_key_jwt of the client
/// <see cref="ClientId"/>, resource at authorize and token, rotating refresh tokens (a reused one is counted and refused,
/// like BlueID), the served-tenant list and directory (contract 3.4), end-session, and logout tokens for back-channel logout.
/// The user is chosen by <c>login_hint</c> or the <c>test_login</c> cookie on the issuer; there is no login form.
/// </summary>
public sealed class TestBlueId : IAsyncDisposable
{
    public const string LoginCookie = "test_login";

    /// <summary>BlueChat's resource in BlueID dev (contract 3.1): the aud of its access tokens.</summary>
    public const string Audience = "https://api.chat.blue.test";

    /// <summary>BlueChat's first-party client (contract 3.1).</summary>
    public const string ClientId = "bluechat";

    public const string ClientKeyId = "bluechat-test";

    private readonly RSA _rsa = RSA.Create(2048);
    private readonly RsaSecurityKey _key;
    private readonly RSA _clientRsa = RSA.Create(2048);
    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, TestUser> _users = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PendingCode> _codes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, RefreshGrant> _refreshTokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _usedRefreshTokens = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _endSessionHints = new();
    private readonly ConcurrentDictionary<string, string> _servedTenants = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string, string), bool> _externalAccess = new();
    private readonly ConcurrentDictionary<(string, string), bool> _directConnect = new();
    private readonly ConcurrentDictionary<string, (string Id, string Tenant, string Name)> _externalPeople = new(StringComparer.OrdinalIgnoreCase);
    private int _externalLookups;
    private readonly Dictionary<string, List<(long Seq, string Id, JsonObject? User)>> _directory = new(StringComparer.Ordinal);
    private long _directorySeq;
    private readonly ConcurrentDictionary<(string Tenant, string ClientId), byte> _tabApis = new();
    private int _tabExchanges;
    private readonly Dictionary<string, List<(long Seq, string Id, string? Name, string[]? Members)>> _groups = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Tenant, string Group), (string Visibility, string[] Owners)> _collaboration = new();
    private readonly ConcurrentDictionary<string, bool> _closedToGuests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Tenant, string Mail), string> _guests = new();
    private readonly ConcurrentDictionary<string, string> _guestRefusals = new(StringComparer.Ordinal);
    private int _refreshCount;
    private int _refreshReuseCount;

    private TestBlueId(WebApplication app)
    {
        _app = app;
        _key = new RsaSecurityKey(_rsa) { KeyId = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)) };
        ClientKeyFile = Path.Combine(Path.GetTempPath(), $"bluechat-test-client-{Guid.NewGuid():N}.pem");
        File.WriteAllText(ClientKeyFile, _clientRsa.ExportPkcs8PrivateKeyPem());
    }

    /// <summary>Issuer URL without a trailing slash, e.g. http://127.0.0.1:51234.</summary>
    public string Authority { get; private set; } = "";

    public string Issuer => Authority + "/";

    /// <summary>PEM file of BlueChat's client key (BC_BLUEID_KEY_FILE); this issuer knows its public half.</summary>
    public string ClientKeyFile { get; }

    /// <summary>Lifetime of access tokens issued by the sign-in flow (refresh tests shorten it).</summary>
    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Refresh-token grants served.</summary>
    public int RefreshCount => Volatile.Read(ref _refreshCount);

    /// <summary>Refresh tokens presented a second time (BlueID would revoke the whole chain): must stay 0.</summary>
    public int RefreshReuseCount => Volatile.Read(ref _refreshReuseCount);

    /// <summary>id_token_hint values received at end-session.</summary>
    public IReadOnlyCollection<string> EndSessionHints => _endSessionHints;

    public void AddUser(string login, TestUser user) => _users[login] = user;

    /// <summary>The tenant's name: BlueChat reads it from the served-tenant list (<see cref="ServeTenant"/>).</summary>
    public void SetTenantName(string tid, string name) => ServeTenant(tid, name);

    /// <summary>A tenant BlueChat serves (contract 3.4): listed by GET /internal/v1/tenants, its directory readable.</summary>
    public void ServeTenant(string tid, string name) => _servedTenants[tid] = name;

    /// <summary>
    /// External access between two tenants (contract 4.6): both sides allowing it is modelled as one switch for the pair; unset = off
    /// ("chưa đặt = tắt"). <c>GET /directory/v1/crossTenantAccess</c> and <c>external/users/by-address</c> answer from it.
    /// </summary>
    public void SetExternalAccess(string tidA, string tidB, bool allowed)
    {
        _externalAccess[(tidA, tidB)] = allowed;
        _externalAccess[(tidB, tidA)] = allowed;
    }

    /// <summary>Direct connect (cross-tenant shared channels, contract 4.6) between two tenants, one switch for the pair; unset = off.</summary>
    public void SetDirectConnect(string tidA, string tidB, bool allowed)
    {
        _directConnect[(tidA, tidB)] = allowed;
        _directConnect[(tidB, tidA)] = allowed;
    }

    /// <summary>A member BlueID finds by address for other organisations (contract 4.6).</summary>
    public void PutExternalPerson(string address, string tid, string sub, string displayName) => _externalPeople[address] = (sub, tid, displayName);

    /// <summary>crossTenantAccess and by-address calls served.</summary>
    public int ExternalLookups => Volatile.Read(ref _externalLookups);

    /// <summary>Puts a person (contract 8.3 user object, <c>id</c> required) into the directory of <paramref name="tid"/>: a change
    /// the next users/delta round returns.</summary>
    public void PutDirectoryUser(string tid, JsonObject user)
    {
        lock (_directory)
        {
            Changes(tid).Add((++_directorySeq, (string)user["id"]!, (JsonObject)user.DeepClone()));
        }
    }

    /// <summary>The bytes GET /directory/v1/users/{id}/photo gives (contract 8.4), whatever the size; how often it was asked is counted.</summary>
    public void PutPhoto(string tid, string id, byte[] bytes) => _photos[(tid, id)] = bytes;

    public int PhotoReads => Volatile.Read(ref _photoReads);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Tenant, string Id), byte[]> _photos = new();
    private int _photoReads;

    private IResult Photo(HttpContext ctx, string id)
    {
        Interlocked.Increment(ref _photoReads);
        return AppTenant(ctx) is not { } tid ? Results.Unauthorized()
            : _photos.TryGetValue((tid, id), out var bytes) ? Results.Bytes(bytes, "image/png") : Refuse(404, "photo_not_found");
    }

    /// <summary>Deletes a person from the directory of <paramref name="tid"/> (users/delta returns it with <c>@removed</c>).</summary>
    public void RemoveDirectoryUser(string tid, string id)
    {
        lock (_directory)
        {
            Changes(tid).Add((++_directorySeq, id, null));
        }
    }

    /// <summary>Guests invited through POST /directory/v1/guests/invitations, by tenant and address: their sub.</summary>
    public IReadOnlyDictionary<(string Tenant, string Mail), string> Guests => _guests;

    /// <summary>Makes BlueID refuse guest invitations of <paramref name="tid"/> with this code (e.g. guest_invitations_disabled).</summary>
    public void RefuseGuestInvitations(string tid, string code) => _guestRefusals[tid] = code;

    /// <summary>Puts a group into the directory of <paramref name="tid"/> with its whole member list: user ids, or <c>group:&lt;id&gt;</c>
    /// for a nested group. groups/delta returns it with the net <c>membersDelta</c> since the caller's token (contract 8.5).</summary>
    public void PutDirectoryGroup(string tid, string id, string name, params string[] members)
    {
        lock (_directory)
        {
            GroupChanges(tid).Add((++_directorySeq, id, name, members.Distinct(StringComparer.Ordinal).ToArray()));
        }
    }

    /// <summary>Puts a collaboration group (contract 1.84) with its people and owners; giving it again with other owners is a change of the group.</summary>
    public void PutCollaborationGroup(string tid, string id, string name, string[] members, string[] owners, string visibility = "PRIVATE")
    {
        _collaboration[(tid, id)] = (visibility, owners);
        PutDirectoryGroup(tid, id, name, members);
    }

    /// <summary>The organisation's setting for guests in all its collaboration groups (contract 1.89); no group changes with it.</summary>
    public void SetGuestsMayAccessGroups(string tid, bool allowed) => _closedToGuests[tid] = !allowed;

    /// <summary>Deletes a group from the directory of <paramref name="tid"/>.</summary>
    public void RemoveDirectoryGroup(string tid, string id)
    {
        lock (_directory)
        {
            GroupChanges(tid).Add((++_directorySeq, id, null, null));
        }
    }

    /// <summary>Contract 9.1: a token for a tab application's API, no scope sent, pre-authorized by the user's organisation.</summary>
    private IResult TabToken(JsonWebToken subject, string resource, string? scope)
    {
        if (scope is not null)
        {
            return Error("invalid_scope");
        }

        var tid = subject.GetPayloadValue<string>("tid");
        if (!subject.Audiences.Contains(Audience) || !_tabApis.ContainsKey((tid, resource["api://".Length..])))
        {
            return Error("invalid_target");
        }

        Interlocked.Increment(ref _tabExchanges);
        var at = DateTime.UtcNow;
        var token = new JwtSecurityToken(Issuer, resource,
        [
            new Claim("sub", subject.Subject), new Claim("tid", tid), new Claim("scp", "access_as_user"), new Claim("client_id", ClientId),
            new Claim("act", $$"""{"sub":"{{ClientId}}","client_id":"{{ClientId}}"}""", System.IdentityModel.Tokens.Jwt.JsonClaimValueTypes.Json),
            new Claim("idtyp", "user"), new Claim("jti", Guid.NewGuid().ToString("N")),
        ], at.AddSeconds(-5), at.AddMinutes(15), new SigningCredentials(_key, SecurityAlgorithms.RsaSha256));
        token.Header["typ"] = "at+jwt";
        return Results.Json(new Dictionary<string, object>
        {
            ["access_token"] = new JwtSecurityTokenHandler().WriteToken(token), ["token_type"] = "Bearer", ["expires_in"] = 900,
            ["issued_token_type"] = "urn:ietf:params:oauth:token-type:access_token",
        });
    }

    /// <summary>BlueAdmin's resource (BID_RESOURCE_ADMIN in development).</summary>
    public const string AdminResource = "https://api.admin.blue.test";

    /// <summary>Where the BlueAdmin stand-in answers (BlueAdmin contract 2.5): set BC_BLUEADMIN_URL to it.</summary>
    public string AdminUrl => Authority + "/fake-blueadmin";

    private readonly ConcurrentDictionary<string, JsonArray> _tiles = new(StringComparer.Ordinal);
    private int _tileReads;

    /// <summary>The custom tiles BlueAdmin keeps for tenant <paramref name="tid"/> (contract 2.5 items).</summary>
    public void SetTiles(string tid, JsonArray tiles) => _tiles[tid] = tiles;

    /// <summary>BlueAdmin answers 500 while this is set.</summary>
    public bool AdminDown { get; set; }

    /// <summary>Tile lists BlueAdmin served so far (to see BlueChat keeps them).</summary>
    public int TileReads => Volatile.Read(ref _tileReads);

    // BlueID contract 1.38, 3.5: a member's token is exchanged for a BlueAdmin token with launcher.read; a guest gets invalid_grant.
    private IResult LauncherToken(JsonWebToken subject, string? scope)
    {
        if (scope != "launcher.read" || !subject.Audiences.Contains(Audience))
        {
            return Error("invalid_scope");
        }

        if (subject.TryGetPayloadValue<string>("acct", out var acct) && acct == "guest")
        {
            return Error("invalid_grant");
        }

        var at = DateTime.UtcNow;
        var token = new JwtSecurityToken(Issuer, AdminResource,
        [
            new Claim("sub", subject.Subject), new Claim("tid", subject.GetPayloadValue<string>("tid")), new Claim("scp", "launcher.read"),
            new Claim("idtyp", "user"), new Claim("jti", Guid.NewGuid().ToString("N")),
        ], at.AddSeconds(-5), at.AddMinutes(10), new SigningCredentials(_key, SecurityAlgorithms.RsaSha256));
        token.Header["typ"] = "at+jwt";
        return Results.Json(new Dictionary<string, object>
        {
            ["access_token"] = new JwtSecurityTokenHandler().WriteToken(token), ["token_type"] = "Bearer", ["expires_in"] = 600,
            ["issued_token_type"] = "urn:ietf:params:oauth:token-type:access_token",
        });
    }

    private readonly ConcurrentDictionary<string, JsonArray> _messages = new(StringComparer.Ordinal);

    /// <summary>The organisation messages BlueAdmin has for person <paramref name="sub"/> (contract 2.6 items).</summary>
    public void SetMessages(string sub, JsonArray messages) => _messages[sub] = messages;

    /// <summary>Message reads and events BlueAdmin got: "sub GET ?query" and "sub id product event".</summary>
    public ConcurrentQueue<string> MessageCalls { get; } = new();

    // BlueAdmin contract 2.6: a person's messages, and what they did with one.
    private async Task<IResult> AdminMessagesAsync(HttpContext ctx, string? id)
    {
        if (Launcher(ctx, out var jwt) is { } refused)
        {
            return refused;
        }

        if (id is null)
        {
            MessageCalls.Enqueue($"{jwt!.Subject} GET {ctx.Request.QueryString}");
            var items = _messages.TryGetValue(jwt.Subject, out var messages) ? messages.DeepClone() : new JsonArray();
            return Results.Json(new JsonObject { ["items"] = items });
        }

        var body = (await JsonNode.ParseAsync(ctx.Request.Body))!;
        MessageCalls.Enqueue($"{jwt!.Subject} {id} {body["product"]} {body["event"]}");
        return Results.NoContent();
    }

    // BlueAdmin contract 2.5: GET /api/launcher/tiles with a launcher.read token → the tiles of its tid.
    private IResult AdminTiles(HttpContext ctx)
    {
        if (Launcher(ctx, out var jwt) is { } refused)
        {
            return refused;
        }

        Interlocked.Increment(ref _tileReads);
        var items = _tiles.TryGetValue(jwt!.GetPayloadValue<string>("tid"), out var tiles) ? tiles.DeepClone() : new JsonArray();
        return Results.Json(new JsonObject { ["success"] = true, ["data"] = new JsonObject { ["items"] = items } });
    }

    private IResult? Launcher(HttpContext ctx, out JsonWebToken? jwt)
    {
        jwt = null;
        if (AdminDown)
        {
            return Results.StatusCode(500);
        }

        var auth = ctx.Request.Headers.Authorization.FirstOrDefault();
        if (auth is null || !auth.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            return Results.StatusCode(401);
        }

        jwt = new JsonWebToken(auth["Bearer ".Length..]);
        if (!jwt.Audiences.Contains(AdminResource) || !jwt.TryGetPayloadValue<string>("scp", out var scp) || scp != "launcher.read")
        {
            return Results.StatusCode(403);
        }

        return null;
    }

    /// <summary>Contract 9.1: the tenant's admin enabled the API of application <paramref name="clientId"/> and pre-authorized BlueChat.</summary>
    public void PreAuthorizeTabApp(string tid, string clientId) => _tabApis[(tid, clientId)] = 0;

    /// <summary>Takes BlueChat off the application's pre-authorized list: the next exchange is refused (invalid_target).</summary>
    public void RevokeTabApp(string tid, string clientId) => _tabApis.TryRemove((tid, clientId), out _);

    /// <summary>Token Exchanges for tab applications answered so far.</summary>
    public int TabExchangeCount => Volatile.Read(ref _tabExchanges);

    private List<(long Seq, string Id, string? Name, string[]? Members)> GroupChanges(string tid) =>
        _groups.TryGetValue(tid, out var list) ? list : _groups[tid] = [];

    private List<(long Seq, string Id, JsonObject? User)> Changes(string tid) =>
        _directory.TryGetValue(tid, out var list) ? list : _directory[tid] = [];

    public static async Task<TestBlueId> StartAsync(int port = 0, string listenHost = "127.0.0.1", string? publicAuthority = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://{listenHost}:{port}");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var self = new TestBlueId(app);
        app.MapGet("/.well-known/openid-configuration", () => Results.Json(new Dictionary<string, object>
        {
            ["issuer"] = self.Issuer,
            ["authorization_endpoint"] = self.Authority + "/connect/authorize",
            ["token_endpoint"] = self.Authority + "/connect/token",
            ["end_session_endpoint"] = self.Authority + "/connect/endsession",
            ["jwks_uri"] = self.Authority + "/jwks",
            ["response_types_supported"] = new[] { "code" },
            ["response_modes_supported"] = new[] { "query", "form_post" },
            ["grant_types_supported"] = new[] { "authorization_code", "refresh_token", "client_credentials" },
            ["code_challenge_methods_supported"] = new[] { "S256" },
            ["token_endpoint_auth_methods_supported"] = new[] { "private_key_jwt" },
            ["subject_types_supported"] = new[] { "public" },
            ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
            ["scopes_supported"] = new[] { "openid", "profile", "email", "offline_access", "chat.read", "chat.write" },
            ["backchannel_logout_supported"] = true,
            ["backchannel_logout_session_supported"] = true,
        }));
        app.MapGet("/jwks", () =>
        {
            var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(self._rsa.ExportParameters(false)) { KeyId = self._key.KeyId });
            return Results.Json(new { keys = new[] { new { kty = jwk.Kty, use = "sig", alg = "RS256", kid = jwk.Kid, n = jwk.N, e = jwk.E } } });
        });
        app.MapGet("/connect/authorize", (HttpContext ctx) => self.Authorize(ctx));
        // A lambda taking only HttpContext binds as a RequestDelegate, which would drop the IResult: execute it.
        app.MapPost("/connect/token", async ctx => await (await self.TokenAsync(ctx)).ExecuteAsync(ctx));
        app.MapGet("/connect/endsession", (HttpContext ctx) =>
        {
            if (ctx.Request.Query["id_token_hint"].FirstOrDefault() is { Length: > 0 } hint)
            {
                self._endSessionHints.Enqueue(hint);
            }

            var to = ctx.Request.Query["post_logout_redirect_uri"].FirstOrDefault();
            return to is not null && IsLoopback(to) ? Results.Redirect(to) : Results.Text("signed out");
        });
        app.MapGet("/directory/v1/users/delta", (HttpContext ctx) => self.UsersDelta(ctx));
        app.MapGet("/directory/v1/users/{id}/photo", (HttpContext ctx, string id) => self.Photo(ctx, id));
        app.MapGet("/directory/v1/groups/delta", (HttpContext ctx) => self.GroupsDelta(ctx));
        app.MapGet("/directory/v1/groups", (HttpContext ctx) => self.CollaborationGroups(ctx));
        app.MapGet("/directory/v1/groups/{id}/owners", (HttpContext ctx, string id) => AppTenantOwners(self, ctx, id));
        app.MapGet("/internal/v1/tenants", (HttpContext ctx) => self.ServedTenants(ctx));
        app.MapGet("/directory/v1/crossTenantAccess/{partner}", (HttpContext ctx, string partner) => self.CrossTenantAccess(ctx, partner));
        app.MapGet("/directory/v1/external/users/by-address", (HttpContext ctx) => self.ExternalByAddress(ctx));
        app.MapGet("/fake-blueadmin/api/launcher/tiles", (HttpContext ctx) => self.AdminTiles(ctx));
        app.MapGet("/fake-blueadmin/api/launcher/messages", async ctx => await (await self.AdminMessagesAsync(ctx, null)).ExecuteAsync(ctx));
        app.MapPost("/fake-blueadmin/api/launcher/messages/{id}/events", (HttpContext ctx, string id) => self.AdminMessagesAsync(ctx, id));
        app.MapPost("/directory/v1/guests/invitations", async ctx => await (await self.InviteGuestAsync(ctx)).ExecuteAsync(ctx));
        await app.StartAsync();
        self.Authority = (publicAuthority ?? app.Urls.First().Replace("[::]", "127.0.0.1", StringComparison.Ordinal)).TrimEnd('/');
        return self;
    }

    /// <summary>Mints an access token for <paramref name="user"/>. Expired, foreign or wrongly typed tokens can be made for negative tests.</summary>
    public string Token(TestUser user, TimeSpan? lifetime = null, string? audience = null, bool signWithForeignKey = false,
        string type = "at+jwt")
    {
        var now = DateTime.UtcNow;
        var expires = now + (lifetime ?? TimeSpan.FromMinutes(15));
        var notBefore = expires.AddMinutes(-16) < now.AddMinutes(-1) ? expires.AddMinutes(-16) : now.AddMinutes(-1);
        var signing = signWithForeignKey ? new RsaSecurityKey(RSA.Create(2048)) { KeyId = _key.KeyId } : _key;
        var token = new JwtSecurityToken(Issuer, audience ?? Audience, AccessClaims(user, user.Scopes, now), notBefore, expires,
            new SigningCredentials(signing, SecurityAlgorithms.RsaSha256));
        token.Header["typ"] = type;
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>A logout token for <paramref name="user"/>'s BlueID session (OIDC Back-Channel Logout 1.0, contract 6).</summary>
    public string LogoutToken(TestUser user, bool withNonce = false, bool signWithForeignKey = false)
    {
        var now = DateTime.UtcNow;
        var claims = new List<Claim>
        {
            new("sub", user.Subject),
            new("sid", user.Session),
            new("jti", Guid.NewGuid().ToString("N")),
            new("iat", EpochTime.GetIntDate(now).ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new("events", "{\"http://schemas.openid.net/event/backchannel-logout\":{}}", System.IdentityModel.Tokens.Jwt.JsonClaimValueTypes.Json),
        };
        if (withNonce)
        {
            claims.Add(new Claim("nonce", "n"));
        }

        var signing = signWithForeignKey ? new RsaSecurityKey(RSA.Create(2048)) { KeyId = _key.KeyId } : _key;
        var token = new JwtSecurityToken(Issuer, ClientId, claims, now.AddSeconds(-5), now.AddMinutes(2),
            new SigningCredentials(signing, SecurityAlgorithms.RsaSha256));
        token.Header["typ"] = "logout+jwt";
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private long _eventSeq;

    /// <summary>The short JWT BlueID asks the tenant status question with (contract 7.7).</summary>
    public string StatusQuestion(string tenant, bool signWithForeignKey = false)
    {
        var now = DateTime.UtcNow;
        var signing = signWithForeignKey ? new RsaSecurityKey(RSA.Create(2048)) { KeyId = _key.KeyId } : _key;
        var token = new JwtSecurityToken(Issuer, Audience, [new Claim("tid", tenant), new Claim("jti", Guid.NewGuid().ToString("N"))],
            now.AddSeconds(-5), now.AddMinutes(1), new SigningCredentials(signing, SecurityAlgorithms.RsaSha256));
        token.Payload["iat"] = EpochTime.GetIntDate(now.AddSeconds(-5));
        token.Header["typ"] = "blueid-status+jwt";
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>A security event token (RFC 8417, contract 7.1) as BlueID pushes it to <c>/blueid/events</c>.</summary>
    public string SecurityEvent(string type, string tenant, string subjectType, string subjectId, string payloadJson, DateTimeOffset? toe = null)
    {
        var now = DateTime.UtcNow;
        var claims = new List<Claim>
        {
            new("jti", Guid.NewGuid().ToString("N")),
            new("iat", EpochTime.GetIntDate(now).ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new("toe", (toe ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new("tid", tenant),
            new("bid_seq", Interlocked.Increment(ref _eventSeq).ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new("bid_subject_type", subjectType),
            new("sub_id", $"{{\"format\":\"opaque\",\"id\":\"{subjectId}\"}}", System.IdentityModel.Tokens.Jwt.JsonClaimValueTypes.Json),
            new("events", $"{{\"urn:blueid:event:{type}:v1\":{payloadJson}}}", System.IdentityModel.Tokens.Jwt.JsonClaimValueTypes.Json),
        };
        var token = new JwtSecurityToken(Issuer, Audience, claims, null, null, new SigningCredentials(_key, SecurityAlgorithms.RsaSha256));
        token.Header["typ"] = "secevent+jwt";
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    // The access token shape of contract 1.18 (5.3): acct, idtyp, scp, jti, iat, client_id, ver.
    private static List<Claim> AccessClaims(TestUser user, string scopes, DateTime now)
    {
        var claims = new List<Claim>
        {
            new("sub", user.Subject),
            new("tid", user.Tenant),
            new("sid", user.Session),
            new("name", user.Name),
            new("acct", user.Guest ? "guest" : "member"),
            new("idtyp", user.TokenType),
            new("scp", scopes),
            new("client_id", user.Client ?? ClientId),
            new("jti", Guid.NewGuid().ToString("N")),
            new("iat", EpochTime.GetIntDate(now).ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
            new("ver", "1.0"),
        };
        if (user.Email is not null)
        {
            claims.Add(new Claim("email", user.Email));
        }

        // Contract 5.3 (1.18): roles is always a JSON array.
        claims.AddRange(user.Roles.Select(role => new Claim("roles", role)));
        // Contract 1.22: the tenant's BlueID administrator roles; 5.3: who acts for the person (a support session).
        claims.AddRange(user.BlueIdAdminRoles.Select(role => new Claim("bid_admin_roles", role)));
        if (user.Act is not null)
        {
            claims.Add(new Claim("act", user.Act, System.IdentityModel.Tokens.Jwt.JsonClaimValueTypes.Json));
        }
        return claims;
    }

    private IResult Authorize(HttpContext ctx)
    {
        var q = ctx.Request.Query;
        string? P(string name) => q[name].FirstOrDefault();
        var redirect = P("redirect_uri");
        if (P("client_id") != ClientId || redirect is null || !IsLoopback(redirect) || !redirect.EndsWith("/signin-oidc", StringComparison.Ordinal))
        {
            return Results.BadRequest("invalid client_id or redirect_uri");
        }

        string Fail(string error) => $"{redirect}?error={error}&state={Uri.EscapeDataString(P("state") ?? "")}";
        if (P("response_type") != "code")
        {
            return Results.Redirect(Fail("unsupported_response_type"));
        }

        if (P("code_challenge_method") != "S256" || string.IsNullOrEmpty(P("code_challenge")))
        {
            return Results.Redirect(Fail("invalid_request"));
        }

        // Contract 3.2: a resource's scopes need resource=.
        if (P("resource") != Audience)
        {
            return Results.Redirect(Fail("invalid_target"));
        }

        var login = P("login_hint") ?? ctx.Request.Cookies[LoginCookie];
        if (login is null || !_users.ContainsKey(login))
        {
            return Results.Redirect(Fail("login_required"));
        }

        var code = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        _codes[code] = new PendingCode(login, P("code_challenge")!, redirect, P("nonce"), P("scope") ?? "openid", DateTimeOffset.UtcNow.AddSeconds(60));
        var state = P("state");
        return Results.Redirect($"{redirect}?code={code}" + (state is null ? "" : $"&state={Uri.EscapeDataString(state)}")
                                + $"&iss={Uri.EscapeDataString(Issuer)}");
    }

    private async Task<IResult> TokenAsync(HttpContext ctx)
    {
        var form = await ctx.Request.ReadFormAsync();
        string? F(string name) => form[name].FirstOrDefault();
        if (F("client_id") != ClientId || !await ClientAuthenticatedAsync(F("client_assertion_type"), F("client_assertion")))
        {
            return Error("invalid_client", HttpStatusCode.Unauthorized);
        }

        var resource = F("resource");
        switch (F("grant_type"))
        {
            case "authorization_code":
                if (F("code") is not { } code || !_codes.TryRemove(code, out var pending) || pending.Expires < DateTimeOffset.UtcNow)
                {
                    return Error("invalid_grant");
                }

                var challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(F("code_verifier") ?? "")));
                if (pending.RedirectUri != F("redirect_uri") || !CryptographicOperations.FixedTimeEquals(
                        Encoding.ASCII.GetBytes(challenge), Encoding.ASCII.GetBytes(pending.CodeChallenge)))
                {
                    return Error("invalid_grant");
                }

                return resource != Audience
                    ? Error("invalid_target")
                    : Results.Json(Tokens(pending.Login, Audience, ResourceScopes(pending.Scope), ResourceScopes(pending.Scope), pending.Nonce));
            case "refresh_token":
                if (F("refresh_token") is not { } presented)
                {
                    return Error("invalid_grant");
                }

                if (!_refreshTokens.TryRemove(presented, out var grant))
                {
                    if (_usedRefreshTokens.ContainsKey(presented))
                    {
                        Interlocked.Increment(ref _refreshReuseCount);
                    }

                    return Error("invalid_grant");
                }

                _usedRefreshTokens[presented] = 0;
                Interlocked.Increment(ref _refreshCount);
                if (resource == Audience)
                {
                    return Results.Json(Tokens(grant.Login, Audience, grant.ChatScopes, grant.ChatScopes, nonce: null));
                }

                // Like BlueID: a refresh token is not widened to another resource's scopes (its directory included).
                return Error(resource == Issuer + "directory" ? "invalid_grant" : "invalid_target");
            case "urn:ietf:params:oauth:grant-type:token-exchange":
            {
                // Contract 1.26, 4.1: a product trades the user's token for a directory token to invite guests (no exchange rule needed).
                var subject = F("subject_token") is { } st ? new JsonWebToken(st) : null;
                if (subject is not null && resource is not null && resource.StartsWith("api://", StringComparison.Ordinal))
                {
                    return TabToken(subject, resource, F("scope"));
                }

                if (subject is not null && resource == AdminResource)
                {
                    return LauncherToken(subject, F("scope"));
                }

                if (subject is null || !subject.Audiences.Contains(Audience) || resource != Issuer + "directory" || F("scope") != "directory.guests.invite")
                {
                    return Error("invalid_target");
                }

                var at = DateTime.UtcNow;
                var exchanged = new JwtSecurityToken(Issuer, Issuer + "directory",
                [
                    new Claim("sub", subject.Subject), new Claim("tid", subject.GetPayloadValue<string>("tid")), new Claim("scope", "directory.guests.invite"),
                    new Claim("idtyp", "user"), new Claim("jti", Guid.NewGuid().ToString("N")),
                ], at.AddSeconds(-5), at.AddMinutes(10), new SigningCredentials(_key, SecurityAlgorithms.RsaSha256));
                exchanged.Header["typ"] = "at+jwt";
                return Results.Json(new Dictionary<string, object>
                {
                    ["access_token"] = new JwtSecurityTokenHandler().WriteToken(exchanged), ["token_type"] = "Bearer", ["expires_in"] = 600,
                    ["issued_token_type"] = "urn:ietf:params:oauth:token-type:access_token",
                });
            }

            case "client_credentials":
                // Contract 3.4: the product's application, for the directory of a tenant it serves (tenant=) or the internal API.
                var tenant = F("tenant");
                if (tenant is not null && !_servedTenants.ContainsKey(tenant))
                {
                    return Error("invalid_request");
                }

                var now = DateTime.UtcNow;
                var claims = new List<Claim>
                {
                    new("sub", ClientId), new("client_id", ClientId), new("tid", tenant ?? "platform"), new("idtyp", "app"),
                    new("scope", F("scope") ?? ""), new("jti", Guid.NewGuid().ToString("N")),
                };
                var app = new JwtSecurityToken(Issuer, resource ?? Issuer, claims, now.AddSeconds(-5), now.AddMinutes(10),
                    new SigningCredentials(_key, SecurityAlgorithms.RsaSha256));
                app.Header["typ"] = "at+jwt";
                return Results.Json(new Dictionary<string, object>
                {
                    ["access_token"] = new JwtSecurityTokenHandler().WriteToken(app), ["token_type"] = "Bearer", ["expires_in"] = 600,
                    ["scope"] = F("scope") ?? "",
                });
            default:
                return Error("unsupported_grant_type");
        }
    }

    /// <summary>private_key_jwt (RFC 7523, contract 4): typ client-authentication+jwt, iss = sub = client, aud = issuer.</summary>
    private async Task<bool> ClientAuthenticatedAsync(string? type, string? assertion)
    {
        if (type != "urn:ietf:params:oauth:client-assertion-type:jwt-bearer" || string.IsNullOrEmpty(assertion))
        {
            return false;
        }

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(assertion, new TokenValidationParameters
        {
            ValidIssuer = ClientId,
            ValidAudience = Issuer,
            IssuerSigningKey = new RsaSecurityKey(_clientRsa.ExportParameters(false)),
            ValidTypes = ["client-authentication+jwt"],
            ClockSkew = TimeSpan.FromSeconds(30),
        });
        return result.IsValid && result.SecurityToken is JsonWebToken jwt && jwt.Subject == ClientId;
    }

    private static IResult Refuse(int status, string code) =>
        Results.Json(new { success = false, data = (object?)null, message = code, errors = new[] { new { code, field = (string?)null } } }, statusCode: status);

    private object Access(string tid, string partner)
    {
        var allowed = _externalAccess.TryGetValue((tid, partner), out var on) && on;
        return new { outbound = allowed, inbound = allowed };
    }

    private object Direct(string tid, string partner)
    {
        var allowed = _directConnect.TryGetValue((tid, partner), out var on) && on;
        return new { outbound = allowed, inbound = allowed };
    }

    private IResult CrossTenantAccess(HttpContext ctx, string partner)
    {
        Interlocked.Increment(ref _externalLookups);
        if (AppTenant(ctx) is not { } tid || !_servedTenants.ContainsKey(tid))
        {
            return Results.Unauthorized();
        }

        if (partner == tid)
        {
            return Refuse(400, "partner_is_self");
        }

        if (!_servedTenants.TryGetValue(partner, out var name))
        {
            return Refuse(404, "partner_not_found");
        }

        return Results.Json(new { success = true, data = new { partnerTenantId = partner, partnerName = name, externalAccess = Access(tid, partner),
            directConnect = Direct(tid, partner) } });
    }

    private IResult ExternalByAddress(HttpContext ctx)
    {
        Interlocked.Increment(ref _externalLookups);
        if (AppTenant(ctx) is not { } tid || !_servedTenants.ContainsKey(tid))
        {
            return Results.Unauthorized();
        }

        var address = ctx.Request.Query["address"].FirstOrDefault() ?? "";
        if (!_externalPeople.TryGetValue(address, out var person) || person.Tenant == tid)
        {
            return Refuse(404, "user_not_found");
        }

        if (!(_externalAccess.TryGetValue((tid, person.Tenant), out var on) && on) && !(_directConnect.TryGetValue((tid, person.Tenant), out var direct) && direct))
        {
            return Refuse(403, "cross_tenant_blocked");
        }

        return Results.Json(new { success = true, data = new { id = person.Id, tenantId = person.Tenant, displayName = person.Name, mail = address,
            userPrincipalName = address, accountType = "MEMBER", access = new { externalAccess = Access(tid, person.Tenant),
                directConnect = Direct(tid, person.Tenant) } } });
    }

    private static string? AppTenant(HttpContext ctx)
    {
        var auth = ctx.Request.Headers.Authorization.FirstOrDefault();
        if (auth is null || !auth.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            return null;
        }

        var jwt = new JsonWebToken(auth["Bearer ".Length..]);
        return jwt.TryGetPayloadValue<string>("idtyp", out var type) && type == "app" && jwt.TryGetPayloadValue<string>("tid", out var tid) ? tid : null;
    }

    private async Task<IResult> InviteGuestAsync(HttpContext ctx)
    {
        var auth = ctx.Request.Headers.Authorization.FirstOrDefault();
        if (auth is null || !auth.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            return Results.Unauthorized();
        }

        var jwt = new JsonWebToken(auth["Bearer ".Length..]);
        if (!jwt.TryGetPayloadValue<string>("scope", out var scope) || scope != "directory.guests.invite" || !jwt.TryGetPayloadValue<string>("tid", out var tid))
        {
            return Results.StatusCode(403);
        }

        static IResult Refused(int status, string code) => Results.Json(new
        {
            success = false, data = (object?)null, message = code, errors = new[] { new { code, field = (string?)null } },
        }, statusCode: status);

        if (_guestRefusals.TryGetValue(tid, out var refusal))
        {
            return Refused(403, refusal);
        }

        var body = await ctx.Request.ReadFromJsonAsync<JsonObject>();
        var mail = ((string?)body?["email"])?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(mail) || !mail.Contains('@'))
        {
            return Refused(400, "validation_failed");
        }

        if (_users.Values.Any(u => u.Tenant == tid && !u.Guest && string.Equals(u.Email, mail, StringComparison.OrdinalIgnoreCase)))
        {
            return Refused(409, "guest_is_member");
        }

        var existing = _guests.ContainsKey((tid, mail));
        var sub = _guests.GetOrAdd((tid, mail), _ => Guid.NewGuid().ToString("N"));
        var data = new { id = sub, mail, displayName = (string?)body?["displayName"] ?? mail, userPrincipalName = mail,
            invitationState = "PENDING_ACCEPTANCE", expiresAt = DateTimeOffset.UtcNow.AddDays(180), existing };
        return Results.Json(new { success = true, data, message = (string?)null, errors = Array.Empty<object>() }, statusCode: existing ? 200 : 201);
    }

    /// <summary>Contract 8.5: one page per round; the token is the change sequence the round reached.</summary>
    private IResult UsersDelta(HttpContext ctx)
    {
        if (AppTenant(ctx) is not { } tid || !_servedTenants.ContainsKey(tid))
        {
            return Results.Unauthorized();
        }

        long since = 0;
        var token = ctx.Request.Query["deltaToken"].FirstOrDefault();
        if (token is not null && !long.TryParse(token, out since))
        {
            return Results.Json(new { success = false, data = (object?)null, message = "bad token", errors = new[] { new { code = "delta_token_invalid", field = (string?)null } } },
                statusCode: 400);
        }

        var items = new JsonArray();
        long reached;
        lock (_directory)
        {
            reached = _directorySeq;
            var latest = Changes(tid).Where(c => c.Seq > since).GroupBy(c => c.Id, StringComparer.Ordinal).Select(g => g.MaxBy(c => c.Seq));
            foreach (var change in latest)
            {
                if (change.User is { } user)
                {
                    items.Add(user.DeepClone());
                }
                else if (token is not null)
                {
                    items.Add(new JsonObject { ["id"] = change.Id, ["@removed"] = new JsonObject { ["reason"] = "deleted" } });
                }
            }
        }

        var data = new JsonObject { ["items"] = items, ["nextCursor"] = null, ["deltaToken"] = reached.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        return Results.Json(new JsonObject { ["success"] = true, ["data"] = data, ["message"] = null, ["errors"] = new JsonArray() });
    }

    /// <summary>Contract 8.5 for groups: a first round carries every member as added; later rounds the net change.</summary>
    private IResult GroupsDelta(HttpContext ctx)
    {
        if (AppTenant(ctx) is not { } tid || !_servedTenants.ContainsKey(tid))
        {
            return Results.Unauthorized();
        }

        long since = 0;
        var token = ctx.Request.Query["deltaToken"].FirstOrDefault();
        if (token is not null && !long.TryParse(token, out since))
        {
            return Results.Json(new { success = false, data = (object?)null, message = "bad token", errors = new[] { new { code = "delta_token_invalid", field = (string?)null } } },
                statusCode: 400);
        }

        var items = new JsonArray();
        long reached;
        lock (_directory)
        {
            reached = _directorySeq;
            foreach (var changes in GroupChanges(tid).GroupBy(c => c.Id, StringComparer.Ordinal))
            {
                var now = changes.MaxBy(c => c.Seq);
                if (now.Seq <= since)
                {
                    continue;
                }

                var before = token is null ? default : changes.Where(c => c.Seq <= since).MaxBy(c => c.Seq);
                if (now.Members is null)
                {
                    if (token is not null)
                    {
                        items.Add(new JsonObject { ["id"] = now.Id, ["@removed"] = new JsonObject { ["reason"] = "deleted" } });
                    }

                    continue;
                }

                var had = before.Members ?? [];
                static JsonArray Of(IEnumerable<string> ids) => new(ids.Select(m => (JsonNode)new JsonObject
                {
                    ["type"] = m.StartsWith("group:", StringComparison.Ordinal) ? "group" : "user",
                    ["id"] = m.StartsWith("group:", StringComparison.Ordinal) ? m["group:".Length..] : m,
                }).ToArray());
                items.Add(new JsonObject
                {
                    ["id"] = now.Id, ["displayName"] = now.Name, ["mail"] = null, ["membership"] = "ASSIGNED",
                    ["type"] = _collaboration.ContainsKey((tid, now.Id)) ? "COLLABORATION" : "SECURITY",
                    ["visibility"] = _collaboration.TryGetValue((tid, now.Id), out var kept) ? kept.Visibility : "PRIVATE",
                    ["membersDelta"] = new JsonObject { ["added"] = Of(now.Members.Except(had)), ["removed"] = Of(had.Except(now.Members)) },
                });
            }
        }

        var data = new JsonObject { ["items"] = items, ["nextCursor"] = null, ["deltaToken"] = reached.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        return Results.Json(new JsonObject { ["success"] = true, ["data"] = data, ["message"] = null, ["errors"] = new JsonArray() });
    }

    private static IResult AppTenantOwners(TestBlueId self, HttpContext ctx, string id) =>
        AppTenant(ctx) is not { } tid ? Results.Unauthorized()
        : Results.Json(new { success = true, message = (string?)null, errors = Array.Empty<object>(), data = new { nextCursor = (string?)null,
            items = (self._collaboration.TryGetValue((tid, id), out var group) ? group.Owners : []).Select(owner => new { type = "user", id = owner }) } });

    private IResult CollaborationGroups(HttpContext ctx) =>
        AppTenant(ctx) is not { } tid ? Results.Unauthorized()
        : ctx.Request.Query["filter"] != "type eq \"COLLABORATION\"" ? Results.BadRequest()
        : Results.Json(new { success = true, message = (string?)null, errors = Array.Empty<object>(), data = new { nextCursor = (string?)null,
            items = _collaboration.Keys.Where(key => key.Tenant == tid)
                .Select(key => new { id = key.Group, type = "COLLABORATION", guestAccess = !_closedToGuests.GetValueOrDefault(tid) }) } });

    private IResult ServedTenants(HttpContext ctx)
    {
        if (AppTenant(ctx) is null)
        {
            return Results.Unauthorized();
        }

        var items = _servedTenants.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => new
        {
            id = t.Key, name = t.Value, status = "ACTIVE", defaultLocale = "vi", defaultTimeZone = "Asia/Ho_Chi_Minh", dataRegion = "vn",
            subscriptions = new[] { new { sku = "chat.standard", seats = 100, validFrom = "2026-01-01T00:00:00Z", validTo = (string?)null, trial = false } },
        });
        return Results.Json(new { success = true, data = new { items, nextCursor = (string?)null }, message = (string?)null, errors = Array.Empty<object>() });
    }

    private static string ResourceScopes(string requested) =>
        string.Join(' ', requested.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(s => s.StartsWith("chat.", StringComparison.Ordinal)));

    private Dictionary<string, object> Tokens(string login, string audience, string scopes, string chatScopes, string? nonce)
    {
        var user = _users[login];
        var now = DateTime.UtcNow;
        var refresh = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        _refreshTokens[refresh] = new RefreshGrant(login, chatScopes);
        var access = new JwtSecurityToken(Issuer, audience, AccessClaims(user, scopes, now), now.AddSeconds(-5), now + AccessTokenLifetime,
            new SigningCredentials(_key, SecurityAlgorithms.RsaSha256));
        access.Header["typ"] = "at+jwt";
        var idClaims = new List<Claim>
        {
            new("sub", user.Subject),
            new("tid", user.Tenant),
            new("sid", user.Session),
            new("name", user.Name),
            new("acct", user.Guest ? "guest" : "member"),
            new("ver", "1.0"),
            new("iat", EpochTime.GetIntDate(now).ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64),
        };
        if (nonce is not null)
        {
            idClaims.Add(new Claim("nonce", nonce));
        }

        var id = new JwtSecurityToken(Issuer, ClientId, idClaims, now.AddSeconds(-5), now.AddMinutes(5),
            new SigningCredentials(_key, SecurityAlgorithms.RsaSha256));
        var handler = new JwtSecurityTokenHandler();
        return new Dictionary<string, object>
        {
            ["access_token"] = handler.WriteToken(access),
            ["id_token"] = handler.WriteToken(id),
            ["refresh_token"] = refresh,
            ["token_type"] = "Bearer",
            ["expires_in"] = (int)AccessTokenLifetime.TotalSeconds,
            ["scope"] = scopes,
        };
    }

    private static bool IsLoopback(string uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && (u.IsLoopback || u.Host == "localhost");

    private static IResult Error(string error, HttpStatusCode status = HttpStatusCode.BadRequest) =>
        Results.Json(new { error }, statusCode: (int)status);

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _rsa.Dispose();
        _clientRsa.Dispose();
        File.Delete(ClientKeyFile);
    }

    private sealed record PendingCode(string Login, string CodeChallenge, string RedirectUri, string? Nonce, string Scope, DateTimeOffset Expires);

    private sealed record RefreshGrant(string Login, string ChatScopes);
}

public sealed record TestUser(string Subject, string Tenant, string Name, string? Email = null, bool Guest = false)
{
    public string Session { get; init; } = Guid.NewGuid().ToString("N");

    /// <summary>"user", or "app" for a client-credentials token (which BlueChat refuses).</summary>
    public string TokenType { get; init; } = "user";

    public string Scopes { get; init; } = "chat.read chat.write";

    /// <summary>The application the token was issued to; null: BlueChat's own client.</summary>
    public string? Client { get; init; }

    /// <summary>BlueChat's application roles at BlueID (Chat.Admin, Chat.ComplianceReader).</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>BlueID administrator roles of the tenant (claim bid_admin_roles, e.g. GLOBAL_ADMIN).</summary>
    public IReadOnlyList<string> BlueIdAdminRoles { get; init; } = [];

    /// <summary>The act claim as JSON (e.g. a support session's), or none.</summary>
    public string? Act { get; init; }

    public static TestUser New(string tenant, string name, string? email = null) =>
        new(Guid.NewGuid().ToString("N"), tenant, name, email);
}

/// <summary>Helpers for HttpClient calls with a bearer token.</summary>
public static class TestHttp
{
    public static HttpRequestMessage With(this HttpRequestMessage request, string token)
    {
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    public static bool IsSuccess(this HttpStatusCode code) => (int)code is >= 200 and < 300;
}
