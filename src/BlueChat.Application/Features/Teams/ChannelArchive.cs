using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>
/// Archives or restores a channel (T-738; Microsoft Support "Archive or restore a channel in Microsoft Teams", read 2026-12-19): "Only team owners
/// for standard, private, and shared channels, and channel owners for private and shared channels can archive and restore channels"; "The
/// conversations and files in the channel become read-only and you'll still be able to search for and within it"; "No one will be able to start
/// new conversations or reply to posts". The first channel "can't be archived or deleted".
/// </summary>
public sealed record SetChannelArchived(Guid TeamId, Guid ChannelId, bool Archived) : IRequest<ChannelDto>;

public sealed class SetChannelArchivedValidator : AbstractValidator<SetChannelArchived>
{
    public SetChannelArchivedValidator() => ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
}

public sealed class SetChannelArchivedHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access, TimeProvider clock)
    : IRequestHandler<SetChannelArchived, ChannelDto>
{
    public async Task<ChannelDto> Handle(SetChannelArchived request, CancellationToken ct)
    {
        var channel = await db.Channels.FirstOrDefaultAsync(item => item.Id == request.ChannelId && item.TeamId == request.TeamId, ct);
        if (channel is null || channel.Type == ChannelType.Standard)
        {
            await access.RequireMemberAsync(request.TeamId, ct);
        }

        if (channel is null)
        {
            throw AppException.NotFound("channel_not_found");
        }

        // Team owners for every kind; a private or shared channel's own owners too. Members never, whatever the team settings say.
        var role = await ChannelRules.RequireChangeAsync(db, currentUser, access, channel, deleting: true, _ => false, ct);
        if (channel.IsGeneral)
        {
            throw AppException.BadRequest("channel_general_fixed");
        }

        if (request.Archived != (channel.ArchivedAt is not null))
        {
            channel.ArchivedAt = request.Archived ? clock.GetUtcNow() : null;
            await db.SaveChangesAsync(ct);
            await access.PublishAsync(request.TeamId, null, ct);
        }

        return ChannelRules.ToDto(channel, role);
    }
}

/// <summary>
/// Team owners recommend a standard channel to the team (T-740; Microsoft Support "Choose channels to display in Microsoft Teams", read 2026-12-20:
/// "Recommended channels are those recommended by team owners"; "To list recommended channels first, select Recommended first").
/// </summary>
public sealed record SetChannelRecommended(Guid TeamId, Guid ChannelId, bool Recommended) : IRequest<ChannelDto>;

public sealed class SetChannelRecommendedValidator : AbstractValidator<SetChannelRecommended>
{
    public SetChannelRecommendedValidator() => ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
}

public sealed class SetChannelRecommendedHandler(BlueChatDbContext db, TeamAccess access) : IRequestHandler<SetChannelRecommended, ChannelDto>
{
    public async Task<ChannelDto> Handle(SetChannelRecommended request, CancellationToken ct)
    {
        var (team, _) = await access.RequireOwnerAsync(request.TeamId, ct);
        TeamAccess.RequireActive(team);
        // Private and shared channels have their own people, who see them anyway: only standard channels are recommended to the team.
        var channel = await db.Channels.FirstOrDefaultAsync(item => item.Id == request.ChannelId && item.TeamId == request.TeamId && item.Type == ChannelType.Standard, ct)
            ?? throw AppException.NotFound("channel_not_found");
        if (channel.Recommended != request.Recommended)
        {
            channel.Recommended = request.Recommended;
            await db.SaveChangesAsync(ct);
            await access.PublishAsync(request.TeamId, null, ct);
        }

        return ChannelRules.ToDto(channel);
    }
}
