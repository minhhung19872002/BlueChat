using System.Globalization;
using System.Text.Json;
using BlueChat.Application.Features.Admin;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace BlueChat.Application.Features.AdminCenter;

// BlueAdmin's product admin contract 1.0 (BlueAdmin docs/05, docs/00 D81): what BlueAdmin shows of BlueChat. Texts come in pairs,
// a stable key and the text in the caller's language (Accept-Language, contract 3.2), from BlueChat's own resources.

public sealed record AdminCenterMetric(string Key, string LabelKey, string Label, double Value, string Unit, double? Limit = null);

public sealed record AdminCenterTarget(string Type, string Id);

public sealed record AdminCenterAction(string Code, string Severity, string TitleKey, string Title, string DescriptionKey, string Description, int Count,
    string? DeepLink, AdminCenterTarget? Target = null);

public sealed record AdminCenterSummaryDto(string Product, IReadOnlyList<AdminCenterMetric> Metrics, IReadOnlyList<AdminCenterAction> Actions, DateTimeOffset GeneratedAt);

public sealed record AdminCenterComponent(string Key, string LabelKey, string Label, string Status, DateTimeOffset CheckedAt, string? MessageKey = null,
    string? Message = null);

public sealed record AdminCenterHealthDto(string Status, IReadOnlyList<AdminCenterComponent> Components, DateTimeOffset CheckedAt);

public sealed record AdminCenterLink(string Key, string LabelKey, string Label, string? Url = null, string? UrlTemplate = null);

public sealed record AdminCenterLinksDto(IReadOnlyList<AdminCenterLink> Items);

public sealed record GetAdminCenterSummary : IRequest<AdminCenterSummaryDto>;

public sealed record GetAdminCenterHealth : IRequest<AdminCenterHealthDto>;

public sealed record GetAdminCenterLinks : IRequest<AdminCenterLinksDto>;

public static class AdminCenterTexts
{
    public const string Product = "CHAT";

    /// <summary>A text of the contract in the request's language (set from Accept-Language for every request).</summary>
    public static string Text(string key) => JsonStringLocalizerFactory.Get(key, CultureInfo.CurrentUICulture);

    public static string Text(string key, params object[] args) => string.Format(CultureInfo.CurrentUICulture, Text(key), args);
}

/// <summary>
/// The home page card (contract 4): people active in the last 7 days, teams, channels, meetings held today; to do: teams with no
/// owner, media nodes near their capacity.
/// </summary>
public sealed class GetAdminCenterSummaryHandler(BlueChatDbContext db, IMediator mediator, MediaNodes nodes, BcSettings settings, TimeProvider clock)
    : IRequestHandler<GetAdminCenterSummary, AdminCenterSummaryDto>
{
    /// <summary>A node this full takes few more people: an admin should add capacity.</summary>
    public const double NodeBusyShare = 0.9;

    public async Task<AdminCenterSummaryDto> Handle(GetAdminCenterSummary request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var usage = await mediator.Send(new GetUsageReport(now.AddDays(-7), now), ct);
        var teams = await db.Teams.CountAsync(ct);
        var channels = await db.Channels.CountAsync(ct);
        var meetingCalls = await (from c in db.Calls
                                  join m in db.Meetings on c.ConversationId equals m.ConversationId
                                  where c.AnsweredAt >= today || (c.AnsweredAt == null && c.CreatedAt >= today)
                                  select c.Id).CountAsync(ct);
        var ownerless = await db.Teams.CountAsync(t => t.BlueIdGroupId == null && !db.TeamMembers.Any(m => m.TeamId == t.Id && m.Role == TeamMemberRole.Owner), ct);
        var busy = (await nodes.LiveAsync()).Count(n => n.Capacity > 0 && n.Participants >= NodeBusyShare * n.Capacity);

        var metrics = new List<AdminCenterMetric>
        {
            Metric("activeUsers", "admin_center.summary.active_users", usage.ActiveUsers),
            Metric("teams", "admin_center.summary.teams", teams),
            Metric("channels", "admin_center.summary.channels", channels),
            Metric("meetingsToday", "admin_center.summary.meetings_today", meetingCalls),
        };
        var actions = new List<AdminCenterAction>();
        if (ownerless > 0)
        {
            actions.Add(Action("CHAT_TEAMS_OWNERLESS", "WARNING", "admin_center.action.ownerless", ownerless, settings.WebUrl + "/admin"));
        }

        if (busy > 0)
        {
            actions.Add(Action("CHAT_MEDIA_NODES_BUSY", "WARNING", "admin_center.action.media_busy", busy, null));
        }

        return new AdminCenterSummaryDto(AdminCenterTexts.Product, metrics, actions, now);
    }

    private static AdminCenterMetric Metric(string key, string labelKey, int value) => new(key, labelKey, AdminCenterTexts.Text(labelKey), value, "count");

    private static AdminCenterAction Action(string code, string severity, string key, int count, string? link) =>
        new(code, severity, key, AdminCenterTexts.Text(key, count), key + ".help", AdminCenterTexts.Text(key + ".help"), count, link);
}

/// <summary>
/// The service's state (contract 13): messaging (the database and the relay to the gateways), calls and meetings (live media nodes),
/// recording (live recorders; left out where the operator runs none, P-CHAT-22). Never names hosts or addresses. TURN servers report nowhere BlueChat reads, so they are not listed.
/// </summary>
public sealed class GetAdminCenterHealthHandler(HealthCheckService health, MediaNodes nodes, IConnectionMultiplexer valkey, TimeProvider clock, BcSettings settings)
    : IRequestHandler<GetAdminCenterHealth, AdminCenterHealthDto>
{
    public async Task<AdminCenterHealthDto> Handle(GetAdminCenterHealth request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var report = await health.CheckHealthAsync(r => r.Tags.Contains("ready"), ct);
        var messaging = report.Status == HealthStatus.Healthy ? "OPERATIONAL" : "INTERRUPTED";

        var live = await nodes.LiveAsync();
        var media = live.Count == 0 ? "INTERRUPTED" : live.All(n => n.Participants >= n.Capacity) ? "DEGRADED" : "OPERATIONAL";

        var recorders = await LiveRecordersAsync();
        var recording = recorders.Count == 0 ? "INTERRUPTED" : recorders.All(r => r.Recordings >= r.Capacity) ? "DEGRADED" : "OPERATIONAL";

        var components = new List<AdminCenterComponent>
        {
            Component("messaging", messaging, now),
            Component("calls", media, now),
        };
        if (settings.RecordingDeployed || recorders.Count > 0)
        {
            components.Add(Component("recording", recording, now));
        }

        var worst = components.Select(c => c.Status).OrderByDescending(Rank).First();
        return new AdminCenterHealthDto(worst, components, now);
    }

    private static int Rank(string status) => status switch { "INTERRUPTED" => 2, "DEGRADED" => 1, _ => 0 };

    private static AdminCenterComponent Component(string key, string status, DateTimeOffset at)
    {
        var labelKey = $"admin_center.health.{key}";
        var messageKey = status == "OPERATIONAL" ? null : $"{labelKey}.{status.ToLowerInvariant()}";
        return new AdminCenterComponent(key, labelKey, AdminCenterTexts.Text(labelKey), status, at, messageKey,
            messageKey is null ? null : AdminCenterTexts.Text(messageKey));
    }

    private async Task<List<BlueChat.Media.Recording.RecorderInfo>> LiveRecordersAsync()
    {
        var db = valkey.GetDatabase();
        var list = new List<BlueChat.Media.Recording.RecorderInfo>();
        foreach (var id in await db.SetMembersAsync(BlueChat.Media.Recording.RecorderProtocol.Registry))
        {
            var value = await db.StringGetAsync(BlueChat.Media.Recording.RecorderProtocol.KeyFor(id.ToString()));
            if (value.IsNullOrEmpty)
            {
                continue;
            }

            try
            {
                if (JsonSerializer.Deserialize<BlueChat.Media.Recording.RecorderInfo>(value.ToString(), BlueChat.Media.Recording.RecorderProtocol.Json) is { } info)
                {
                    list.Add(info);
                }
            }
            catch (JsonException)
            {
                // Something else under the key: not a usable recorder.
            }
        }

        return list;
    }
}

/// <summary>Deep links (contract 12): BlueChat's admin centre in the web app. BlueChat has no admin page per person.</summary>
public sealed class GetAdminCenterLinksHandler(BcSettings settings) : IRequestHandler<GetAdminCenterLinks, AdminCenterLinksDto>
{
    public Task<AdminCenterLinksDto> Handle(GetAdminCenterLinks request, CancellationToken ct) =>
        Task.FromResult(new AdminCenterLinksDto(
        [
            new AdminCenterLink("admin_center", "admin_center.link.admin_center", AdminCenterTexts.Text("admin_center.link.admin_center"), settings.WebUrl + "/admin"),
            new AdminCenterLink("reports", "admin_center.link.reports", AdminCenterTexts.Text("admin_center.link.reports"), settings.WebUrl + "/admin"),
        ]));
}
