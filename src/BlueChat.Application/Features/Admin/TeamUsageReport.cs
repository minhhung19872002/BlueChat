using System.Globalization;
using System.Text;
using BlueChat.Application.Features.Calls;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Admin;

/// <summary>
/// One team's use over the period (T-905), after Microsoft Learn "Microsoft Teams usage reports: team usage" (updated 2026-06-15, read
/// 2026-12-22). Active people posted, replied or reacted in one of the team's channels. What apps wrote is not counted, as there.
/// </summary>
public sealed record TeamUsageRowDto(Guid TeamId, string Name, TeamVisibility Visibility, int ActiveUsers, int ActiveGuests, int ActiveExternal,
    int ActiveChannels, int ActiveSharedChannels, int Meetings, int Posts, int Replies, int Mentions, int Reactions, int UrgentMessages, DateTimeOffset? LastActivity);

/// <summary>One UTC day of the period, over all teams (T-929); people are counted once a day however many teams they use.</summary>
public sealed record TeamUsageDayDto(DateOnly Day, int ActiveTeams, int ActivePeople, int Posts, int Replies, int Reactions);

/// <summary>Every team, used or not; <c>ActiveTeams</c>: those with any activity in the period. <c>Trend</c>: its days, oldest first, today last.</summary>
public sealed record TeamUsageReportDto(int Days, int ActiveTeams, IReadOnlyList<TeamUsageRowDto> Teams, IReadOnlyList<TeamUsageDayDto> Trend);

public sealed record GetTeamUsageReport(int Days = 30) : IRequest<TeamUsageReportDto>;

/// <summary>One team's own days (T-933), in the shape of the report's trend.</summary>
public sealed record GetTeamUsageTrend(Guid TeamId, int Days = 30) : IRequest<IReadOnlyList<TeamUsageDayDto>>;

/// <summary>The same as CSV (UTF-8 with BOM).</summary>
public sealed record ExportTeamUsageReport(int Days = 30) : IRequest<string>;

public sealed class GetTeamUsageReportValidator : AbstractValidator<GetTeamUsageReport>
{
    /// <summary>"trends over the last 7, 30, 90, or 180 days".</summary>
    internal static readonly int[] Periods = [7, 30, 90, 180];

    public GetTeamUsageReportValidator() => RuleFor(x => x.Days).Must(d => Periods.Contains(d)).WithErrorCode("team_usage_period_invalid");
}

public sealed class GetTeamUsageTrendValidator : AbstractValidator<GetTeamUsageTrend>
{
    public GetTeamUsageTrendValidator() => RuleFor(x => x.Days).Must(d => GetTeamUsageReportValidator.Periods.Contains(d)).WithErrorCode("team_usage_period_invalid");
}

public sealed class GetTeamUsageTrendHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<GetTeamUsageTrend, IReadOnlyList<TeamUsageDayDto>>
{
    public async Task<IReadOnlyList<TeamUsageDayDto>> Handle(GetTeamUsageTrend request, CancellationToken ct) =>
        await db.Teams.AnyAsync(t => t.Id == request.TeamId, ct)
            ? await TeamUsageTrend.LoadAsync(db, clock.GetUtcNow(), request.Days, request.TeamId, ct)
            : throw Infrastructure.Common.AppException.NotFound("team_not_found");
}

public sealed class GetTeamUsageReportHandler(BlueChatDbContext db, TimeProvider clock) : IRequestHandler<GetTeamUsageReport, TeamUsageReportDto>
{
    public async Task<TeamUsageReportDto> Handle(GetTeamUsageReport request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var since = now.AddDays(-request.Days);
        var teams = await db.Teams.AsNoTracking().Select(t => new { t.Id, t.Name, t.Visibility }).ToListAsync(ct);
        var channels = (await db.Channels.AsNoTracking().Select(c => new { c.Id, c.TeamId, c.Type }).ToListAsync(ct)).ToLookup(c => c.TeamId);

        // Counted by the database per channel and person: an organisation's messages are never loaded.
        var sent = (await (from post in db.Conversations.AsNoTracking()
                           where post.Type == ConversationType.ChannelThread && post.ChannelId != null
                           join m in db.Messages.AsNoTracking() on post.Id equals m.ConversationId
                           where m.CreatedAt >= since && m.Kind != MessageKind.System && !m.ByApp && m.Via == null
                           group m by new { Channel = post.ChannelId!.Value, m.SenderId } into g
                           select new
                           {
                               g.Key.Channel, User = g.Key.SenderId, Posts = g.Count(m => m.Sequence == 1), Replies = g.Count(m => m.Sequence > 1),
                               Mentions = g.Count(m => m.Mentions != null), Urgent = g.Count(m => m.Importance == MessageImportance.Urgent), Last = g.Max(m => m.CreatedAt),
                           }).ToListAsync(ct)).ToLookup(s => s.Channel);
        var reacted = (await (from post in db.Conversations.AsNoTracking()
                              where post.Type == ConversationType.ChannelThread && post.ChannelId != null
                              join r in db.Reactions.AsNoTracking() on post.Id equals r.ConversationId
                              where r.CreatedAt >= since
                              group r by new { Channel = post.ChannelId!.Value, r.UserId } into g
                              select new { g.Key.Channel, User = g.Key.UserId, Count = g.Count(), Last = g.Max(r => r.CreatedAt) }).ToListAsync(ct)).ToLookup(r => r.Channel);
        // Held in the period, as in a team's own analytics (T-593).
        var meetings = await db.Meetings.AsNoTracking().Where(m => m.ChannelId != null && m.CancelledAt == null && m.StartAt >= since && m.StartAt <= now)
            .GroupBy(m => m.ChannelId!.Value).Select(g => new { Channel = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Channel, g => g.Count, ct);

        var people = sent.SelectMany(g => g.Select(s => s.User)).Concat(reacted.SelectMany(g => g.Select(r => r.User))).Distinct().ToList();
        var accounts = await db.Users.AsNoTracking().Where(u => people.Contains(u.Id)).Select(u => new { u.Id, u.IsGuest, External = u.ExternalTenantId != null,
            App = u.BotId != null || u.ApplicationClientId != null }).ToDictionaryAsync(u => u.Id, ct);
        var guestMembers = (await db.TeamMembers.AsNoTracking().Where(m => m.Role == TeamMemberRole.Guest).Select(m => new { m.TeamId, m.UserId }).ToListAsync(ct))
            .Select(m => (m.TeamId, m.UserId)).ToHashSet();

        var rows = teams.Select(team =>
        {
            var own = channels[team.Id].ToList();
            var messages = own.SelectMany(c => sent[c.Id]).ToList();
            var reactions = own.SelectMany(c => reacted[c.Id]).ToList();
            var active = messages.Select(m => m.User).Concat(reactions.Select(r => r.User)).Distinct()
                .Where(id => !accounts.TryGetValue(id, out var a) || !a.App).ToList();
            var external = active.Count(id => accounts.TryGetValue(id, out var a) && a.External);
            var guests = active.Count(id => !(accounts.TryGetValue(id, out var a) && a.External) && (a is { IsGuest: true } || guestMembers.Contains((team.Id, id))));
            var used = own.Where(c => sent[c.Id].Any() || reacted[c.Id].Any()).ToList();
            return new TeamUsageRowDto(team.Id, team.Name, team.Visibility, active.Count - guests - external, guests, external, used.Count,
                used.Count(c => c.Type == ChannelType.Shared), own.Sum(c => meetings.GetValueOrDefault(c.Id)), messages.Sum(m => m.Posts), messages.Sum(m => m.Replies),
                messages.Sum(m => m.Mentions), reactions.Sum(r => r.Count), messages.Sum(m => m.Urgent),
                messages.Select(m => (DateTimeOffset?)m.Last).Concat(reactions.Select(r => (DateTimeOffset?)r.Last)).Max());
        }).OrderByDescending(r => r.LastActivity).ThenBy(r => r.Name, StringComparer.CurrentCulture).ToList();
        return new TeamUsageReportDto(request.Days, rows.Count(r => r.LastActivity is not null), rows, await TeamUsageTrend.LoadAsync(db, now, request.Days, null, ct));
    }
}

internal static class TeamUsageTrend
{
    /// <summary>Every day of the period, today last: over all teams, or one team's own.</summary>
    public static async Task<List<TeamUsageDayDto>> LoadAsync(BlueChatDbContext db, DateTimeOffset now, int days, Guid? only, CancellationToken ct)
    {
        // Whole days only: the period's first, cut short, would look like a rise.
        var first = DateOnly.FromDateTime(now.UtcDateTime).AddDays(1 - days);
        var since = new DateTimeOffset(first, TimeOnly.MinValue, TimeSpan.Zero);
        var threads = from post in db.Conversations.AsNoTracking()
                      where post.Type == ConversationType.ChannelThread
                      join channel in db.Channels.AsNoTracking() on post.ChannelId equals channel.Id
                      join team in db.Teams.AsNoTracking() on channel.TeamId equals team.Id
                      where only == null || team.Id == only
                      select new { post.Id, TeamId = team.Id };
        var people = db.Users.AsNoTracking().Where(u => u.BotId == null && u.ApplicationClientId == null);
        var sent = from thread in threads
                   join m in db.Messages.AsNoTracking() on thread.Id equals m.ConversationId
                   where m.CreatedAt >= since && m.Kind != MessageKind.System && !m.ByApp && m.Via == null
                   select new { Day = DateOnly.FromDateTime(m.CreatedAt.UtcDateTime), thread.TeamId, User = m.SenderId, First = m.Sequence == 1 };
        var reacted = from thread in threads
                      join r in db.Reactions.AsNoTracking() on thread.Id equals r.ConversationId
                      where r.CreatedAt >= since
                      select new { Day = DateOnly.FromDateTime(r.CreatedAt.UtcDateTime), thread.TeamId, User = r.UserId };
        var used = sent.Select(s => new { s.Day, s.TeamId, s.User }).Union(reacted);

        var messages = await sent.GroupBy(s => s.Day).Select(g => new { g.Key, Posts = g.Count(s => s.First), Replies = g.Count(s => !s.First) }).ToDictionaryAsync(g => g.Key, ct);
        var reactions = await reacted.GroupBy(r => r.Day).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var teams = await used.Select(u => new { u.Day, u.TeamId }).Distinct().GroupBy(u => u.Day).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var active = await used.Where(u => people.Any(p => p.Id == u.User)).Select(u => new { u.Day, u.User }).Distinct().GroupBy(u => u.Day)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return Enumerable.Range(0, days).Select(i => first.AddDays(i)).Select(day => new TeamUsageDayDto(day, teams.GetValueOrDefault(day),
            active.GetValueOrDefault(day), messages.TryGetValue(day, out var m) ? m.Posts : 0, m?.Replies ?? 0, reactions.GetValueOrDefault(day))).ToList();
    }
}

public sealed class ExportTeamUsageReportHandler(IMediator mediator) : IRequestHandler<ExportTeamUsageReport, string>
{
    public async Task<string> Handle(ExportTeamUsageReport request, CancellationToken ct)
    {
        var report = await mediator.Send(new GetTeamUsageReport(request.Days), ct);
        var csv = new StringBuilder("\uFEFF");
        csv.Append("Team ID,Team,Privacy,Internal active users,Active guests,External active users,Active channels,Active shared channels,Meetings,Posts,Replies,Mentions,Reactions,Urgent messages,Last activity\r\n");
        foreach (var r in report.Teams)
        {
            csv.Append(r.TeamId).Append(',').Append(CsvCells.Text(r.Name)).Append(',').Append(r.Visibility).Append(',')
                .Append(string.Join(',', new[] { r.ActiveUsers, r.ActiveGuests, r.ActiveExternal, r.ActiveChannels, r.ActiveSharedChannels, r.Meetings, r.Posts, r.Replies,
                    r.Mentions, r.Reactions, r.UrgentMessages }.Select(n => n.ToString(CultureInfo.InvariantCulture))))
                .Append(',').Append(CsvCells.Time(r.LastActivity)).Append("\r\n");
        }

        return csv.ToString();
    }
}
