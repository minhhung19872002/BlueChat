using BlueChat.Application.Features.Activity;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>What the channel list marks (T-954). Microsoft: "You know a channel has messages you haven't read or activity you
/// haven't seen when its name is in bold."; "If a channel displays an @ symbol, you've been @mentioned."; "In the Threads
/// layout, only new messages in the main conversation bold the channel name."
/// (support.microsoft.com/en-us/office/catch-up-on-channel-messages-in-microsoft-teams-56cae2de-69c0-445e-ae7f-7d8f5d205857,
/// read 2026-12-24). The @ is for what counts on the Teams badge (T-092), so the number always leads to a channel.</summary>
public static class ChannelUnread
{
    /// <summary>The channels with something from others since the person's last visit; before the first visit, since they joined.</summary>
    /// <param name="elsewhere">The channels are another organisation's and <paramref name="me"/> the person's stand-in there: the caller has checked
    /// that they are in them, as the usual filter by organisation does not apply.</param>
    public static async Task<HashSet<Guid>> OfAsync(BlueChatDbContext db, Guid me, IReadOnlyCollection<Guid> channelIds, CancellationToken ct, bool elsewhere = false)
    {
        if (channelIds.Count == 0)
        {
            return [];
        }

        var since = db.Channels.Where(channel => channelIds.Contains(channel.Id)).Select(channel => new
        {
            channel.Id,
            channel.Layout,
            // No date at all (read only through a share, never opened): nothing is marked until the first visit.
            Since = db.ChannelPreferences.Where(item => item.UserId == me && item.ChannelId == channel.Id && item.DeletedAt == null).Select(item => item.LastVisitedAt).FirstOrDefault()
                ?? db.ChannelMembers.Where(item => item.UserId == me && item.ChannelId == channel.Id && item.DeletedAt == null).Select(item => (DateTimeOffset?)item.CreatedAt).FirstOrDefault()
                ?? db.TeamMembers.Where(item => item.UserId == me && item.TeamId == channel.TeamId && item.DeletedAt == null).Select(item => (DateTimeOffset?)item.CreatedAt).FirstOrDefault(),
        });
        return (await (elsewhere ? since.IgnoreQueryFilters() : since).Where(channel => db.Conversations.Any(post => post.ChannelId == channel.Id
                && post.DeletedAt == null && post.LastMessageAt > channel.Since
                && db.Messages.Any(message => message.ConversationId == post.Id && message.SenderId != me && message.DeletedAt == null
                    && message.Kind != MessageKind.System && message.CreatedAt > channel.Since
                    && (message.Sequence == 1 || channel.Layout == ChannelLayout.Posts))))
            .Select(channel => channel.Id).ToListAsync(ct)).ToHashSet();
    }

    /// <summary>The channels with an unread personal or tag mention.</summary>
    public static async Task<HashSet<Guid>> MentionsAsync(BlueChatDbContext db, Guid me, DateTimeOffset now, CancellationToken ct) =>
        (await ActivityQueries.Visible(db, me, now)
            .Where(item => item.ReadAt == null && item.ChannelId != null && ActivityQueries.ChannelBadgeMentions.Contains(item.Kind))
            .Select(item => item.ChannelId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
}
