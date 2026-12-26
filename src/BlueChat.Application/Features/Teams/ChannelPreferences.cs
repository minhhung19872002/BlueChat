using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>A person's own list of teams and channels (T-075). Microsoft: "If you no longer want a channel to show in your
/// list of chats and channels, hide it"; "A hidden channel will still receive notifications for @Mentions…"; "Make channels
/// easier to find by pinning them"
/// (support.microsoft.com/en-us/teams/teams-channels/show-hide-or-favorite-a-channel-in-microsoft-teams, read 2026-11-29);
/// teams: "Hold and drag it anywhere on your list of teams"
/// (support.microsoft.com/en-us/teams/teams-channels/reorder-the-teams-list-in-microsoft-teams, read 2026-11-29).
/// Teams "automatically shows a team's first channel", so the first channel cannot be hidden; 50 pinned channels is
/// BlueChat's own limit.</summary>
public static class ChannelPreferences
{
    public const int MaxPinned = 50;

    public static async Task<Dictionary<Guid, ChannelPreference>> OfAsync(BlueChatDbContext db, Guid userId, IReadOnlyCollection<Guid> teamIds, CancellationToken ct) =>
        await db.ChannelPreferences.AsNoTracking().Where(item => item.UserId == userId && teamIds.Contains(item.TeamId))
            .ToDictionaryAsync(item => item.ChannelId, ct);

    /// <summary>The caller's pins that still count: channels they read (shared ones included, docs/00 D20).</summary>
    public static IQueryable<ChannelPreference> LivePinned(BlueChatDbContext db, Guid userId)
    {
        var readable = ChannelReaders.Readable(db, userId);
        return db.ChannelPreferences.Where(item => item.UserId == userId && item.PinnedOrder != null
            && readable.Any(channel => channel.Id == item.ChannelId && channel.TeamId == item.TeamId));
    }

    public static ChannelDto ToDto(Channel channel, IReadOnlyDictionary<Guid, ChannelPreference> preferences,
        IReadOnlyDictionary<Guid, ChannelMemberRole>? roles = null)
    {
        var preference = preferences.GetValueOrDefault(channel.Id);
        ChannelMemberRole? role = roles is not null && roles.TryGetValue(channel.Id, out var found) ? found : null;
        return new ChannelDto(channel.Id, channel.Name, channel.Description, channel.IsGeneral, channel.SortOrder,
            // Any channel may be hidden, the first one too: "Hiding all of the channels in a team will also hide the team" (T-594).
            preference?.Hidden == true, preference?.PinnedOrder, channel.Type, role, channel.Layout,
            Notifications: new ChannelNotificationsDto(preference?.NotifyNewPosts ?? false, preference?.NotifyBanner ?? true, preference?.IncludeThreadReplies ?? false,
                preference?.Muted ?? false, preference?.NotifyTagMentions ?? true, preference?.FollowNewPostsSince is not null),
            LastVisitedAt: preference?.LastVisitedAt, Archived: channel.ArchivedAt is not null, Recommended: channel.Recommended);
    }
}

/// <summary>Hides or shows, pins or unpins a channel in the caller's own list; null leaves that part as it is.</summary>
/// <summary>Null leaves a part as it is. The notification parts are T-082 (docs/00 D27).</summary>
public sealed record SetChannelPreference(Guid TeamId, Guid ChannelId, bool? Hidden, bool? Pinned, bool? NotifyNewPosts = null, bool? NotifyBanner = null,
    bool? IncludeThreadReplies = null, bool? Muted = null, bool? NotifyTagMentions = null, bool? FollowNewPosts = null) : IRequest<ChannelDto>;

/// <summary>Follows (or stops following) a channel post: its replies land in the person's feed.</summary>
public sealed record FollowChannelPost(Guid TeamId, Guid ChannelId, Guid PostId, bool Following) : IRequest;

public sealed class FollowChannelPostValidator : AbstractValidator<FollowChannelPost>
{
    public FollowChannelPostValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
        RuleFor(request => request.PostId).NotEmpty();
    }
}

public sealed class FollowChannelPostHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TimeProvider clock) : IRequestHandler<FollowChannelPost>
{
    public async Task Handle(FollowChannelPost request, CancellationToken ct)
    {
        await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        await access.RequirePostAsync(request.TeamId, request.ChannelId, request.PostId, ct);
        // The same single statement as automatic following, so the two never collide.
        await BlueChat.Infrastructure.Activity.PostFollows.UpsertAsync(db, currentUser.TenantId, request.PostId, request.ChannelId, currentUser.UserId,
            request.Following, overwrite: true, clock.GetUtcNow(), currentUser.UserId, ct);
    }
}

/// <summary>The caller's own order of their teams; the list must name exactly the teams they are in.</summary>
public sealed record ReorderMyTeams(IReadOnlyList<Guid> TeamIds) : IRequest;

/// <summary>The caller's own order of their pinned channels; the list must name exactly those channels.</summary>
public sealed record ReorderPinnedChannels(IReadOnlyList<Guid> ChannelIds) : IRequest;

public sealed class SetChannelPreferenceValidator : AbstractValidator<SetChannelPreference>
{
    public SetChannelPreferenceValidator()
    {
        RuleFor(request => request.TeamId).NotEmpty();
        RuleFor(request => request.ChannelId).NotEmpty();
    }
}

public sealed class ReorderMyTeamsValidator : AbstractValidator<ReorderMyTeams>
{
    public ReorderMyTeamsValidator() => RuleFor(request => request.TeamIds).NotNull()
        .Must(ids => ids.Count <= 1_000 && ids.Distinct().Count() == ids.Count).WithErrorCode("teams_order_invalid");
}

public sealed class ReorderPinnedChannelsValidator : AbstractValidator<ReorderPinnedChannels>
{
    public ReorderPinnedChannelsValidator() => RuleFor(request => request.ChannelIds).NotNull()
        .Must(ids => ids.Count <= ChannelPreferences.MaxPinned && ids.Distinct().Count() == ids.Count).WithErrorCode("teams_order_invalid");
}

public sealed class SetChannelPreferenceHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock) : IRequestHandler<SetChannelPreference, ChannelDto>
{
    public async Task<ChannelDto> Handle(SetChannelPreference request, CancellationToken ct)
    {
        var channel = await ChannelReaders.Readable(db, currentUser.UserId).AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == request.ChannelId && item.TeamId == request.TeamId, ct) ?? throw AppException.NotFound("channel_not_found");
        var roles = await PrivateChannels.MyRolesAsync(db, currentUser.UserId, [channel.TeamId], ct);

        // One person's list changes run one at a time, so pinned positions stay distinct.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "channel-list", ct);
        var preference = await db.ChannelPreferences.FirstOrDefaultAsync(item => item.UserId == currentUser.UserId && item.ChannelId == channel.Id, ct);
        if (preference is null)
        {
            preference = new ChannelPreference { UserId = currentUser.UserId, TeamId = channel.TeamId, ChannelId = channel.Id };
            db.ChannelPreferences.Add(preference);
        }

        preference.NotifyNewPosts = request.NotifyNewPosts ?? preference.NotifyNewPosts;
        preference.NotifyBanner = request.NotifyBanner ?? preference.NotifyBanner;
        preference.IncludeThreadReplies = request.IncludeThreadReplies ?? preference.IncludeThreadReplies;
        preference.NotifyTagMentions = request.NotifyTagMentions ?? preference.NotifyTagMentions;
        // T-981: from now on; asking again while it is on keeps the moment it was turned on.
        if (request.FollowNewPosts is { } follow)
        {
            preference.FollowNewPostsSince = follow ? preference.FollowNewPostsSince ?? clock.GetUtcNow() : null;
        }

        // T-524: the three levels. Muting turns off all new posts; asking for all new posts unmutes.
        preference.Muted = request.Muted ?? (request.NotifyNewPosts == true ? false : preference.Muted);
        if (preference.Muted)
        {
            preference.NotifyNewPosts = false;
        }
        if (request.Hidden is { } hidden)
        {
            preference.Hidden = hidden;
        }

        if (request.Pinned == true && preference.PinnedOrder is null)
        {
            var pinned = await ChannelPreferences.LivePinned(db, currentUser.UserId).Select(item => item.PinnedOrder!.Value).ToListAsync(ct);
            if (pinned.Count >= ChannelPreferences.MaxPinned)
            {
                throw AppException.BadRequest("channels_pinned_full");
            }

            preference.PinnedOrder = pinned.Count == 0 ? 0 : pinned.Max() + 1;
        }
        else if (request.Pinned == false)
        {
            preference.PinnedOrder = null;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ChannelPreferences.ToDto(channel, new Dictionary<Guid, ChannelPreference> { [channel.Id] = preference }, roles);
    }
}

public sealed class ReorderMyTeamsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<ReorderMyTeams>
{
    public async Task Handle(ReorderMyTeams request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "team-list", ct);
        var memberships = await (from member in db.TeamMembers
                                 join team in db.Teams on member.TeamId equals team.Id
                                 where member.UserId == currentUser.UserId
                                 select member).ToListAsync(ct);
        if (memberships.Count != request.TeamIds.Count || memberships.Any(member => !request.TeamIds.Contains(member.TeamId)))
        {
            throw AppException.BadRequest("teams_order_invalid");
        }

        foreach (var member in memberships)
        {
            member.SortOrder = request.TeamIds.ToList().IndexOf(member.TeamId);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}

public sealed class ReorderPinnedChannelsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<ReorderPinnedChannels>
{
    public async Task Handle(ReorderPinnedChannels request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "channel-list", ct);
        var pinned = await ChannelPreferences.LivePinned(db, currentUser.UserId).ToListAsync(ct);
        if (pinned.Count != request.ChannelIds.Count || pinned.Any(item => !request.ChannelIds.Contains(item.ChannelId)))
        {
            throw AppException.BadRequest("teams_order_invalid");
        }

        foreach (var item in pinned)
        {
            item.PinnedOrder = request.ChannelIds.ToList().IndexOf(item.ChannelId);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}
