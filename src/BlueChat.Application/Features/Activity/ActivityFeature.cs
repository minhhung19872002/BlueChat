using System.Text.Json;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Activity;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Activity;

/// <summary>The filters of the feed. Microsoft Support (explore-the-activity-feed-in-microsoft-teams, read 2026-11-30):
/// "Unread", "@Mentions", "Tag mentions", "Replies", "Reactions".</summary>
public enum ActivityFilter
{
    All,
    Unread,
    Mentions,
    TagMentions,
    Replies,
    Reactions,
}

/// <summary>One entry as its owner sees it. <c>Preview</c> is the start of the message, <c>Place</c> the chat or "team ·
/// channel" it is in; <c>PostId</c> opens a channel post in context.</summary>
public sealed record ActivityItemDto(Guid Id, ActivityKind Kind, Guid? ActorId, string? ActorName, Guid? ConversationId, Guid? MessageId,
    Guid? TeamId, Guid? ChannelId, Guid? PostId, string? Preview, string? Place, string? Detail, DateTimeOffset CreatedAt, bool Read, long? Sequence = null,
    Guid? MeetingId = null, Guid? RecordingId = null);

public sealed record GetActivity(ActivityFilter Filter = ActivityFilter.All, DateTimeOffset? Before = null, int Limit = 50) : IRequest<IReadOnlyList<ActivityItemDto>>;

/// <summary>New entries since the feed was last opened ("the number of new activity items since your last visit").</summary>
public sealed record GetActivityBadge : IRequest<int>;

/// <summary>The Teams app's badge (T-092). Microsoft Support (catch-up-with-and-manage-badge-count-activity-in-microsoft-teams,
/// read 2026-12-06): "+1 for each channel with an unread personal @mention or an unread tag @mention" and "+1 for each unread
/// followed thread".</summary>
public sealed record GetTeamsBadge : IRequest<int>;

/// <summary>Opening a channel: its count "clears when the channel is opened" — the caller's unread mentions and followed-thread
/// replies in it are read.</summary>
public sealed record MarkChannelActivityRead(Guid ChannelId) : IRequest;

/// <summary>Every channel's unread mentions and followed-thread replies read at once (T-319 in Teams): what opening each channel does.</summary>
public sealed record MarkAllChannelActivityRead : IRequest;

/// <summary>Opening the feed: the badge count "clears when you navigate to the activity app".</summary>
public sealed record MarkActivitySeen : IRequest;

public sealed record MarkActivityRead(Guid Id, bool Read) : IRequest;

/// <summary>"More options &gt; Mark all as read".</summary>
public sealed record MarkAllActivityRead : IRequest;

public sealed class GetActivityValidator : AbstractValidator<GetActivity>
{
    public GetActivityValidator()
    {
        RuleFor(request => request.Filter).IsInEnum();
        RuleFor(request => request.Limit).InclusiveBetween(1, 100);
    }
}

public sealed class MarkActivityReadValidator : AbstractValidator<MarkActivityRead>
{
    public MarkActivityReadValidator() => RuleFor(request => request.Id).NotEmpty();
}

internal static class ActivityQueries
{
    private static readonly ActivityKind[] MentionKinds =
        [ActivityKind.Mention, ActivityKind.TeamMention, ActivityKind.ChannelMention, ActivityKind.TagMention, ActivityKind.EveryoneMention];

    /// <summary>What makes a channel count on the Teams badge: a personal or a tag mention (not @team or @channel).</summary>
    public static readonly ActivityKind[] ChannelBadgeMentions = [ActivityKind.Mention, ActivityKind.TagMention];

    /// <summary>Replies in channel posts: in the person's own post, or in one they follow. The Teams badge counts those of followed posts,
    /// the same as the list of followed posts shows as unread (BUG-210).</summary>
    public static readonly ActivityKind[] PostReplies = [ActivityKind.ThreadReply, ActivityKind.Reply];

    /// <summary>The caller's entries they may still read (one rule with the missed activity email).</summary>
    public static IQueryable<ActivityItem> Visible(BlueChatDbContext db, Guid userId, DateTimeOffset now) => ActivityVisibility.Visible(db, userId, now);

    public static IQueryable<ActivityItem> Filtered(IQueryable<ActivityItem> items, ActivityFilter filter) => filter switch
    {
        ActivityFilter.Unread => items.Where(item => item.ReadAt == null),
        ActivityFilter.Mentions => items.Where(item => MentionKinds.Contains(item.Kind)),
        ActivityFilter.TagMentions => items.Where(item => item.Kind == ActivityKind.TagMention),
        ActivityFilter.Replies => items.Where(item => item.Kind == ActivityKind.Reply || item.Kind == ActivityKind.ThreadReply),
        ActivityFilter.Reactions => items.Where(item => item.Kind == ActivityKind.Reaction),
        _ => items,
    };
}

public sealed class GetActivityHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<GetActivity, IReadOnlyList<ActivityItemDto>>
{
    public const int PreviewLength = 200;

    public async Task<IReadOnlyList<ActivityItemDto>> Handle(GetActivity request, CancellationToken ct)
    {
        var items = ActivityQueries.Filtered(ActivityQueries.Visible(db, currentUser.UserId, clock.GetUtcNow()), request.Filter);
        if (request.Before is { } before)
        {
            items = items.Where(item => item.CreatedAt < before);
        }

        var rows = await (from item in items.AsNoTracking()
                          orderby item.CreatedAt descending, item.Id descending
                          select new
                          {
                              item,
                              Actor = db.Users.Where(user => user.Id == item.ActorId).Select(user => user.DisplayName).FirstOrDefault(),
                              Text = db.Messages.Where(message => message.Id == item.MessageId).Select(message => message.BodyText).FirstOrDefault(),
                              Sequence = db.Messages.Where(message => message.Id == item.MessageId).Select(message => (long?)message.Sequence).FirstOrDefault(),
                              Chat = db.Conversations.Where(conversation => conversation.Id == item.ConversationId && conversation.ChannelId == null)
                                  .Select(conversation => conversation.Title).FirstOrDefault(),
                              Team = db.Teams.Where(team => team.Id == item.TeamId).Select(team => team.Name).FirstOrDefault(),
                              Channel = db.Channels.Where(channel => channel.Id == item.ChannelId).Select(channel => channel.Name).FirstOrDefault(),
                          }).Take(request.Limit).ToListAsync(ct);
        var files = await BlueChat.Infrastructure.Chat.MessageViews.FileNamesAsync(db, rows.Where(row => row.Text is "" && row.item.MessageId is not null).Select(row => row.item.MessageId!.Value).ToList(), ct);
        var unnamed = await BlueChat.Application.Features.Chat.ConversationNames.OfAsync(db, currentUser.UserId,
            rows.Where(row => row.Chat is null && row.Channel is null && row.item.ConversationId is not null).Select(row => row.item.ConversationId!.Value).Distinct().ToList(), ct);
        return rows.Select(row => new ActivityItemDto(row.item.Id, row.item.Kind, row.item.ActorId, row.Actor, row.item.ConversationId, row.item.MessageId,
            row.item.TeamId, row.item.ChannelId, row.item.ChannelId is null ? null : row.item.ConversationId,
            row.Text is null ? row.item.Preview : row.Text.Length == 0 && row.item.MessageId is { } only && files.TryGetValue(only, out var names) ? names : row.Text.Length > PreviewLength ? row.Text[..PreviewLength] + "…" : row.Text,
            // A mention in a meeting's notes (T-982) names the meeting itself.
            NoteMention.Is(row.item.Kind, row.item.MeetingId) ? null : row.Channel is not null ? $"{row.Team} · {row.Channel}" : row.Chat ?? (row.item.ConversationId is { } chat && unnamed.TryGetValue(chat, out var called) ? called : row.Team), row.item.Detail, row.item.CreatedAt, row.item.ReadAt is not null,
            row.Sequence, row.item.MeetingId, row.item.RecordingId)).ToList();
    }
}

public sealed class GetActivityBadgeHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<GetActivityBadge, int>
{
    public async Task<int> Handle(GetActivityBadge request, CancellationToken ct)
    {
        var seen = await db.ActivitySeen.Where(item => item.UserId == currentUser.UserId).Select(item => (DateTimeOffset?)item.SeenAt).FirstOrDefaultAsync(ct);
        return await ActivityQueries.Visible(db, currentUser.UserId, clock.GetUtcNow())
            .CountAsync(item => item.ReadAt == null && (seen == null || item.CreatedAt > seen), ct);
    }
}

public sealed class GetTeamsBadgeHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<GetTeamsBadge, int>
{
    public async Task<int> Handle(GetTeamsBadge request, CancellationToken ct)
    {
        var unread = ActivityQueries.Visible(db, currentUser.UserId, clock.GetUtcNow()).Where(item => item.ReadAt == null && item.ChannelId != null);
        var channels = await unread.Where(item => ActivityQueries.ChannelBadgeMentions.Contains(item.Kind)).Select(item => item.ChannelId).Distinct().CountAsync(ct);
        var threads = await unread.Where(item => ActivityQueries.PostReplies.Contains(item.Kind)
            && db.PostFollows.Any(follow => follow.UserId == currentUser.UserId && follow.PostId == item.ConversationId && follow.Following)).Select(item => item.ConversationId).Distinct().CountAsync(ct);
        // Posts followed through their channel's setting (T-981) have no entries: their unread replies themselves, as the list shows them.
        var byChannel = await PostFollowing.UnreadByChannel(db, currentUser.UserId).Select(reply => reply.ConversationId).Distinct()
            .Where(postId => db.Conversations.Any(post => post.Id == postId && ChannelReaders.Readable(db, currentUser.UserId).Any(channel => channel.Id == post.ChannelId))
                && db.Messages.Any(root => root.ConversationId == postId && root.Sequence == 1 && root.DeletedAt == null)).CountAsync(ct);
        return channels + threads + byChannel;
    }
}

internal static class ChannelRead
{
    /// <summary>Tells the person's other windows and devices that a channel, or with null every channel, was read (T-954).</summary>
    public static UserEvent Event(ICurrentUser user, Guid? channelId, DateTimeOffset now) =>
        new(Guid.CreateVersion7(), user.TenantId, user.UserId, "channel.read", JsonSerializer.SerializeToElement(new { channelId }), now);
}

public sealed class MarkChannelActivityReadHandler(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock) : IRequestHandler<MarkChannelActivityRead>
{
    public async Task Handle(MarkChannelActivityRead request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.ActivityItems.Where(item => item.UserId == currentUser.UserId && item.ChannelId == request.ChannelId && item.ReadAt == null
                && (ActivityQueries.ChannelBadgeMentions.Contains(item.Kind) || ActivityQueries.PostReplies.Contains(item.Kind)))
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ReadAt, now).SetProperty(item => item.UpdatedAt, now), ct);

        // The visit itself (T-471): what was posted after it is new next time. Only a channel the caller reads.
        var channel = await ChannelReaders.Readable(db, currentUser.UserId).AsNoTracking().Where(item => item.Id == request.ChannelId)
            .Select(item => new { item.Id, item.TeamId }).FirstOrDefaultAsync(ct);
        if (channel is null)
        {
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "channel-list", ct);
        var preference = await db.ChannelPreferences.FirstOrDefaultAsync(item => item.UserId == currentUser.UserId && item.ChannelId == channel.Id, ct);
        if (preference is null)
        {
            preference = new ChannelPreference { UserId = currentUser.UserId, TeamId = channel.TeamId, ChannelId = channel.Id };
            db.ChannelPreferences.Add(preference);
        }

        preference.LastVisitedAt = now;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await events.PublishAsync(ChannelRead.Event(currentUser, channel.Id, now), ct);
        // "any team that has at least one channel visit from any team member before its expiration date is automatically renewed" (T-741).
        await TeamExpiry.RenewOnVisitAsync(db, currentUser.TenantId, channel.TeamId, now, ct);
    }
}

public sealed class MarkAllChannelActivityReadHandler(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock) : IRequestHandler<MarkAllChannelActivityRead>
{
    public async Task Handle(MarkAllChannelActivityRead request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.ActivityItems.Where(item => item.UserId == currentUser.UserId && item.ChannelId != null && item.ReadAt == null
                && (ActivityQueries.ChannelBadgeMentions.Contains(item.Kind) || ActivityQueries.PostReplies.Contains(item.Kind)))
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ReadAt, now).SetProperty(item => item.UpdatedAt, now), ct);

        // Every channel the caller reads counts as visited now, so none stays marked in the list (T-954).
        var channels = await ChannelReaders.Readable(db, currentUser.UserId).AsNoTracking().Select(item => new { item.Id, item.TeamId }).ToListAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "channel-list", ct);
        var known = await db.ChannelPreferences.Where(item => item.UserId == currentUser.UserId).ToDictionaryAsync(item => item.ChannelId, ct);
        foreach (var channel in channels)
        {
            if (!known.TryGetValue(channel.Id, out var preference))
            {
                preference = new ChannelPreference { UserId = currentUser.UserId, TeamId = channel.TeamId, ChannelId = channel.Id };
                db.ChannelPreferences.Add(preference);
            }

            preference.LastVisitedAt = now;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await events.PublishAsync(ChannelRead.Event(currentUser, null, now), ct);
    }
}

public sealed class MarkActivitySeenHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<MarkActivitySeen>
{
    public async Task Handle(MarkActivitySeen request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "activity-seen", ct);
        var row = await db.ActivitySeen.FirstOrDefaultAsync(item => item.UserId == currentUser.UserId, ct);
        if (row is null)
        {
            db.ActivitySeen.Add(new ActivitySeen { UserId = currentUser.UserId, SeenAt = now });
        }
        else
        {
            row.SeenAt = now;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}

public sealed class MarkActivityReadHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<MarkActivityRead>
{
    public async Task Handle(MarkActivityRead request, CancellationToken ct)
    {
        var item = await db.ActivityItems.FirstOrDefaultAsync(row => row.Id == request.Id && row.UserId == currentUser.UserId, ct)
            ?? throw AppException.NotFound("activity_not_found");
        item.ReadAt = request.Read ? item.ReadAt ?? clock.GetUtcNow() : null;
        await db.SaveChangesAsync(ct);
    }
}

public sealed class MarkAllActivityReadHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<MarkAllActivityRead>
{
    public async Task Handle(MarkAllActivityRead request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.ActivityItems.Where(item => item.UserId == currentUser.UserId && item.ReadAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ReadAt, now).SetProperty(item => item.UpdatedAt, now), ct);
    }
}
