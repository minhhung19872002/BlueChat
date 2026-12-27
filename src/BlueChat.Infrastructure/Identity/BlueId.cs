using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using BlueChat.Infrastructure.Configuration;
using BlueID.AspNetCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.Infrastructure.Identity;

/// <summary>
/// The ONE place where BlueChat depends on BlueID's contract (BlueID docs/05, version 1.18; BlueChat docs/00 Z1, D32).
/// BlueChat does not manage sign-in: it accepts BlueID access tokens validated by the BlueID.AspNetCore package
/// (typ at+jwt, RS256/ES256, exact issuer, aud = BlueChat's resource, 60 s skew, revocations of contract 7.5).
/// </summary>
public static class BlueIdClaims
{
    public const string Subject = "sub";
    public const string Tenant = "tid";
    public const string Session = "sid";
    public const string Name = "name";
    public const string Email = "email";

    /// <summary>"member" | "guest" (contract 5.3); only user tokens carry it.</summary>
    public const string Account = "acct";

    /// <summary>"user" | "app" (contract 5.3).</summary>
    public const string TokenSubjectType = "idtyp";

    /// <summary>Scopes of the token's own resource, space separated (contract 5.3).</summary>
    public const string Scopes = "scp";

    public const string AuthenticationMethods = "amr";

    /// <summary>BlueChat's scopes (contract 3.1): reading, and everything that changes something.</summary>
    public const string ReadScope = "chat.read";
    public const string WriteScope = "chat.write";

    public static bool IsGuest(ClaimsPrincipal principal) =>
        string.Equals(principal.FindFirstValue(Account), "guest", StringComparison.Ordinal);

    /// <summary>A token issued to a person (not to an application with client credentials).</summary>
    public static bool IsUserToken(ClaimsPrincipal principal) =>
        string.Equals(principal.FindFirstValue(TokenSubjectType), "user", StringComparison.Ordinal);

    /// <summary>BlueChat's application roles at BlueID (contract 3.1): Chat.Admin and Chat.ComplianceReader.</summary>
    public const string Roles = "roles";

    /// <summary>
    /// BlueChat's roles from the token. Through BlueAdmin (scope chat.admin) the tenant's BlueID global administrator counts as a
    /// BlueChat administrator too (BlueAdmin contract 2.3, docs/00 D81); BlueChat's own tokens keep to Chat.Admin.
    /// </summary>
    public static IReadOnlyList<BlueChat.Domain.AdminRole> AdminRoles(ClaimsPrincipal principal) =>
        principal.FindAll(Roles).Select(c => c.Value switch
            {
                "Chat.Admin" => (BlueChat.Domain.AdminRole?)BlueChat.Domain.AdminRole.TenantAdmin,
                "Chat.ComplianceReader" => BlueChat.Domain.AdminRole.ComplianceOfficer,
                _ => null,
            })
            .Concat(HasScope(principal, AdminCenter.Scope) && AdminCenter.IsGlobalAdmin(principal) ? [BlueChat.Domain.AdminRole.TenantAdmin] : [])
            // BlueID 1.27 (contract 13.3): the tenant-wide admin role CHAT_ADMIN, given to people only, is BlueChat's administrator.
            .Concat(principal.FindAll(AdminCenter.BlueIdAdminRoles).Any(c => c.Value == AdminCenter.ChatAdminRole) ? [BlueChat.Domain.AdminRole.TenantAdmin] : [])
            .OfType<BlueChat.Domain.AdminRole>().Distinct().Order().ToList();

    public static bool HasScope(ClaimsPrincipal principal, string scope) =>
        principal.FindAll(Scopes).SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Contains(scope, StringComparer.Ordinal);

    /// <summary>Reading needs chat.read or chat.write; any other method needs chat.write.</summary>
    public static bool AllowsMethod(ClaimsPrincipal principal, string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method)
            ? HasScope(principal, ReadScope) || HasScope(principal, WriteScope)
            : HasScope(principal, WriteScope);
}

public static class BlueIdAuthentication
{
    /// <summary>Hub paths where browsers pass the token in the query string (WebSocket cannot send headers).</summary>
    public const string HubPathPrefix = "/hubs";

    public static IServiceCollection AddBlueIdAuthentication(this IServiceCollection services, BcSettings settings)
    {
        if (settings.BlueIdRequireHttps && !settings.BlueIdAuthority.StartsWith("https://", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("BC_BLUEID_AUTHORITY must be an https:// URL (BC_BLUEID_ALLOW_HTTP=true only in tests).");
        }

        // Shared by every node (the package's defaults live in one process's memory); registered before AddBlueId.
        services.AddSingleton<IBlueIdRevocations, ValkeyRevocations>();
        services.AddSingleton<IBlueIdEventStore, ValkeyEventStore>();
        services.AddBlueId(o =>
        {
            o.Issuer = settings.BlueIdAuthority + "/";
            o.Resource = settings.BlueIdResource;
            o.ClientId = settings.BlueIdClientId;
            o.PrivateKeyPem = settings.BlueIdPrivateKeyPem;
            o.KeyId = settings.BlueIdKeyId;
            o.EventBearerToken = settings.BlueIdEventToken;
            o.PollEvents = settings.BlueIdPollEvents;
            o.BackchannelHandler = TrustedHandler(settings.BlueIdCaFile);
        });
        services.AddScoped<DirectorySync>();
        services.AddScoped<DirectoryGroupOwners>();
        services.AddScoped<TenantNames>();
        services.AddHttpContextAccessor();
        services.AddScoped<UserAccessToken>();
        services.AddScoped<GuestInvitations>();
        services.AddScoped<OrganisationTiles>();
        services.AddScoped<OrganisationMessages>();
        // BlueAdmin in development is served under its own Caddy root (BC_BLUEADMIN_CA_FILE), not BlueID's.
        services.AddHttpClient(OrganisationTiles.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => (HttpMessageHandler?)TrustedHandler(settings.BlueAdminCaFile)
            ?? new HttpClientHandler());
        services.AddScoped<AppTabTokens>();
        services.AddScoped<ExternalAccess>();
        services.AddScoped<PersonPhotos>();
        services.AddScoped<BotCaller>();
        services.AddScoped<OrganisationAppCaller>();
        services.AddScoped<BotIdentity>();
        services.AddScoped<SharedChannelGuestIdentity>();
        services.AddSingleton<DirectorySyncWorker>();
        BlueChatSessions.AddSessionCore(services);
        services.PostConfigure<JwtBearerOptions>(BlueIdDefaults.Scheme, o =>
        {
            // AddBlueId's events stay (revocation check, insufficient_claims); only where the token comes from is added.
            o.Events.OnMessageReceived = ctx =>
            {
                var path = ctx.HttpContext.Request.Path;
                if (path.StartsWithSegments(HubPathPrefix, StringComparison.Ordinal)
                    && ctx.Request.Query["access_token"].FirstOrDefault() is { Length: > 0 } token)
                {
                    ctx.Token = token;
                }

                return Task.CompletedTask;
            };
        });
        services.AddAuthorization();
        return services;
    }

    /// <summary>A handler that trusts only the given root (BlueID dev's Caddy CA, BlueID docs/12 3); null: the OS store.</summary>
    internal static SocketsHttpHandler? TrustedHandler(string? caFile)
    {
        if (string.IsNullOrEmpty(caFile))
        {
            return null;
        }

        var root = X509CertificateLoader.LoadCertificateFromFile(caFile);
        return new SocketsHttpHandler
        {
            SslOptions =
            {
                CertificateChainPolicy = new X509ChainPolicy
                {
                    TrustMode = X509ChainTrustMode.CustomRootTrust,
                    CustomTrustStore = { root },
                    RevocationMode = X509RevocationMode.NoCheck,
                },
            },
        };
    }
}
