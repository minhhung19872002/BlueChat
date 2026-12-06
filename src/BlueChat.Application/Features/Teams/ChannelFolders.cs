using BlueChat.Infrastructure.Identity;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

// Folders in a channel's Files tab (T-083). Microsoft Support "Collaborate on files in Microsoft Teams" (read 2026-12-06): in the
// Files tab, "New" makes a folder and "upload files or folders directly". Whoever may post in the channel organises its files.

public sealed record ChannelFolderDto(Guid Id, string Name, Guid? ParentId, Guid? CreatedBy, DateTimeOffset CreatedAt);

/// <summary>All the channel's folders, flat (each names its parent).</summary>
public sealed record GetChannelFolders(Guid TeamId, Guid ChannelId) : IRequest<IReadOnlyList<ChannelFolderDto>>;

public sealed record CreateChannelFolder(Guid TeamId, Guid ChannelId, string Name, Guid? ParentId) : IRequest<ChannelFolderDto>;

/// <summary>Renames a folder; the name must still be free where it is.</summary>
public sealed record RenameChannelFolder(Guid TeamId, Guid ChannelId, Guid FolderId, string Name) : IRequest<ChannelFolderDto>;

/// <summary>Moves a file put straight into the Files tab to another folder (null: the top). Files sent in posts stay with the post.</summary>
public sealed record MoveChannelFile(Guid TeamId, Guid ChannelId, Guid FileId, Guid? FolderId) : IRequest;

/// <summary>Removes an empty folder (no files, no folders in it).</summary>
public sealed record DeleteChannelFolder(Guid TeamId, Guid ChannelId, Guid FolderId) : IRequest;

public sealed class GetChannelFoldersValidator : AbstractValidator<GetChannelFolders>
{
    public GetChannelFoldersValidator() => ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
}

public sealed class CreateChannelFolderValidator : AbstractValidator<CreateChannelFolder>
{
    public CreateChannelFolderValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.Name).Must(ChannelFolderRules.ValidName).WithErrorCode("folder_name_invalid");
    }
}

public sealed class RenameChannelFolderValidator : AbstractValidator<RenameChannelFolder>
{
    public RenameChannelFolderValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.FolderId).NotEmpty();
        RuleFor(request => request.Name).Must(ChannelFolderRules.ValidName).WithErrorCode("folder_name_invalid");
    }
}

public sealed class MoveChannelFileValidator : AbstractValidator<MoveChannelFile>
{
    public MoveChannelFileValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.FileId).NotEmpty();
    }
}

public sealed class RenameChannelFolderHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TeamAccess teams)
    : IRequestHandler<RenameChannelFolder, ChannelFolderDto>
{
    public async Task<ChannelFolderDto> Handle(RenameChannelFolder request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, channel.Id, "channel-folders", ct);
        var folder = await db.ChannelFolders.FirstOrDefaultAsync(item => item.Id == request.FolderId && item.ChannelId == channel.Id, ct)
            ?? throw AppException.NotFound("folder_not_found");
        var name = request.Name.Trim();
        var lower = name.ToLowerInvariant();
        if (await db.ChannelFolders.AnyAsync(item => item.ChannelId == channel.Id && item.ParentId == folder.ParentId && item.Id != folder.Id
            && item.Name.ToLower() == lower, ct))
        {
            throw AppException.Conflict("folder_exists");
        }

        folder.Name = name;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
        return new ChannelFolderDto(folder.Id, folder.Name, folder.ParentId, folder.CreatedBy, folder.CreatedAt);
    }
}

public sealed class MoveChannelFileHandler(BlueChatDbContext db, ChannelPostAccess access, TeamAccess teams) : IRequestHandler<MoveChannelFile>
{
    public async Task Handle(MoveChannelFile request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        var file = await db.Files.FirstOrDefaultAsync(item => item.Id == request.FileId && item.ChannelId == channel.Id && item.LibraryAt != null, ct)
            ?? throw AppException.NotFound("file_not_found");
        if (request.FolderId is { } folderId && !await db.ChannelFolders.AnyAsync(folder => folder.Id == folderId && folder.ChannelId == channel.Id, ct))
        {
            throw AppException.NotFound("folder_not_found");
        }

        file.FolderId = request.FolderId;
        await db.SaveChangesAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
    }
}

public sealed class DeleteChannelFolderValidator : AbstractValidator<DeleteChannelFolder>
{
    public DeleteChannelFolderValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.FolderId).NotEmpty();
    }
}

public sealed class GetChannelFoldersHandler(BlueChatDbContext db, ChannelPostAccess access) : IRequestHandler<GetChannelFolders, IReadOnlyList<ChannelFolderDto>>
{
    public async Task<IReadOnlyList<ChannelFolderDto>> Handle(GetChannelFolders request, CancellationToken ct)
    {
        var (_, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        return await db.ChannelFolders.AsNoTracking().Where(folder => folder.ChannelId == channel.Id).OrderBy(folder => folder.Name)
            .Select(folder => new ChannelFolderDto(folder.Id, folder.Name, folder.ParentId, folder.CreatedBy, folder.CreatedAt)).ToListAsync(ct);
    }
}

public sealed class CreateChannelFolderHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TeamAccess teams)
    : IRequestHandler<CreateChannelFolder, ChannelFolderDto>
{
    public async Task<ChannelFolderDto> Handle(CreateChannelFolder request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        var name = request.Name.Trim();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, channel.Id, "channel-folders", ct);
        if (request.ParentId is { } parentId && !await db.ChannelFolders.AnyAsync(folder => folder.Id == parentId && folder.ChannelId == channel.Id, ct))
        {
            throw AppException.NotFound("folder_not_found");
        }

        if (await db.ChannelFolders.CountAsync(folder => folder.ChannelId == channel.Id, ct) >= ChannelFolderRules.MaxFolders)
        {
            throw AppException.BadRequest("folders_full");
        }

        // One name per place, letter case aside (as in a file system people know).
        var lower = name.ToLowerInvariant();
        if (await db.ChannelFolders.AnyAsync(folder => folder.ChannelId == channel.Id && folder.ParentId == request.ParentId && folder.Name.ToLower() == lower, ct))
        {
            throw AppException.Conflict("folder_exists");
        }

        var created = new ChannelFolder { TeamId = team.Id, ChannelId = channel.Id, ParentId = request.ParentId, Name = name };
        db.ChannelFolders.Add(created);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
        return new ChannelFolderDto(created.Id, created.Name, created.ParentId, currentUser.UserId, created.CreatedAt);
    }
}

public sealed class DeleteChannelFolderHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TeamAccess teams, TimeProvider clock)
    : IRequestHandler<DeleteChannelFolder>
{
    public async Task Handle(DeleteChannelFolder request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, channel.Id, "channel-folders", ct);
        var folder = await db.ChannelFolders.FirstOrDefaultAsync(item => item.Id == request.FolderId && item.ChannelId == channel.Id, ct)
            ?? throw AppException.NotFound("folder_not_found");
        if (await db.ChannelFolders.AnyAsync(item => item.ParentId == folder.Id, ct)
            || await db.Files.AnyAsync(file => file.FolderId == folder.Id && file.ChannelId == channel.Id, ct))
        {
            throw AppException.Conflict("folder_not_empty");
        }

        folder.DeletedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await teams.PublishAsync(team.Id, null, ct);
    }
}
