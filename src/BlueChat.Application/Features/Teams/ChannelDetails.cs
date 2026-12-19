using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Teams;

/// <summary>Owner: an owner of the channel (the team's owners for a standard channel, the channel's own owners otherwise; T-739's "channel owners").</summary>
public sealed record ChannelPersonDto(Guid UserId, string? DisplayName, bool Owner = false);

/// <summary>A recent change of the team or channel shown in the channel's details (T-737): a person joined, or the channel was made.</summary>
public sealed record ChannelUpdateDto(string Kind, Guid? UserId, string? DisplayName, DateTimeOffset At);

/// <summary>
/// The channel's details pane (T-737; Microsoft Support "Show channel info in Microsoft Teams", read 2026-12-19: "a channel description, member
/// list, recent contributors, pinned posts, and updates"; "only the three most recent pinned posts are visible in channel info"; updates
/// "from the past 12 months"; a private or shared channel "shows only the list of people in that channel").
/// </summary>
public sealed record ChannelDetailsDto(string? Description, int MemberCount, IReadOnlyList<ChannelPersonDto> Members, IReadOnlyList<ChannelPersonDto> RecentContributors,
    IReadOnlyList<PinnedPostDto> Pinned, int PinnedCount, IReadOnlyList<ChannelUpdateDto> Updates);

public static class ChannelDetailsRules
{
    public const int Members = 20;
    public const int Contributors = 10;
    public const int Pinned = 3;
    public const int Updates = 20;
    public static readonly TimeSpan ContributorWindow = TimeSpan.FromDays(30);
    public static readonly TimeSpan UpdateWindow = TimeSpan.FromDays(365);
}

public sealed record GetChannelDetails(Guid TeamId, Guid ChannelId) : IRequest<ChannelDetailsDto>;

public sealed class GetChannelDetailsValidator : AbstractValidator<GetChannelDetails>
{
    public GetChannelDetailsValidator() => ChannelPostValidation.Ids(this, request => request.TeamId, request => request.ChannelId);
}

public sealed class GetChannelDetailsHandler(BlueChatDbContext db, ICurrentUser currentUser, ChannelPostAccess access, TimeProvider clock)
    : IRequestHandler<GetChannelDetails, ChannelDetailsDto>
{
    public async Task<ChannelDetailsDto> Handle(GetChannelDetails request, CancellationToken ct)
    {
        var (team, channel) = await access.RequireChannelAsync(request.TeamId, request.ChannelId, write: false, ct);
        var now = clock.GetUtcNow();
        var readers = ChannelReaders.UserIds(db, channel);
        var people = db.Users.AsNoTracking().IgnoreQueryFilters().Where(user => user.TenantId == currentUser.TenantId || readers.Contains(user.Id));
        var memberCount = await readers.Distinct().CountAsync(ct);
        var owners = channel.Type == ChannelType.Standard
            ? db.TeamMembers.Where(member => member.TeamId == team.Id && member.Role == TeamMemberRole.Owner).Select(member => member.UserId)
            : db.ChannelMembers.Where(member => member.ChannelId == channel.Id && member.Role == ChannelMemberRole.Owner).Select(member => member.UserId);
        // Owners first, then everyone else by name.
        var members = await people.Where(user => readers.Contains(user.Id)).OrderByDescending(user => owners.Contains(user.Id)).ThenBy(user => user.DisplayName)
            .ThenBy(user => user.Id).Take(ChannelDetailsRules.Members).Select(user => new ChannelPersonDto(user.Id, user.DisplayName, owners.Contains(user.Id))).ToListAsync(ct);

        // Who wrote here lately, the latest first: posts and replies of the channel's threads.
        var since = now - ChannelDetailsRules.ContributorWindow;
        var recent = await (from message in db.Messages.AsNoTracking()
                            join post in db.Conversations.AsNoTracking() on message.ConversationId equals post.Id
                            where post.ChannelId == channel.Id && post.Type == ConversationType.ChannelThread && message.Kind != MessageKind.System
                                && message.DeletedAt == null && message.CreatedAt >= since && readers.Contains(message.SenderId)
                            group message by message.SenderId into byAuthor
                            orderby byAuthor.Max(m => m.CreatedAt) descending
                            select byAuthor.Key).Take(ChannelDetailsRules.Contributors).ToListAsync(ct);
        var names = await people.Where(user => recent.Contains(user.Id)).ToDictionaryAsync(user => user.Id, user => (string?)user.DisplayName, ct);
        var contributors = recent.Select(id => new ChannelPersonDto(id, names.GetValueOrDefault(id))).ToList();

        var pins = await ChannelPinList.ReadAsync(db, team, channel, await access.RoleInTeamAsync(team.Id, ct), currentUser.UserId, ct);

        // Updates of the past 12 months: people who joined (the team for a standard channel, the channel itself otherwise) and the channel's start.
        var after = now - ChannelDetailsRules.UpdateWindow;
        var joined = channel.Type == ChannelType.Standard
            ? db.TeamMembers.AsNoTracking().Where(member => member.TeamId == team.Id && member.CreatedAt >= after)
                .Select(member => new { member.UserId, member.CreatedAt })
            : db.ChannelMembers.AsNoTracking().Where(member => member.ChannelId == channel.Id && member.CreatedAt >= after)
                .Select(member => new { member.UserId, member.CreatedAt });
        var joins = await (from member in joined
                           join user in people on member.UserId equals user.Id
                           orderby member.CreatedAt descending
                           select new ChannelUpdateDto("memberAdded", member.UserId, user.DisplayName, member.CreatedAt)).Take(ChannelDetailsRules.Updates).ToListAsync(ct);
        var updates = joins;
        if (channel.CreatedAt >= after)
        {
            updates = updates.Append(new ChannelUpdateDto("channelCreated", null, null, channel.CreatedAt)).ToList();
        }

        updates = updates.OrderByDescending(update => update.At).Take(ChannelDetailsRules.Updates).ToList();
        return new ChannelDetailsDto(channel.Description, memberCount, members, contributors, pins.Posts.Take(ChannelDetailsRules.Pinned).ToList(),
            pins.Posts.Count, updates);
    }
}
