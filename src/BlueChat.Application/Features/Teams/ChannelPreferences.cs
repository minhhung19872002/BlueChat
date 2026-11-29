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

    /// <summary>The caller's pins that still count: live channels of teams they are in.</summary>
    public static IQueryable<ChannelPreference> LivePinned(BlueChatDbContext db, Guid userId) =>
        db.ChannelPreferences.Where(item => item.UserId == userId && item.PinnedOrder != null
            && db.Channels.Any(channel => channel.Id == item.ChannelId)
            && db.TeamMembers.Any(member => member.TeamId == item.TeamId && member.UserId == userId)
            && db.Teams.Any(team => team.Id == item.TeamId));

    public static ChannelDto ToDto(Channel channel, IReadOnlyDictionary<Guid, ChannelPreference> preferences,
        IReadOnlyDictionary<Guid, ChannelMemberRole>? roles = null)
    {
        var preference = preferences.GetValueOrDefault(channel.Id);
        ChannelMemberRole? role = roles is not null && roles.TryGetValue(channel.Id, out var found) ? found : null;
        return new ChannelDto(channel.Id, channel.Name, channel.Description, channel.IsGeneral, channel.SortOrder,
            !channel.IsGeneral && preference?.Hidden == true, preference?.PinnedOrder, channel.Type, role, channel.Layout);
    }
}

/// <summary>Hides or shows, pins or unpins a channel in the caller's own list; null leaves that part as it is.</summary>
public sealed record SetChannelPreference(Guid TeamId, Guid ChannelId, bool? Hidden, bool? Pinned) : IRequest<ChannelDto>;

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

public sealed class SetChannelPreferenceHandler(BlueChatDbContext db, ICurrentUser currentUser, TeamAccess access) : IRequestHandler<SetChannelPreference, ChannelDto>
{
    public async Task<ChannelDto> Handle(SetChannelPreference request, CancellationToken ct)
    {
        await access.RequireMemberAsync(request.TeamId, ct);
        var channel = await db.Channels.AsNoTracking().FirstOrDefaultAsync(item => item.Id == request.ChannelId && item.TeamId == request.TeamId, ct)
            ?? throw AppException.NotFound("channel_not_found");
        var roles = await PrivateChannels.MyRolesAsync(db, currentUser.UserId, [channel.TeamId], ct);
        if (channel.Type == ChannelType.Private && !roles.ContainsKey(channel.Id))
        {
            throw AppException.NotFound("channel_not_found");
        }

        if (request.Hidden == true && channel.IsGeneral)
        {
            throw AppException.BadRequest("channel_general_shown");
        }

        // One person's list changes run one at a time, so pinned positions stay distinct.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "channel-list", ct);
        var preference = await db.ChannelPreferences.FirstOrDefaultAsync(item => item.UserId == currentUser.UserId && item.ChannelId == channel.Id, ct);
        if (preference is null)
        {
            preference = new ChannelPreference { UserId = currentUser.UserId, TeamId = channel.TeamId, ChannelId = channel.Id };
            db.ChannelPreferences.Add(preference);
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
