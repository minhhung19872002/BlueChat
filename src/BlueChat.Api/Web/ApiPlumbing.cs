using System.Globalization;
using System.Net;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Localization;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace BlueChat.Api.Web;

/// <summary>Response envelope of every successful API call (spec §7.3).</summary>
public sealed record ApiResponse<T>(bool Success, T? Data, string? Message = null, IReadOnlyDictionary<string, string[]>? Errors = null);

/// <summary>The BlueAdmin contract's envelope (3.1): errors are a list of stable codes, each maybe naming a field.</summary>
public sealed record AdminCenterResponse<T>(bool Success, T? Data, string? Message, IReadOnlyList<AdminCenterFieldError> Errors);

public sealed record AdminCenterFieldError(string Code, string? Field);

public static class ApiResponse
{
    public static AdminCenterResponse<T> AdminCenter<T>(T data) => new(true, data, null, []);

    public static ApiResponse<T> Ok<T>(T data) => new(true, data);
}

/// <summary>
/// What a page sends as it goes away (text being written, a hang-up) carries this header: its connection closes with the page, and that must
/// not cancel the work half way (BUG-375).
/// </summary>
public static class LeavingRequests
{
    public const string Header = "X-BlueChat-Leaving";

    public static IApplicationBuilder UseLeavingRequests(this IApplicationBuilder app) => app.Use((ctx, next) =>
    {
        if (ctx.Request.Headers.ContainsKey(Header))
        {
            ctx.RequestAborted = CancellationToken.None;
        }

        return next(ctx);
    });
}

/// <summary>
/// Admin endpoints declare the permission they need (spec §7.2: chat.admin.&lt;group&gt;.&lt;action&gt;). The scan test fails
/// for any endpoint without [RequirePermission], [SelfGuarded] or [AllowAnonymous].
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
public sealed class RequirePermissionAttribute(string permission) : Attribute, IAsyncAuthorizationFilter
{
    public string Permission { get; } = permission;

    public Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (context.HttpContext.User.Identity?.IsAuthenticated != true)
        {
            context.Result = new ChallengeResult();
            return Task.CompletedTask;
        }

        var me = context.HttpContext.RequestServices.GetRequiredService<ICurrentUser>();
        if (!me.IsResolved || !me.Has(Permission))
        {
            context.Result = Problems.Result(context.HttpContext, HttpStatusCode.Forbidden, "forbidden");
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// An endpoint of BlueAdmin's contract (docs/00 D81). Only BlueAdmin's tokens reach it (the identity middleware); here: BlueAdmin
/// acting for a person needs <see cref="Permission"/> of that person in BlueChat; BlueAdmin's own token (AdminCenter.Read) only where
/// <see cref="App"/> allows; a support session never where <see cref="Write"/> is set.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
public sealed class AdminCenterAccessAttribute(string permission) : Attribute, IAsyncAuthorizationFilter
{
    public string Permission { get; } = permission;

    public bool App { get; init; }

    public bool Write { get; init; }

    public Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        if (http.User.Identity?.IsAuthenticated != true)
        {
            context.Result = new ChallengeResult();
            return Task.CompletedTask;
        }

        var caller = AdminCenter.Caller(http);
        var me = http.RequestServices.GetRequiredService<ICurrentUser>();
        string? refusal = caller switch
        {
            null => "insufficient_scope",
            { IsApp: true } => App && !Write ? null : "insufficient_scope",
            _ when !me.IsResolved || !me.Has(Permission) => "forbidden",
            { IsSupport: true } when Write => "support_session_read_only",
            _ => null,
        };
        if (refusal is not null)
        {
            context.Result = Problems.Result(http, HttpStatusCode.Forbidden, refusal);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// An authenticated endpoint that only touches the caller's own data; <see cref="Reason"/> says why no permission is
/// needed. The guard itself is authentication (applied by [Authorize]).
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
public sealed class SelfGuardedAttribute(string reason) : AuthorizeAttribute
{
    public string Reason { get; } = reason;
}

/// <summary>RFC 7807 with a stable `code` and a title in the caller's language (spec §0.2).</summary>
public static class Problems
{
    public static ObjectResult Result(HttpContext ctx, HttpStatusCode status, string code,
        IReadOnlyDictionary<string, string[]>? errors = null) =>
        AdminCenter.IsPath(ctx.Request.Path)
            ? new(AdminCenterError(ctx, code, [])) { StatusCode = (int)status }
            : new(Build(ctx, (int)status, code, errors)) { StatusCode = (int)status, ContentTypes = { "application/problem+json" } };

    /// <summary>The BlueAdmin contract's error shape (3.1): the envelope with a message in the caller's language and stable codes.</summary>
    public static AdminCenterResponse<object> AdminCenterError(HttpContext ctx, string code, IReadOnlyList<AdminCenterFieldError> fields) =>
        new(false, null, JsonStringLocalizerFactory.Get("error." + code, RequestCulture(ctx)),
            [new AdminCenterFieldError(code, null), .. fields.Where(f => f.Field is not null)]);

    public static ProblemDetails Build(HttpContext ctx, int status, string code, IReadOnlyDictionary<string, string[]>? errors = null)
    {
        var culture = RequestCulture(ctx);
        var p = new ProblemDetails
        {
            Status = status,
            Title = JsonStringLocalizerFactory.Get("error." + code, culture),
            Type = "https://bluechat.test/errors/" + code,
            Instance = ctx.Request.Path,
        };
        p.Extensions["code"] = code;
        p.Extensions["traceId"] = ctx.TraceIdentifier;
        if (errors is not null)
        {
            p.Extensions["errors"] = errors;
        }

        return p;
    }

    public static async Task WriteAsync(HttpContext ctx, HttpStatusCode status, string code)
    {
        ctx.Response.StatusCode = (int)status;
        if (AdminCenter.IsPath(ctx.Request.Path))
        {
            await ctx.Response.WriteAsJsonAsync(AdminCenterError(ctx, code, []));
            return;
        }

        ctx.Response.ContentType = "application/problem+json";
        await ctx.Response.WriteAsJsonAsync(Build(ctx, (int)status, code), (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json");
    }

    /// <summary>Language for user-facing text: Accept-Language best match among the shipped languages.</summary>
    public static CultureInfo RequestCulture(HttpContext ctx)
    {
        var header = ctx.Request.Headers.AcceptLanguage.ToString();
        foreach (var part in header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var tag = part.Split(';')[0];
            try
            {
                var culture = CultureInfo.GetCultureInfo(tag);
                if (JsonStringLocalizerFactory.Resolve(culture) != JsonStringLocalizerFactory.Fallback || tag.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                {
                    return culture;
                }
            }
            catch (CultureNotFoundException)
            {
            }
        }

        return CultureInfo.GetCultureInfo(JsonStringLocalizerFactory.Fallback);
    }

    /// <summary>Maps exceptions to problem+json; unexpected ones become 500 internal_error without details.</summary>
    public static void UseBlueChatExceptionHandler(this WebApplication app) =>
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            // What the API refuses on purpose is an answer, not a fault to log with its stack (BUG-159).
            SuppressDiagnosticsCallback = context => context.Exception is AppException or ValidationException or BadHttpRequestException,
            ExceptionHandler = WriteErrorAsync,
        });

    public static async Task WriteErrorAsync(HttpContext ctx)
    {
        var error = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
        switch (error)
        {
            case AppException a:
                await WriteAsync(ctx, (HttpStatusCode)a.Status, a.Code);
                break;
            case ValidationException v when AdminCenter.IsPath(ctx.Request.Path):
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(AdminCenterError(ctx, "validation_failed",
                    v.Errors.Select(f => new AdminCenterFieldError(f.ErrorCode.StartsWith("field_", StringComparison.Ordinal) ? f.ErrorCode : "field_invalid",
                        ToCamel(f.PropertyName))).ToList()));
                break;
            case ValidationException v:
                var culture = RequestCulture(ctx);
                var errors = v.Errors.GroupBy(f => ToCamel(f.PropertyName))
                    .ToDictionary(g => g.Key, g => g.Select(f => JsonStringLocalizerFactory.Get("error." + Code(f.ErrorCode), culture)).Distinct().ToArray());
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(Build(ctx, 400, "validation_failed", errors),
                    (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json");
                break;
            case BadHttpRequestException:
                await WriteAsync(ctx, HttpStatusCode.BadRequest, "bad_request");
                break;
            // Valkey did not answer in time (a busy machine): the same request usually works a moment later, so say that (BUG-209).
            case StackExchange.Redis.RedisTimeoutException or StackExchange.Redis.RedisConnectionException:
                ctx.Response.Headers.RetryAfter = "2";
                await WriteAsync(ctx, HttpStatusCode.ServiceUnavailable, "temporarily_unavailable");
                break;
            default:
                await WriteAsync(ctx, HttpStatusCode.InternalServerError, "internal_error");
                break;
        }
    }

    private static string Code(string errorCode) =>
        errorCode.Contains('_', StringComparison.Ordinal) && errorCode == errorCode.ToLowerInvariant() ? errorCode : "validation_failed";

    private static string ToCamel(string path) =>
        string.Join('.', path.Split('.').Where(p => p != "Settings" || path == "Settings")
            .Select(p => p.Length == 0 ? p : char.ToLowerInvariant(p[0]) + p[1..]));
}
