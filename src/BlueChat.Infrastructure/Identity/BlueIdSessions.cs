using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using BlueChat.Infrastructure.Configuration;
using BlueID.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.StackExchangeRedis;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;

namespace BlueChat.Infrastructure.Identity;

/// <summary>
/// The web's BlueID session (docs/00 D32, BFF): the browser holds only the <c>__Host-</c> cookie; BlueID's tokens stay
/// on the server, encrypted in Valkey, so API and Gateway nodes share them and BlueID can end them (back-channel logout).
/// </summary>
public static class BlueChatSessions
{
    /// <summary>Default scheme: a bearer token when the request has one, else the session cookie.</summary>
    public const string PolicyScheme = "bluechat";
    public const string CookieScheme = "bc.session";
    public const string SignInScheme = "blueid-signin";
    public const string CookieName = "__Host-bc.session";

    /// <summary>Requests that change something with the cookie must carry this header (value "1"); other sites cannot add it.</summary>
    public const string CsrfHeader = "X-BlueChat-Csrf";

    public const string CallbackPath = "/signin-oidc";
    public const string SignedOutCallbackPath = "/signout-callback-oidc";

    /// <summary>Refresh the access token this long before it expires.</summary>
    public static readonly TimeSpan RefreshBefore = TimeSpan.FromMinutes(2);

    internal const string SessionItem = "bc.session";
    internal const string RevokedItem = "bc.session.revoked";

    /// <summary>The scopes the web asks for (contract 3.1, 3.3): BlueChat's own and a refresh token.</summary>
    public static readonly string[] Scopes = ["openid", "profile", "email", "offline_access", BlueIdClaims.ReadScope, BlueIdClaims.WriteScope];

    internal static void AddSessionCore(IServiceCollection services)
    {
        services.AddDataProtection().SetApplicationName("BlueChat");
        // One key ring for every API and Gateway node (cookies made by one are read by all).
        services.AddOptions<KeyManagementOptions>().Configure<IConnectionMultiplexer>((o, valkey) =>
            o.XmlRepository = new RedisXmlRepository(() => valkey.GetDatabase(), "bc:dataprotection:keys"));
        services.AddSingleton<SessionRecords>();
        services.AddSingleton<AccessTokenValidator>();
        services.AddSingleton<SessionCookieEvents>();
        services.AddAuthentication(o =>
            {
                o.DefaultScheme = PolicyScheme;
                o.DefaultChallengeScheme = PolicyScheme;
            })
            .AddPolicyScheme(PolicyScheme, "BlueID token or session", o => o.ForwardDefaultSelector = ctx =>
                ctx.Request.Headers.Authorization.Count > 0
                || (ctx.Request.Path.StartsWithSegments(BlueIdAuthentication.HubPathPrefix, StringComparison.Ordinal) && ctx.Request.Query.ContainsKey("access_token"))
                    ? BlueIdDefaults.Scheme
                    : CookieScheme)
            .AddCookie(CookieScheme, o =>
            {
                o.Cookie.Name = CookieName;
                o.Cookie.HttpOnly = true;
                o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.Path = "/";
                o.ExpireTimeSpan = SessionRecords.Lifetime;
                o.SlidingExpiration = true;
                o.EventsType = typeof(SessionCookieEvents);
            });
    }

    /// <summary>
    /// The API's sign-in with BlueID (contract 3.2, 4, 6; BlueID docs/11 4): authorization code + PKCE, resource at authorize
    /// and token, private_key_jwt, xms_cc cp1, id_token_hint at sign-out.
    /// </summary>
    public static IServiceCollection AddBlueIdSignIn(this IServiceCollection services, BcSettings settings)
    {
        settings.RequireBlueIdClient();
        services.AddSingleton<SessionRefresher>();
        services.AddScoped<IBlueIdEventHandler, BlueChatEventHandler>();
        services.AddScoped<IBlueIdTenantStatusProvider, BlueChatTenantStatus>();
        services.AddAuthentication().AddOpenIdConnect(SignInScheme, o =>
        {
            o.Authority = settings.BlueIdAuthority + "/";
            o.RequireHttpsMetadata = settings.BlueIdRequireHttps;
            o.ClientId = settings.BlueIdClientId;
            o.ResponseType = OpenIdConnectResponseType.Code;
            // A top-level GET back from BlueID: the correlation cookies can stay SameSite=Lax.
            o.ResponseMode = OpenIdConnectResponseMode.Query;
            o.UsePkce = true;
            o.SaveTokens = true;
            o.MapInboundClaims = false;
            o.GetClaimsFromUserInfoEndpoint = false;
            o.UseTokenLifetime = false;
            o.SignInScheme = CookieScheme;
            o.SignOutScheme = CookieScheme;
            o.CallbackPath = CallbackPath;
            o.SignedOutCallbackPath = SignedOutCallbackPath;
            o.SignedOutRedirectUri = "/";
            o.CorrelationCookie.SameSite = SameSiteMode.Lax;
            o.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
            o.NonceCookie.SameSite = SameSiteMode.Lax;
            o.NonceCookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Scope.Clear();
            foreach (var scope in Scopes)
            {
                o.Scope.Add(scope);
            }

            o.TokenValidationParameters.NameClaimType = BlueIdClaims.Name;
            o.BackchannelHttpHandler = BlueIdAuthentication.TrustedHandler(settings.BlueIdCaFile);
            o.Events = new OpenIdConnectEvents
            {
                OnRedirectToIdentityProvider = ctx =>
                {
                    ctx.ProtocolMessage.SetParameter("resource", settings.BlueIdResource);
                    ctx.ProtocolMessage.SetParameter("claims", ClaimsRequest(ctx.Properties.Items.TryGetValue("claims", out var c) ? c : null));
                    if (ctx.Properties.Items.TryGetValue("ui_locales", out var locales) && locales is not null)
                    {
                        ctx.ProtocolMessage.UiLocales = locales;
                    }

                    return Task.CompletedTask;
                },
                // .NET pushes the request (PAR, RFC 9126) when discovery offers it; PAR authenticates the client as well.
                OnPushAuthorization = async ctx =>
                {
                    var metadata = await ctx.Options.ConfigurationManager!.GetConfigurationAsync(ctx.HttpContext.RequestAborted);
                    ctx.ProtocolMessage.ClientSecret = null;
                    ctx.ProtocolMessage.ClientAssertionType = ClientAssertionType;
                    ctx.ProtocolMessage.ClientAssertion = Assertion(ctx.HttpContext, metadata.Issuer);
                    ctx.HandleClientAuthentication();
                },
                OnAuthorizationCodeReceived = async ctx =>
                {
                    var metadata = await ctx.Options.ConfigurationManager!.GetConfigurationAsync(ctx.HttpContext.RequestAborted);
                    ctx.TokenEndpointRequest!.ClientSecret = null;
                    ctx.TokenEndpointRequest.ClientAssertionType = ClientAssertionType;
                    ctx.TokenEndpointRequest.ClientAssertion = Assertion(ctx.HttpContext, metadata.Issuer);
                    ctx.TokenEndpointRequest.SetParameter("resource", settings.BlueIdResource);
                },
                OnRedirectToIdentityProviderForSignOut = async ctx =>
                {
                    // Contract 6: without id_token_hint BlueID only shows a confirmation page.
                    var session = await ctx.HttpContext.AuthenticateAsync(CookieScheme);
                    if (session.Properties?.Items.TryGetValue(SessionItem, out var id) == true && id is not null)
                    {
                        var records = ctx.HttpContext.RequestServices.GetRequiredService<SessionRecords>();
                        ctx.ProtocolMessage.IdTokenHint = (await records.GetAsync(id))?.IdToken;
                        await records.EndAsync(id);
                    }
                },
                OnRemoteFailure = ctx =>
                {
                    ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(BlueChatSessions))
                        .LogWarning(ctx.Failure, "BlueID sign-in failed");
                    ctx.Response.Redirect("/?signin=failed");
                    ctx.HandleResponse();
                    return Task.CompletedTask;
                },
            };
        });
        // Discovery and keys from the same cache as the token validation (one refresh schedule, one trusted handler).
        services.AddOptions<OpenIdConnectOptions>(SignInScheme).Configure<ConfigurationManager<OpenIdConnectConfiguration>>((o, config) =>
            o.ConfigurationManager = config);
        return services;
    }

    private const string ClientAssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    private static string Assertion(HttpContext http, string issuer) =>
        BlueIdTokenClient.CreateAssertion(http.RequestServices.GetRequiredService<IOptions<BlueIdOptions>>().Value, issuer);

    /// <summary>{"access_token":{"xms_cc":{"values":["cp1"]}, "nbf": …}}: always cp1 (7.6); nbf only from a well-formed demand.</summary>
    internal static string ClaimsRequest(string? demandBase64Url)
    {
        var accessToken = new Dictionary<string, object> { ["xms_cc"] = new { values = new[] { "cp1" } } };
        if (demandBase64Url is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(Base64UrlEncoder.Decode(demandBase64Url));
                if (doc.RootElement.TryGetProperty("access_token", out var at) && at.TryGetProperty("nbf", out var nbf))
                {
                    accessToken["nbf"] = nbf.Clone();
                }
            }
            catch (Exception e) when (e is JsonException or FormatException or ArgumentException)
            {
                // A malformed demand is ignored: the sign-in still asks for cp1.
            }
        }

        return JsonSerializer.Serialize(new { access_token = accessToken });
    }

    /// <summary>A path on this site to return to after sign-in; anything else becomes "/".</summary>
    public static string SafeReturnPath(string? path) =>
        path is { Length: > 0 and <= 2048 } && path[0] == '/' && !path.StartsWith("//", StringComparison.Ordinal)
        && !path.StartsWith("/auth/", StringComparison.Ordinal) && !path.Any(c => c == '\\' || char.IsControl(c))
            ? path
            : "/";
}

/// <summary>BlueID's tokens of one web session.</summary>
public sealed record SessionTokens(
    [property: JsonPropertyName("a")] string AccessToken,
    [property: JsonPropertyName("r")] string? RefreshToken,
    [property: JsonPropertyName("i")] string? IdToken,
    [property: JsonPropertyName("e")] DateTimeOffset ExpiresAt,
    [property: JsonPropertyName("j")] string? Jti,
    [property: JsonPropertyName("s")] string? BlueIdSession,
    [property: JsonPropertyName("t")] string? Tenant = null,
    [property: JsonPropertyName("u")] string? Subject = null);

/// <summary>Server-side session records in Valkey: tokens encrypted with the shared key ring, indexed by BlueID's sid.</summary>
public sealed class SessionRecords(IConnectionMultiplexer valkey, IDataProtectionProvider protection)
{
    /// <summary>Idle lifetime of a web session; BlueID's refresh token bounds it as well.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    private static readonly TimeSpan LockFor = TimeSpan.FromSeconds(20);
    private readonly IDataProtector _protector = protection.CreateProtector("BlueChat.Sessions.v1");

    private static RedisKey Key(string id) => "bc:session:" + id;

    private static RedisKey BySid(string sid) => "bc:session:sid:" + sid;

    private static RedisKey Lock(string id) => "bc:session:lock:" + id;

    private static RedisKey ByUser(string tid, string sub) => $"bc:session:user:{tid}:{sub}";

    public async Task<string> CreateAsync(SessionTokens tokens)
    {
        var id = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        await SaveAsync(id, tokens);
        return id;
    }

    public async Task SaveAsync(string id, SessionTokens tokens)
    {
        var db = valkey.GetDatabase();
        await db.StringSetAsync(Key(id), _protector.Protect(JsonSerializer.Serialize(tokens)), Lifetime);
        if (tokens.BlueIdSession is { } sid)
        {
            await db.SetAddAsync(BySid(sid), id);
            await db.KeyExpireAsync(BySid(sid), Lifetime);
        }

        if (tokens.Tenant is { } tid && tokens.Subject is { } sub)
        {
            await db.SetAddAsync(ByUser(tid, sub), id);
            await db.KeyExpireAsync(ByUser(tid, sub), Lifetime);
        }
    }

    public async Task<SessionTokens?> GetAsync(string id)
    {
        var value = await valkey.GetDatabase().StringGetAsync(Key(id));
        if (value.IsNullOrEmpty)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SessionTokens>(_protector.Unprotect(value.ToString()));
        }
        catch (CryptographicException)
        {
            return null; // the key ring was replaced: the session is gone
        }
    }

    public Task EndAsync(string id) => valkey.GetDatabase().KeyDeleteAsync(Key(id));

    /// <summary>Back-channel logout and sessions_revoked: every web session of that BlueID session ends.</summary>
    public async Task<int> EndBlueIdSessionAsync(string sid)
    {
        var db = valkey.GetDatabase();
        var ids = await db.SetMembersAsync(BySid(sid));
        foreach (var id in ids)
        {
            await db.KeyDeleteAsync(Key(id.ToString()));
        }

        await db.KeyDeleteAsync(BySid(sid));
        return ids.Length;
    }

    /// <summary>user.disabled, user.deleted, password change, every session revoked: all web sessions of the person end.</summary>
    public async Task<int> EndUserSessionsAsync(string tid, string sub)
    {
        var db = valkey.GetDatabase();
        var ids = await db.SetMembersAsync(ByUser(tid, sub));
        foreach (var id in ids)
        {
            await db.KeyDeleteAsync(Key(id.ToString()));
        }

        await db.KeyDeleteAsync(ByUser(tid, sub));
        return ids.Length;
    }

    public Task<bool> TryLockAsync(string id) => valkey.GetDatabase().StringSetAsync(Lock(id), "1", LockFor, When.NotExists);

    public Task<bool> IsLockedAsync(string id) => valkey.GetDatabase().KeyExistsAsync(Lock(id));

    public Task UnlockAsync(string id) => valkey.GetDatabase().KeyDeleteAsync(Lock(id));
}

/// <summary>Validates a BlueID access token exactly like the bearer scheme does (contract 5.2) and returns its claims.</summary>
public sealed class AccessTokenValidator(IOptionsMonitor<JwtBearerOptions> jwt)
{
    public async Task<ClaimsPrincipal?> ValidateAsync(string token, CancellationToken ct)
    {
        var options = jwt.Get(BlueIdDefaults.Scheme);
        var config = await options.ConfigurationManager!.GetConfigurationAsync(ct);
        var parameters = options.TokenValidationParameters.Clone();
        parameters.IssuerSigningKeys = config.SigningKeys;
        var result = await new JsonWebTokenHandler { MapInboundClaims = false }.ValidateTokenAsync(token, parameters);
        return result.IsValid
            ? new ClaimsPrincipal(new ClaimsIdentity(result.ClaimsIdentity.Claims, BlueIdDefaults.Scheme, BlueIdClaims.Name, "roles"))
            : null;
    }

    public static string? Jti(string token) => new JsonWebToken(token).Id is { Length: > 0 } id ? id : null;
}

/// <summary>The session cookie's checks on every request: the server-side record exists, BlueID has not revoked it, and
/// (on the API) the access token is refreshed before it expires.</summary>
public sealed class SessionCookieEvents(SessionRecords records, AccessTokenValidator validator, IBlueIdRevocations revocations,
    IServiceProvider services, TimeProvider clock, ILogger<SessionCookieEvents> log) : CookieAuthenticationEvents
{
    /// <summary>A session whose token expired this long ago is not used while BlueID cannot be reached.</summary>
    private static readonly TimeSpan OutageGrace = TimeSpan.FromMinutes(5);

    public override async Task SigningIn(CookieSigningInContext context)
    {
        var ct = context.HttpContext.RequestAborted;
        var access = context.Properties.GetTokenValue("access_token");
        var principal = access is null ? null : await validator.ValidateAsync(access, ct);
        if (principal is null || !BlueIdClaims.IsUserToken(principal))
        {
            throw new AuthenticationFailureException("BlueID did not return a valid BlueChat access token.");
        }

        var expires = DateTimeOffset.TryParse(context.Properties.GetTokenValue("expires_at"), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : clock.GetUtcNow().AddMinutes(5);
        var tokens = new SessionTokens(access!, context.Properties.GetTokenValue("refresh_token"), context.Properties.GetTokenValue("id_token"),
            expires, AccessTokenValidator.Jti(access!), principal.FindFirstValue(BlueIdClaims.Session),
            principal.FindFirstValue(BlueIdClaims.Tenant), principal.FindFirstValue(BlueIdClaims.Subject));
        if (services.GetService<SessionRefresher>() is { } refresher)
        {
            tokens = await refresher.RememberTenantAsync(context.HttpContext, principal, tokens, ct);
        }

        context.Properties.Items[SessionItem] = await records.CreateAsync(tokens);
        // The cookie carries no token (BFF): they stay in the record.
        context.Properties.StoreTokens([]);
        context.Principal = principal;
    }

    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var ct = context.HttpContext.RequestAborted;
        if (!context.Properties.Items.TryGetValue(SessionItem, out var id) || id is null || await records.GetAsync(id) is not { } tokens)
        {
            await RejectAsync(context);
            return;
        }

        if (await revocations.CheckAsync(context.Principal!, ct) is { } revoked)
        {
            context.HttpContext.Items[RevokedItem] = revoked;
            await records.EndAsync(id);
            await RejectAsync(context);
            return;
        }

        var now = clock.GetUtcNow();
        if (tokens.ExpiresAt - now < RefreshBefore && services.GetService<SessionRefresher>() is { } refresher)
        {
            var result = await refresher.RefreshAsync(id, tokens, ct);
            if (result.Ended)
            {
                await records.EndAsync(id);
                await RejectAsync(context);
                return;
            }

            tokens = result.Tokens!;
        }

        if (tokens.ExpiresAt < now - OutageGrace)
        {
            // Not refreshed (BlueID unreachable, or the Gateway, which never refreshes): no answer on an old token.
            context.RejectPrincipal();
            return;
        }

        // The web session's own BlueID token, for calls BlueChat makes to BlueID on the person's behalf (UserAccessToken).
        context.HttpContext.Items[UserAccessToken.Item] = tokens.AccessToken;
        if (tokens.Jti != context.Principal!.FindFirstValue("jti") && await validator.ValidateAsync(tokens.AccessToken, ct) is { } fresh)
        {
            context.ReplacePrincipal(fresh);
            context.ShouldRenew = true;
        }
    }

    public override Task RedirectToLogin(RedirectContext<CookieAuthenticationOptions> context)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        if (context.HttpContext.Items[RevokedItem] is Revocation revoked)
        {
            // Contract 7.6: the web signs in again with these claims (/auth/signin?claims=…).
            context.Response.Headers.WWWAuthenticate = BlueIdServiceCollectionExtensions.Challenge(revoked);
        }

        return Task.CompletedTask;
    }

    public override Task RedirectToAccessDenied(RedirectContext<CookieAuthenticationOptions> context)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    private async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        log.LogInformation("Web session ended");
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieScheme);
    }

    private const string CookieScheme = BlueChatSessions.CookieScheme;
    private const string SessionItem = BlueChatSessions.SessionItem;
    private const string RevokedItem = BlueChatSessions.RevokedItem;
    private static TimeSpan RefreshBefore => BlueChatSessions.RefreshBefore;
}

public sealed record RefreshResult(SessionTokens? Tokens, bool Ended);

/// <summary>Refreshes session tokens at BlueID (rotating refresh tokens, contract 4) — one request per session at a time,
/// because BlueID treats a reused refresh token as theft and revokes the whole chain.</summary>
public sealed class SessionRefresher(SessionRecords records, IOptions<BlueIdOptions> blue, ConfigurationManager<OpenIdConnectConfiguration> config,
    IHttpClientFactory http, TimeProvider clock, ILogger<SessionRefresher> log)
{
    private static readonly TimeSpan WaitStep = TimeSpan.FromMilliseconds(100);

    public async Task<RefreshResult> RefreshAsync(string id, SessionTokens current, CancellationToken ct)
    {
        if (!await records.TryLockAsync(id))
        {
            // Another request (maybe on another node) is refreshing: wait for its result instead of reusing the token.
            for (var i = 0; i < 100 && await records.IsLockedAsync(id); i++)
            {
                await Task.Delay(WaitStep, ct);
            }

            return await records.GetAsync(id) is { } after ? new RefreshResult(after, false) : new RefreshResult(null, true);
        }

        try
        {
            var latest = await records.GetAsync(id);
            if (latest is null)
            {
                return new RefreshResult(null, true);
            }

            if (latest.Jti != current.Jti || latest.ExpiresAt - clock.GetUtcNow() >= BlueChatSessions.RefreshBefore || latest.RefreshToken is null)
            {
                return new RefreshResult(latest, false);
            }

            var answer = await RequestAsync(latest.RefreshToken, blue.Value.Resource, scope: null, ct);
            switch (answer.Outcome)
            {
                case TokenOutcome.Refused:
                    return new RefreshResult(null, true);
                case TokenOutcome.Unavailable:
                    return new RefreshResult(latest, false);
            }

            var next = latest with
            {
                AccessToken = answer.AccessToken!,
                RefreshToken = answer.RefreshToken ?? latest.RefreshToken,
                IdToken = answer.IdToken ?? latest.IdToken,
                ExpiresAt = answer.ExpiresAt,
                Jti = AccessTokenValidator.Jti(answer.AccessToken!),
            };
            await records.SaveAsync(id, next);
            return new RefreshResult(next, false);
        }
        finally
        {
            await records.UnlockAsync(id);
        }
    }

    /// <summary>
    /// Tokens do not carry the tenant's name (contract 5.3): at sign-in the session's refresh token asks for a directory
    /// token (resource {issuer}/directory, contract 3.2) and reads GET /directory/v1/tenant. Returns the rotated tokens.
    /// </summary>
    public async Task<SessionTokens> RememberTenantAsync(HttpContext httpContext, ClaimsPrincipal principal, SessionTokens tokens, CancellationToken ct)
    {
        if (tokens.RefreshToken is null || principal.FindFirstValue(BlueIdClaims.Tenant) is not { } tid)
        {
            return tokens;
        }

        var directory = (await config.GetConfigurationAsync(ct)).Issuer.TrimEnd('/') + "/directory";
        var answer = await RequestAsync(tokens.RefreshToken, directory, "directory.read", ct);
        if (answer.Outcome != TokenOutcome.Issued)
        {
            log.LogWarning("No directory token for the tenant's name ({Outcome})", answer.Outcome);
            return tokens;
        }

        tokens = tokens with { RefreshToken = answer.RefreshToken ?? tokens.RefreshToken };
        try
        {
            using var client = http.CreateClient(BlueIdDefaults.HttpClient);
            using var request = new HttpRequestMessage(HttpMethod.Get, directory + "/v1/tenant");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", answer.AccessToken);
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                log.LogWarning("GET /directory/v1/tenant answered {Status}", (int)response.StatusCode);
                return tokens;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var data = doc.RootElement.TryGetProperty("data", out var d) ? d : doc.RootElement;
            if (data.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } tenantName)
            {
                await httpContext.RequestServices.GetRequiredService<IdentityResolver>().RememberTenantNameAsync(tid, tenantName, ct);
            }
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException)
        {
            log.LogWarning(e, "Reading the tenant's name from BlueID failed");
        }

        return tokens;
    }

    private enum TokenOutcome
    {
        Issued,
        Refused,
        Unavailable,
    }

    private sealed record TokenAnswer(TokenOutcome Outcome, string? AccessToken = null, string? RefreshToken = null, string? IdToken = null,
        DateTimeOffset ExpiresAt = default);

    private async Task<TokenAnswer> RequestAsync(string refreshToken, string resource, string? scope, CancellationToken ct)
    {
        try
        {
            var o = blue.Value;
            var metadata = await config.GetConfigurationAsync(ct);
            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
                ["client_id"] = o.ClientId!,
                ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
                ["client_assertion"] = BlueIdTokenClient.CreateAssertion(o, metadata.Issuer),
                ["resource"] = resource,
            };
            if (scope is not null)
            {
                form["scope"] = scope;
            }

            using var client = http.CreateClient(BlueIdDefaults.HttpClient);
            using var response = await client.PostAsync(metadata.TokenEndpoint, new FormUrlEncodedContent(form), ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            {
                log.LogInformation("BlueID refused a refresh: {Body}", body.Length > 200 ? body[..200] : body);
                return new TokenAnswer(TokenOutcome.Refused);
            }

            if (!response.IsSuccessStatusCode)
            {
                log.LogWarning("BlueID token endpoint answered {Status}", (int)response.StatusCode);
                return new TokenAnswer(TokenOutcome.Unavailable);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var seconds = root.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) ? s : 300;
            return Text("access_token") is { } access
                ? new TokenAnswer(TokenOutcome.Issued, access, Text("refresh_token"), Text("id_token"), clock.GetUtcNow().AddSeconds(seconds))
                : new TokenAnswer(TokenOutcome.Unavailable);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException
                                       || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning(e, "BlueID token endpoint unreachable");
            return new TokenAnswer(TokenOutcome.Unavailable);
        }
    }
}
