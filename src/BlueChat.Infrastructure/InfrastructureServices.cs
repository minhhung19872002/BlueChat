using System.Globalization;
using System.Security.Claims;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Storage;
using BlueChat.Infrastructure.Realtime;
using BlueChat.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Formatting.Compact;
using StackExchange.Redis;

namespace BlueChat.Infrastructure;

public static class InfrastructureServices
{
    /// <summary>Every BlueChat process formats and parses with the invariant culture (spec §0.2, §13).</summary>
    public static void UseInvariantProcessCulture()
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
    }

    /// <summary>Serilog: structured JSON to stdout and a rolling file per process (spec §1).</summary>
    public static void AddBlueChatLogging(this IHostApplicationBuilder builder, BcSettings settings, string process)
    {
        Log.Logger = new LoggerConfiguration()
            .ReadFrom.Configuration(builder.Configuration)
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", Serilog.Events.LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("process", process)
            .WriteTo.Console(new CompactJsonFormatter())
            .WriteTo.File(new CompactJsonFormatter(), Path.Combine(settings.LogDirectory, $"{process}-.json"),
                rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
            .CreateLogger();
        builder.Services.AddSerilog();
    }

    public static IServiceCollection AddBlueChatInfrastructure(this IServiceCollection services, BcSettings settings)
    {
        services.AddSingleton(settings);
        services.AddSingleton(TimeProvider.System);
        services.AddMemoryCache();
        services.AddScoped<ITenantContext, TenantContext>();
        services.AddScoped<AuditColumnsInterceptor>();
        services.AddScoped<TeamChangeNotifications>();
        services.AddScoped<ChannelAutoMembers>();
        services.AddDbContext<BlueChatDbContext>((sp, o) => o
            .UseNpgsql(settings.DbConnection, n => n.MigrationsHistoryTable("__ef_migrations", "tenant"))
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(sp.GetRequiredService<ChannelAutoMembers>(), sp.GetRequiredService<TeamChangeNotifications>(), sp.GetRequiredService<AuditColumnsInterceptor>()));
        services.AddScoped<AuditWriter>();
        services.AddScoped<AuditChainVerifier>();

        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(ValkeyOptions(settings.Valkey)));
        services.AddSingleton<IUserEventPublisher, ValkeyUserEventPublisher>();
        services.AddScoped<IMessageStore, MessageStore>();
        services.AddScoped<Activity.ActivityFeed>();
        services.AddScoped<Activity.ActivityCleanup>();
        services.AddSingleton<Presence.PresenceStore>();
        services.AddScoped<Push.PushOutbox>();
        services.AddSingleton<Activity.MissedDigest>();
        services.AddSingleton<Meetings.MeetingMails>();
        services.AddSingleton<Meetings.MeetingResponseLinks>();
        services.AddSingleton<Meetings.MeetingJoinSecrets>();
        services.AddHttpClient<Push.PushSender>(client => client.Timeout = TimeSpan.FromSeconds(10));
        services.AddScoped<UrgentReminders>();
        services.AddScoped<Meetings.MeetingChatAccess>();
        services.AddSingleton<Calls.CallTicketKeys>();
        services.AddSingleton<Calls.GuestPasses>();
        services.AddSingleton<Chat.WebhookRateLimit>();
        services.AddSingleton<Common.PublicFormLimit>();
        services.AddSingleton<Calls.GuestJoinLimit>();
        services.AddSingleton(new Chat.OutgoingWebhookOptions
        {
            Addresses = BlueChat.Turn.PeerAddressPolicy.DenyPrivateExcept(settings.CallbackAllowNetworks), AllowHttp = settings.CallbackAllowHttp,
        });
        services.AddSingleton<Chat.OutgoingWebhookSender>();
        services.AddSingleton<Chat.OutgoingWebhookKeys>();
        services.AddSingleton<Calls.MediaNodes>();
        services.AddScoped<Calls.CallEndings>();
        services.AddScoped<Calls.CallSweep>();
        services.AddSingleton<Calls.Recorders>();
        services.AddScoped<Calls.Rewinds>();
        services.AddScoped<Calls.RecordingFinisher>();
        services.AddScoped<ScheduledSender>();
        services.AddSingleton(new LinkPreviewOptions());
        if (settings.S3 is { } s3)
        {
            services.AddSingleton(s3);
            services.AddHttpClient<IObjectStore, S3ObjectStore>();
            services.AddScoped<BlueChat.Infrastructure.Files.FileUploads>();
            services.AddScoped<BlueChat.Infrastructure.Files.FileCleanup>();
            services.AddScoped<BlueChat.Infrastructure.Calls.RecordingExpiry>();
            services.AddScoped<BlueChat.Infrastructure.Compliance.RetentionSweep>();
            services.AddScoped<BlueChat.Infrastructure.Compliance.InformationBarriers>();
            services.AddScoped<BlueChat.Infrastructure.Compliance.DataLossPrevention>();
            services.AddScoped<BlueChat.Infrastructure.Compliance.DlpGate>();
            services.AddScoped<TenantPurge>();
        }
        services.AddSingleton<LinkPreviewFetcher>();
        services.AddScoped<JobIdentity>();
        services.AddScoped<IPolicyResolver, PolicyResolver>();

        services.AddScoped<CurrentUser>();
        services.AddScoped<ICurrentUser>(sp => sp.GetRequiredService<CurrentUser>());
        services.AddScoped<IdentityResolver>();
        services.AddSingleton<DirectoryListeners>();

        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("postgres", tags: ["ready"])
            .AddCheck<ValkeyHealthCheck>("valkey", tags: ["ready"]);
        return services;
    }

    public static ConfigurationOptions ValkeyOptions(string connection)
    {
        var o = ConfigurationOptions.Parse(connection);
        o.AbortOnConnectFail = false; // keep retrying; readiness reports the outage
        o.ClientName = "bluechat";
        return o;
    }

    /// <summary>/health/live (process up) and /health/ready (PostgreSQL and Valkey reachable).</summary>
    public static void MapBlueChatHealth(this WebApplication app)
    {
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();
    }

    /// <summary>
    /// Cross-site request forgery (docs/00 D32): a request that uses the session cookie and changes something must carry
    /// <see cref="BlueChatSessions.CsrfHeader"/>, and a hub connection made with the cookie must come from the web's origin.
    /// Bearer requests are not affected (browsers never add an Authorization header on their own).
    /// </summary>
    public static IApplicationBuilder UseBlueChatCsrf(this IApplicationBuilder app, BcSettings settings) =>
        app.Use(async (ctx, next) =>
        {
            var request = ctx.Request;
            if (request.Headers.Authorization.Count == 0 && request.Cookies.ContainsKey(BlueChatSessions.CookieName))
            {
                var safe = HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || HttpMethods.IsOptions(request.Method);
                var hub = request.Path.StartsWithSegments(BlueIdAuthentication.HubPathPrefix, StringComparison.Ordinal);
                var origin = request.Headers.Origin.FirstOrDefault();
                var forged = (!safe && request.Path.StartsWithSegments("/api", StringComparison.Ordinal)
                                 && request.Headers[BlueChatSessions.CsrfHeader] != "1")
                             || (hub && origin is not null && !string.Equals(origin, settings.WebUrl, StringComparison.OrdinalIgnoreCase));
                if (forged)
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    ctx.Response.ContentType = "application/problem+json; charset=utf-8";
                    await ctx.Response.WriteAsJsonAsync(new { success = false, status = 403, code = "csrf_required" });
                    return;
                }
            }

            await next(ctx);
        });

    /// <summary>
    /// After authentication: map the BlueID principal to tenant + user (provisioning on first sign-in). Anonymous
    /// requests pass through untouched; endpoints that need a user are guarded by authorization.
    /// </summary>
    public static IApplicationBuilder UseBlueChatIdentity(this IApplicationBuilder app, Func<HttpContext, ResolveFailure, Task> onFailure) =>
        app.Use(async (ctx, next) =>
        {
            if (ctx.User.Identity?.IsAuthenticated == true)
            {
                // The Bot API takes a bot's application token and nothing else; no other path takes one (docs/00 D91).
                if (ctx.Request.Path.StartsWithSegments(BotIdentity.PathPrefix, StringComparison.Ordinal))
                {
                    if (!await ctx.RequestServices.GetRequiredService<BotIdentity>().ResolveAsync(ctx.User, ctx.RequestAborted))
                    {
                        await onFailure(ctx, ResolveFailure.InsufficientScope);
                        return;
                    }

                    await next(ctx);
                    return;
                }

                // A person of another organisation in the host's shared channel (docs/00 D92): BlueChat's own clients only, posts only.
                if (SharedChannelGuests.Host(ctx) is { } host)
                {
                    if (!SharedChannelGuests.Allows(ctx.Request.Method, ctx.Request.Path) || !PublicApi.IsFirstParty(ctx.User, ctx.RequestServices.GetRequiredService<BcSettings>())
                        || !BlueIdClaims.AllowsMethod(ctx.User, ctx.Request.Method)
                        || !await ctx.RequestServices.GetRequiredService<SharedChannelGuestIdentity>().ResolveAsync(ctx.User, host,
                            SharedChannelGuests.IsCallPath(ctx.Request.Method, ctx.Request.Path), ctx.RequestAborted))
                    {
                        await onFailure(ctx, ResolveFailure.NotAllowed);
                        return;
                    }

                    await next(ctx);
                    return;
                }

                var resolver = ctx.RequestServices.GetRequiredService<IdentityResolver>();
                // An organisation's application with an organisation-wide read role: its subscriptions and the messages they name (docs/00 D90).
                if (OrganisationApps.AppTenant(ctx.User, ctx.Request.Method, ctx.Request.Path) is { } subscriberTenant)
                {
                    await resolver.ResolveAppTenantAsync(subscriberTenant, ctx.RequestAborted);
                    var jobs = ctx.RequestServices.GetRequiredService<JobIdentity>();
                    // Team.Manage.All changes act under the application's own user (shown as the one who made them); reads act for no one.
                    var manages = !HttpMethods.IsGet(ctx.Request.Method) && OrganisationApps.Roles(ctx.Request.Method, ctx.Request.Path) is [OrganisationApps.ManageTeamsRole];
                    var client = ctx.User.FindFirstValue("client_id") ?? ctx.User.FindFirstValue("azp");
                    if (ctx.RequestServices.GetRequiredService<ITenantContext>().TenantId is not { } subscriber || subscriber == Guid.Empty
                        || (manages && client is null)
                        || await (manages
                            ? jobs.ActAsApplicationAsync(subscriber, client!, ctx.User.FindFirstValue("name") ?? ctx.User.FindFirstValue("app_displayname"), ctx.RequestAborted)
                            : jobs.ActForTenantAsync(subscriber, ctx.RequestAborted)) != ResolveFailure.None)
                    {
                        await onFailure(ctx, ResolveFailure.TenantSuspended);
                        return;
                    }

                    if (manages)
                    {
                        ctx.RequestServices.GetRequiredService<OrganisationAppCaller>().Set(client!);
                    }

                    await next(ctx);
                    return;
                }

                // BlueAdmin's tokens open /blueadmin and nothing else; nothing else opens /blueadmin (docs/00 D81).
                var adminPath = AdminCenter.IsPath(ctx.Request.Path);
                var adminScope = BlueIdClaims.HasScope(ctx.User, AdminCenter.Scope);
                if (adminPath && AdminCenter.AppTenant(ctx.User) is { } appTenant)
                {
                    await resolver.ResolveAppTenantAsync(appTenant, ctx.RequestAborted);
                    AdminCenter.SetCaller(ctx, new AdminCenterCaller(IsApp: true, IsSupport: false));
                    await next(ctx);
                    return;
                }

                if (adminPath != adminScope || (adminPath && !BlueIdClaims.IsUserToken(ctx.User)))
                {
                    await onFailure(ctx, ResolveFailure.InsufficientScope);
                    return;
                }

                var failure = await resolver.ResolveAsync(ctx.User, ctx.RequestAborted);
                if (adminPath)
                {
                    AdminCenter.SetCaller(ctx, new AdminCenterCaller(IsApp: false, IsSupport: AdminCenter.IsSupportSession(ctx.User)));
                }
                else if (failure == ResolveFailure.None)
                {
                    // BlueChat's own clients: the whole API by chat.read / chat.write. Any other application: the public API by its
                    // scopes only (docs/00 D89).
                    if (PublicApi.IsFirstParty(ctx.User, ctx.RequestServices.GetRequiredService<BcSettings>()))
                    {
                        if (!BlueIdClaims.AllowsMethod(ctx.User, ctx.Request.Method))
                        {
                            failure = ResolveFailure.NotAllowed;
                        }
                    }
                    else if (!PublicApi.Allows(ctx.User, ctx.Request.Method, ctx.Request.Path))
                    {
                        failure = ResolveFailure.InsufficientScope;
                    }
                }

                if (failure != ResolveFailure.None)
                {
                    await onFailure(ctx, failure);
                    return;
                }
            }

            await next(ctx);
        });
}

internal sealed class DatabaseHealthCheck(BlueChatDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default) =>
        await db.Database.CanConnectAsync(ct) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("postgres unreachable");
}

internal sealed class ValkeyHealthCheck(IConnectionMultiplexer valkey) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        try
        {
            await valkey.GetDatabase().PingAsync();
            return HealthCheckResult.Healthy();
        }
        catch (RedisException e)
        {
            return HealthCheckResult.Unhealthy("valkey unreachable", e);
        }
    }
}
