using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueID.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace BlueChat.Api.Web;

/// <summary>
/// The web's sign-in through the API (BFF, docs/00 D32): the browser navigates here, the API talks to BlueID and keeps
/// the tokens. BlueID calls the back-channel logout (OIDC Back-Channel Logout 1.0, contract 6).
/// </summary>
public static class AuthEndpoints
{
    private const string LogoutEvent = "http://schemas.openid.net/event/backchannel-logout";

    public static void MapBlueChatAuth(this WebApplication app, BcSettings settings)
    {
        // /auth/signin?returnTo=/chat&lang=vi[&claims=<base64url of insufficient_claims>][&stay=1]
        // "stay": the person chose to stay signed in (T-519; Microsoft Support "What's new in Microsoft Teams", July 2026, read 2026-12-14:
        // Teams for web "honors your sign-in preference across browser sessions"). The session cookie then outlives the browser; without
        // it, closing the browser ends the session here.
        app.MapGet("/auth/signin", (string? returnTo, string? lang, string? claims, string? stay) =>
        {
            var properties = new AuthenticationProperties { RedirectUri = BlueChatSessions.SafeReturnPath(returnTo), IsPersistent = stay is "1" or "true" };
            if (claims is { Length: > 0 and < 2048 })
            {
                properties.Items["claims"] = claims;
            }

            if (lang is { Length: > 0 and <= 35 } && lang.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            {
                properties.Items["ui_locales"] = lang;
            }

            return Results.Challenge(properties, [BlueChatSessions.SignInScheme]);
        }).AllowAnonymous();

        // A form POST (top-level navigation): SameSite=Lax keeps other sites from signing the user out.
        app.MapPost("/auth/signout", (HttpContext http) => http.User.Identity?.IsAuthenticated == true
            ? Results.SignOut(new AuthenticationProperties { RedirectUri = "/" }, [BlueChatSessions.CookieScheme, BlueChatSessions.SignInScheme])
            : Results.Redirect("/")).AllowAnonymous().DisableAntiforgery();

        app.MapGet("/auth/session", (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(new { signedIn = http.User.Identity?.IsAuthenticated == true });
        }).AllowAnonymous();

        // Security events pushed by BlueID (RFC 8935, contract 7) and the tenant status question (7.7).
        app.MapBlueIdEvents("/blueid/events");
        app.MapBlueIdTenantStatus("/blueid/tenants/{tid}/status").AllowAnonymous();

        app.MapPost("/blueid/backchannel-logout", async (HttpContext http, ConfigurationManager<OpenIdConnectConfiguration> config,
            SessionRecords records, StackExchange.Redis.IConnectionMultiplexer valkey, ILogger<SessionRecords> log) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!http.Request.HasFormContentType)
            {
                return Results.BadRequest();
            }

            var form = await http.Request.ReadFormAsync(http.RequestAborted);
            var metadata = await config.GetConfigurationAsync(http.RequestAborted);
            var result = await new JsonWebTokenHandler { MapInboundClaims = false }.ValidateTokenAsync(form["logout_token"].ToString(),
                new TokenValidationParameters
                {
                    ValidIssuer = metadata.Issuer,
                    ValidAudience = settings.BlueIdClientId,
                    IssuerSigningKeys = metadata.SigningKeys,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256, SecurityAlgorithms.EcdsaSha256],
                    ValidTypes = ["logout+jwt"],
                    ClockSkew = TimeSpan.FromSeconds(60),
                });
            // Back-Channel Logout 1.0, 2.6: the logout event, a sid (BlueID always sends one), never a nonce.
            if (!result.IsValid || result.SecurityToken is not JsonWebToken jwt || !HasLogoutEvent(jwt)
                || jwt.TryGetPayloadValue<string>("nonce", out _) || !jwt.TryGetPayloadValue<string>("sid", out var sid) || string.IsNullOrEmpty(sid))
            {
                log.LogWarning("Refused a logout token: {Error}", result.Exception?.Message ?? "claims");
                return Results.BadRequest();
            }

            var ended = await records.EndBlueIdSessionAsync(sid);
            await BlueChat.Infrastructure.Realtime.ConnectionKicks.PublishAsync(valkey,
                new BlueChat.Infrastructure.Realtime.UserControl(Guid.Empty, Guid.Empty, "signed_out", sid));
            log.LogInformation("Back-channel logout ended {Count} web session(s)", ended);
            return Results.Ok();
        }).AllowAnonymous().DisableAntiforgery();
    }

    private static bool HasLogoutEvent(JsonWebToken jwt) =>
        jwt.TryGetPayloadValue<Dictionary<string, object>>("events", out var events) && events.ContainsKey(LogoutEvent);
}
