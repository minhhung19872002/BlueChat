using System.Globalization;
using System.Text;
using BlueChat.Application.Features.Admin;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.AdminCenter;

public sealed record AdminCenterColumn(string Key, string Type, string LabelKey, string Label, bool Chart = false);

public sealed record AdminCenterReportInfo(string Name, string TitleKey, string Title, string DescriptionKey, string Description, string Kind,
    IReadOnlyList<string> Periods, IReadOnlyList<AdminCenterColumn> Columns);

public sealed record AdminCenterReportsDto(IReadOnlyList<AdminCenterReportInfo> Items);

public sealed record AdminCenterReportDto(string Name, string Period, string From, string To, DateTimeOffset GeneratedAt, IReadOnlyList<AdminCenterColumn> Columns,
    IReadOnlyList<Dictionary<string, object?>> Rows, string? NextCursor);

public sealed record GetAdminCenterReports : IRequest<AdminCenterReportsDto>;

public sealed record GetAdminCenterReport(string Name, string? Period, int? Top, string? Cursor, string? GroupBy = null) : IRequest<AdminCenterReportDto>;

/// <summary>The whole period as CSV (contract 10.2: UTF-8 with BOM, labels first, people by their sign-in name, no paging).</summary>
public sealed record ExportAdminCenterReport(string Name, string? Period, string? GroupBy = null) : IRequest<string>;

internal sealed record DailyCount(DateOnly Day, int Value);

internal sealed record DailyChat(DateOnly Day, int ChatMessages, int ChannelMessages);

internal sealed record DailyMeetings(DateOnly Day, int Meetings, int MeetingMinutes);

internal sealed record DailyExperience(DateOnly Day, int Sessions, int PoorSessions);

internal sealed record DailyNetworkExperience(DateOnly Day, string? Network, int Sessions, int PoorSessions);

internal sealed record DailyDevices(DateOnly Day, int Users, int Web, int Desktop, int Mobile);

internal sealed record GroupActivity(string GroupId, string Name, DateOnly? LastDay, int ChannelMessages, int ActiveUsers);

internal sealed record AdoptionDays(Guid UserId, int Communication, int Meetings, int Teamwork, int Mobility, DateOnly LastDay);

/// <summary>
/// Usage reports for BlueAdmin (contract 10, docs/00 D81), days in UTC up to yesterday: <c>activeUsers</c> (people who wrote or joined
/// a call that day), <c>chatActivity</c> (messages in chats and in channels), <c>meetingActivity</c> (meetings held and minutes spent
/// in them), <c>userActivity</c> per person (as BlueChat's own usage report, which reads at most 93 days) and <c>adoption</c> per person
/// (contract 10.3, P-CHAT-12: days with chat messages, meetings, channel posts and the phone app). <c>groupActivity</c> has a row for the
/// team of every collaboration group (contract 10.6, P-CHAT-24).
/// </summary>
internal static class AdminCenterReportBook
{
    public static readonly Dictionary<string, int> Days = new() { ["D7"] = 7, ["D30"] = 30, ["D90"] = 90, ["D180"] = 180 };

    public static AdminCenterColumn Column(string key, string type, bool chart = false) =>
        new(key, type, "admin_center.report.col." + key, AdminCenterTexts.Text("admin_center.report.col." + key), chart);

    public static IReadOnlyList<AdminCenterReportInfo> All() =>
    [
        Info("activeUsers", "DAILY", Days.Keys.ToList(), [Column("date", "date"), Column("activeUsers", "int", true)]),
        Info("chatActivity", "DAILY", Days.Keys.ToList(), [Column("date", "date"), Column("chatMessages", "int", true), Column("channelMessages", "int", true)]),
        Info("meetingActivity", "DAILY", Days.Keys.ToList(), [Column("date", "date"), Column("meetings", "int", true), Column("meetingMinutes", "int", true)]),
        Info("userActivity", "PER_USER", ["D7", "D30", "D90"],
        [
            Column("user", "user"), Column("lastActivity", "datetime"), Column("chatMessages", "int"), Column("channelMessages", "int"),
            Column("meetingsAttended", "int"), Column("callMinutes", "int"),
        ]),
        Info("adoption", "PER_USER", ["D7", "D30"],
            [Column("user", "user"), Column("communication", "int"), Column("meetings", "int"), Column("teamwork", "int"), Column("mobility", "int"), Column("lastActivityDate", "date")]),
        Info("experience", "DAILY", ["D7", "D30"], [Column("date", "date"), Column("sessions", "int", true), Column("poorSessions", "int", true)]),
        Info("deviceUsage", "DAILY", Days.Keys.ToList(),
            [Column("date", "date"), Column("users", "int", true), Column("web", "int", true), Column("desktop", "int", true), Column("mobile", "int", true)]),
        Info("groupActivity", "PER_GROUP", Days.Keys.ToList(),
            [Column("group", "group"), Column("lastActivityDate", "date"), Column("channelMessages", "int"), Column("activeUsers", "int")]),
    ];

    private static AdminCenterReportInfo Info(string name, string kind, IReadOnlyList<string> periods, IReadOnlyList<AdminCenterColumn> columns)
    {
        var key = "admin_center.report." + name;
        return new AdminCenterReportInfo(name, key, AdminCenterTexts.Text(key), key + ".help", AdminCenterTexts.Text(key + ".help"), kind, periods, columns);
    }

    public static async Task<(AdminCenterReportInfo Info, string Period, DateOnly From, DateOnly To, List<Dictionary<string, object?>> Rows)> RunAsync(
        BlueChatDbContext db, IMediator mediator, TimeProvider clock, string name, string? requested, string? groupBy, CancellationToken ct)
    {
        var info = All().FirstOrDefault(r => r.Name == name) ?? throw AppException.NotFound("report_not_found");
        var period = requested ?? "D30";
        if (!info.Periods.Contains(period))
        {
            throw AppException.BadRequest("period_unsupported");
        }

        if (groupBy is not null && (name, groupBy) is not ("experience", "network"))
        {
            throw AppException.BadRequest("group_by_unsupported");
        }

        var to = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(-1);
        var from = to.AddDays(1 - Days[period]);
        var start = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var end = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var tenant = db.CurrentTenantId;
        var rows = new List<Dictionary<string, object?>>();
        static string Date(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        switch (name)
        {
            case "activeUsers":
                foreach (var d in await db.Database.SqlQuery<DailyCount>($"""
                    WITH days AS (SELECT generate_series({from}::timestamp, {to}::timestamp, interval '1 day')::date AS day),
                    act AS (
                        SELECT (m.created_at AT TIME ZONE 'UTC')::date AS day, m.sender_id AS user_id FROM chat.messages m
                        WHERE m.tenant_id = {tenant} AND m.deleted_at IS NULL AND m.kind = 'Text' AND m.created_at >= {start} AND m.created_at < {end}
                        UNION ALL
                        SELECT (p.joined_at AT TIME ZONE 'UTC')::date, p.user_id FROM chat.call_participants p
                        WHERE p.tenant_id = {tenant} AND p.deleted_at IS NULL AND p.joined_at >= {start} AND p.joined_at < {end})
                    SELECT d.day AS day, count(DISTINCT a.user_id)::int AS value FROM days d LEFT JOIN act a ON a.day = d.day GROUP BY d.day ORDER BY d.day
                    """).ToListAsync(ct))
                {
                    rows.Add(new() { ["date"] = Date(d.Day), ["activeUsers"] = d.Value });
                }

                break;
            case "chatActivity":
                foreach (var d in await db.Database.SqlQuery<DailyChat>($"""
                    WITH days AS (SELECT generate_series({from}::timestamp, {to}::timestamp, interval '1 day')::date AS day),
                    msg AS (
                        SELECT (m.created_at AT TIME ZONE 'UTC')::date AS day, c.type = 'ChannelThread' AS channel FROM chat.messages m
                        JOIN chat.conversations c ON c.id = m.conversation_id
                        WHERE m.tenant_id = {tenant} AND m.deleted_at IS NULL AND m.kind = 'Text' AND m.created_at >= {start} AND m.created_at < {end})
                    SELECT d.day AS day, count(msg.day) FILTER (WHERE NOT msg.channel)::int AS chat_messages,
                        count(msg.day) FILTER (WHERE msg.channel)::int AS channel_messages
                    FROM days d LEFT JOIN msg ON msg.day = d.day GROUP BY d.day ORDER BY d.day
                    """).ToListAsync(ct))
                {
                    rows.Add(new() { ["date"] = Date(d.Day), ["chatMessages"] = d.ChatMessages, ["channelMessages"] = d.ChannelMessages });
                }

                break;
            case "groupActivity":
                // What people wrote in the channels of each collaboration group's team; a quiet group has zeros, a deleted one no row.
                foreach (var g in await db.Database.SqlQuery<GroupActivity>($"""
                    SELECT t.blue_id_group_id AS group_id, t.name AS name, max((m.created_at AT TIME ZONE 'UTC')::date) AS last_day,
                        count(m.id)::int AS channel_messages, count(DISTINCT m.sender_id)::int AS active_users
                    FROM team.teams t
                    LEFT JOIN chat.conversations c ON c.team_id = t.id AND c.type = 'ChannelThread'
                    LEFT JOIN chat.messages m ON m.conversation_id = c.id AND m.deleted_at IS NULL AND m.kind = 'Text' AND m.created_at >= {start} AND m.created_at < {end}
                    WHERE t.tenant_id = {tenant} AND t.deleted_at IS NULL AND t.blue_id_group_id IS NOT NULL
                    GROUP BY t.id, t.blue_id_group_id, t.name ORDER BY lower(t.name), t.id
                    """).ToListAsync(ct))
                {
                    rows.Add(new()
                    {
                        ["group"] = new AdminCenterReportGroup(g.GroupId, g.Name), ["lastActivityDate"] = g.LastDay is { } last ? Date(last) : null,
                        ["channelMessages"] = g.ChannelMessages, ["activeUsers"] = g.ActiveUsers,
                    });
                }

                break;
            case "deviceUsage":
                // People active in each kind of client (admin.device_activity, T-241); someone who used two kinds counts in both, once in users (P-CHAT-16).
                foreach (var d in await db.Database.SqlQuery<DailyDevices>($"""
                    WITH days AS (SELECT generate_series({from}::timestamp, {to}::timestamp, interval '1 day')::date AS day)
                    SELECT d.day AS day, count(DISTINCT a.user_id)::int AS users,
                        count(DISTINCT a.user_id) FILTER (WHERE a.platform = 'Web')::int AS web,
                        count(DISTINCT a.user_id) FILTER (WHERE a.platform = 'Windows')::int AS desktop,
                        count(DISTINCT a.user_id) FILTER (WHERE a.platform IN ('Android', 'Ios'))::int AS mobile
                    FROM days d LEFT JOIN admin.device_activity a ON a.day = d.day AND a.tenant_id = {tenant} AND a.deleted_at IS NULL
                    GROUP BY d.day ORDER BY d.day
                    """).ToListAsync(ct))
                {
                    rows.Add(new() { ["date"] = Date(d.Day), ["users"] = d.Users, ["web"] = d.Web, ["desktop"] = d.Desktop, ["mobile"] = d.Mobile });
                }

                break;
            case "experience" when groupBy == "network":
                // The same stays by the range they began on (P-CHAT-17). A range only one person used in the period is that person's own
                // connection rather than an office: it is counted under no range, as are stays whose range is not known.
                info = info with { Columns = [Column("date", "date"), Column("network", "string"), Column("sessions", "int"), Column("poorSessions", "int")] };
                foreach (var d in await db.Database.SqlQuery<DailyNetworkExperience>($"""
                    WITH stays AS (
                        SELECT q.user_id, (min(q."from") AT TIME ZONE 'UTC')::date AS day,
                            (array_agg(q.network_range ORDER BY q."from"))[1] AS network,
                            bool_or(q.quality = 'Poor' OR q.video_quality = 'Poor') AS poor
                        FROM chat.call_quality_reports q
                        WHERE q.tenant_id = {tenant} AND q.deleted_at IS NULL AND (q.quality <> 'Unclassified' OR q.video_quality <> 'Unclassified')
                        GROUP BY q.call_id, q.user_id
                        HAVING min(q."from") >= {start} AND min(q."from") < {end}),
                    shared AS (SELECT network FROM stays WHERE network IS NOT NULL GROUP BY network HAVING count(DISTINCT user_id) > 1)
                    SELECT s.day AS day, h.network AS network, count(*)::int AS sessions, count(*) FILTER (WHERE s.poor)::int AS poor_sessions
                    FROM stays s LEFT JOIN shared h ON h.network = s.network GROUP BY s.day, h.network ORDER BY s.day, h.network NULLS LAST
                    """).ToListAsync(ct))
                {
                    rows.Add(new() { ["date"] = Date(d.Day), ["network"] = d.Network, ["sessions"] = d.Sessions, ["poorSessions"] = d.PoorSessions });
                }

                break;
            case "experience":
                // Contract 10.4 (P-CHAT-13): a session is one person's stay in one call or meeting that the browser measured (T-242,
                // docs/00 D53) with at least one classified minute, counted on the day of its first minute; poor when any minute's
                // audio or received video was poor by the Call Quality Dashboard thresholds (CallQualityRules). No names, no addresses.
                foreach (var d in await db.Database.SqlQuery<DailyExperience>($"""
                    WITH days AS (SELECT generate_series({from}::timestamp, {to}::timestamp, interval '1 day')::date AS day),
                    stays AS (
                        SELECT (min(q."from") AT TIME ZONE 'UTC')::date AS day,
                            bool_or(q.quality = 'Poor' OR q.video_quality = 'Poor') AS poor
                        FROM chat.call_quality_reports q
                        WHERE q.tenant_id = {tenant} AND q.deleted_at IS NULL AND (q.quality <> 'Unclassified' OR q.video_quality <> 'Unclassified')
                        GROUP BY q.call_id, q.user_id
                        HAVING min(q."from") >= {start} AND min(q."from") < {end})
                    SELECT d.day AS day, count(s.day)::int AS sessions, count(s.day) FILTER (WHERE s.poor)::int AS poor_sessions
                    FROM days d LEFT JOIN stays s ON s.day = d.day GROUP BY d.day ORDER BY d.day
                    """).ToListAsync(ct))
                {
                    rows.Add(new() { ["date"] = Date(d.Day), ["sessions"] = d.Sessions, ["poorSessions"] = d.PoorSessions });
                }

                break;
            case "meetingActivity":
                // A meeting held: someone was in its room that day; minutes: time people spent there, counted on the day they joined.
                foreach (var d in await db.Database.SqlQuery<DailyMeetings>($"""
                    WITH days AS (SELECT generate_series({from}::timestamp, {to}::timestamp, interval '1 day')::date AS day),
                    att AS (
                        SELECT (a.joined_at AT TIME ZONE 'UTC')::date AS day, m.id AS meeting_id,
                            extract(epoch FROM (LEAST(COALESCE(a.left_at, {end}), {end}) - a.joined_at)) / 60.0 AS minutes
                        FROM chat.call_attendance a JOIN chat.calls c ON c.id = a.call_id JOIN meeting.meetings m ON m.conversation_id = c.conversation_id
                        WHERE a.tenant_id = {tenant} AND a.deleted_at IS NULL AND a.joined_at >= {start} AND a.joined_at < {end})
                    SELECT d.day AS day, count(DISTINCT att.meeting_id)::int AS meetings, coalesce(round(sum(att.minutes)), 0)::int AS meeting_minutes
                    FROM days d LEFT JOIN att ON att.day = d.day GROUP BY d.day ORDER BY d.day
                    """).ToListAsync(ct))
                {
                    rows.Add(new() { ["date"] = Date(d.Day), ["meetings"] = d.Meetings, ["meetingMinutes"] = d.MeetingMinutes });
                }

                break;
            case "adoption":
                // Days in the period each person: wrote in a chat (communication), joined a meeting's room or set one up (meetings),
                // posted or replied in a team channel (teamwork), used BlueChat on Android or iOS (mobility). Only people with any.
                var days = await db.Database.SqlQuery<AdoptionDays>($"""
                    WITH act AS (
                        SELECT m.sender_id AS user_id, (m.created_at AT TIME ZONE 'UTC')::date AS day,
                            CASE WHEN c.type = 'ChannelThread' THEN 'teamwork' ELSE 'communication' END AS kind
                        FROM chat.messages m JOIN chat.conversations c ON c.id = m.conversation_id
                        WHERE m.tenant_id = {tenant} AND m.deleted_at IS NULL AND m.kind = 'Text' AND m.created_at >= {start} AND m.created_at < {end}
                        UNION ALL
                        SELECT a.user_id, (a.joined_at AT TIME ZONE 'UTC')::date, 'meetings'
                        FROM chat.call_attendance a JOIN chat.calls c ON c.id = a.call_id JOIN meeting.meetings mt ON mt.conversation_id = c.conversation_id
                        WHERE a.tenant_id = {tenant} AND a.deleted_at IS NULL AND a.joined_at >= {start} AND a.joined_at < {end}
                        UNION ALL
                        SELECT mt.organizer_id, (mt.created_at AT TIME ZONE 'UTC')::date, 'meetings' FROM meeting.meetings mt
                        WHERE mt.tenant_id = {tenant} AND mt.deleted_at IS NULL AND mt.created_at >= {start} AND mt.created_at < {end}
                        UNION ALL
                        SELECT d.user_id, d.day, 'mobility' FROM admin.device_activity d
                        WHERE d.tenant_id = {tenant} AND d.deleted_at IS NULL AND d.platform IN ('Android', 'Ios') AND d.day >= {from} AND d.day <= {to})
                    SELECT user_id, count(DISTINCT day) FILTER (WHERE kind = 'communication')::int AS communication,
                        count(DISTINCT day) FILTER (WHERE kind = 'meetings')::int AS meetings,
                        count(DISTINCT day) FILTER (WHERE kind = 'teamwork')::int AS teamwork,
                        count(DISTINCT day) FILTER (WHERE kind = 'mobility')::int AS mobility, max(day) AS last_day
                    FROM act GROUP BY user_id
                    """).ToListAsync(ct);
                var adopters = days.Select(d => d.UserId).ToList();
                var people = await db.Users.AsNoTracking().Where(u => adopters.Contains(u.Id))
                    .Select(u => new { u.Id, u.BlueIdUserId, u.DisplayName, u.Email }).ToDictionaryAsync(u => u.Id, ct);
                rows.AddRange(days.Where(d => people.ContainsKey(d.UserId))
                    .OrderBy(d => people[d.UserId].DisplayName, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.UserId)
                    .Select(d => new Dictionary<string, object?>
                    {
                        ["user"] = new AdminCenterReportUser(people[d.UserId].BlueIdUserId, people[d.UserId].DisplayName, people[d.UserId].Email),
                        ["communication"] = d.Communication, ["meetings"] = d.Meetings, ["teamwork"] = d.Teamwork, ["mobility"] = d.Mobility,
                        ["lastActivityDate"] = Date(d.LastDay),
                    }));
                break;
            default:
                var usage = await mediator.Send(new GetUsageReport(start, end), ct);
                var ids = usage.People.Select(p => p.UserId).ToList();
                var subjects = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.BlueIdUserId, ct);
                rows.AddRange(usage.People.Select(p => new Dictionary<string, object?>
                {
                    ["user"] = new AdminCenterReportUser(subjects.GetValueOrDefault(p.UserId) ?? "", p.DisplayName, p.Email),
                    ["lastActivity"] = p.LastActivity, ["chatMessages"] = p.ChatMessages, ["channelMessages"] = p.ChannelMessages,
                    ["meetingsAttended"] = p.MeetingsAttended, ["callMinutes"] = p.CallMinutes,
                }));
                break;
        }

        return (info, period, from, to, rows);
    }
}

public sealed record AdminCenterReportUser(string Id, string DisplayName, string? UserPrincipalName);

public sealed record AdminCenterReportGroup(string Id, string DisplayName);

public sealed class GetAdminCenterReportsHandler : IRequestHandler<GetAdminCenterReports, AdminCenterReportsDto>
{
    public Task<AdminCenterReportsDto> Handle(GetAdminCenterReports request, CancellationToken ct) => Task.FromResult(new AdminCenterReportsDto(AdminCenterReportBook.All()));
}

public sealed class GetAdminCenterReportHandler(BlueChatDbContext db, IMediator mediator, TimeProvider clock) : IRequestHandler<GetAdminCenterReport, AdminCenterReportDto>
{
    public const int DefaultTop = 100;
    public const int MaxTop = 500;

    public async Task<AdminCenterReportDto> Handle(GetAdminCenterReport request, CancellationToken ct)
    {
        var offset = 0;
        if (request.Cursor is { Length: > 0 } cursor)
        {
            try
            {
                offset = int.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(cursor)), NumberStyles.None, CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is FormatException or OverflowException)
            {
                throw AppException.BadRequest("cursor_invalid");
            }
        }

        var top = Math.Clamp(request.Top ?? DefaultTop, 1, MaxTop);
        var (info, period, from, to, rows) = await AdminCenterReportBook.RunAsync(db, mediator, clock, request.Name, request.Period, request.GroupBy, ct);
        var page = rows.Skip(offset).Take(top).ToList();
        var next = offset + top < rows.Count ? Convert.ToBase64String(Encoding.UTF8.GetBytes((offset + top).ToString(CultureInfo.InvariantCulture))) : null;
        return new AdminCenterReportDto(info.Name, period, from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            clock.GetUtcNow(), info.Columns, page, next);
    }
}

public sealed class ExportAdminCenterReportHandler(BlueChatDbContext db, IMediator mediator, TimeProvider clock) : IRequestHandler<ExportAdminCenterReport, string>
{
    public async Task<string> Handle(ExportAdminCenterReport request, CancellationToken ct)
    {
        var (info, _, _, _, rows) = await AdminCenterReportBook.RunAsync(db, mediator, clock, request.Name, request.Period, request.GroupBy, ct);
        var csv = new StringBuilder("﻿");
        csv.Append(string.Join(',', info.Columns.Select(c => BlueChat.Application.Features.Calls.CsvCells.Text(c.Label)))).Append("\r\n");
        foreach (var row in rows)
        {
            csv.Append(string.Join(',', info.Columns.Select(c => row.GetValueOrDefault(c.Key) switch
            {
                AdminCenterReportUser u => BlueChat.Application.Features.Calls.CsvCells.Text(u.UserPrincipalName ?? u.DisplayName),
                AdminCenterReportGroup g => BlueChat.Application.Features.Calls.CsvCells.Text(g.DisplayName),
                DateTimeOffset t => BlueChat.Application.Features.Calls.CsvCells.Time(t),
                null => "",
                var v => BlueChat.Application.Features.Calls.CsvCells.Text(Convert.ToString(v, CultureInfo.InvariantCulture)),
            }))).Append("\r\n");
        }

        return csv.ToString();
    }
}
