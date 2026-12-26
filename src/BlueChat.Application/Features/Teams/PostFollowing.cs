using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>
/// Which channel posts a person follows (docs/00 D143): those with their own follow row, and those a channel's "follow all new posts" covers
/// (T-981; Microsoft Support "Manage channel notifications in Microsoft Teams", read 2026-12-26: "Choose to Follow all new threads if you
/// want to see new replies in Followed threads at the top of your list of chats and channels. This setting won't notify you in the Activity
/// feed."). The second kind is worked out when read, so a new post in a channel of thousands writes nothing per member; a row of the
/// person's own, following or not, always wins. The activity feed looks only at the rows, so the setting adds nothing to it.
/// </summary>
public static class PostFollowing
{
    /// <summary>The posts followed only through their channel's setting. Not checked here: that the person still reads the channel.</summary>
    public static IQueryable<Conversation> ByChannel(BlueChatDbContext db, Guid me) =>
        from preference in db.ChannelPreferences
        join post in db.Conversations on (Guid?)preference.ChannelId equals post.ChannelId
        where preference.UserId == me && preference.FollowNewPostsSince != null && !preference.Muted
            && post.Type == ConversationType.ChannelThread && post.CreatedAt >= preference.FollowNewPostsSince
            && !db.PostFollows.Any(follow => follow.UserId == me && follow.PostId == post.Id)
        select post;

    /// <summary>The ids of every post the person follows, either way.</summary>
    public static IQueryable<Guid> Ids(BlueChatDbContext db, Guid me) =>
        db.PostFollows.Where(follow => follow.UserId == me && follow.Following).Select(follow => follow.PostId)
            .Concat(ByChannel(db, me).Select(post => post.Id));

    /// <summary>Replies by others, the ones people wrote (not the call and meeting updates).</summary>
    public static IQueryable<ChatMessage> Replies(BlueChatDbContext db, Guid me) => db.Messages.Where(message => message.Sequence > 1
        && message.SenderId != me && message.DeletedAt == null && message.Kind != MessageKind.System && message.Kind != MessageKind.CallEvent
        && message.Kind != MessageKind.MeetingEvent);

    /// <summary>
    /// The unread replies in posts followed through the channel's setting. They have no activity entry to carry "read", so they are those
    /// after the person's last visit to the channel, or after where they marked the post themselves if that was later.
    /// </summary>
    public static IQueryable<ChatMessage> UnreadByChannel(BlueChatDbContext db, Guid me) =>
        from post in ByChannel(db, me)
        join preference in db.ChannelPreferences.Where(item => item.UserId == me) on post.ChannelId equals (Guid?)preference.ChannelId
        from mark in db.PostReadMarks.Where(item => item.UserId == me && item.PostId == post.Id
            && (preference.LastVisitedAt == null || item.MarkedAt > preference.LastVisitedAt)).DefaultIfEmpty()
        where mark != null || preference.LastVisitedAt == null || post.LastMessageAt > preference.LastVisitedAt
        from message in Replies(db, me).Where(item => item.ConversationId == post.Id
            && (mark != null ? item.Sequence > mark.ReadSequence : preference.LastVisitedAt == null || item.CreatedAt > preference.LastVisitedAt))
        select message;
}
