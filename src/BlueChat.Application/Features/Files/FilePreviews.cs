using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Files;

/// <summary>
/// Keeps a small picture of an image or a video (T-924), drawn by the app that uploads it, so chats, the Files grid and search load a few
/// kilobytes instead of the whole file. Only the uploader gives it, once; the bytes must be a WebP or JPEG image.
/// </summary>
public sealed record SetFilePreview(Guid FileId, byte[] Content) : IRequest;

/// <summary>The small picture, for whoever may read the file. An image without one is given itself while it is small enough.</summary>
public sealed record GetFilePreview(Guid FileId) : IRequest<FilePreviewContent>;

public sealed record FilePreviewContent(FileDto File, string ContentType, bool Small, StoredObject Body);

public static class FilePreviewRules
{
    public const int MaxBytes = 256 * 1024;

    /// <summary>The largest image handed out in place of a missing picture.</summary>
    public const long MaxOriginalBytes = 5 * 1024 * 1024;

    public static string? Type(ReadOnlySpan<byte> bytes) => CustomEmojiRules.SniffImage(bytes) is "image/webp" or "image/jpeg" ? CustomEmojiRules.SniffImage(bytes) : null;

    public static bool Pictured(FileItem file) => file.Inline
        && (file.ContentType.StartsWith("image/", StringComparison.Ordinal) || file.ContentType.StartsWith("video/", StringComparison.Ordinal));
}

public sealed class SetFilePreviewHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore store, BcSettings settings) : IRequestHandler<SetFilePreview>
{
    public async Task Handle(SetFilePreview request, CancellationToken ct)
    {
        var file = await db.Files.FirstOrDefaultAsync(item => item.Id == request.FileId && item.UploadedBy == currentUser.UserId && item.VersionOf == null, ct)
            ?? throw AppException.NotFound("file_not_found");
        if (file.Status != FileStatus.Ready)
        {
            throw AppException.Conflict("file_not_ready");
        }

        if (request.Content.Length > FilePreviewRules.MaxBytes || !FilePreviewRules.Pictured(file) || FilePreviewRules.Type(request.Content) is not { } type)
        {
            throw AppException.BadRequest("file_preview_invalid");
        }

        // What people see in the chat is not exchanged afterwards.
        if (file.HasPreview)
        {
            throw AppException.Conflict("file_preview_exists");
        }

        await store.PutAsync(settings.FilesBucket, file.PreviewKey, request.Content, type, ct);
        file.HasPreview = true;
        await db.SaveChangesAsync(ct);
    }
}

public sealed class GetFilePreviewHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore store, BcSettings settings)
    : IRequestHandler<GetFilePreview, FilePreviewContent>
{
    public async Task<FilePreviewContent> Handle(GetFilePreview request, CancellationToken ct)
    {
        var file = await FileAccess.RequireReadableAsync(db, currentUser, request.FileId, ct);
        if (file.Status != FileStatus.Ready || !FilePreviewRules.Pictured(file))
        {
            throw AppException.NotFound("file_preview_not_found");
        }

        if (file.HasPreview && await store.GetAsync(settings.FilesBucket, file.PreviewKey, ct) is { } small)
        {
            return new FilePreviewContent(FileDto.From(file), small.ContentType, true, small);
        }

        if (!file.ContentType.StartsWith("image/", StringComparison.Ordinal) || file.Size > FilePreviewRules.MaxOriginalBytes)
        {
            throw AppException.NotFound("file_preview_not_found");
        }

        var body = await store.GetAsync(settings.FilesBucket, file.ObjectKey, ct) ?? throw AppException.NotFound("file_not_found");
        return new FilePreviewContent(FileDto.From(file), file.ContentType, false, body);
    }
}
