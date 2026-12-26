using System.Globalization;
using System.Text.Json;
using BlueChat.Application.Features.Teams;
using BlueChat.Domain;
using BlueChat.Infrastructure.Audit;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Compliance;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Files;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Storage;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BlueChat.Application.Features.Files;

// Moving and copying several files and folders of a channel's Files tab (T-988, docs/00 D150). Microsoft Support "Move or copy files in
// Microsoft Teams" and "Move or copy files in SharePoint" (read 2026-12-26): several files are chosen, then "Move to" or "Copy to" and a
// destination; "When you use Move to, the history of the document is copied to the new destination"; "When you use Copy to with documents
// that have version history, only the latest version is copied."

public enum TransferKind
{
    File,
    Folder,
}

/// <summary>What to do when the destination already has the name. Nothing is ever overwritten.</summary>
public enum NameClash
{
    /// <summary>Leave the item where it is and answer <see cref="TransferStatus.Conflict"/>, so the person decides.</summary>
    Ask,

    /// <summary>Give the arriving item a number: "Plan (1).docx".</summary>
    KeepBoth,
}

public enum TransferStatus
{
    Done,
    Conflict,
    Failed,

    /// <summary>Not started: this request had used its time. Send it again.</summary>
    Pending,
}

/// <summary>One thing to move or copy. <see cref="FolderId"/>: its own destination folder (a file of a folder being transferred); without
/// one it goes to the request's.</summary>
public sealed record TransferItem(TransferKind Kind, Guid Id, Guid? FolderId = null);

/// <summary>
/// Moves (<see cref="Copy"/> false) or copies items of one channel's Files tab to a folder of this or another channel. A folder that changes
/// channel, or is copied, is made at the destination and answers with the files still to go there (<see cref="TransferResultDto.Next"/>): the
/// caller sends those the same way, so no request grows with the size of a folder.
/// </summary>
public sealed record TransferFiles(Guid TeamId, Guid ChannelId, Guid TargetTeamId, Guid TargetChannelId, Guid? TargetFolderId, bool Copy, NameClash OnClash,
    IReadOnlyList<TransferItem> Items) : IRequest<TransferResultDto>;

public sealed record TransferItemDto(TransferKind Kind, Guid Id, TransferStatus Status, string? Name, string? SavedAs, string? Code, string? Message);

public sealed record TransferNextDto(Guid FileId, Guid FolderId, string Name);

/// <param name="Items">What became of each item asked for, in order.</param>
/// <param name="Next">Files of transferred folders, each with the folder made for it at the destination.</param>
/// <param name="LeftFolders">Folders the move leaves empty once their files have gone: for <see cref="RemoveEmptyFolders"/>.</param>
public sealed record TransferResultDto(IReadOnlyList<TransferItemDto> Items, IReadOnlyList<TransferNextDto> Next, IReadOnlyList<Guid> LeftFolders);

/// <summary>The end of a move of folders to another channel: removes those of <see cref="FolderIds"/> that are empty, inner ones first. A
/// folder that still holds a file that could not be moved stays. Answers how many went.</summary>
public sealed record RemoveEmptyFolders(Guid TeamId, Guid ChannelId, IReadOnlyList<Guid> FolderIds) : IRequest<int>;

public static class FileTransferRules
{
    public const int MaxItems = 100;

    /// <summary>Files in one folder (with those inside it) that go in one transfer.</summary>
    public const int MaxFolderFiles = 5000;

    /// <summary>A request starts no further item after this long; the rest answer <see cref="TransferStatus.Pending"/>.</summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(15);

    /// <summary>"Plan.docx" → "Plan (1).docx", the first number no name in <paramref name="taken"/> (lower case) has.</summary>
    public static string Numbered(string name, IReadOnlySet<string> taken, int max, bool file)
    {
        var extension = file ? Path.GetExtension(name) : "";
        if (extension.Length > 20 || extension.Length == name.Length)
        {
            extension = "";
        }

        var stem = name[..^extension.Length];
        for (var number = 1; ; number++)
        {
            var suffix = $" ({number.ToString(CultureInfo.InvariantCulture)}){extension}";
            var candidate = (stem.Length + suffix.Length > max ? stem[..(max - suffix.Length)].TrimEnd() : stem) + suffix;
            if (!taken.Contains(candidate.ToLowerInvariant()))
            {
                return candidate;
            }
        }
    }
}

public sealed class TransferFilesValidator : AbstractValidator<TransferFiles>
{
    public TransferFilesValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.TargetTeamId).NotEmpty();
        RuleFor(request => request.TargetChannelId).NotEmpty();
        RuleFor(request => request.OnClash).IsInEnum();
        RuleFor(request => request.Items).NotEmpty().Must(items => items is null || items.Count <= FileTransferRules.MaxItems);
        RuleForEach(request => request.Items).Must(item => item is not null && Enum.IsDefined(item.Kind) && item.Id != Guid.Empty);
    }
}

public sealed class RemoveEmptyFoldersValidator : AbstractValidator<RemoveEmptyFolders>
{
    public RemoveEmptyFoldersValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.FolderIds).NotEmpty().Must(ids => ids is null || ids.Count <= ChannelFolderRules.MaxFolders);
    }
}

public sealed class TransferFilesHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TeamAccess teams, FileUploads uploads,
    InformationBarriers barriers, DataLossPrevention dlp, IObjectStore store, BcSettings settings, AuditWriter audit, TimeProvider clock,
    ILogger<TransferFilesHandler> log) : IRequestHandler<TransferFiles, TransferResultDto>
{
    /// <summary>Where things come from and go to, once the caller's rights in both channels are known.</summary>
    private sealed record Route(TransferFiles Request, Channel Source, Channel Target, Func<DateTimeOffset, bool> Kept)
    {
        public bool SameChannel => Source.Id == Target.Id;

        public bool SameTeam => Source.TeamId == Target.TeamId;
    }

    /// <summary>The destination has the name and the person is to be asked.</summary>
    private sealed class NameTaken : Exception;

    public async Task<TransferResultDto> Handle(TransferFiles request, CancellationToken ct)
    {
        var route = await OpenAsync(request, ct);
        var results = new List<TransferItemDto>();
        var next = new List<TransferNextDto>();
        var left = new List<Guid>();
        var started = clock.GetTimestamp();
        foreach (var item in request.Items)
        {
            if (results.Count > 0 && clock.GetElapsedTime(started) > FileTransferRules.Budget)
            {
                results.Add(new TransferItemDto(item.Kind, item.Id, TransferStatus.Pending, null, null, null, null));
                continue;
            }

            string? name = null;
            void Named(string found) => name = found;
            try
            {
                var savedAs = item.Kind == TransferKind.File
                    ? await (request.Copy ? CopyFileAsync(route, item, Named, ct) : MoveFileAsync(route, item, Named, ct))
                    : await (request.Copy || !route.SameChannel ? RemakeFolderAsync(route, item, Named, next, left, ct) : MoveFolderAsync(route, item, Named, ct));
                results.Add(new TransferItemDto(item.Kind, item.Id, TransferStatus.Done, name, savedAs == name ? null : savedAs, null, null));
            }
            catch (NameTaken)
            {
                results.Add(new TransferItemDto(item.Kind, item.Id, TransferStatus.Conflict, name, null, null, null));
            }
            catch (AppException refused)
            {
                results.Add(Failed(item, name, refused.Code));
            }
            catch (Exception error) when (error is HttpRequestException or IOException or DbUpdateException && !ct.IsCancellationRequested)
            {
                // The store or the database failed this one; the others still have their turn.
                log.LogWarning(error, "A file or folder could not be transferred");
                results.Add(Failed(item, name, AppException.Conflict("file_transfer_failed").Code));
            }

            // Nothing half done is carried into the next item.
            db.ChangeTracker.Clear();
        }

        var done = results.Where(result => result.Status == TransferStatus.Done).ToList();
        if (done.Count > 0)
        {
            if (!route.SameChannel)
            {
                await audit.WriteAsync(new AuditEntry(request.Copy ? "files.copied" : "files.moved", AuditResult.Success, currentUser.TenantId, currentUser.UserId,
                    Entity: "channel", EntityId: route.Target.Id.ToString(),
                    NewValueJson: JsonSerializer.Serialize(new
                    {
                        fromChannel = route.Source.Id, files = done.Where(result => result.Kind == TransferKind.File).Select(result => result.Id),
                        folders = done.Where(result => result.Kind == TransferKind.Folder).Select(result => result.Id),
                    })), ct);
            }

            await teams.PublishAsync(route.Target.TeamId, null, ct);
            if (!route.SameTeam)
            {
                await teams.PublishAsync(route.Source.TeamId, null, ct);
            }
        }

        return new TransferResultDto(results, next, left);
    }

    private static TransferItemDto Failed(TransferItem item, string? name, string code) =>
        new(item.Kind, item.Id, TransferStatus.Failed, name, null, code, JsonStringLocalizerFactory.Get("error." + code, CultureInfo.CurrentUICulture));

    /// <summary>The caller's rights: to read the source (to write there too when moving), to write at the destination, and nothing that keeps
    /// the source's files where they are.</summary>
    private async Task<Route> OpenAsync(TransferFiles request, CancellationToken ct)
    {
        var (sourceTeam, source) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: !request.Copy, ct);
        var (_, target) = await access.RequireChannelAsync(request.TargetTeamId, request.TargetChannelId, write: true, ct);
        if (source.Id != target.Id)
        {
            // Someone a barrier keeps from the caller reads the destination (T-253).
            var apart = (await barriers.BlockedForAsync(currentUser.UserId, ct)).ToList();
            if (apart.Count > 0 && await ChannelReaders.UserIds(db, target).AnyAsync(id => apart.Contains(id), ct))
            {
                throw AppException.Forbidden("barrier_blocked");
            }
        }

        if (source.TeamId == target.TeamId)
        {
            return new Route(request, source, target, _ => false);
        }

        // A label that keeps the team's messages from being forwarded (T-980) keeps its files in the team too.
        if (await TeamLabelRules.OfAsync(db, sourceTeam, ct) is { AllowForwarding: false })
        {
            throw AppException.Forbidden("team_label_files_stay");
        }

        return new Route(request, source, target, request.Copy ? _ => false : await KeptAsync(source.TeamId, target.TeamId, ct));
    }

    /// <summary>
    /// Which files of the source's team must not leave it: all of a team under a legal hold (or its delay, T-964) that does not hold the
    /// destination's team, and those still in a retention period that covers only the source's team (T-250). At the destination another
    /// policy could remove them before their time.
    /// </summary>
    private async Task<Func<DateTimeOffset, bool>> KeptAsync(Guid from, Guid to, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        foreach (var hold in await db.LegalHolds.AsNoTracking().ToListAsync(ct))
        {
            var (_, held) = RetentionRules.Held([hold], now);
            if (held.Contains(from) && !held.Contains(to))
            {
                return _ => true;
            }
        }

        var days = (await db.RetentionPolicies.AsNoTracking().Where(policy => policy.Enabled).ToListAsync(ct))
            .Where(policy => policy.Locations.HasFlag(RetentionLocations.ChannelFiles) && policy.Action is RetentionAction.Retain or RetentionAction.RetainThenDelete
                && RetentionRules.Teams(policy) is var named && named.Contains(from) && !named.Contains(to))
            .Select(policy => policy.Days).DefaultIfEmpty(0).Max();
        return created => days > 0 && created.AddDays(days) > now;
    }

    private async Task<string> MoveFileAsync(Route route, TransferItem item, Action<string> named, CancellationToken ct)
    {
        var folder = item.FolderId ?? route.Request.TargetFolderId;
        var seen = await SourceFileAsync(route, item.Id, named, ct);
        if (seen.LibraryAt is null)
        {
            throw AppException.Conflict("file_in_post");
        }

        if (!route.SameChannel)
        {
            await uploads.RequireAllowedTypeAsync(seen.Name, route.Target.Id, ct);
            await RequireNoSensitiveDataAsync(route, seen, ct);
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockFoldersAsync(route.Target.Id, ct);
        var file = (await db.Files.FromSql($"SELECT * FROM files.files WHERE id = {item.Id} AND tenant_id = {currentUser.TenantId} AND deleted_at IS NULL FOR UPDATE")
            .IgnoreQueryFilters().ToListAsync(ct)).SingleOrDefault();
        if (file is null || file.ChannelId != route.Source.Id || file.LibraryAt is null)
        {
            // Deleted or moved by someone else meanwhile.
            throw AppException.NotFound("file_not_found");
        }

        await RequireFolderAsync(route.Target.Id, folder, ct);
        if (route.SameChannel && file.FolderId == folder)
        {
            throw AppException.Conflict("already_there");
        }

        if (!route.SameChannel)
        {
            if (file.ConversationId != route.Source.Id || await db.Attachments.AnyAsync(attachment => attachment.FileId == file.Id, ct))
            {
                throw AppException.Conflict("file_in_post");
            }

            if (route.Kept(file.CreatedAt))
            {
                throw AppException.Conflict("file_kept");
            }
        }

        var name = await FreeFileNameAsync(route, folder, file.Name, ct);
        file.Name = name;
        file.FolderId = folder;
        if (!route.SameChannel)
        {
            file.ChannelId = route.Target.Id;
            file.ConversationId = route.Target.Id;
            // Its earlier versions go with it (T-122).
            await db.Files.Where(version => version.VersionOf == file.Id).ExecuteUpdateAsync(set => set
                .SetProperty(version => version.ChannelId, route.Target.Id).SetProperty(version => version.ConversationId, route.Target.Id), ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return name;
    }

    private async Task<string> CopyFileAsync(Route route, TransferItem item, Action<string> named, CancellationToken ct)
    {
        var folder = item.FolderId ?? route.Request.TargetFolderId;
        var file = await SourceFileAsync(route, item.Id, named, ct);
        if (!route.SameChannel)
        {
            await RequireMayLeaveMeetingAsync(file, ct);
            await RequireNoSensitiveDataAsync(route, file, ct);
        }

        // Asked before any byte is copied, and settled again once the copy is there.
        await RequireFolderAsync(route.Target.Id, folder, ct);
        await FreeFileNameAsync(route, folder, file.Name, ct);
        var copy = await uploads.CopyIntoChannelAsync(file, route.Target.TeamId, route.Target.Id, ct);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await LockFoldersAsync(route.Target.Id, ct);
            await RequireFolderAsync(route.Target.Id, folder, ct);
            copy.Name = await FreeFileNameAsync(route, folder, file.Name, ct);
            copy.AltText = file.AltText;
            copy.LibraryAt = clock.GetUtcNow();
            copy.FolderId = folder;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return copy.Name;
        }
        catch
        {
            await uploads.DiscardAsync(copy, CancellationToken.None);
            throw;
        }
    }

    private async Task<string> MoveFolderAsync(Route route, TransferItem item, Action<string> named, CancellationToken ct)
    {
        var parent = item.FolderId ?? route.Request.TargetFolderId;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockFoldersAsync(route.Target.Id, ct);
        var folders = await db.ChannelFolders.Where(folder => folder.ChannelId == route.Source.Id).ToListAsync(ct);
        var folder = folders.FirstOrDefault(entry => entry.Id == item.Id) ?? throw AppException.NotFound("folder_not_found");
        named(folder.Name);
        RequireOutside(folders, folder, parent);
        if (folder.ParentId == parent)
        {
            throw AppException.Conflict("already_there");
        }

        folder.Name = FreeFolderName(route, folders, parent, folder.Name);
        folder.ParentId = parent;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return folder.Name;
    }

    /// <summary>Makes the folder and those inside it at the destination; its files follow one by one.</summary>
    private async Task<string> RemakeFolderAsync(Route route, TransferItem item, Action<string> named, List<TransferNextDto> next, List<Guid> left, CancellationToken ct)
    {
        var parent = item.FolderId ?? route.Request.TargetFolderId;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockFoldersAsync(route.Target.Id, ct);
        var sources = await db.ChannelFolders.AsNoTracking().Where(folder => folder.ChannelId == route.Source.Id).ToListAsync(ct);
        var root = sources.FirstOrDefault(entry => entry.Id == item.Id) ?? throw AppException.NotFound("folder_not_found");
        named(root.Name);
        var targets = route.SameChannel ? sources : await db.ChannelFolders.AsNoTracking().Where(folder => folder.ChannelId == route.Target.Id).ToListAsync(ct);
        if (route.SameChannel)
        {
            RequireOutside(sources, root, parent);
        }
        else if (parent is { } wanted && targets.All(folder => folder.Id != wanted))
        {
            throw AppException.NotFound("folder_not_found");
        }

        // Outer folders before the ones inside them.
        var tree = new List<ChannelFolder> { root };
        for (var index = 0; index < tree.Count; index++)
        {
            tree.AddRange(sources.Where(folder => folder.ParentId == tree[index].Id));
        }

        if (targets.Count + tree.Count > ChannelFolderRules.MaxFolders)
        {
            throw AppException.BadRequest("folders_full");
        }

        var ids = tree.Select(folder => folder.Id).ToList();
        var files = await db.Files.AsNoTracking()
            .Where(file => file.ChannelId == route.Source.Id && file.LibraryAt != null && file.Status == FileStatus.Ready && file.FolderId != null
                && ids.Contains(file.FolderId.Value))
            .OrderBy(file => file.Name).Take(FileTransferRules.MaxFolderFiles + 1).Select(file => new { file.Id, FolderId = file.FolderId!.Value, file.Name }).ToListAsync(ct);
        if (files.Count > FileTransferRules.MaxFolderFiles)
        {
            throw AppException.BadRequest("folder_too_large");
        }

        var made = new Dictionary<Guid, ChannelFolder>();
        foreach (var folder in tree)
        {
            made[folder.Id] = new ChannelFolder
            {
                TeamId = route.Target.TeamId, ChannelId = route.Target.Id,
                Name = folder.Id == root.Id ? FreeFolderName(route, targets, parent, root.Name) : folder.Name,
                ParentId = folder.Id == root.Id ? parent : made[folder.ParentId!.Value].Id,
            };
        }

        db.ChannelFolders.AddRange(made.Values);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        next.AddRange(files.Select(file => new TransferNextDto(file.Id, made[file.FolderId].Id, file.Name)));
        if (!route.Request.Copy)
        {
            left.AddRange(ids);
        }

        return made[root.Id].Name;
    }

    /// <summary>A file the Files tab of the source shows the caller: put straight in, or sent in a post that is still there.</summary>
    private async Task<FileItem> SourceFileAsync(Route route, Guid fileId, Action<string> named, CancellationToken ct)
    {
        var file = await db.Files.AsNoTracking().FirstOrDefaultAsync(item => item.Id == fileId && item.ChannelId == route.Source.Id && item.VersionOf == null
            && item.Status == FileStatus.Ready && (item.LibraryAt != null || db.Attachments.Any(attachment => attachment.FileId == item.Id
                && db.Messages.Any(message => message.Id == attachment.MessageId && message.DeletedAt == null))), ct)
            ?? throw AppException.NotFound("file_not_found");
        named(file.Name);
        return file;
    }

    /// <summary>A file sent in the thread of a meeting whose organiser turned forwarding or copying off stays there (T-595).</summary>
    private async Task RequireMayLeaveMeetingAsync(FileItem file, CancellationToken ct)
    {
        var options = await db.Meetings.AsNoTracking().Where(meeting => meeting.ConversationId == file.ConversationId).Select(meeting => meeting.Options).FirstOrDefaultAsync(ct);
        if (options is not null && Meetings.MeetingOptionsDto.Read(options) is { AllowForwarding: false } or { PreventCopying: true })
        {
            throw AppException.Forbidden("meeting_forwarding_off");
        }
    }

    /// <summary>A file for other readers is checked as one sent in a post there would be (T-254). The compliance officers see the refusal.</summary>
    private async Task RequireNoSensitiveDataAsync(Route route, FileItem file, CancellationToken ct)
    {
        if (!await db.DlpPolicies.AnyAsync(policy => policy.Enabled, ct)
            || await AttachedFileText.ReadAsync(store, settings.FilesBucket, file.ObjectKey, file.Name, file.ContentType, file.Size, ct) is not { } text)
        {
            return;
        }

        var broken = await dlp.BrokenAsync(text, RetentionLocations.ChannelMessages, ct);
        if (broken.Count > 0)
        {
            await audit.WriteAsync(new AuditEntry("dlp.blocked", AuditResult.Denied, currentUser.TenantId, currentUser.UserId, Entity: "conversation",
                EntityId: route.Target.Id.ToString(), NewValueJson: JsonSerializer.Serialize(new { policies = broken.Select(p => new { p.Id, p.Name }) })), ct);
            throw new AppException(422, "file_dlp_blocked");
        }
    }

    private Task LockFoldersAsync(Guid channelId, CancellationToken ct) => UserLock.AcquireAsync(db, currentUser.TenantId, channelId, "channel-folders", ct);

    private async Task RequireFolderAsync(Guid channelId, Guid? folderId, CancellationToken ct)
    {
        if (folderId is { } id && !await db.ChannelFolders.AnyAsync(folder => folder.Id == id && folder.ChannelId == channelId, ct))
        {
            throw AppException.NotFound("folder_not_found");
        }
    }

    /// <summary>The destination is in the channel, and is neither the folder itself nor inside it.</summary>
    private static void RequireOutside(IReadOnlyList<ChannelFolder> folders, ChannelFolder folder, Guid? parent)
    {
        var steps = 0;
        for (var at = parent; at is { } id && steps <= folders.Count; steps++)
        {
            if (id == folder.Id)
            {
                throw AppException.Conflict("folder_into_itself");
            }

            at = (folders.FirstOrDefault(entry => entry.Id == id) ?? throw AppException.NotFound("folder_not_found")).ParentId;
        }
    }

    /// <summary>The name the file has at the destination: its own, or a numbered one when both are kept. Letter case aside.</summary>
    private async Task<string> FreeFileNameAsync(Route route, Guid? folder, string name, CancellationToken ct)
    {
        var there = db.Files.Where(file => file.ChannelId == route.Target.Id && file.LibraryAt != null && file.VersionOf == null && file.FolderId == folder);
        var lower = name.ToLowerInvariant();
        if (!await there.AnyAsync(file => file.Name.ToLower() == lower, ct))
        {
            return name;
        }

        return route.Request.OnClash == NameClash.KeepBoth
            ? FileTransferRules.Numbered(name, (await there.Select(file => file.Name).ToListAsync(ct)).Select(taken => taken.ToLowerInvariant()).ToHashSet(), 255, file: true)
            : throw new NameTaken();
    }

    private static string FreeFolderName(Route route, IEnumerable<ChannelFolder> folders, Guid? parent, string name)
    {
        var taken = folders.Where(folder => folder.ParentId == parent).Select(folder => folder.Name.ToLowerInvariant()).ToHashSet();
        return !taken.Contains(name.ToLowerInvariant()) ? name
            : route.Request.OnClash == NameClash.KeepBoth ? FileTransferRules.Numbered(name, taken, ChannelFolderRules.MaxName, file: false)
            : throw new NameTaken();
    }
}

public sealed class RemoveEmptyFoldersHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TeamAccess teams, TimeProvider clock)
    : IRequestHandler<RemoveEmptyFolders, int>
{
    public async Task<int> Handle(RemoveEmptyFolders request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, channel.Id, "channel-folders", ct);
        var folders = await db.ChannelFolders.Where(folder => folder.ChannelId == channel.Id).ToListAsync(ct);
        var filled = (await db.Files.Where(file => file.ChannelId == channel.Id && file.FolderId != null).Select(file => file.FolderId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        var asked = folders.Where(folder => request.FolderIds.Contains(folder.Id) && !filled.Contains(folder.Id)).ToList();
        var now = clock.GetUtcNow();
        var removed = 0;
        // Each round takes the folders with nothing left inside, until a round takes none.
        while (asked.Where(folder => folders.All(other => other.ParentId != folder.Id)).ToList() is { Count: > 0 } empty)
        {
            foreach (var folder in empty)
            {
                folder.DeletedAt = now;
                folders.Remove(folder);
                asked.Remove(folder);
                removed++;
            }
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        if (removed > 0)
        {
            await teams.PublishAsync(team.Id, null, ct);
        }

        return removed;
    }
}
