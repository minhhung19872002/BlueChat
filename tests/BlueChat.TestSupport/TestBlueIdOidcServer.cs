using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace BlueChat.TestSupport;

/// <summary>
/// TEST ONLY. A complete little OIDC provider standing in for BlueID in browser E2E tests: discovery, JWKS,
/// authorization-code flow with PKCE (S256 required), refresh tokens (rotated), end-session, userinfo. The user is
/// chosen by <c>login_hint</c> or the <c>test_login</c> cookie (set by the test on the issuer's origin) — there is no
/// login form. Tokens carry the claims BlueChat expects from BlueID (docs/00 Z1, B1), like <see cref="TestBlueId"/>.
/// </summary>
public sealed class TestBlueIdOidcServer : IAsyncDisposable
{
    public const string LoginCookie = "test_login";

    private readonly RSA _rsa = RSA.Create(2048);
    private readonly RsaSecurityKey _key;
    private readonly ConcurrentDictionary<string, TestUser> _users = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PendingCode> _codes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _refreshTokens = new(StringComparer.Ordinal);
    private WebApplication? _app;

    private TestBlueIdOidcServer(string clientId, TimeSpan accessTokenLifetime)
    {
        ClientId = clientId;
        AccessTokenLifetime = accessTokenLifetime;
        _key = new RsaSecurityKey(_rsa) { KeyId = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)) };
    }

    public string Authority { get; private set; } = "";

    public string ClientId { get; }

    public TimeSpan AccessTokenLifetime { get; }

    private int _refreshCount;

    /// <summary>Number of refresh-token grants served (lets tests prove silent renewal happened).</summary>
    public int RefreshCount => Volatile.Read(ref _refreshCount);

    public void AddUser(string login, TestUser user) => _users[login] = user;

    public static async Task<TestBlueIdOidcServer> StartAsync(int port = 0, string clientId = "bluechat-web",
        TimeSpan? accessTokenLifetime = null, string listenHost = "127.0.0.1", string? publicAuthority = null)
    {
        var self = new TestBlueIdOidcServer(clientId, accessTokenLifetime ?? TimeSpan.FromMinutes(5));
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls($"http://{listenHost}:{port}");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        self._app = app;

        // The SPA calls discovery, JWKS and the token endpoint from another origin.
        app.Use(async (ctx, next) =>
        {
            ctx.Response.Headers.AccessControlAllowOrigin = "*";
            ctx.Response.Headers.AccessControlAllowHeaders = "Content-Type, Authorization";
            ctx.Response.Headers.AccessControlAllowMethods = "GET, POST, OPTIONS";
            if (HttpMethods.IsOptions(ctx.Request.Method))
            {
                ctx.Response.StatusCode = 204;
                return;
            }

            await next(ctx);
        });

        app.MapGet("/.well-known/openid-configuration", () => Results.Json(new Dictionary<string, object>
        {
            ["issuer"] = self.Issuer,
            ["authorization_endpoint"] = self.Authority + "/connect/authorize",
            ["token_endpoint"] = self.Authority + "/connect/token",
            ["userinfo_endpoint"] = self.Authority + "/connect/userinfo",
            ["end_session_endpoint"] = self.Authority + "/connect/endsession",
            ["jwks_uri"] = self.Authority + "/jwks",
            ["response_types_supported"] = new[] { "code" },
            ["grant_types_supported"] = new[] { "authorization_code", "refresh_token" },
            ["code_challenge_methods_supported"] = new[] { "S256" },
            ["subject_types_supported"] = new[] { "public" },
            ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
            ["scopes_supported"] = new[] { "openid", "profile", "email", "offline_access", "chat.read", "chat.write" },
        }));

        app.MapGet("/jwks", () =>
        {
            var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(self._rsa.ExportParameters(false)) { KeyId = self._key.KeyId });
            return Results.Json(new { keys = new[] { new { kty = jwk.Kty, use = "sig", alg = "RS256", kid = jwk.Kid, n = jwk.N, e = jwk.E } } });
        });

        app.MapGet("/connect/authorize", (HttpContext ctx) => self.Authorize(ctx));
        app.MapPost("/connect/token", async (HttpContext ctx) => await self.TokenAsync(ctx));
        app.MapGet("/connect/userinfo", (HttpContext ctx) => UserInfo(ctx));
        app.MapGet("/connect/endsession", (HttpContext ctx) =>
        {
            var to = ctx.Request.Query["post_logout_redirect_uri"].FirstOrDefault();
            return to is not null && IsAllowedRedirect(to, requireCallbackPath: false) ? Results.Redirect(to) : Results.Text("signed out");
        });

        await app.StartAsync();
        self.Authority = (publicAuthority ?? app.Urls.First().Replace("[::]", "127.0.0.1", StringComparison.Ordinal)).TrimEnd('/');
        return self;
    }

    private string Issuer => Authority + "/";

    private IResult Authorize(HttpContext ctx)
    {
        var q = ctx.Request.Query;
        string? P(string name) => q[name].FirstOrDefault();
        var redirect = P("redirect_uri");
        if (P("client_id") != ClientId || redirect is null || !IsAllowedRedirect(redirect, requireCallbackPath: true))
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

        var login = P("login_hint") ?? ctx.Request.Cookies[LoginCookie];
        if (login is null || !_users.TryGetValue(login, out var user))
        {
            return Results.Redirect(Fail("login_required"));
        }

        var code = Base64Url(RandomNumberGenerator.GetBytes(32));
        _codes[code] = new PendingCode(user, P("code_challenge")!, redirect, P("nonce"), P("scope") ?? "openid",
            DateTimeOffset.UtcNow.AddSeconds(60));
        var state = P("state");
        return Results.Redirect($"{redirect}?code={code}" + (state is null ? "" : $"&state={Uri.EscapeDataString(state)}")
                                + $"&iss={Uri.EscapeDataString(Issuer)}");
    }

    private async Task<IResult> TokenAsync(HttpContext ctx)
    {
        var form = await ctx.Request.ReadFormAsync();
        string? F(string name) => form[name].FirstOrDefault();
        if (F("client_id") != ClientId)
        {
            return Error("invalid_client");
        }

        switch (F("grant_type"))
        {
            case "authorization_code":
                if (F("code") is not { } code || !_codes.TryRemove(code, out var pending) || pending.Expires < DateTimeOffset.UtcNow)
                {
                    return Error("invalid_grant");
                }

                var verifier = F("code_verifier") ?? "";
                var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
                if (pending.RedirectUri != F("redirect_uri") || !CryptographicOperations.FixedTimeEquals(
                        Encoding.ASCII.GetBytes(challenge), Encoding.ASCII.GetBytes(pending.CodeChallenge)))
                {
                    return Error("invalid_grant");
                }

                return Results.Json(Tokens(pending.User, pending.Scope, pending.Nonce));
            case "refresh_token":
                if (F("refresh_token") is not { } rt || !_refreshTokens.TryRemove(rt, out var login)
                    || !_users.TryGetValue(login, out var user))
                {
                    return Error("invalid_grant");
                }

                Interlocked.Increment(ref _refreshCount);
                return Results.Json(Tokens(user, F("scope") ?? "openid", nonce: null));
            default:
                return Error("unsupported_grant_type");
        }
    }

    private static IResult UserInfo(HttpContext ctx)
    {
        var auth = ctx.Request.Headers.Authorization.FirstOrDefault();
        if (auth is null || !auth.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            return Results.Unauthorized();
        }

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(auth["Bearer ".Length..]);
        return Results.Json(jwt.Claims.Where(c => c.Type is "sub" or "name" or "email").ToDictionary(c => c.Type, c => c.Value));
    }

    private Dictionary<string, object> Tokens(TestUser user, string scope, string? nonce)
    {
        var login = _users.First(kv => kv.Value == user).Key;
        var refresh = Base64Url(RandomNumberGenerator.GetBytes(32));
        _refreshTokens[refresh] = login;
        return new Dictionary<string, object>
        {
            ["access_token"] = Jwt(user, TestBlueId.Audience, AccessTokenLifetime, nonce: null, accessToken: true),
            ["id_token"] = Jwt(user, ClientId, TimeSpan.FromMinutes(5), nonce, accessToken: false),
            ["refresh_token"] = refresh,
            ["token_type"] = "Bearer",
            ["expires_in"] = (int)AccessTokenLifetime.TotalSeconds,
            ["scope"] = scope,
        };
    }

    private string Jwt(TestUser user, string audience, TimeSpan lifetime, string? nonce, bool accessToken)
    {
        var now = DateTime.UtcNow;
        var claims = new List<Claim>
        {
            new("sub", user.Subject),
            new("tid", user.Tenant),
            new("sid", user.Session),
            new("name", user.Name),
            new("acct", user.Guest ? "guest" : "member"),
            new("jti", Guid.NewGuid().ToString("N")),
            new("ver", "1.0"),
        };
        if (accessToken)
        {
            // Contract 1.18, 5.3: only access tokens carry idtyp and scp.
            claims.Add(new Claim("idtyp", user.TokenType));
            claims.Add(new Claim("scp", user.Scopes));
            claims.Add(new Claim("client_id", ClientId));
        }

        if (user.Email is not null)
        {
            claims.Add(new Claim("email", user.Email));
        }

        if (nonce is not null)
        {
            claims.Add(new Claim("nonce", nonce));
        }

        var token = new JwtSecurityToken(Issuer, audience, claims, now.AddSeconds(-30), now + lifetime,
            new SigningCredentials(_key, SecurityAlgorithms.RsaSha256));
        if (accessToken)
        {
            token.Header["typ"] = "at+jwt";
        }

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>Only loopback HTTP origins (the Vite dev server and test hosts) may receive codes.</summary>
    private static bool IsAllowedRedirect(string uri, bool requireCallbackPath) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u)
        && u.Scheme is "http" or "https"
        && (u.IsLoopback || u.Host == "localhost")
        && (!requireCallbackPath || u.AbsolutePath == "/auth/callback");

    private static IResult Error(string error) => Results.Json(new { error }, statusCode: 400);

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }

        _rsa.Dispose();
    }

    private sealed record PendingCode(TestUser User, string CodeChallenge, string RedirectUri, string? Nonce, string Scope,
        DateTimeOffset Expires);
}
