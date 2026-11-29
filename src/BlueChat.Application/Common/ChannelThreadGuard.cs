using System.Collections.Concurrent;
using System.Reflection;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Common;

/// <summary>Channel posts are conversations too, but only the channel API may touch them: their people come from the
/// team, not from the conversation's member rows (docs/00 D19). Any chat or file request naming a channel post's
/// conversation is answered as if the conversation did not exist.</summary>
public sealed class ChannelThreadGuard<TRequest, TResponse>(BlueChatDbContext db) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> Properties = new();

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var property = Properties.GetOrAdd(typeof(TRequest), type =>
            type.Namespace is "BlueChat.Application.Features.Chat" or "BlueChat.Application.Features.Files" ? type.GetProperty("ConversationId", typeof(Guid)) : null);
        if (property?.GetValue(request) is Guid conversationId
            && await db.Conversations.AnyAsync(conversation => conversation.Id == conversationId && conversation.Type == ConversationType.ChannelThread, cancellationToken))
        {
            throw AppException.NotFound("conversation_not_found");
        }

        return await next(cancellationToken);
    }
}
