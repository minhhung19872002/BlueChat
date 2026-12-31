using System.Net;
using System.Threading.RateLimiting;
using BlueChat.Api.Web;
using BlueChat.Application;
using BlueChat.Infrastructure;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Serilog;

InfrastructureServices.UseInvariantProcessCulture();

var builder = WebApplication.CreateBuilder(args);
var settings = BcSettings.Load(builder.Configuration);
settings.RequireS3(); // files need the object store (docs/00 D15)
builder.AddBlueChatLogging(settings, "api");
builder.Services.AddBlueChatInfrastructure(settings);
builder.Services.AddBlueChatApplication();
// Background jobs of the API node; safe on several nodes at once (rows are claimed with SKIP LOCKED).
builder.Services.AddHostedService<BlueChat.Infrastructure.Chat.UrgentReminderWorker>();
builder.Services.AddHostedService<BlueChat.Infrastructure.Meetings.MeetingChatAccessWorker>();
builder.Services.AddHostedService<BlueChat.Infrastructure.Chat.ScheduledSendWorker>();
builder.Services.AddHostedService<BlueChat.Infrastructure.Files.FileCleanupWorker>();
builder.Services.AddHostedService<BlueChat.Infrastructure.Activity.ActivityCleanupWorker>();
builder.Services.AddHostedService<BlueChat.Infrastructure.Push.PushWorker>();
builder.Services.AddHostedService<BlueChat.Infrastructure.Activity.MissedDigestWorker>();
builder.Services.AddHostedService<BlueChat.Infrastructure.Meetings.MeetingMailWorker>();
builder.Services.AddHostedService<TenantPurgeWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BlueChat.Infrastructure.Identity.DirectorySyncWorker>());
builder.Services.AddHostedService<BlueChat.Infrastructure.Calls.CallSweepWorker>();
builder.Services.AddHostedService<BlueChat.Infrastructure.Calls.RecordingEventsWorker>();
builder.Services.AddHostedService<BlueChat.Infrastructure.Calls.RecordingExpiryWorker>();
builder.Services.AddHostedService<BlueChat.Application.Features.Apps.OutgoingWebhookWorker>();
builder.Services.AddHostedService<BlueChat.Application.Features.Chat.ExternalChatWorker>();
builder.Services.AddHostedService<BlueChat.Application.Features.Apps.WorkflowWorker>();
builder.Services.AddHostedService<BlueChat.Application.Features.Apps.ChangeNotificationWorker>();
builder.Services.AddHostedService<BlueChat.Application.Features.Chat.MessageReminderWorker>();
builder.Services.AddHostedService<BlueChat.Application.Features.Teams.TeamExpiryWorker>();
builder.Services.AddHostedService<BlueChat.Application.Features.Apps.BotActivityWorker>();
builder.Services.AddHostedService<BlueChat.Infrastructure.Compliance.RetentionWorker>();
builder.Services.AddHostedService<BlueChat.Application.Features.Meetings.WebinarReminderWorker>();
builder.Services.AddHostedService<BlueChat.Application.Features.Meetings.RoomReleaseWorker>();
builder.Services.AddHostedService<BlueChat.Application.Features.Meetings.BreakoutTimerWorker>();
builder.Services.AddBlueIdAuthentication(settings);
builder.Services.AddBlueIdSignIn(settings);
builder.Services.AddControllers(o => o.ModelBinderProviders.Insert(0, new UtcQueryTimeBinder()))
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new UtcJsonTimes()));
builder.Services.AddProblemDetails();
builder.Services.Configure<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>(o =>
    o.InvalidModelStateResponseFactory = ctx => Problems.Result(ctx.HttpContext, HttpStatusCode.BadRequest, "bad_request",
        ctx.ModelState.Where(kv => kv.Value?.Errors.Count > 0)
            .ToDictionary(kv => kv.Key, _ => BadRequestCode)));
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(settings.WebUrl)
    .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE", "HEAD")
    .WithHeaders("Content-Type", "Authorization", "Accept-Language", BlueChatSessions.CsrfHeader, LeavingRequests.Header, BlueChat.Infrastructure.Calls.GuestPasses.Header, "Tus-Resumable", "Upload-Length", "Upload-Metadata", "Upload-Offset")
    .WithExposedHeaders("Location", "Upload-Offset", "Upload-Length", "Tus-Resumable")
    .SetPreflightMaxAge(TimeSpan.FromHours(1))));
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
    foreach (var cidr in settings.TrustedProxies)
    {
        o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
    }
});
builder.Services.AddRateLimiter(o =>
{
    // Per signed-in user (sub), else per client IP. Generous: protects the service, not a business limit.
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => RateLimitPartition.GetTokenBucketLimiter(
        ctx.User.FindFirst(BlueIdClaims.Subject)?.Value ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = 200, TokensPerPeriod = 100, ReplenishmentPeriod = TimeSpan.FromSeconds(1), QueueLimit = 0,
        }));
    o.OnRejected = (ctx, _) => new ValueTask(Problems.WriteAsync(ctx.HttpContext, HttpStatusCode.TooManyRequests, "rate_limited"));
});
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen();
}

var app = builder.Build();

// One process applies migrations at start (EF Core takes a database lock, so parallel replicas are safe).
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<BlueChatDbContext>().Database.MigrateAsync();
}

app.UseForwardedHeaders();
app.UseLeavingRequests();
// Every answer under /blueadmin, errors included, names the BlueAdmin contract BlueChat implements (docs/00 D81).
app.Use((ctx, next) =>
{
    if (AdminCenter.IsPath(ctx.Request.Path))
    {
        ctx.Response.OnStarting(() =>
        {
            ctx.Response.Headers[AdminCenter.VersionHeader] = AdminCenter.Version;
            return Task.CompletedTask;
        });
    }

    return next(ctx);
});
// Outside the exception handler, so the log has the status the caller got: a refusal (404, 409…) is not a server error (BUG-159).
// Request logs never carry a secret: an incoming webhook's URL ends in its secret (security review, BUG-078).
app.UseSerilogRequestLogging(o => o.GetMessageTemplateProperties = (ctx, path, elapsed, status) =>
[
    new Serilog.Events.LogEventProperty("RequestMethod", new Serilog.Events.ScalarValue(ctx.Request.Method)),
    new Serilog.Events.LogEventProperty("RequestPath", new Serilog.Events.ScalarValue(BlueChat.Api.Web.LogRedaction.Path(path))),
    new Serilog.Events.LogEventProperty("StatusCode", new Serilog.Events.ScalarValue(status)),
    new Serilog.Events.LogEventProperty("Elapsed", new Serilog.Events.ScalarValue(elapsed)),
]);
app.UseBlueChatExceptionHandler();
// Registered before authentication/authorization so their 401/403/404 without a body get a problem+json body.
app.UseStatusCodePages(async ctx =>
{
    var http = ctx.HttpContext;
    if (http.Response.HasStarted)
    {
        return;
    }

    var code = http.Response.StatusCode switch
    {
        401 => BlueChat.Infrastructure.Identity.AdminCenter.IsPath(http.Request.Path) ? "unauthorized" : "unauthenticated",
        403 => "forbidden",
        404 => "not_found",
        405 => "bad_request",
        _ => null,
    };
    if (code is not null)
    {
        await Problems.WriteAsync(http, (HttpStatusCode)http.Response.StatusCode, code);
    }
});
// Server-made text (built-in team templates) follows the caller's language; formatting stays invariant (CurrentCulture).
app.Use((ctx, next) =>
{
    System.Globalization.CultureInfo.CurrentUICulture = Problems.RequestCulture(ctx);
    return next(ctx);
});
app.UseCors();
app.UseAuthentication();
app.UseBlueChatCsrf(settings);
app.UseBlueChatIdentity((ctx, failure) => Problems.WriteAsync(ctx, HttpStatusCode.Forbidden, failure switch
{
    ResolveFailure.TenantSuspended => "tenant_suspended",
    ResolveFailure.UserLocked => "user_locked",
    ResolveFailure.NotAllowed => "token_not_allowed",
    ResolveFailure.GuestAccessDisabled => "guest_access_disabled",
    ResolveFailure.InsufficientScope => "insufficient_scope",
    _ => "missing_tenant_claim",
}));
app.UseRateLimiter();
app.UseAuthorization();
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapBlueChatHealth();
app.MapBlueChatAuth(settings);
app.MapMeetingResponses();
app.MapControllers();
await app.RunAsync();

/// <summary>Entry point marker for WebApplicationFactory in integration tests.</summary>
public partial class Program
{
    private static readonly string[] BadRequestCode = ["bad_request"];
}
