using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>A channel post the caller follows, for the "Followed threads" quick view (T-047): newest activity first, with the replies
/// the caller has not read yet (their unread reply entries in the activity feed).</summary>
public sealed record FollowedPostDto(Guid TeamId, string TeamName, Guid ChannelId, string ChannelName, Guid PostId, string? Subject, string Text,
    Guid AuthorId, DateTimeOffset LastActivityAt, int Unread);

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
            }).Take(limit).ToListAsync(ct);
        return rows.Select(row => new FollowedPostDto(row.Id, row.TeamName, row.ChannelId, row.ChannelName, row.PostId, row.Title,
            row.BodyText.Length > 200 ? row.BodyText[..200] + "…" : row.BodyText, row.SenderId, row.LastActivityAt, row.Unread)).ToList();
    }
}
