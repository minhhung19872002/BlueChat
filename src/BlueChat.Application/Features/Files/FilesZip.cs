using System.IO.Compression;
using System.Text;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Files;

/// <summary>
/// Several files and folders of a channel's Files tab as one ZIP (T-1004; Microsoft Support "Download files and folders from OneDrive or
/// SharePoint", read 2026-12-27: "your browser will start downloading a .zip file containing all the files and folders you selected").
/// Without a channel: files sent in chats, each one the person can read; the page names the ZIP after the chat.
/// Answers what goes in it, everything checked, so that a refusal comes before the first byte.
/// </summary>
public sealed record GetFilesZip(Guid? TeamId, Guid? ChannelId, IReadOnlyList<Guid> FileIds, IReadOnlyList<Guid> FolderIds) : IRequest<FilesZip>;

public sealed record FilesZipEntry(string Path, string ObjectKey, DateTimeOffset At);

/// <param name="EmptyFolders">Folders with nothing in them, each ending in "/": they are in the ZIP too.</param>
/// <param name="Name">None for files of chats.</param>
public sealed record FilesZip(string? Name, IReadOnlyList<FilesZipEntry> Files, IReadOnlyList<string> EmptyFolders);

public static class FilesZipRules
{
    /// <summary>As much as one download of a folder holds; the page keeps the whole ZIP until it is saved.</summary>
    public const long MaxBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>A name as one part of a path inside the ZIP: never a way out of the folder it is unpacked in.</summary>
    public static string Part(string name)
    {
        var part = new string([.. name.Select(c => c is '/' or '\\' or ':' || char.IsControl(c) ? '_' : c)]).Trim().TrimEnd('.');
        return part.Length == 0 ? "_" : part;
    }
}

public sealed class GetFilesZipValidator : AbstractValidator<GetFilesZip>
{
    public GetFilesZipValidator()
    {
        RuleFor(request => request).Must(request => request.TeamId is null == request.ChannelId is null && (request.ChannelId is not null || request.FolderIds.Count == 0))
            .WithErrorCode("files_zip_empty");
        RuleFor(request => request).Must(request => request.FileIds.Count + request.FolderIds.Count is > 0 and <= FileTransferRules.MaxItems)
            .WithErrorCode("files_zip_empty");
    }
}

public sealed class GetFilesZipHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access) : IRequestHandler<GetFilesZip, FilesZip>
{
    public async Task<FilesZip> Handle(GetFilesZip request, CancellationToken ct)
    {
        var channel = request is { TeamId: { } teamId, ChannelId: { } channelId } ? (await access.RequireChannelAsync(teamId, channelId, write: false, ct)).Channel : null;
        var entries = new List<FilesZipEntry>();
        var empty = new List<string>();
        var total = 0L;
        var top = new HashSet<string>();

        // Each name once in its folder: files sent in posts may share theirs.
        static string Free(string name, HashSet<string> taken, bool file)
        {
            var part = FilesZipRules.Part(name);
            if (!taken.Add(part.ToLowerInvariant()))
            {
                part = FileTransferRules.Numbered(part, taken, 255, file);
                taken.Add(part.ToLowerInvariant());
            }

            return part;
        }

        void Add(string folder, HashSet<string> taken, FileItem file)
        {
            total += file.Size;
            if (total > FilesZipRules.MaxBytes || entries.Count >= FileTransferRules.MaxFolderFiles)
            {
                throw AppException.Conflict("files_zip_too_large");
            }

            entries.Add(new FilesZipEntry(folder + Free(file.Name, taken, true), file.ObjectKey, file.CreatedAt));
        }

        var folders = channel is null ? [] : await db.ChannelFolders.AsNoTracking().Where(folder => folder.ChannelId == channel.Id).ToListAsync(ct);
        foreach (var id in request.FolderIds.Distinct())
        {
            var folder = folders.FirstOrDefault(item => item.Id == id) ?? throw AppException.NotFound("folder_not_found");
            await AddFolderAsync(folder, "", top);
        }

        foreach (var id in request.FileIds.Distinct())
        {
            var file = await FileAccess.RequireReadableAsync(db, currentUser, id, ct);
            if ((channel is not null && file.ChannelId != channel.Id) || file.VersionOf is not null)
            {
                throw AppException.NotFound("file_not_found");
            }

            if (file.Status != FileStatus.Ready)
            {
                throw AppException.Conflict("file_not_ready");
            }

            Add("", top, file);
        }

        return new FilesZip(channel is null ? null : FilesZipRules.Part(request.FolderIds.Count == 1 && request.FileIds.Count == 0
            ? folders.Single(item => item.Id == request.FolderIds[0]).Name : channel.Name) + ".zip", entries, empty);

        async Task AddFolderAsync(ChannelFolder folder, string parent, HashSet<string> siblings)
        {
            var path = parent + Free(folder.Name, siblings, false) + "/";
            var taken = new HashSet<string>();
            var inside = folders.Where(item => item.ParentId == folder.Id).OrderBy(item => item.Name).ToList();
            foreach (var child in inside)
            {
                await AddFolderAsync(child, path, taken);
            }

            var files = await db.Files.AsNoTracking().Where(file => file.ChannelId == folder.ChannelId && file.FolderId == folder.Id && file.LibraryAt != null
                && file.VersionOf == null && file.Status == FileStatus.Ready).OrderBy(file => file.Name).Take(FileTransferRules.MaxFolderFiles + 1).ToListAsync(ct);
            foreach (var file in files)
            {
                Add(path, taken, file);
            }

            if (inside.Count == 0 && files.Count == 0)
            {
                empty.Add(path);
            }
        }
    }
}

/// <summary>Writes the ZIP as it is read from the store: nothing of it is kept in memory or on disk.</summary>
public sealed class FilesZipWriter(IObjectStore store, BcSettings settings)
{
    public async Task WriteAsync(FilesZip zip, Stream output, CancellationToken ct)
    {
        await using var held = new AsyncOnlyStream(output);
        await using (var archive = await ZipArchive.CreateAsync(held, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8, ct))
        {
            await FillAsync(zip, archive, ct);
        }

        await held.FlushAsync(ct);
    }

    private async Task FillAsync(FilesZip zip, ZipArchive archive, CancellationToken ct)
    {
        foreach (var folder in zip.EmptyFolders)
        {
            archive.CreateEntry(folder);
        }

        foreach (var file in zip.Files)
        {
            // Deleted while the others were read: the download breaks off rather than ending as if whole.
            await using var stored = await store.GetAsync(settings.FilesBucket, file.ObjectKey, ct) ?? throw new IOException("A file of the ZIP is gone.");
            var entry = archive.CreateEntry(file.Path, CompressionLevel.Fastest);
            entry.LastWriteTime = file.At;
            await using var target = await entry.OpenAsync(ct);
            await stored.Content.CopyToAsync(target, ct);
        }
    }

    /// <summary><see cref="ZipArchive"/> writes its small headers synchronously even when used asynchronously, which the web server refuses:
    /// those wait here for the next asynchronous write.</summary>
    private sealed class AsyncOnlyStream(Stream output) : Stream
    {
        private readonly MemoryStream _waiting = new();

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count) => _waiting.Write(buffer, offset, count);

        public override void Write(ReadOnlySpan<byte> buffer) => _waiting.Write(buffer);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await SendWaitingAsync(cancellationToken);
            await output.WriteAsync(buffer, cancellationToken);
        }

        public override void Flush()
        {
            // Sent with the next asynchronous write.
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            await SendWaitingAsync(cancellationToken);
            await output.FlushAsync(cancellationToken);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        private async Task SendWaitingAsync(CancellationToken ct)
        {
            if (_waiting.Length > 0)
            {
                await output.WriteAsync(_waiting.GetBuffer().AsMemory(0, (int)_waiting.Length), ct);
                _waiting.SetLength(0);
            }
        }
    }
}
