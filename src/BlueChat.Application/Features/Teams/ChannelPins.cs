using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>A pinned post of a channel (T-736), newest pin first.</summary>
public sealed record PinnedPostDto(Guid PostId, string? Subject, string Text, Guid AuthorId, string? AuthorName, DateTimeOffset PinnedAt, Guid PinnedBy);

/// <summary>The channel's pinned posts and whether the caller may pin or unpin.</summary>
public sealed record ChannelPinsDto(IReadOnlyList<PinnedPostDto> Posts, bool YouMayPin);

public static class ChannelPinRules
{
    public const int MaxPins = 50;

    /// <summary>
    /// Who pins (T-736; Microsoft Support "Show channel info in Microsoft Teams", read 2026-12-19: pin a post from its "More options" ›
    /// "Pin"; members pin when "Moderation" is "On" and "Allow members to pin channel messages" is chosen): team owners and the channel's
    /// moderators always; members when moderation is on and allows it; guests never.
    /// </summary>
    public static bool MayPin(ChannelModeration moderation, TeamMemberRole role, Guid userId) =>
        moderation.IsModerator(role, userId) || (role != TeamMemberRole.Guest && moderation.Enabled && moderation.MembersCanPin);
}

public sealed record GetChannelPins(Guid TeamId, Guid ChannelId) : IRequest<ChannelPinsDto>;

public sealed record SetChannelPostPinned(Guid TeamId, Guid ChannelId, Guid PostId, bool Pinned) : IRequest<ChannelPinsDto>;

public sealed class GetChannelPinsValidator : AbstractValidator<GetChannelPins>
{
    public GetChannelPinsValidator() => ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
}

public sealed class SetChannelPostPinnedValidator : AbstractValidator<SetChannelPostPinned>
{
    public SetChannelPostPinnedValidator()
    {
        ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
        RuleFor(request => request.PostId).NotEmpty();
    }
}

public sealed class GetChannelPinsHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access) : IRequestHandler<GetChannelPins, ChannelPinsDto>
{
    public async Task<ChannelPinsDto> Handle(GetChannelPins request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        return await ChannelPinList.ReadAsync(db, team, channel, await access.RoleInTeamAsync(team.Id, ct), currentUser.UserId, ct);
    }
}

public sealed class SetChannelPostPinnedHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TimeProvider clock)
    : IRequestHandler<SetChannelPostPinned, ChannelPinsDto>
{
    public async Task<ChannelPinsDto> Handle(SetChannelPostPinned request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: true, ct);
        await access.RequirePostAsync(team.Id, channel.Id, request.PostId, ct);
        var role = await access.RoleInTeamAsync(team.Id, ct);
        if (!ChannelPinRules.MayPin(ChannelModeration.Parse(channel.Moderation), role, currentUser.UserId))
        {
            throw AppException.Forbidden("channel_pin_forbidden");
        }

        var pin = await db.ChannelPinnedPosts.FirstOrDefaultAsync(item => item.ChannelId == channel.Id && item.PostId == request.PostId, ct);
        if (request.Pinned && pin is null)
        {
            if (await db.ChannelPinnedPosts.CountAsync(item => item.ChannelId == channel.Id, ct) >= ChannelPinRules.MaxPins)
            {
                throw AppException.Conflict("channel_pins_full");
            }

            db.ChannelPinnedPosts.Add(new ChannelPinnedPost
            {
                TeamId = team.Id, ChannelId = channel.Id, PostId = request.PostId, PinnedBy = currentUser.UserId, PinnedAt = clock.GetUtcNow(),
            });
        }
        else if (!request.Pinned && pin is not null)
        {
            pin.DeletedAt = clock.GetUtcNow();
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (request.Pinned)
        {
            // Pinned twice at once: the other request kept it.
        }

        return await ChannelPinList.ReadAsync(db, team, channel, role, currentUser.UserId, ct);
    }
}

internal static class ChannelPinList
{
    public static async Task<ChannelPinsDto> ReadAsync(BlueChatDbContext db, Team team, Channel channel, TeamMemberRole role, Guid userId, CancellationToken ct)
    {
        var rows = await (
            from pin in db.ChannelPinnedPosts.AsNoTracking()
            join post in db.Conversations.AsNoTracking() on pin.PostId equals post.Id
            join root in db.Messages.AsNoTracking() on new { ConversationId = post.Id, Sequence = 1L } equals new { root.ConversationId, root.Sequence }
            where pin.ChannelId == channel.Id && pin.DeletedAt == null && root.DeletedAt == null
            orderby pin.PinnedAt descending, pin.Id descending
            select new
            {
                pin.PostId, post.Title, root.BodyText, root.SenderId, pin.PinnedAt, pin.PinnedBy,
                AuthorName = db.Users.IgnoreQueryFilters().Where(user => user.Id == root.SenderId).Select(user => user.DisplayName).FirstOrDefault(),
            }).Take(ChannelPinRules.MaxPins).ToListAsync(ct);
        var posts = rows.Select(row => new PinnedPostDto(row.PostId, row.Title, row.BodyText.Length > 200 ? row.BodyText[..200] + "…" : row.BodyText,
            row.SenderId, row.AuthorName, row.PinnedAt, row.PinnedBy)).ToList();
        var mayPin = team.ArchivedAt is null && channel.ArchivedAt is null && ChannelPinRules.MayPin(ChannelModeration.Parse(channel.Moderation), role, userId);
        return new ChannelPinsDto(posts, mayPin);
    }
}
