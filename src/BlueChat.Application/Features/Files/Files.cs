using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Files;

public sealed record FileDto(Guid Id, Guid ConversationId, string Name, long Size, string ContentType, FileStatus Status, bool Inline, long ReceivedBytes,
    int Version = 1, string? AltText = null)
{
    public static FileDto From(FileItem file) =>
        new(file.Id, file.ConversationId, file.Name, file.Size, file.ContentType, file.Status, file.Inline, file.ReceivedBytes, file.Version, file.AltText);
}

public sealed record GetFile(Guid FileId) : IRequest<FileDto>;

/// <summary>A file's bytes for someone allowed to read it: the uploader, or a member who can read the message the file was
/// sent with (spec §8.7: rights follow conversation membership).</summary>
public sealed record GetFileContent(Guid FileId) : IRequest<FileContent>;

public sealed record FileContent(FileDto File, StoredObject Body);

public sealed class GetFileHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetFile, FileDto>
{
    public async Task<FileDto> Handle(GetFile request, CancellationToken ct) =>
        FileDto.From(await FileAccess.RequireReadableAsync(db, currentUser, request.FileId, ct));
}

public sealed class GetFileContentHandler(BlueChatDbContext db, ICurrentUser currentUser, IObjectStore store, BcSettings settings)
    : IRequestHandler<GetFileContent, FileContent>
{
    public async Task<FileContent> Handle(GetFileContent request, CancellationToken ct)
    {
        var file = await FileAccess.RequireReadableAsync(db, currentUser, request.FileId, ct);
        if (file.Status != FileStatus.Ready)
        {
            throw AppException.Conflict("file_not_ready");
        }

        var body = await store.GetAsync(settings.FilesBucket, file.ObjectKey, ct) ?? throw AppException.NotFound("file_not_found");
        return new FileContent(FileDto.From(file), body);
    }
}

internal static class FileAccess
{
    public static async Task<FileItem> RequireReadableAsync(BlueChatDbContext db, ICurrentUser currentUser, Guid fileId, CancellationToken ct)
    {
        var file = await db.Files.AsNoTracking().FirstOrDefaultAsync(item => item.Id == fileId, ct)
            ?? throw AppException.NotFound("file_not_found");
        if (file.VersionOf is { } current)
        {
            // An earlier version (T-122) is read by whoever reads the file it belongs to.
            await RequireReadableAsync(db, currentUser, current, ct);
            return file;
        }

        if (file.UploadedBy == currentUser.UserId)
        {
            return file;
        }

        if (file.ChannelId is { } channelId)
        {
            // Channel files (T-083): readable by whoever reads the channel, once sent in a post that is not deleted, put straight into
            // the channel's Files tab, or as the banner image of an announcement that is not deleted (T-079).
            var channelReadable = await ChannelReaders.Readable(db, currentUser.UserId).AnyAsync(channel => channel.Id == channelId, ct)
                && (file.LibraryAt is not null || await (from attachment in db.Attachments
                           join message in db.Messages on attachment.MessageId equals message.Id
                           where attachment.FileId == fileId && message.DeletedAt == null
                           select attachment.Id).AnyAsync(ct)
                    || await (from post in db.Conversations
                              join message in db.Messages on post.Id equals message.ConversationId
                              where post.AnnouncementImageId == fileId && post.ChannelId == channelId && message.Sequence == 1 && message.DeletedAt == null
                              select post.Id).AnyAsync(ct));
            return channelReadable ? file : throw AppException.NotFound("file_not_found");
        }

        var readable = await (
            from attachment in db.Attachments
            join message in db.Messages on attachment.MessageId equals message.Id
            join member in db.ConversationMembers on message.ConversationId equals member.ConversationId
            where attachment.FileId == fileId && member.UserId == currentUser.UserId && message.DeletedAt == null
                && message.Sequence >= member.HistoryFromSequence
                && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence)
            select attachment.Id).AnyAsync(ct);
        return readable ? file : throw AppException.NotFound("file_not_found");
    }
}

/// <summary>
/// Attaches a file already in BlueChat to a message in this chat (T-335; Microsoft Support "What's new in Microsoft Teams", August-September
/// 2026, read 2026-12-13: "Select Attach files in a Teams compose box to quickly browse and share cloud-based files"): a copy of a file the
/// caller may read, which they then send like an upload of their own.
/// </summary>
public sealed record CopyFileToChat(Guid ConversationId, Guid FileId, Guid? TeamId = null) : IRequest<FileDto>;

public sealed class CopyFileToChatHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Files.FileUploads uploads)
    : IRequestHandler<CopyFileToChat, FileDto>
{
    public async Task<FileDto> Handle(CopyFileToChat request, CancellationToken ct)
    {
        // Someone outside the chat learns nothing about files, not even that one is missing: the chat is checked first.
        if (request.TeamId is null && !await db.ConversationMembers.AnyAsync(member => member.ConversationId == request.ConversationId
                && member.UserId == currentUser.UserId && member.LeftAt == null, ct))
        {
            throw AppException.NotFound("conversation_not_found");
        }

        var source = await FileAccess.RequireReadableAsync(db, currentUser, request.FileId, ct);
        if (source.Status != FileStatus.Ready || source.VersionOf is not null)
        {
            throw AppException.NotFound("file_not_found");
        }

        // A channel post's attachment (T-338) when the team is given; the conversation id is then the channel's.
        return FileDto.From(request.TeamId is { } teamId
            ? await uploads.CopyIntoChannelAsync(source, teamId, request.ConversationId, ct)
            : await uploads.CopyIntoAsync(source, request.ConversationId, ct));
    }
}
