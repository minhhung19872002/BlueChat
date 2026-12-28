namespace BlueChat.Domain;

public enum TeamVisibility
{
    Public,
    Private,
    OrgWide,
}

public enum TeamMemberRole
{
    Owner,
    Member,
    Guest,
}

public enum ChannelType
{
    Standard,
    Private,
    Shared,
}

public enum ChannelLayout
{
    Posts,
    Threads,
}

/// <summary>team.teams (spec §5, §8.2). <c>Settings</c> holds what owners allow members (jsonb).</summary>
public sealed class Team : Entity
{
    public required string Name { get; set; }

    public string? Description { get; set; }

    public TeamVisibility Visibility { get; set; } = TeamVisibility.Private;

    public string? AvatarKey { get; set; }

    /// <summary>The team code people of the organisation join with (T-057); null when the owners have not made one.</summary>
    public string? JoinCode { get; set; }

    /// <summary>When the team was last renewed under the expiration policy (T-741), by an owner or by a channel visit; null: never.</summary>
    public DateTimeOffset? RenewedAt { get; set; }

    /// <summary>The last expiry notice the owners got in this period (30, 15 or 1 days ahead); null after a renewal.</summary>
    public int? ExpiryNoticeDays { get; set; }

    /// <summary>Set while the team is archived (read only); null otherwise.</summary>
    public DateTimeOffset? ArchivedAt { get; set; }

    /// <summary>jsonb: member and guest permissions, mention and fun settings.</summary>
    public string Settings { get; set; } = "{}";

    /// <summary>The team's sensitivity label (T-918); a deleted label no longer counts.</summary>
    public Guid? LabelId { get; set; }

    /// <summary>The BlueID collaboration group whose chat space this is (docs/00 D156); null for an ordinary team.</summary>
    public string? BlueIdGroupId { get; set; }
}

/// <summary>team.labels: a sensitivity label for teams (T-918): what its teams' owners cannot change.</summary>
public sealed class TeamLabel : Entity
{
    public required string Name { get; set; }

    public string? Description { get; set; }

    /// <summary>Public or private, locked while the label is on; null lets the owners choose.</summary>
    public TeamVisibility? Privacy { get; set; }

    public bool AllowGuests { get; set; } = true;

    /// <summary>A private team with the label can be found by people who may discover private teams.</summary>
    public bool Discoverable { get; set; } = true;

    public TeamLabelSharing Sharing { get; set; }

    /// <summary>Whether posts and replies of the team's channels may be forwarded (T-980).</summary>
    public bool AllowForwarding { get; set; } = true;

    /// <summary>Goes on new teams until their creator chooses another (T-923); one label of the organisation at most.</summary>
    public bool IsDefault { get; set; }
}

/// <summary>Which other teams may be invited to the shared channels of a team with the label (T-918).</summary>
public enum TeamLabelSharing
{
    Any,
    InternalOnly,
    SameLabelOnly,
    PrivateTeamOnly,
}

/// <summary>team.team_members. A member who leaves or is removed is soft deleted; joining again adds a new row.</summary>
public sealed class TeamMember : Entity
{
    public Guid TeamId { get; set; }

    public Guid UserId { get; set; }

    public TeamMemberRole Role { get; set; } = TeamMemberRole.Member;

    /// <summary>The person's own place for this team in their list (T-075); null keeps the default order.</summary>
    public int? SortOrder { get; set; }

    /// <summary>On a row that ended: still in the BlueID group the team belongs to, but not let in for now (locked, or guests are not allowed).
    /// Let in again, they get back what they had in the team (docs/00 D157).</summary>
    public bool KeptOut { get; set; }
}

/// <summary>team.channels. The first channel of a team (<c>IsGeneral</c>) cannot be deleted. A deleted channel can be
/// restored for 30 days, and its name stays taken in the team during that time.</summary>
public sealed class Channel : Entity
{
    public Guid TeamId { get; set; }

    public required string Name { get; set; }

    public string? Description { get; set; }

    public ChannelType Type { get; set; } = ChannelType.Standard;

    public bool IsGeneral { get; set; }

    public ChannelLayout Layout { get; set; } = ChannelLayout.Posts;

    public int SortOrder { get; set; }

    public DateTimeOffset? ArchivedAt { get; set; }

    /// <summary>Team owners recommend the channel to the team's members (T-740: "Recommended channels are those recommended by team owners").</summary>
    public bool Recommended { get; set; }

    /// <summary>jsonb: channel moderation (T-081) — on or off, who starts posts, whether members reply, the moderators.</summary>
    public string Moderation { get; set; } = "{}";

    /// <summary>Private and shared channels: whoever joins the team comes into the channel too (T-1033).</summary>
    public bool AutoAddNewMembers { get; set; }

    /// <summary>Private and shared channels: the team's tags whose people come into the channel when they get the tag (T-1033).</summary>
    public List<Guid> AutoAddTags { get; set; } = [];
}

/// <summary>team.join_requests: a member asked the owners to add someone (T-056). Answered requests are soft deleted.</summary>
public sealed class TeamJoinRequest : Entity
{
    public Guid TeamId { get; set; }

    /// <summary>The person to be added.</summary>
    public Guid UserId { get; set; }

    /// <summary>The member who asked.</summary>
    public Guid RequestedBy { get; set; }
}

/// <summary>team.channel_preferences: how one person shows a channel in their own list (T-075): hidden, or pinned at a place.</summary>
public sealed class ChannelPreference : Entity
{
    public Guid UserId { get; set; }

    public Guid TeamId { get; set; }

    public Guid ChannelId { get; set; }

    public bool Hidden { get; set; }

    /// <summary>Position among the person's pinned channels (ascending); null when not pinned.</summary>
    public int? PinnedOrder { get; set; }

    /// <summary>T-082: notified of every new post ("for all new messages or posts").</summary>
    public bool NotifyNewPosts { get; set; }

    /// <summary>"Activity and banner" (true) or "Activity" only: whether the channel's notifications also pop up.</summary>
    public bool NotifyBanner { get; set; } = true;

    /// <summary>"Include thread replies": every reply in the channel, not only in followed posts.</summary>
    public bool IncludeThreadReplies { get; set; }

    /// <summary>T-524 "Mute": nothing from the channel reaches the person (no new posts, replies, channel, team or tag mentions);
    /// an @mention of them by name still does.</summary>
    public bool Muted { get; set; }

    /// <summary>T-524: notified when a tag they carry is @mentioned in the channel.</summary>
    public bool NotifyTagMentions { get; set; } = true;

    /// <summary>When the person last opened the channel (T-471): posts and replies after it are new to them.</summary>
    public DateTimeOffset? LastVisitedAt { get; set; }

    /// <summary>T-981 "follow all new posts": posts made from this moment on are followed (docs/00 D143); null while off.</summary>
    public DateTimeOffset? FollowNewPostsSince { get; set; }
}

/// <summary>team.post_read_marks: how far a person marked a post read by hand (T-981), for posts followed through their channel's setting:
/// those have no activity entries to mark. Written only when someone marks a post, never per member (docs/00 D143).</summary>
public sealed class PostReadMark : Entity
{
    public Guid PostId { get; set; }

    public Guid ChannelId { get; set; }

    public Guid UserId { get; set; }

    /// <summary>Replies up to this number are read.</summary>
    public long ReadSequence { get; set; }

    /// <summary>A later visit to the channel counts instead.</summary>
    public DateTimeOffset MarkedAt { get; set; }
}

/// <summary>team.post_follows: someone follows (or chose not to follow) a channel post. Microsoft: "You'll automatically
/// follow a thread if you replied in the thread, if you're @mentioned in the thread, or if someone else starts a thread
/// from your original message"; "Follow thread" by hand.</summary>
/// <summary>team.channel_pinned_posts: a post pinned in its channel (T-736), shown in the channel's details.</summary>
public sealed class ChannelPinnedPost : Entity
{
    public Guid TeamId { get; set; }

    public Guid ChannelId { get; set; }

    public Guid PostId { get; set; }

    public Guid PinnedBy { get; set; }

    public DateTimeOffset PinnedAt { get; set; }
}

public sealed class PostFollow : Entity
{
    public Guid PostId { get; set; }

    public Guid ChannelId { get; set; }

    public Guid UserId { get; set; }

    /// <summary>False: the person stopped following; automatic following does not start again.</summary>
    public bool Following { get; set; } = true;
}

public enum ChannelMemberRole
{
    Owner,
    Member,
}

/// <summary>team.channel_members: the people of a private channel (T-071); they must be members of the team.</summary>
public sealed class ChannelMember : Entity
{
    public Guid ChannelId { get; set; }

    public Guid TeamId { get; set; }

    public Guid UserId { get; set; }

    public ChannelMemberRole Role { get; set; } = ChannelMemberRole.Member;

    /// <summary>Set when the person (a stand-in) is in the channel because their team in another organisation is (T-073): the membership
    /// lasts while that share is active and they are in that team.</summary>
    public Guid? ExternalShareId { get; set; }
}

/// <summary>team.tags: a named group of team members to @mention together (T-065).</summary>
public sealed class TeamTag : Entity
{
    public Guid TeamId { get; set; }

    public required string Name { get; set; }

    /// <summary>What the tag is for (T-895), optional.</summary>
    public string? Description { get; set; }
}

/// <summary>team.tag_members: a team member assigned a tag.</summary>
public sealed class TeamTagMember : Entity
{
    public Guid TagId { get; set; }

    public Guid TeamId { get; set; }

    public Guid UserId { get; set; }
}

/// <summary>team.channel_notes: the shared page of a channel's Notes tab (T-084); <c>Version</c> grows with every save.</summary>
public sealed class ChannelNote : Entity
{
    public Guid ChannelId { get; set; }

    public Guid TeamId { get; set; }

    public string Html { get; set; } = "";

    public string Text { get; set; } = "";

    public int Version { get; set; }
}

/// <summary>team.channel_shares: a shared channel (T-072) shared with another team of the organisation; its members read and
/// write the channel. Shares with teams the channel owner does not own need that team's owner to accept (docs/00 D20, later).</summary>
public sealed class ChannelShare : Entity
{
    public Guid ChannelId { get; set; }

    /// <summary>The channel's own (parent) team.</summary>
    public Guid TeamId { get; set; }

    public Guid SharedWithTeamId { get; set; }

    public ChannelShareStatus Status { get; set; }

    /// <summary>Until when the current step (accept, then approve) may be taken; null once active.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    public Guid? InvitedBy { get; set; }
}

/// <summary>team.channel_external_shares: a shared channel shared with a team of another organisation (T-073, docs/00 D92). The host's
/// channel owner invites that team's owner by address; the owner, at home, accepts with one of their teams; a channel owner approves.
/// The team's people are then in the channel as stand-ins, while they are in that team.</summary>
public sealed class ChannelExternalShare : Entity
{
    public Guid ChannelId { get; set; }

    /// <summary>The channel's own (host) team.</summary>
    public Guid TeamId { get; set; }

    /// <summary>The other organisation (its tenant id here).</summary>
    public Guid PartnerTenantId { get; set; }

    /// <summary>The invited team owner's BlueID subject, and name.</summary>
    public required string OwnerSubject { get; set; }

    public required string OwnerName { get; set; }

    /// <summary>The team in the other organisation, once its owner accepts.</summary>
    public Guid? PartnerTeamId { get; set; }

    public string? PartnerTeamName { get; set; }

    public ChannelShareStatus Status { get; set; }

    public DateTimeOffset? ExpiresAt { get; set; }

    public Guid? InvitedBy { get; set; }
}

/// <summary>Microsoft Learn: a team owner accepts an invite within 14 days, then a channel owner approves within 14 days.</summary>
public enum ChannelShareStatus
{
    Active = 0,
    /// <summary>Waiting for an owner of the invited team.</summary>
    Invited = 1,
    /// <summary>Accepted by the invited team; waiting for a channel owner.</summary>
    Accepted = 2,
}

/// <summary>team.templates: a tenant's own team template (T-051), kept by admins. <c>Settings</c> holds team settings and
/// <c>Channels</c> the standard channels a new team gets, both as JSON.</summary>
public sealed class TeamTemplate : Entity
{
    public string Name { get; set; } = "";

    public string? Description { get; set; }

    public TeamVisibility Visibility { get; set; } = TeamVisibility.Private;

    public string Settings { get; set; } = "{}";

    public string Channels { get; set; } = "[]";
}

/// <summary>team.channel_tabs: a website tab of a channel (T-085): a name and an https address opened in a new browser tab.</summary>
public static class ChannelFolderRules
{
    public const int MaxName = 100;

    /// <summary>Folders in one channel's Files tab.</summary>
    public const int MaxFolders = 500;

    /// <summary>A name people can read, without path separators or control characters.</summary>
    public static bool ValidName(string? name) => name is not null && name.Trim().Length is > 0 and <= MaxName && name.Trim() is not ("." or "..")
        && !name.Any(c => char.IsControl(c) || c is '/' or '\\');
}

/// <summary>A folder in a channel's Files tab (T-083: "New → Folder"); folders nest through <see cref="ParentId"/>.</summary>
public sealed class ChannelFolder : Entity
{
    public Guid TeamId { get; set; }

    public Guid ChannelId { get; set; }

    /// <summary>The folder it is in; null at the top of the Files tab.</summary>
    public Guid? ParentId { get; set; }

    public required string Name { get; set; }
}

public sealed class ChannelTab : Entity
{
    public Guid TeamId { get; set; }

    public Guid ChannelId { get; set; }

    public required string Name { get; set; }

    public required string Url { get; set; }

    public int SortOrder { get; set; }

    /// <summary>Set for a tab of one of the organisation's apps (T-086, D87): shown framed at the app's content address, with SSO.</summary>
    public Guid? AppId { get; set; }
}
