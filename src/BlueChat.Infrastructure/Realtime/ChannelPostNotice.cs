using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Infrastructure.Realtime;

/// <summary>The small "channel.activity" notice (team, channel, post; no body, BUG-056) for a change to a channel post that does
/// not come through the channel routes: its meeting's room opening or closing (BUG-122). Every reader of the channel reloads it.</summary>
public static class ChannelPostNotice
{
    /// <summary>Does nothing unless <paramref name="conversationId"/> is a channel post.</summary>
    public static async Task PublishAsync(BlueChatDbContext db, IUserEventPublisher events, Guid tenantId, Guid conversationId, DateTimeOffset now,
        CancellationToken ct)
    {
        var channelId = await db.Conversations.AsNoTracking()
            .Where(c => c.Id == conversationId && c.Type == ConversationType.ChannelThread)
            .Select(c => c.ChannelId).FirstOrDefaultAsync(ct);
        var channel = channelId is null ? null : await db.Channels.AsNoTracking().FirstOrDefaultAsync(c => c.Id == channelId, ct);
        if (channel is null)
        {
            return;
        }

        var readers = await ChannelReaders.UserIds(db, channel).Distinct().ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { teamId = channel.TeamId, channelId = channel.Id, postId = conversationId });
        await events.PublishManyAsync(readers.Select(userId => new UserEvent(Guid.CreateVersion7(), tenantId, userId, "channel.activity", payload, now))
            .ToList(), ct);
    }
}
