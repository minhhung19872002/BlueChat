using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Apps;

/// <summary>
/// Messages an app posted (T-211, T-212): an outgoing webhook's answer or a bot's message in a channel is stored under the person who
/// added it, with the app's name in <c>Via</c> and <c>ByApp</c>, and shown as the app's. That person cannot edit, delete or restore it
/// as their own; a bot changes only what it posted itself (its own messages in a personal chat, and those it wrote in a channel),
/// never the installer's. An incoming webhook's message (T-210, D48) stays its owner's: <c>Via</c> without <c>ByApp</c>.
/// </summary>
public static class AppMessages
{
    /// <param name="mayDeleteAppMessage">A person deleting a bot's message, as their messaging policy allows (T-631).</param>
    public static async Task RequireMayChangeAsync(BlueChatDbContext db, BotCaller bot, Guid conversationId, Guid messageId, CancellationToken ct,
        bool mayDeleteAppMessage = false)
    {
        var message = await db.Messages.AsNoTracking().Where(m => m.Id == messageId && m.ConversationId == conversationId)
            .Select(m => new { m.SenderId, m.Via, m.ByApp }).FirstOrDefaultAsync(ct);
        if (message is null)
        {
            return; // The store answers for a message that is not there.
        }

        var allowed = bot.IsSet ? message.SenderId == bot.BotUserId || (message.ByApp && message.Via == bot.Name) : !message.ByApp || mayDeleteAppMessage;
        if (!allowed)
        {
            throw AppException.Forbidden("app_message");
        }
    }
}
