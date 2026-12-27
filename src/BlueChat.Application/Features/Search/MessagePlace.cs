using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Search;

/// <summary>
/// Where the original of a forwarded message stands, for someone who may read it there now (T-980; Microsoft Support "Forward messages in Microsoft
/// Teams", read 2026-12-27: "Select the timestamp to open the original chat or channel message."; "If you have permission to view the original
/// conversation, Teams will take you directly to it."). Anyone else gets the same answer as for a message that never was, so this tells nobody
/// that a chat or channel exists. It covers chats and channel posts alike, each by its own rule, so it is not one of the chat requests
/// (<c>ChannelThreadGuard</c> keeps those away from channel posts).
/// </summary>
public sealed record GetMessagePlace(Guid ConversationId, Guid MessageId) : IRequest<MessagePlaceDto>;

/// <summary><c>TeamId</c> and <c>ChannelId</c> only for a channel's post or reply; the post is the conversation.</summary>
public sealed record MessagePlaceDto(Guid ConversationId, Guid MessageId, long Sequence, Guid? TeamId, Guid? ChannelId);

public sealed class GetMessagePlaceHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetMessagePlace, MessagePlaceDto>
{
    public async Task<MessagePlaceDto> Handle(GetMessagePlace request, CancellationToken ct)
    {
        var channels = ChannelReaders.Readable(db, currentUser.UserId);
        return await (from message in db.Messages.AsNoTracking()
                      join conversation in db.Conversations.AsNoTracking() on message.ConversationId equals conversation.Id
                      where message.Id == request.MessageId && conversation.Id == request.ConversationId && message.DeletedAt == null
                          // A member row in a post does not say that one still reads the channel (BUG-279).
                          && (conversation.Type == ConversationType.ChannelThread
                              ? channels.Any(channel => channel.Id == conversation.ChannelId && channel.TeamId == conversation.TeamId)
                              : db.ConversationMembers.Any(member => member.ConversationId == conversation.Id && member.UserId == currentUser.UserId
                                  && message.Sequence >= member.HistoryFromSequence && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence)))
                      select new MessagePlaceDto(conversation.Id, message.Id, message.Sequence, conversation.TeamId, conversation.ChannelId))
            .FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("message_not_found");
    }
}
