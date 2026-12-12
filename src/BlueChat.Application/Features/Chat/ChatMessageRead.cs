using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>
/// One message of a chat, as the message list gives it — Graph's <c>GET /chats/{id}/messages/{id}</c>, the address a change notification
/// names (T-215, D90). A person reads it within their window of the chat (a chat they left included, up to when they left). With
/// <c>AsOrganisation</c> the organisation's application reads any chat of the organisation (role Chat.Messages.Read.All).
/// </summary>
public sealed record GetChatMessage(Guid ConversationId, Guid MessageId, bool AsOrganisation = false) : IRequest<MessageDto>;

/// <summary>One message (the post or a reply) of a channel post — the channel's address in a change notification. A person must read the
/// channel; with <c>AsOrganisation</c> the organisation's application reads any channel (role Channel.Messages.Read.All).</summary>
public sealed record GetChannelMessage(Guid TeamId, Guid ChannelId, Guid PostId, Guid MessageId, bool AsOrganisation = false) : IRequest<MessageDto>;

internal static class SingleMessage
{
    public static async Task<MessageDto> LoadAsync(BlueChatDbContext db, Guid conversationId, Guid messageId, MessageViews.ReadWindow window,
        CancellationToken ct)
    {
        var row = await db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == messageId && m.ConversationId == conversationId
                && m.Sequence >= window.From && (window.To == null || m.Sequence <= window.To), ct)
            ?? throw AppException.NotFound("message_not_found");
        var view = (await MessageViews.LoadAsync(db, [row], ct, new Dictionary<Guid, MessageViews.ReadWindow> { [conversationId] = window }))[0];
        return SendMessageHandler.ToDto(view);
    }
}

public sealed class GetChatMessageHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetChatMessage, MessageDto>
{
    public async Task<MessageDto> Handle(GetChatMessage request, CancellationToken ct)
    {
        MessageViews.ReadWindow window;
        if (request.AsOrganisation)
        {
            // Chats only: channel posts are read through the channel (another role).
            if (!await db.Conversations.AnyAsync(c => c.Id == request.ConversationId && c.Type != ConversationType.ChannelThread, ct))
            {
                throw AppException.NotFound("conversation_not_found");
            }

            window = new MessageViews.ReadWindow(0, null);
        }
        else
        {
            window = MessageViews.ReadWindow.Of(await MessageAccess.RequireReaderAsync(db, currentUser, request.ConversationId, ct));
        }

        return await SingleMessage.LoadAsync(db, request.ConversationId, request.MessageId, window, ct);
    }
}

public sealed class GetChannelMessageHandler(BlueChatDbContext db, ChannelPostAccess access) : IRequestHandler<GetChannelMessage, MessageDto>
{
    public async Task<MessageDto> Handle(GetChannelMessage request, CancellationToken ct)
    {
        if (!request.AsOrganisation)
        {
            await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        }

        await access.RequirePostAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        // Everyone who reads the channel reads the whole post.
        return await SingleMessage.LoadAsync(db, request.PostId, request.MessageId, new MessageViews.ReadWindow(0, null), ct);
    }
}
