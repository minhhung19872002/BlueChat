using System.Text.Json;
using BlueChat.Application.Features.Me;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>A channel post the caller follows, for the "Followed threads" quick view (T-047): newest activity first, with the replies
/// the caller has not read yet (their unread reply entries in the activity feed).</summary>
public sealed record FollowedPostDto(Guid TeamId, string TeamName, Guid ChannelId, string ChannelName, Guid PostId, string? Subject, string Text,
    Guid AuthorId, DateTimeOffset LastActivityAt, int Unread,
    /* There are replies by others to mark as unread (T-972). */ bool HasReplies = false);

public sealed record GetFollowedPosts(int Limit = 50) : IRequest<IReadOnlyList<FollowedPostDto>>;

public sealed class GetFollowedPostsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetFollowedPosts, IReadOnlyList<FollowedPostDto>>
{
    public const int MaxLimit = 100;

    public async Task<IReadOnlyList<FollowedPostDto>> Handle(GetFollowedPosts request, CancellationToken ct)
    {
        var me = currentUser.UserId;
        var limit = Math.Clamp(request.Limit, 1, MaxLimit);
        var readable = ChannelReaders.Readable(db, me).Select(channel => channel.Id);
        var rows = await (
            from follow in db.PostFollows
            join post in db.Conversations on follow.PostId equals post.Id
            join channel in db.Channels on post.ChannelId equals channel.Id
            join team in db.Teams on channel.TeamId equals team.Id
            join root in db.Messages on new { ConversationId = post.Id, Sequence = 1L } equals new { root.ConversationId, root.Sequence }
            where follow.UserId == me && follow.Following && readable.Contains(channel.Id) && root.DeletedAt == null
            orderby post.LastMessageAt descending, post.Id descending
            select new
            {
                team.Id, TeamName = team.Name, ChannelId = channel.Id, ChannelName = channel.Name, PostId = post.Id, post.Title, root.BodyText, root.SenderId,
                LastActivityAt = post.LastMessageAt ?? root.CreatedAt,
                Unread = db.ActivityItems.Count(item => item.UserId == me && item.ConversationId == post.Id && item.ReadAt == null
                    && (item.Kind == ActivityKind.ThreadReply || item.Kind == ActivityKind.Reply)),
                HasReplies = db.ActivityItems.Any(item => item.UserId == me && item.ConversationId == post.Id
                    && (item.Kind == ActivityKind.ThreadReply || item.Kind == ActivityKind.Reply)),
            }).Take(limit).ToListAsync(ct);
        return rows.Select(row => new FollowedPostDto(row.Id, row.TeamName, row.ChannelId, row.ChannelName, row.PostId, row.Title,
            row.BodyText.Length > 200 ? row.BodyText[..200] + "…" : row.BodyText, row.SenderId, row.LastActivityAt, row.Unread, row.HasReplies)).ToList();
    }
}

/// <summary>Marks the replies in one followed post as read, or its newest one as unread, without opening it (T-972).</summary>
public sealed record MarkFollowedPost(Guid PostId, bool Read) : IRequest;

public sealed class MarkFollowedPostHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Realtime.IUserEventPublisher events, TimeProvider clock)
    : IRequestHandler<MarkFollowedPost>
{
    public async Task Handle(MarkFollowedPost request, CancellationToken ct)
    {
        var me = currentUser.UserId;
        if (!await db.PostFollows.AnyAsync(follow => follow.UserId == me && follow.PostId == request.PostId && follow.Following, ct))
        {
            throw AppException.NotFound("post_not_found");
        }

        var now = clock.GetUtcNow();
        var replies = db.ActivityItems.Where(item => item.UserId == me && item.ConversationId == request.PostId
            && (item.Kind == ActivityKind.ThreadReply || item.Kind == ActivityKind.Reply));
        if (request.Read)
        {
            await replies.Where(item => item.ReadAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ReadAt, now).SetProperty(item => item.UpdatedAt, now), ct);
        }
        else if (await replies.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id).FirstOrDefaultAsync(ct) is { } newest)
        {
            newest.ReadAt = null;
            await db.SaveChangesAsync(ct);
        }

        await events.PublishAsync(new BlueChat.Infrastructure.Realtime.UserEvent(Guid.CreateVersion7(), currentUser.TenantId, me, "post.followed.changed",
            JsonSerializer.SerializeToElement(new { postId = request.PostId }), now), ct);
    }
}

/// <summary>A post of the Discover feed (T-840): the post, where it is, who wrote it, how many replied, whether I follow it.</summary>
public sealed record DiscoverPostDto(Guid TeamId, string TeamName, Guid ChannelId, string ChannelName, Guid PostId, string? Subject, string Text,
    Guid AuthorId, string AuthorName, DateTimeOffset LastActivityAt, int Replies, bool Following);

/// <summary>
/// The Discover feed (T-840; Microsoft Support "First things to know about Teams Discover Feed", read 2026-12-21: "a personalized, scrollable
/// feed of Teams channel content that helps you catch up on posts from people, topics, and channels"; "You can like, comment, or share posts
/// from the Discover Feed just like any other channel post"; "When you've seen all the posts currently available, you'll see a message
/// saying, "You're all caught up.""). Posts by others in the channels I read, newest activity first, within <see cref="Days"/> days, less
/// the posts, people and channels I chose not to see; pages go back with <c>before</c> (the last one's activity time).
/// </summary>
public sealed record GetDiscoverFeed(DateTimeOffset? Before = null, int Limit = 20) : IRequest<IReadOnlyList<DiscoverPostDto>>;

public sealed class GetDiscoverFeedHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<GetDiscoverFeed, IReadOnlyList<DiscoverPostDto>>
{
    public const int Days = 30;
    public const int MaxLimit = 50;

    public async Task<IReadOnlyList<DiscoverPostDto>> Handle(GetDiscoverFeed request, CancellationToken ct)
    {
        var me = currentUser.UserId;
        var limit = Math.Clamp(request.Limit, 1, MaxLimit);
        var json = await db.UserSettings.AsNoTracking().Where(s => s.UserId == me).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var settings = json is null ? new UserSettingsDto() : JsonSerializer.Deserialize<UserSettingsDto>(json, UserSettingsDto.Json) ?? new UserSettingsDto();
        var hiddenPosts = settings.DiscoverHiddenPosts.ToList();
        var hiddenPeople = settings.DiscoverHiddenPeople.ToList();
        var hiddenChannels = settings.DiscoverHiddenChannels.ToList();
        var since = clock.GetUtcNow().AddDays(-Days);
        var before = request.Before ?? DateTimeOffset.MaxValue;
        var readable = ChannelReaders.Readable(db, me).Where(channel => channel.ArchivedAt == null).Select(channel => channel.Id);
        var rows = await (
            from post in db.Conversations
            join channel in db.Channels on post.ChannelId equals channel.Id
            join team in db.Teams on channel.TeamId equals team.Id
            join root in db.Messages on new { ConversationId = post.Id, Sequence = 1L } equals new { root.ConversationId, root.Sequence }
            join author in db.Users on root.SenderId equals author.Id
            let activity = post.LastMessageAt ?? root.CreatedAt
            where post.Type == ConversationType.ChannelThread && readable.Contains(channel.Id) && team.ArchivedAt == null && root.DeletedAt == null
                && root.Kind == MessageKind.Text && root.SenderId != me && activity >= since && activity < before
                && !hiddenPosts.Contains(post.Id) && !hiddenPeople.Contains(root.SenderId) && !hiddenChannels.Contains(channel.Id)
            orderby activity descending, post.Id descending
            select new
            {
                team.Id, TeamName = team.Name, ChannelId = channel.Id, ChannelName = channel.Name, PostId = post.Id, post.Title, root.BodyText,
                root.SenderId, AuthorName = author.DisplayName, Activity = activity,
                Replies = db.Messages.Count(m => m.ConversationId == post.Id && m.Sequence > 1 && m.Kind == MessageKind.Text && m.DeletedAt == null),
                Following = db.PostFollows.Any(f => f.PostId == post.Id && f.UserId == me && f.Following),
            }).Take(limit).ToListAsync(ct);
        return rows.Select(row => new DiscoverPostDto(row.Id, row.TeamName, row.ChannelId, row.ChannelName, row.PostId, row.Title,
            row.BodyText.Length > 400 ? row.BodyText[..400] + "…" : row.BodyText, row.SenderId, row.AuthorName, row.Activity, row.Replies,
            row.Following)).ToList();
    }
}
