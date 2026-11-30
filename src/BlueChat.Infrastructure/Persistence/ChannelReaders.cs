using BlueChat.Domain;

namespace BlueChat.Infrastructure.Persistence;

/// <summary>Who reads a channel — the one place every channel route asks (docs/00 D20). Standard channels: the members of
/// the parent team. Private channels: their own people. Shared channels (T-072): their own people, who need not be in the
/// parent team, and the members of every team the channel is shared with. A deleted team's channels have no readers.</summary>
public static class ChannelReaders
{
    public static IQueryable<Channel> Readable(BlueChatDbContext db, Guid userId) =>
        db.Channels.Where(channel => db.Teams.Any(team => team.Id == channel.TeamId)
            && ((channel.Type == ChannelType.Standard && db.TeamMembers.Any(member => member.TeamId == channel.TeamId && member.UserId == userId))
                // Private channels: their own people, who are always in the team too.
                || (channel.Type == ChannelType.Private && db.ChannelMembers.Any(member => member.ChannelId == channel.Id && member.UserId == userId)
                    && db.TeamMembers.Any(member => member.TeamId == channel.TeamId && member.UserId == userId))
                || (channel.Type == ChannelType.Shared && db.ChannelMembers.Any(member => member.ChannelId == channel.Id && member.UserId == userId))
                // Teams it is shared with, while they exist (a deleted team's members are no one's readers).
                || (channel.Type == ChannelType.Shared && db.ChannelShares.Any(share => share.ChannelId == channel.Id && share.Status == ChannelShareStatus.Active
                    && db.Teams.Any(team => team.Id == share.SharedWithTeamId)
                    && db.TeamMembers.Any(member => member.TeamId == share.SharedWithTeamId && member.UserId == userId)))));

    /// <summary>The same rule from the channel's side: the ids of everyone who reads <paramref name="channel"/>.</summary>
    public static IQueryable<Guid> UserIds(BlueChatDbContext db, Channel channel) => channel.Type switch
    {
        ChannelType.Standard => db.TeamMembers.Where(member => member.TeamId == channel.TeamId).Select(member => member.UserId),
        ChannelType.Private => db.ChannelMembers.Where(member => member.ChannelId == channel.Id
                && db.TeamMembers.Any(teamMember => teamMember.TeamId == channel.TeamId && teamMember.UserId == member.UserId)).Select(member => member.UserId),
        _ => db.ChannelMembers.Where(member => member.ChannelId == channel.Id).Select(member => member.UserId)
            .Union(db.ChannelShares.Where(share => share.ChannelId == channel.Id && share.Status == ChannelShareStatus.Active
                    && db.Teams.Any(team => team.Id == share.SharedWithTeamId))
                .SelectMany(share => db.TeamMembers.Where(member => member.TeamId == share.SharedWithTeamId).Select(member => member.UserId))),
    };
}
