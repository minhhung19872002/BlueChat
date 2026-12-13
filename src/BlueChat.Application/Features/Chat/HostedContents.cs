using BlueChat.Application.Features.Files;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>
/// The images shown inside a message (T-215, docs/00 D89), read with the right to read the message. Microsoft Graph "chatMessageHostedContent"
/// (learn.microsoft.com/graph/api/resources/chatmessagehostedcontent, read 2026-12-13): "the content of images and code snippets that are
/// hosted in a chat message", listed at <c>…/messages/{id}/hostedContents</c> and read at <c>…/hostedContents/{id}/$value</c> with the chat or
/// channel message permission. In BlueChat those are the message's inline images; files sent with it stay outside the public API.
/// </summary>
public sealed record GetHostedContents(Guid? ConversationId, Guid? TeamId, Guid? ChannelId, Guid? PostId, Guid MessageId, bool AsOrganisation)
    : IRequest<IReadOnlyList<HostedContentDto>>;

public sealed record GetHostedContent(Guid? ConversationId, Guid? TeamId, Guid? ChannelId, Guid? PostId, Guid MessageId, Guid ContentId,
    bool AsOrganisation) : IRequest<FileContent>;

public sealed record HostedContentDto(Guid Id, string ContentType);

internal static class HostedContentRules
{
    /// <summary>The message, as the caller may read it (404 otherwise), through the same rules as reading it.</summary>
    public static Task<MessageDto> MessageAsync(ISender mediator, Guid? conversationId, Guid? teamId, Guid? channelId, Guid? postId, Guid messageId,
        bool asOrganisation, CancellationToken ct) =>
        conversationId is { } chat
            ? mediator.Send(new GetChatMessage(chat, messageId, asOrganisation), ct)
            : mediator.Send(new GetChannelMessage(teamId!.Value, channelId!.Value, postId!.Value, messageId, asOrganisation), ct);

    public static IEnumerable<HostedContentDto> Of(MessageDto message) =>
        message.IsDeleted ? [] : message.Attachments.Where(a => a.Inline).Select(a => new HostedContentDto(a.FileId, a.ContentType));
}

public sealed class GetHostedContentsHandler(ISender mediator) : IRequestHandler<GetHostedContents, IReadOnlyList<HostedContentDto>>
{
    public async Task<IReadOnlyList<HostedContentDto>> Handle(GetHostedContents request, CancellationToken ct) =>
        HostedContentRules.Of(await HostedContentRules.MessageAsync(mediator, request.ConversationId, request.TeamId, request.ChannelId, request.PostId,
            request.MessageId, request.AsOrganisation, ct)).ToList();
}

public sealed class GetHostedContentHandler(ISender mediator, BlueChatDbContext db, IObjectStore store, BcSettings settings)
    : IRequestHandler<GetHostedContent, FileContent>
{
    public async Task<FileContent> Handle(GetHostedContent request, CancellationToken ct)
    {
        var message = await HostedContentRules.MessageAsync(mediator, request.ConversationId, request.TeamId, request.ChannelId, request.PostId,
            request.MessageId, request.AsOrganisation, ct);
        if (!HostedContentRules.Of(message).Any(c => c.Id == request.ContentId))
        {
            throw AppException.NotFound("file_not_found");
        }

        var file = await db.Files.AsNoTracking().FirstOrDefaultAsync(f => f.Id == request.ContentId, ct) ?? throw AppException.NotFound("file_not_found");
        var body = await store.GetAsync(settings.FilesBucket, file.ObjectKey, ct) ?? throw AppException.NotFound("file_not_found");
        return new FileContent(FileDto.From(file), body);
    }
}
