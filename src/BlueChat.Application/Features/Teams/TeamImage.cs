using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Storage;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>Sets (or with neither removes) a team's image (T-064): an uploaded image, or one of BlueChat's own avatars. Microsoft
/// Support (change-your-team-picture-in-microsoft-teams, read 2026-12-06): "Select an avatar or select Upload picture to choose a
/// new image from your files, or Delete to remove the chosen team picture"; owners only. Owners upload the image through the
/// team's first channel and set it here; members see it. The 4 MB limit follows the group chat image (T-004). An avatar is kept
/// as <c>avatar:N</c> in the image key.</summary>
public sealed record SetTeamImage(Guid TeamId, Guid? FileId, int? Avatar = null) : IRequest<TeamDto>;

public sealed record GetTeamImage(Guid TeamId) : IRequest<StoredObject>;

public sealed class SetTeamImageValidator : AbstractValidator<SetTeamImage>
{
    public SetTeamImageValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.Avatar).InclusiveBetween(1, SetTeamImageHandler.Avatars).When(request => request.Avatar is not null)
            .WithErrorCode("team_image_invalid");
        RuleFor(request => request).Must(request => request.FileId is null || request.Avatar is null).WithErrorCode("team_image_invalid");
    }
}

public sealed class GetTeamImageValidator : AbstractValidator<GetTeamImage>
{
    public GetTeamImageValidator() => RuleFor(request => request.TeamId).NotEmpty();
}

public sealed class SetTeamImageHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access) : IRequestHandler<SetTeamImage, TeamDto>
{
    public const long MaxBytes = 4L * 1024 * 1024;

    /// <summary>How many avatars BlueChat offers (drawn by the web client, numbered from 1).</summary>
    public const int Avatars = 12;

    public async Task<TeamDto> Handle(SetTeamImage request, CancellationToken ct)
    {
        var (team, member) = await access.RequireOwnerAsync(request.TeamId, ct);
        TeamAccess.RequireActive(team);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (request.FileId is { } fileId)
        {
            // Locked so file cleanup (SKIP LOCKED) cannot delete it while it becomes the team image.
            var file = (await db.Files.FromSql($"SELECT * FROM files.files WHERE id = {fileId} AND tenant_id = {currentUser.TenantId} AND deleted_at IS NULL FOR UPDATE")
                .IgnoreQueryFilters().AsNoTracking().ToListAsync(ct)).SingleOrDefault();
            var inTeam = file?.ChannelId is { } channelId && await db.Channels.AnyAsync(channel => channel.Id == channelId && channel.TeamId == team.Id, ct);
            if (file is null || !inTeam || file.UploadedBy != currentUser.UserId || file.Status != FileStatus.Ready || !file.Inline
                || !file.ContentType.StartsWith("image/", StringComparison.Ordinal) || file.Size > MaxBytes)
            {
                throw AppException.BadRequest("team_image_invalid");
            }

            team.AvatarKey = fileId.ToString("N");
        }
        else if (request.Avatar is { } avatar)
        {
            team.AvatarKey = $"avatar:{avatar}";
        }
        else
        {
            team.AvatarKey = null;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await access.PublishAsync(team.Id, null, ct);
        return await access.ToDtoAsync(team, member.Role, ct);
    }
}

public sealed class GetTeamImageHandler(BlueChatDbContext db, TeamAccess access, IObjectStore store, BcSettings settings) : IRequestHandler<GetTeamImage, StoredObject>
{
    public async Task<StoredObject> Handle(GetTeamImage request, CancellationToken ct)
    {
        var (team, _) = await access.RequireMemberAsync(request.TeamId, ct);
        if (team.AvatarKey is null || !Guid.TryParseExact(team.AvatarKey, "N", out var fileId))
        {
            throw AppException.NotFound("team_image_not_found");
        }

        var file = await db.Files.AsNoTracking().FirstOrDefaultAsync(item => item.Id == fileId, ct) ?? throw AppException.NotFound("team_image_not_found");
        return await store.GetAsync(settings.FilesBucket, file.ObjectKey, ct) ?? throw AppException.NotFound("team_image_not_found");
    }
}
