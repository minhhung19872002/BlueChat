using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>
/// Team analytics (T-593), following Microsoft Support "View analytics for your teams in Microsoft Teams" (read 2026-12-15): for a
/// given period, across the teams "that you are a member of or own", "the number of active users, guests, and the total number of
/// messages sent in each team"; for one team, users and meetings with engagement (posts, replies, mentions, reactions); and the same
/// for one channel. Counted only in the channels the caller reads (ChannelReaders, docs/00 D20), so a private channel they are not
/// in adds nothing. Active people are those who posted, replied or reacted in the period.
/// </summary>
public static class TeamAnalytics
{
    /// <summary>The periods offered: the last 7, 30 or 90 days.</summary>
    public static readonly int[] Periods = [7, 30, 90];

    internal sealed record Activity(int Posts, int Replies, int Mentions, int Reactions, HashSet<Guid> Active);

    /// <summary>Posts, replies, mentions, reactions and active people in these channels since <paramref name="since"/>.</summary>
    internal static async Task<Dictionary<Guid, Activity>> ByChannelAsync(BlueChatDbContext db, IReadOnlyCollection<Guid> channelIds, DateTimeOffset since,
        CancellationToken ct)
    {
        var messages = await (
            from post in db.Conversations.AsNoTracking()
            where post.Type == ConversationType.ChannelThread && post.ChannelId != null && channelIds.Contains(post.ChannelId.Value)
            join message in db.Messages.AsNoTracking() on post.Id equals message.ConversationId
            where message.CreatedAt >= since && message.Kind != MessageKind.System
            select new { Channel = post.ChannelId!.Value, message.Sequence, message.SenderId, Mentioned = message.Mentions != null }).ToListAsync(ct);
        var reactions = await (
            from post in db.Conversations.AsNoTracking()
            where post.Type == ConversationType.ChannelThread && post.ChannelId != null && channelIds.Contains(post.ChannelId.Value)
            join reaction in db.Reactions.AsNoTracking() on post.Id equals reaction.ConversationId
            where reaction.CreatedAt >= since
            select new { Channel = post.ChannelId!.Value, reaction.UserId }).ToListAsync(ct);
        return channelIds.ToDictionary(id => id, id =>
        {
            var sent = messages.Where(m => m.Channel == id).ToList();
            var reacted = reactions.Where(r => r.Channel == id).ToList();
            return new Activity(sent.Count(m => m.Sequence == 1), sent.Count(m => m.Sequence > 1), sent.Count(m => m.Mentioned), reacted.Count,
                [.. sent.Select(m => m.SenderId), .. reacted.Select(r => r.UserId)]);
        });
    }

    internal static DateTimeOffset Since(DateTimeOffset now, int days) => now.AddDays(-days);
}

/// <summary>One team in the analytics across teams: whether it is private, its people and guests, who was active and what they sent.</summary>
public sealed record TeamAnalyticsRowDto(Guid TeamId, string Name, bool Private, int People, int ActiveUsers, int ActiveGuests, int Posts, int Replies);

/// <summary>One channel of a team's analytics.</summary>
public sealed record ChannelAnalyticsDto(Guid ChannelId, string Name, ChannelType Type, int Users, int ActiveUsers, int Posts, int Replies, int Mentions,
    int Reactions, int Meetings);

/// <summary>A team's analytics for the period, with each channel the caller reads.</summary>
public sealed record TeamAnalyticsDto(Guid TeamId, string Name, int Days, int Users, int ActiveUsers, int ActiveGuests, int Posts, int Replies, int Mentions,
    int Reactions, int Meetings, IReadOnlyList<ChannelAnalyticsDto> Channels);

public sealed record GetTeamsAnalytics(int Days = 30) : IRequest<IReadOnlyList<TeamAnalyticsRowDto>>;

public sealed record GetTeamAnalytics(Guid TeamId, int Days = 30) : IRequest<TeamAnalyticsDto>;

public sealed class GetTeamsAnalyticsValidator : AbstractValidator<GetTeamsAnalytics>
{
    public GetTeamsAnalyticsValidator() => RuleFor(x => x.Days).Must(d => TeamAnalytics.Periods.Contains(d)).WithErrorCode("analytics_period_invalid");
}

public sealed class GetTeamAnalyticsValidator : AbstractValidator<GetTeamAnalytics>
{
    public GetTeamAnalyticsValidator() => RuleFor(x => x.Days).Must(d => TeamAnalytics.Periods.Contains(d)).WithErrorCode("analytics_period_invalid");
}

public sealed class GetTeamsAnalyticsHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<GetTeamsAnalytics, IReadOnlyList<TeamAnalyticsRowDto>>
{
    public async Task<IReadOnlyList<TeamAnalyticsRowDto>> Handle(GetTeamsAnalytics request, CancellationToken ct)
    {
        var me = currentUser.UserId;
        var teams = await (from member in db.TeamMembers.AsNoTracking()
                           where member.UserId == me
                           join team in db.Teams.AsNoTracking() on member.TeamId equals team.Id
                           orderby team.Name
                           select team).ToListAsync(ct);
        var teamIds = teams.Select(t => t.Id).ToList();
        var channels = await ChannelReaders.Readable(db, me).AsNoTracking().Where(c => teamIds.Contains(c.TeamId))
            .Select(c => new { c.Id, c.TeamId }).ToListAsync(ct);
        var activity = await TeamAnalytics.ByChannelAsync(db, [.. channels.Select(c => c.Id)], TeamAnalytics.Since(clock.GetUtcNow(), request.Days), ct);
        var people = await db.TeamMembers.AsNoTracking().Where(m => teamIds.Contains(m.TeamId)).Select(m => new { m.TeamId, m.UserId, m.Role }).ToListAsync(ct);
        var guests = await TeamAccess.GuestsAmongAsync(db, people.Select(p => p.UserId).Distinct(), ct);
        return [.. teams.Select(team =>
        {
            var inTeam = people.Where(p => p.TeamId == team.Id).ToList();
            var teamGuests = inTeam.Where(p => p.Role == TeamMemberRole.Guest || guests.Contains(p.UserId)).Select(p => p.UserId).ToHashSet();
            var used = channels.Where(c => c.TeamId == team.Id).Select(c => activity[c.Id]).ToList();
            var active = used.SelectMany(a => a.Active).ToHashSet();
            return new TeamAnalyticsRowDto(team.Id, team.Name, team.Visibility == TeamVisibility.Private, inTeam.Count, active.Count,
                active.Count(teamGuests.Contains), used.Sum(a => a.Posts), used.Sum(a => a.Replies));
        })];
    }
}

public sealed class GetTeamAnalyticsHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access, TimeProvider clock)
    : IRequestHandler<GetTeamAnalytics, TeamAnalyticsDto>
{
    public async Task<TeamAnalyticsDto> Handle(GetTeamAnalytics request, CancellationToken ct)
    {
        var (team, _) = await access.RequireMemberAsync(request.TeamId, ct);
        var now = clock.GetUtcNow();
        var since = TeamAnalytics.Since(now, request.Days);
        var channels = await ChannelReaders.Readable(db, currentUser.UserId).AsNoTracking().Where(c => c.TeamId == team.Id)
            .OrderByDescending(c => c.IsGeneral).ThenBy(c => c.SortOrder).ThenBy(c => c.Name).ToListAsync(ct);
        var ids = channels.Select(c => c.Id).ToList();
        var activity = await TeamAnalytics.ByChannelAsync(db, ids, since, ct);
        // Meetings held in the period: channel meetings that started in it and were not cancelled.
        var meetings = await db.Meetings.AsNoTracking()
            .Where(m => m.ChannelId != null && ids.Contains(m.ChannelId.Value) && m.CancelledAt == null && m.StartAt >= since && m.StartAt <= now)
            .GroupBy(m => m.ChannelId!.Value).Select(g => new { Channel = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Channel, g => g.Count, ct);
        var rows = new List<ChannelAnalyticsDto>();
        foreach (var channel in channels)
        {
            var a = activity[channel.Id];
            var users = await ChannelReaders.UserIds(db, channel).Distinct().CountAsync(ct);
            rows.Add(new ChannelAnalyticsDto(channel.Id, channel.Name, channel.Type, users, a.Active.Count, a.Posts, a.Replies, a.Mentions, a.Reactions,
                meetings.GetValueOrDefault(channel.Id)));
        }

        var members = await db.TeamMembers.AsNoTracking().Where(m => m.TeamId == team.Id).Select(m => new { m.UserId, m.Role }).ToListAsync(ct);
        var guestAccounts = await TeamAccess.GuestsAmongAsync(db, members.Select(m => m.UserId), ct);
        var guests = members.Where(m => m.Role == TeamMemberRole.Guest || guestAccounts.Contains(m.UserId)).Select(m => m.UserId).ToHashSet();
        var active = activity.Values.SelectMany(a => a.Active).ToHashSet();
        return new TeamAnalyticsDto(team.Id, team.Name, request.Days, members.Count, active.Count, active.Count(guests.Contains),
            rows.Sum(r => r.Posts), rows.Sum(r => r.Replies), rows.Sum(r => r.Mentions), rows.Sum(r => r.Reactions), rows.Sum(r => r.Meetings), rows);
    }
}
