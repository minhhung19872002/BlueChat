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

    /// <summary>Set while the team is archived (read only); null otherwise.</summary>
    public DateTimeOffset? ArchivedAt { get; set; }

    /// <summary>jsonb: member and guest permissions, mention and fun settings.</summary>
    public string Settings { get; set; } = "{}";
}

/// <summary>team.team_members. A member who leaves or is removed is soft deleted; joining again adds a new row.</summary>
public sealed class TeamMember : Entity
{
    public Guid TeamId { get; set; }

    public Guid UserId { get; set; }

    public TeamMemberRole Role { get; set; } = TeamMemberRole.Member;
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
}
