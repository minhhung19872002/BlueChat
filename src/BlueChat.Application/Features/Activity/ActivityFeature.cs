using BlueChat.Domain;
using BlueChat.Infrastructure.Activity;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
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
    Guid? TeamId, Guid? ChannelId, Guid? PostId, string? Preview, string? Place, string? Detail, DateTimeOffset CreatedAt, bool Read, long? Sequence = null);

public sealed record GetActivity(ActivityFilter Filter = ActivityFilter.All, DateTimeOffset? Before = null, int Limit = 50) : IRequest<IReadOnlyList<ActivityItemDto>>;

/// <summary>New entries since the feed was last opened ("the number of new activity items since your last visit").</summary>
public sealed record GetActivityBadge : IRequest<int>;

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

    /// <summary>The caller's live entries whose subject they may still read: a channel they read, a chat they are in (from
    /// where their history starts), a team they are in; the message not deleted. Checked in the query, not afterwards.</summary>
    public static IQueryable<ActivityItem> Visible(BlueChatDbContext db, Guid userId, DateTimeOffset now)
    {
        var from = now - ActivityFeed.Retention;
        var channels = ChannelReaders.Readable(db, userId);
        return db.ActivityItems.Where(item => item.UserId == userId && item.CreatedAt > from
            && (item.MessageId == null || db.Messages.Any(message => message.Id == item.MessageId && message.DeletedAt == null))
            && (item.ChannelId != null
                ? channels.Any(channel => channel.Id == item.ChannelId)
                : item.ConversationId != null
                    ? db.ConversationMembers.Any(member => member.ConversationId == item.ConversationId && member.UserId == userId && member.LeftAt == null
                        && db.Messages.Any(message => message.Id == item.MessageId && message.Sequence >= member.HistoryFromSequence))
                    : db.TeamMembers.Any(member => member.TeamId == item.TeamId && member.UserId == userId) && db.Teams.Any(team => team.Id == item.TeamId)));
    }

    public static IQueryable<ActivityItem> Filtered(IQueryable<ActivityItem> items, ActivityFilter filter) => filter switch
    {
        ActivityFilter.Unread => items.Where(item => item.ReadAt == null),
        ActivityFilter.Mentions => items.Where(item => MentionKinds.Contains(item.Kind)),
        ActivityFilter.TagMentions => items.Where(item => item.Kind == ActivityKind.TagMention),
        ActivityFilter.Replies => items.Where(item => item.Kind == ActivityKind.Reply),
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
        return rows.Select(row => new ActivityItemDto(row.item.Id, row.item.Kind, row.item.ActorId, row.Actor, row.item.ConversationId, row.item.MessageId,
            row.item.TeamId, row.item.ChannelId, row.item.ChannelId is null ? null : row.item.ConversationId,
            row.Text is null ? null : row.Text.Length > PreviewLength ? row.Text[..PreviewLength] + "…" : row.Text,
            row.Channel is not null ? $"{row.Team} · {row.Channel}" : row.Chat ?? row.Team, row.item.Detail, row.item.CreatedAt, row.item.ReadAt is not null,
            row.Sequence)).ToList();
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
