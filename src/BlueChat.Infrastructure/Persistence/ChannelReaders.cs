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
                || (channel.Type != ChannelType.Standard && db.ChannelMembers.Any(member => member.ChannelId == channel.Id && member.UserId == userId))
                || (channel.Type == ChannelType.Shared && db.ChannelShares.Any(share => share.ChannelId == channel.Id && share.Status == ChannelShareStatus.Active
                    && db.TeamMembers.Any(member => member.TeamId == share.SharedWithTeamId && member.UserId == userId)))));
}
