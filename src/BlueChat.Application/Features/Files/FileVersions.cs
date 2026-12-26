using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Compliance;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Files;

/// <summary>One version of a file (T-122). <see cref="Current"/>: the content the file has now; the others are earlier versions,
/// whose bytes are read at <c>/files/{Id}/content</c>.</summary>
public sealed record FileVersionDto(Guid Id, int Version, long Size, string ContentType, Guid By, DateTimeOffset At, bool Current);

/// <summary>T-122 (spec 8.7 "phiên bản"): a newly uploaded file becomes the new content of an existing one. The existing content is
/// kept as an earlier version; the file keeps its id and name, so every message and the Files tab show the new content.</summary>
public sealed record AddFileVersion(Guid FileId, Guid UploadId, string? DlpOverrideReason = null) : IRequest<FileDto>;

public sealed record GetFileVersions(Guid FileId) : IRequest<IReadOnlyList<FileVersionDto>>;

/// <summary>T-122: an earlier version becomes the content again, as a new version; the content it replaces is kept.</summary>
public sealed record RestoreFileVersion(Guid FileId, Guid VersionId, string? DlpOverrideReason = null) : IRequest<FileDto>;

public sealed class AddFileVersionValidator : AbstractValidator<AddFileVersion>
{
    public AddFileVersionValidator()
    {
        RuleFor(request => request.FileId).NotEmpty();
        RuleFor(request => request.UploadId).NotEmpty().NotEqual(request => request.FileId);
    }
}

public sealed class RestoreFileVersionValidator : AbstractValidator<RestoreFileVersion>
{
    public RestoreFileVersionValidator()
    {
        RuleFor(request => request.FileId).NotEmpty();
        RuleFor(request => request.VersionId).NotEmpty();
    }
}

internal static class FileVersioning
{
    /// <summary>Most versions a file keeps; beyond it a new version is refused rather than an old one dropped without a word.</summary>
    public const int MaxVersions = 100;

    /// <summary>Who may change a file's content: the person who uploaded it, or, for a file in a channel's Files tab, anyone who
    /// reads the channel (a Files tab is shared by the channel, as T-083 lets all of them upload there).</summary>
    public static async Task<FileItem> RequireEditableAsync(BlueChatDbContext db, ICurrentUser currentUser, Guid fileId, CancellationToken ct)
    {
        var file = await db.Files.FirstOrDefaultAsync(item => item.Id == fileId && item.VersionOf == null && item.Status == FileStatus.Ready, ct)
            ?? throw AppException.NotFound("file_not_found");
        if (file.UploadedBy == currentUser.UserId)
        {
            return file;
        }

        if (file.LibraryAt is not null && file.ChannelId is { } channelId
            && await ChannelReaders.Readable(db, currentUser.UserId).AnyAsync(channel => channel.Id == channelId, ct))
        {
            return file;
        }

        throw AppException.NotFound("file_not_found");
    }

    /// <summary>BUG-307: the files of an archived channel or team are read only, like everything else in it (T-738); the checks on
    /// uploading and moving did not reach changing a file that is already there.</summary>
    public static async Task RequireChannelOpenAsync(BlueChatDbContext db, FileItem file, CancellationToken ct)
    {
        if (file.ChannelId is not { } channelId)
        {
            return;
        }

        var place = await (from channel in db.Channels.IgnoreQueryFilters()
                           join team in db.Teams.IgnoreQueryFilters() on channel.TeamId equals team.Id
                           where channel.TenantId == file.TenantId && team.TenantId == file.TenantId && channel.Id == channelId
                           select new { Team = team.ArchivedAt, Channel = channel.ArchivedAt }).FirstOrDefaultAsync(ct);
        if (place?.Team is not null)
        {
            throw AppException.BadRequest("team_archived");
        }

        if (place?.Channel is not null)
        {
            throw AppException.BadRequest("channel_archived");
        }
    }

    /// <summary>Exchanges the content of two rows: the bytes, their type and who put them in when.</summary>
    public static void SwapContent(FileItem a, FileItem b)
    {
        (a.ObjectKey, b.ObjectKey) = (b.ObjectKey, a.ObjectKey);
        (a.Size, b.Size) = (b.Size, a.Size);
        (a.ContentType, b.ContentType) = (b.ContentType, a.ContentType);
        (a.Inline, b.Inline) = (b.Inline, a.Inline);
        (a.Sha256, b.Sha256) = (b.Sha256, a.Sha256);
        (a.HasPreview, b.HasPreview) = (b.HasPreview, a.HasPreview);
        var (aBy, aAt) = (a.VersionBy ?? a.UploadedBy, a.VersionAt ?? a.CreatedAt);
        var (bBy, bAt) = (b.VersionBy ?? b.UploadedBy, b.VersionAt ?? b.CreatedAt);
        (a.VersionBy, a.VersionAt, b.VersionBy, b.VersionAt) = (bBy, bAt, aBy, aAt);
    }

    public static async Task RefreshMessagesAsync(BlueChatDbContext db, Infrastructure.Chat.IMessageStore messages, Guid fileId, CancellationToken ct) =>
        await messages.RefreshAsync(await db.Attachments.Where(a => a.FileId == fileId).Select(a => a.MessageId).ToListAsync(ct), ct);
}

public sealed class AddFileVersionHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock, Infrastructure.Chat.IMessageStore messages, DlpGate dlp)
    : IRequestHandler<AddFileVersion, FileDto>
{
    public async Task<FileDto> Handle(AddFileVersion request, CancellationToken ct)
    {
        var file = await FileVersioning.RequireEditableAsync(db, currentUser, request.FileId, ct);
        await FileVersioning.RequireChannelOpenAsync(db, file, ct);

        // The new content: the caller's own finished upload, not sent, not in a Files tab, not a version, uploaded where the file
        // is: the same chat, or the same channel (an unsent channel upload carries the channel's id).
        var place = file.ChannelId ?? file.ConversationId;
        var upload = await db.Files.FirstOrDefaultAsync(item => item.Id == request.UploadId && item.UploadedBy == currentUser.UserId
            && item.Status == FileStatus.Ready && item.VersionOf == null && item.LibraryAt == null
            && item.ConversationId == place && item.ChannelId == file.ChannelId, ct)
            ?? throw AppException.BadRequest("file_version_invalid");
        if (await db.Attachments.AnyAsync(a => a.FileId == upload.Id, ct))
        {
            throw AppException.BadRequest("file_version_invalid");
        }

        if (await db.Files.CountAsync(item => item.VersionOf == file.Id, ct) >= FileVersioning.MaxVersions - 1)
        {
            throw AppException.Conflict("file_versions_full");
        }

        await dlp.RequireSharedFileAsync(file, upload, file.Name, request.DlpOverrideReason, ct);
        upload.VersionAt = clock.GetUtcNow();
        upload.VersionBy = currentUser.UserId;
        FileVersioning.SwapContent(file, upload);
        // The upload's row now keeps the content the file had, under that content's number.
        upload.VersionOf = file.Id;
        upload.Version = file.Version;
        upload.Name = file.Name;
        file.Version++;
        await db.SaveChangesAsync(ct);
        await FileVersioning.RefreshMessagesAsync(db, messages, file.Id, ct);
        return FileDto.From(file);
    }
}

public sealed class GetFileVersionsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetFileVersions, IReadOnlyList<FileVersionDto>>
{
    public async Task<IReadOnlyList<FileVersionDto>> Handle(GetFileVersions request, CancellationToken ct)
    {
        var file = await FileAccess.RequireReadableAsync(db, currentUser, request.FileId, ct);
        if (file.VersionOf is not null)
        {
            throw AppException.NotFound("file_not_found");
        }

        var earlier = await db.Files.AsNoTracking().Where(item => item.VersionOf == file.Id).OrderByDescending(item => item.Version).ToListAsync(ct);
        return earlier.Prepend(file)
            .Select(item => new FileVersionDto(item.Id, item.Version, item.Size, item.ContentType, item.VersionBy ?? item.UploadedBy,
                item.VersionAt ?? item.CreatedAt, item.Id == file.Id))
            .ToList();
    }
}

public sealed class RestoreFileVersionHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock, Infrastructure.Chat.IMessageStore messages, DlpGate dlp)
    : IRequestHandler<RestoreFileVersion, FileDto>
{
    public async Task<FileDto> Handle(RestoreFileVersion request, CancellationToken ct)
    {
        var file = await FileVersioning.RequireEditableAsync(db, currentUser, request.FileId, ct);
        await FileVersioning.RequireChannelOpenAsync(db, file, ct);
        var version = await db.Files.FirstOrDefaultAsync(item => item.Id == request.VersionId && item.VersionOf == file.Id, ct)
            ?? throw AppException.NotFound("file_version_not_found");
        await dlp.RequireSharedFileAsync(file, version, file.Name, request.DlpOverrideReason, ct);

        // The restored content becomes the newest version; the content it replaces takes the restored row's place in the list.
        FileVersioning.SwapContent(file, version);
        version.Version = file.Version;
        file.Version++;
        file.VersionBy = currentUser.UserId;
        file.VersionAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await FileVersioning.RefreshMessagesAsync(db, messages, file.Id, ct);
        return FileDto.From(file);
    }
}
