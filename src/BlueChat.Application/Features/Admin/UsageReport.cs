using System.Globalization;
using System.Text;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Admin;

/// <summary>One person's use of BlueChat over a period (T-241, docs/00 D54).</summary>
public sealed record UsageRowDto(Guid UserId, string DisplayName, string? Email, DateTimeOffset? LastActivity, int ChatMessages, int ChannelMessages,
    int CallsJoined, int MeetingsOrganized, int MeetingsAttended, int CallMinutes, IReadOnlyList<string>? Platforms = null);

/// <summary><c>PlatformUsers</c>: how many people were active in each kind of client (windows, web, android, ios).</summary>
public sealed record UsageReportDto(DateTimeOffset From, DateTimeOffset To, int ActiveUsers, int ChatMessages, int ChannelMessages, int CallsJoined,
    int CallMinutes, IReadOnlyList<UsageRowDto> People, IReadOnlyDictionary<string, int>? PlatformUsers = null);

/// <summary>Everyone in the organisation with what they did in [From, To) (at most 93 days); people who did nothing too.</summary>
public sealed record GetUsageReport(DateTimeOffset From, DateTimeOffset To) : IRequest<UsageReportDto>;

/// <summary>The same as CSV (UTF-8 with BOM).</summary>
public sealed record ExportUsageReport(DateTimeOffset From, DateTimeOffset To) : IRequest<string>;

public sealed class GetUsageReportHandler(BlueChatDbContext db) : IRequestHandler<GetUsageReport, UsageReportDto>
{
    public async Task<UsageReportDto> Handle(GetUsageReport request, CancellationToken ct)
    {
        var (start, end) = (request.From, request.To);
        if (end <= start || end - start > TimeSpan.FromDays(93))
        {
            throw AppException.BadRequest("report_period_invalid");
        }

        var people = await db.Users.AsNoTracking().Where(u => u.Status == UserStatus.Active && u.ExternalTenantId == null && u.BotId == null && u.ApplicationClientId == null).Select(u => new { u.Id, u.DisplayName, u.Email }).ToListAsync(ct);
        // Messages people wrote (not system notices), split by where: a channel's thread or a chat.
        var messages = await (from m in db.Messages.AsNoTracking()
                              join c in db.Conversations.AsNoTracking() on m.ConversationId equals c.Id
                              where m.Kind == MessageKind.Text && m.CreatedAt >= start && m.CreatedAt < end
                              group m by new { m.SenderId, Channel = c.Type == ConversationType.ChannelThread } into g
                              select new { g.Key.SenderId, g.Key.Channel, Count = g.Count(), Last = g.Max(m => m.CreatedAt) }).ToListAsync(ct);
        var calls = await db.CallParticipants.AsNoTracking().Where(p => p.JoinedAt != null && p.JoinedAt >= start && p.JoinedAt < end)
            .GroupBy(p => p.UserId).Select(g => new { UserId = g.Key, Count = g.Count(), Last = g.Max(p => p.JoinedAt) }).ToListAsync(ct);
        var stretches = await db.CallAttendance.AsNoTracking().Where(a => a.JoinedAt >= start && a.JoinedAt < end)
            .Select(a => new { a.UserId, a.JoinedAt, a.LeftAt }).ToListAsync(ct);
        var organized = await db.Meetings.AsNoTracking().Where(m => m.CreatedAt >= start && m.CreatedAt < end)
            .GroupBy(m => m.OrganizerId).Select(g => new { UserId = g.Key, Count = g.Count() }).ToListAsync(ct);
        // A meeting attended: its room's call joined in the period (meetings own the call's chat).
        var attended = await (from p in db.CallParticipants.AsNoTracking()
                              join c in db.Calls.AsNoTracking() on p.CallId equals c.Id
                              join m in db.Meetings.AsNoTracking() on c.ConversationId equals m.ConversationId
                              where p.JoinedAt != null && p.JoinedAt >= start && p.JoinedAt < end
                              group m.Id by p.UserId into g
                              select new { UserId = g.Key, Count = g.Distinct().Count() }).ToListAsync(ct);

        // The kinds of client each person was active in (device usage), by day (UTC) within the period.
        var (firstDay, lastDay) = (DateOnly.FromDateTime(start.UtcDateTime), DateOnly.FromDateTime(end.AddTicks(-1).UtcDateTime));
        var devices = (await db.DeviceActivity.AsNoTracking().Where(d => d.Day >= firstDay && d.Day <= lastDay)
                .Select(d => new { d.UserId, d.Platform }).Distinct().ToListAsync(ct))
            .GroupBy(d => d.UserId).ToDictionary(g => g.Key, g => g.Select(d => d.Platform).Order().Select(DeviceUsage.Name).ToList());

        var minutes = stretches.GroupBy(s => s.UserId)
            .ToDictionary(g => g.Key, g => (int)Math.Round(g.Sum(s => ((s.LeftAt ?? end) < end ? (s.LeftAt ?? end) : end).Subtract(s.JoinedAt).TotalMinutes)));
        var rows = people.Select(p =>
        {
            var chat = messages.FirstOrDefault(m => m.SenderId == p.Id && !m.Channel);
            var channel = messages.FirstOrDefault(m => m.SenderId == p.Id && m.Channel);
            var call = calls.FirstOrDefault(c => c.UserId == p.Id);
            var last = new[] { chat?.Last, channel?.Last, call?.Last }.Where(d => d is not null).DefaultIfEmpty(null).Max();
            return new UsageRowDto(p.Id, p.DisplayName, p.Email, last, chat?.Count ?? 0, channel?.Count ?? 0, call?.Count ?? 0,
                organized.FirstOrDefault(o => o.UserId == p.Id)?.Count ?? 0, attended.FirstOrDefault(a => a.UserId == p.Id)?.Count ?? 0,
                minutes.GetValueOrDefault(p.Id), devices.GetValueOrDefault(p.Id) ?? []);
        }).OrderByDescending(r => r.LastActivity).ThenBy(r => r.DisplayName, StringComparer.CurrentCulture).ToList();
        return new UsageReportDto(start, end, rows.Count(r => r.LastActivity is not null), rows.Sum(r => r.ChatMessages), rows.Sum(r => r.ChannelMessages),
            rows.Sum(r => r.CallsJoined), rows.Sum(r => r.CallMinutes), rows,
            Enum.GetValues<ClientPlatform>().Select(DeviceUsage.Name).ToDictionary(name => name, name => rows.Count(r => r.Platforms!.Contains(name))));
    }
}

public sealed class ExportUsageReportHandler(IMediator mediator) : IRequestHandler<ExportUsageReport, string>
{
    public async Task<string> Handle(ExportUsageReport request, CancellationToken ct)
    {
        var report = await mediator.Send(new GetUsageReport(request.From, request.To), ct);
        var csv = new StringBuilder("﻿");
        csv.Append("Name,Email,Last activity,Chat messages,Channel messages,Calls joined,Meetings organized,Meetings attended,Call minutes,Windows,Web,Android,iOS\r\n");
        foreach (var r in report.People)
        {
            csv.Append(CsvCells.Text(r.DisplayName)).Append(',').Append(CsvCells.Text(r.Email)).Append(',').Append(CsvCells.Time(r.LastActivity)).Append(',')
                .Append(string.Join(',', new[] { r.ChatMessages, r.ChannelMessages, r.CallsJoined, r.MeetingsOrganized, r.MeetingsAttended, r.CallMinutes }
                    .Select(n => n.ToString(CultureInfo.InvariantCulture)))).Append(',')
                .Append(string.Join(',', Enum.GetValues<ClientPlatform>().Select(p => r.Platforms!.Contains(DeviceUsage.Name(p)) ? "Yes" : ""))).Append("\r\n");
        }

        return csv.ToString();
    }
}
