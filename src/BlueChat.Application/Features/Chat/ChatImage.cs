using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>Sets (or with null removes) the image of a group chat (T-004). Microsoft: group chats only, "maximum upload
/// size is 4MB" (support.microsoft.com/en-us/teams/chat/personalize-your-group-chat-image-in-microsoft-teams, read
/// 2026-11-29). The image is a file the caller uploaded into the chat; any member may change it.</summary>
public sealed record SetConversationImage(Guid ConversationId, Guid? FileId) : IRequest<MessageDto>;

public sealed record GetConversationImage(Guid ConversationId) : IRequest<StoredObject>;

public static class ChatImageLimits
{
    public const long MaxBytes = 4L * 1024 * 1024;
}

public sealed class SetConversationImageValidator : AbstractValidator<SetConversationImage>
{
    public SetConversationImageValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

public sealed class SetConversationImageHandler(BlueChatDbContext db, ICurrentUser currentUser, IMessageStore store,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies)
    : IRequestHandler<SetConversationImage, MessageDto>
{
    public async Task<MessageDto> Handle(SetConversationImage request, CancellationToken ct)
    {
        // "updating … custom group chat avatars", as the messaging policy allows (T-632).
        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowCustomGroupChatAvatars)
        {
            throw AppException.Forbidden("chat_image_disabled");
        }

        var conversation = await GroupMembership.RequireActiveGroupMemberAsync(db, currentUser, request.ConversationId, ct);
        if (request.FileId is { } fileId)
        {
            var file = await db.Files.AsNoTracking().FirstOrDefaultAsync(item => item.Id == fileId && item.ConversationId == conversation.Id
                && item.UploadedBy == currentUser.UserId && item.Status == FileStatus.Ready, ct);
            if (file is null || !file.Inline || !file.ContentType.StartsWith("image/", StringComparison.Ordinal) || file.Size > ChatImageLimits.MaxBytes)
            {
                throw AppException.BadRequest("chat_image_invalid");
            }
        }

        var stored = await store.StoreSystemAsync(conversation.Id,
            new SystemEvent(SystemEventTypes.ImageChanged, currentUser.UserId, []),
            async _ =>
            {
                if (request.FileId is { } chosen)
                {
                    // Locked so file cleanup (SKIP LOCKED) cannot delete it while it becomes the chat image.
                    var locked = await db.Files.FromSql($"SELECT * FROM files.files WHERE id = {chosen} AND tenant_id = {currentUser.TenantId} AND deleted_at IS NULL FOR UPDATE")
                        .IgnoreQueryFilters().AsNoTracking().ToListAsync(ct);
                    if (locked.Count != 1)
                    {
                        throw AppException.BadRequest("chat_image_invalid");
                    }
                }

                conversation.AvatarKey = request.FileId?.ToString("N");
            }, ct);
        return SendMessageHandler.ToDto(stored);
    }
}

/// <summary>Any member of the chat, including people who left it, sees its image.</summary>
public sealed class GetConversationImageHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore objects, BcSettings settings,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies)
    : IRequestHandler<GetConversationImage, StoredObject>
{
    public async Task<StoredObject> Handle(GetConversationImage request, CancellationToken ct)
    {
        await MessageAccess.RequireReaderAsync(db, currentUser, request.ConversationId, ct);
        // "… or fetching custom group chat avatars" (T-632): without it the chat shows its generic mark.
        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowCustomGroupChatAvatars)
        {
            throw AppException.NotFound("chat_image_not_found");
        }

        var key = await db.Conversations.Where(item => item.Id == request.ConversationId).Select(item => item.AvatarKey).SingleAsync(ct);
        if (key is null || !Guid.TryParseExact(key, "N", out var fileId))
        {
            throw AppException.NotFound("chat_image_not_found");
        }

        var objectKey = await db.Files.Where(file => file.Id == fileId).Select(file => file.ObjectKey).SingleOrDefaultAsync(ct)
            ?? throw AppException.NotFound("chat_image_not_found");
        return await objects.GetAsync(settings.FilesBucket, objectKey, ct) ?? throw AppException.NotFound("chat_image_not_found");
    }
}
