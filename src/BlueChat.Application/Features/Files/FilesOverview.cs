using BlueChat.Application.Features.Search;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Files;

/// <summary>The Files screen (spec 8.7, T-123): "tệp gần đây, tệp tôi đã chia sẻ, tệp trong các nhóm".</summary>
public enum FilesView
{
    Recent,
    SharedByMe,
    InTeams,

    /// <summary>Files other people sent me in chats (T-362), not in channels.</summary>
    SharedWithMe,

    /// <summary>Files I opened (T-708), the last opened first: "Select from the list of recently opened files".</summary>
    RecentlyOpened,

    /// <summary>Files I marked as favourites (T-735; Microsoft Support "Explore the Files list in Microsoft Teams", read 2026-12-16:
    /// "Favorites" "shows files you've marked as your favorite files."), the last marked first.</summary>
    Favorites,
}

public sealed record GetFilesOverview(FilesView View, int Limit = 100) : IRequest<IReadOnlyList<FileHitDto>>;

public sealed class GetFilesOverviewValidator : AbstractValidator<GetFilesOverview>
{
    public GetFilesOverviewValidator()
    {
        RuleFor(request => request.View).IsInEnum();
        RuleFor(request => request.Limit).InclusiveBetween(1, 200);
    }
}

/// <summary>Files of messages the caller may read (the search's reading rule), newest first: all of them, the caller's own,
/// or those of channels.</summary>
public sealed class GetFilesOverviewHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetFilesOverview, IReadOnlyList<FileHitDto>>
{
    public async Task<IReadOnlyList<FileHitDto>> Handle(GetFilesOverview request, CancellationToken ct)
    {
        var messages = MessageReading.Readable(db, currentUser.UserId);
        var rows = from attachment in db.Attachments.AsNoTracking()
                   join file in db.Files.AsNoTracking() on attachment.FileId equals file.Id
                   join message in messages on attachment.MessageId equals message.Id
                   join conversation in db.Conversations.AsNoTracking() on message.ConversationId equals conversation.Id
                   where file.Status == FileStatus.Ready
                   select new { file, message, conversation };
        rows = request.View switch
        {
            FilesView.SharedByMe => rows.Where(row => row.message.SenderId == currentUser.UserId),
            FilesView.InTeams => rows.Where(row => row.conversation.ChannelId != null),
            FilesView.SharedWithMe => rows.Where(row => row.message.SenderId != currentUser.UserId && row.conversation.ChannelId == null),
            _ => rows,
        };
        var opened = db.FileOpens.AsNoTracking().Where(open => open.UserId == currentUser.UserId);
        var favorites = db.FileFavorites.AsNoTracking().Where(favorite => favorite.UserId == currentUser.UserId);
        var ordered = request.View == FilesView.RecentlyOpened
            ? from row in rows
              join open in opened on row.file.Id equals open.FileId
              orderby open.OpenedAt descending, row.message.CreatedAt descending, row.file.Id
              select row
            : request.View == FilesView.Favorites
            ? from row in rows
              join favorite in favorites on row.file.Id equals favorite.FileId
              orderby favorite.AddedAt descending, row.message.CreatedAt descending, row.file.Id
              select row
            : rows.OrderByDescending(row => row.message.CreatedAt).ThenBy(row => row.file.Id);
        var list = await ordered.Take(request.Limit)
            .Select(row => new
            {
                row.file.Id, row.file.Name, row.file.Size, MessageId = row.message.Id, row.message.ConversationId, row.message.Sequence,
                row.conversation.TeamId, row.conversation.ChannelId, row.message.CreatedAt, row.conversation.Title, row.file.ContentType, row.file.Inline,
                row.message.SenderId, SenderName = db.Users.Where(user => user.Id == row.message.SenderId).Select(user => user.DisplayName).FirstOrDefault(),
                Team = db.Teams.Where(team => team.Id == row.conversation.TeamId).Select(team => team.Name).FirstOrDefault(),
                Channel = db.Channels.Where(channel => channel.Id == row.conversation.ChannelId).Select(channel => channel.Name).FirstOrDefault(),
                Favorite = favorites.Any(favorite => favorite.FileId == row.file.Id),
            }).ToListAsync(ct);
        // A one-on-one chat, or a group without a title, goes by its people, as in the chat list and in search (BUG-208).
        var unnamed = await BlueChat.Application.Features.Chat.ConversationNames.OfAsync(db, currentUser.UserId,
            list.Where(row => row.ChannelId is null && row.Title is null).Select(row => row.ConversationId).Distinct().ToList(), ct);
        return list.Select(row => new FileHitDto(row.Id, row.Name, row.Size, row.MessageId, row.ConversationId, row.Sequence, row.TeamId, row.ChannelId,
            row.CreatedAt, row.ChannelId is not null ? $"{row.Team} · {row.Channel}" : row.Title ?? unnamed.GetValueOrDefault(row.ConversationId), row.ContentType, row.Inline, row.SenderId, row.SenderName,
            row.Favorite)).ToList();
    }
}

/// <summary>The caller marks a file they may read as a favourite, or takes the mark off (T-735).</summary>
public sealed record SetFileFavorite(Guid FileId, bool Favorite) : IRequest;

public sealed class SetFileFavoriteHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<SetFileFavorite>
{
    public async Task Handle(SetFileFavorite request, CancellationToken ct)
    {
        await FileAccess.RequireReadableAsync(db, currentUser, request.FileId, ct);
        var mark = await db.FileFavorites.FirstOrDefaultAsync(item => item.UserId == currentUser.UserId && item.FileId == request.FileId, ct);
        if (!request.Favorite)
        {
            if (mark is not null)
            {
                mark.DeletedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
            }

            return;
        }

        if (mark is not null)
        {
            return;
        }

        // Marked before and taken off: the same row comes back (one row per person and file).
        var earlier = await db.FileFavorites.IgnoreQueryFilters().FirstOrDefaultAsync(item => item.TenantId == currentUser.TenantId
            && item.UserId == currentUser.UserId && item.FileId == request.FileId, ct);
        if (earlier is not null)
        {
            earlier.DeletedAt = null;
            earlier.AddedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
            return;
        }

        db.FileFavorites.Add(new FileFavorite { UserId = currentUser.UserId, FileId = request.FileId, AddedAt = clock.GetUtcNow() });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Marked twice at once: the other request kept it.
        }
    }
}

/// <summary>T-122: the uploader renames a file. The name is cleaned like an upload's, and may not end in a program's
/// extension. The content type stays what the bytes said.</summary>
public sealed record RenameFile(Guid FileId, string Name, string? DlpOverrideReason = null) : IRequest<BlueChat.Application.Features.Files.FileDto>;

/// <summary>The caller opened a file they may read (T-708): viewing, playing, opening or downloading it.</summary>
public sealed record MarkFileOpened(Guid FileId) : IRequest;

public sealed class MarkFileOpenedHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<MarkFileOpened>
{
    public async Task Handle(MarkFileOpened request, CancellationToken ct)
    {
        await FileAccess.RequireReadableAsync(db, currentUser, request.FileId, ct);
        var now = clock.GetUtcNow();
        var open = await db.FileOpens.FirstOrDefaultAsync(item => item.UserId == currentUser.UserId && item.FileId == request.FileId, ct);
        if (open is null)
        {
            db.FileOpens.Add(new FileOpen { UserId = currentUser.UserId, FileId = request.FileId, OpenedAt = now });
        }
        else
        {
            open.OpenedAt = now;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (open is null)
        {
            // Opened twice at once: the other request recorded it.
        }
    }
}

/// <summary>
/// T-707 (Microsoft Support "Send a file, picture, or link in Microsoft Teams", read 2026-12-16: "Enter alt text up to 240 characters, then
/// select Save."; "To update the description after sending, go to the message and choose Edit."): the uploader sets an image's alt text,
/// before or after sending; empty removes it.
/// </summary>
public sealed record SetFileAltText(Guid FileId, string? AltText) : IRequest<BlueChat.Application.Features.Files.FileDto>;

public sealed class SetFileAltTextValidator : AbstractValidator<SetFileAltText>
{
    public const int MaxLength = 240;

    public SetFileAltTextValidator()
    {
        RuleFor(request => request.FileId).NotEmpty();
        RuleFor(request => request.AltText).MaximumLength(MaxLength);
    }
}

public sealed class SetFileAltTextHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Chat.IMessageStore messages)
    : IRequestHandler<SetFileAltText, FileDto>
{
    public async Task<FileDto> Handle(SetFileAltText request, CancellationToken ct)
    {
        var file = await db.Files.FirstOrDefaultAsync(item => item.Id == request.FileId && item.UploadedBy == currentUser.UserId && item.VersionOf == null, ct)
            ?? throw BlueChat.Infrastructure.Common.AppException.NotFound("file_not_found");
        await FileVersioning.RequireChannelOpenAsync(db, file, ct);
        if (!file.ContentType.StartsWith("image/", StringComparison.Ordinal))
        {
            throw BlueChat.Infrastructure.Common.AppException.BadRequest("alt_text_images_only");
        }

        file.AltText = string.IsNullOrWhiteSpace(request.AltText) ? null : request.AltText.Trim();
        await db.SaveChangesAsync(ct);
        // Open chats show the new description on the messages that carry the image.
        await messages.RefreshAsync(await db.Attachments.Where(a => a.FileId == file.Id).Select(a => a.MessageId).ToListAsync(ct), ct);
        return FileDto.From(file);
    }
}

/// <summary>T-122: the uploader deletes a file; it leaves every message it was sent with, and its bytes are removed, or kept while a
/// legal hold covers it (BUG-341).</summary>
public sealed record DeleteFile(Guid FileId) : IRequest;

public sealed class RenameFileValidator : AbstractValidator<RenameFile>
{
    public RenameFileValidator()
    {
        RuleFor(request => request.FileId).NotEmpty();
        RuleFor(request => request.Name).NotEmpty().MaximumLength(255).WithErrorCode("file_name_invalid");
    }
}

public sealed class DeleteFileValidator : AbstractValidator<DeleteFile>
{
    public DeleteFileValidator() => RuleFor(request => request.FileId).NotEmpty();
}

public sealed class RenameFileHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Chat.IMessageStore messages,
    BlueChat.Infrastructure.Compliance.DlpGate dlp)
    : IRequestHandler<RenameFile, FileDto>
{
    public async Task<FileDto> Handle(RenameFile request, CancellationToken ct)
    {
        var file = await db.Files.FirstOrDefaultAsync(item => item.Id == request.FileId && item.UploadedBy == currentUser.UserId
            && item.Status == FileStatus.Ready && item.VersionOf == null, ct) ?? throw BlueChat.Infrastructure.Common.AppException.NotFound("file_not_found");
        await FileVersioning.RequireChannelOpenAsync(db, file, ct);
        var name = BlueChat.Infrastructure.Files.FileUploads.CleanName(request.Name);
        if (BlueChat.Infrastructure.Files.FileInspector.IsBlockedName(name))
        {
            throw BlueChat.Infrastructure.Common.AppException.BadRequest("file_name_invalid");
        }

        await dlp.RequireSharedFileAsync(file, file, name, request.DlpOverrideReason, ct);
        file.Name = name;
        await db.SaveChangesAsync(ct);
        // Chats open on a message carrying the file show the new name at once.
        await messages.RefreshAsync(await db.Attachments.Where(a => a.FileId == file.Id).Select(a => a.MessageId).ToListAsync(ct), ct);
        return FileDto.From(file);
    }
}

public sealed class DeleteFileHandler(BlueChatDbContext db, ICurrentUser currentUser, BlueChat.Infrastructure.Storage.IObjectStore store,
    BlueChat.Infrastructure.Configuration.BcSettings settings, TimeProvider clock, BlueChat.Infrastructure.Chat.IMessageStore messages) : IRequestHandler<DeleteFile>
{
    public async Task Handle(DeleteFile request, CancellationToken ct)
    {
        var file = await db.Files.FirstOrDefaultAsync(item => item.Id == request.FileId && item.UploadedBy == currentUser.UserId && item.VersionOf == null, ct)
            ?? throw BlueChat.Infrastructure.Common.AppException.NotFound("file_not_found");
        await FileVersioning.RequireChannelOpenAsync(db, file, ct);
        var now = clock.GetUtcNow();
        var held = file.Status == FileStatus.Ready
            && (await BlueChat.Infrastructure.Compliance.RetentionRules.HeldAmongAsync(db, file.TenantId, [file.Id], now, ct)).Count > 0;
        file.DeletedAt = now;
        if (held)
        {
            // Its earlier versions follow with the cleanup, and all of them go once the hold is over.
            file.Status = FileStatus.Kept;
        }

        await db.SaveChangesAsync(ct);
        if (!held)
        {
            await store.DeleteAsync(settings.FilesBucket, file.ObjectKey, ct);
            if (file.HasPreview)
            {
                await store.DeleteAsync(settings.FilesBucket, file.PreviewKey, ct);
            }
        }

        // The file disappears from the messages that carried it in open chats too.
        await messages.RefreshAsync(await db.Attachments.Where(a => a.FileId == file.Id).Select(a => a.MessageId).ToListAsync(ct), ct);
    }
}
