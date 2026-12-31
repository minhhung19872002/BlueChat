namespace BlueChat.Domain;

/// <summary>
/// Columns every business table carries (spec §5): id, tenant_id, created/updated at+by, deleted_at (soft delete).
/// Unique indexes are filtered on <c>deleted_at IS NULL</c>.
/// </summary>
public abstract class Entity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid TenantId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid? CreatedBy { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? UpdatedBy { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
}

public enum TenantStatus
{
    Active,
    Suspended,

    /// <summary>BlueID deleted the tenant (contract 7.2, tenant.deleted): no access, its data is being purged.</summary>
    Deleting,
}

/// <summary>tenant.tenants. For this table tenant_id equals id.</summary>
public sealed class Tenant : Entity
{
    public required string Name { get; set; }

    /// <summary>Tenant id in BlueID (the <c>tid</c> claim of access tokens).</summary>
    public required string BlueIdTenantId { get; set; }

    public string Plan { get; set; } = "standard";

    public TenantStatus Status { get; set; } = TenantStatus.Active;

    /// <summary>BCP 47, e.g. "vi" or "en".</summary>
    public string DefaultLocale { get; set; } = "en";

    /// <summary>IANA time zone, e.g. "Asia/Ho_Chi_Minh".</summary>
    public string DefaultTimeZone { get; set; } = "UTC";

    public string DataRegion { get; set; } = "default";

    /// <summary>jsonb: tenant limits (Z6 targets) overriding the platform defaults.</summary>
    public string Limits { get; set; } = "{}";

    /// <summary>"Messaging settings > Priority account chat control" (T-743): on for the organisation; people also need it in their messaging
    /// policy ("The messaging setting and the messaging policy must both be enabled"). Off by default.</summary>
    public bool PriorityChatControl { get; set; }

    /// <summary>Name pronunciation on profile cards (T-751) turned off for the organisation; on unless an administrator turns it off.</summary>
    public bool NamePronunciationOff { get; set; }

    /// <summary>FeedbackSurveyForAnonymousUsers Disabled (T-804): guests without an account get no survey when the meeting ends.</summary>
    public bool GuestSurveysOff { get; set; }

    /// <summary>Meeting invitations' "Email invitation" settings (T-819; Teams admin center > Meetings > Meeting settings): the organisation's
    /// logo, privacy and security page, help page and footer text, "Displayed in meeting invites". All optional.</summary>
    public string? InviteLogoUrl { get; set; }

    public string? InviteLegalUrl { get; set; }

    public string? InviteHelpUrl { get; set; }

    public string? InviteFooter { get; set; }

    /// <summary>ReportMeeting Disabled (T-820): no "Report a concern" in meetings; enabled unless an administrator turns it off.</summary>
    public bool MeetingReportsOff { get; set; }

    /// <summary>Two people sharing their screens at once (T-959) turned off for the organisation; on unless an administrator turns it off.</summary>
    public bool SimultaneousSharingOff { get; set; }

    /// <summary>E-mail to channels (T-754) turned off for the organisation; on unless an administrator turns it off.</summary>
    public bool ChannelEmailOff { get; set; }

    /// <summary>"EnableExternalAccessRestrictionsForChatParticipants" (T-831, off by default): people whose external access policy
    /// does not allow chatting with other organisations cannot be in group chats that have people of another organisation.</summary>
    public bool ExternalChatParticipantRestrictions { get; set; }

    /// <summary>Privacy mode (T-896; Microsoft Learn presence-admins, updated 2026-12-09, read 2026-12-22): "When privacy mode is enabled,
    /// presence is never shared outside your organization, regardless of your external access settings." Off unless turned on.</summary>
    public bool PresencePrivacyMode { get; set; }

    /// <summary>"Block specific users from communicating with people in my organization" (T-899), off unless turned on.</summary>
    public bool BlockExternalUsers { get; set; }

    /// <summary>The e-mail addresses blocked while <see cref="BlockExternalUsers"/> is on, in lower case.</summary>
    public List<string> BlockedExternalUsers { get; set; } = [];

    /// <summary>Team expiration policy (T-741): how many days a team lives without renewal; null when expiration is off (the default).</summary>
    public int? TeamLifetimeDays { get; set; }

    /// <summary>When the expiration policy was turned on: no team expires sooner than 35 days after it.</summary>
    public DateTimeOffset? TeamLifetimeSince { get; set; }

    /// <summary>Who manages the tags of teams (T-895).</summary>
    public TagManagers TagManagers { get; set; }

    /// <summary>"Team owners can change who can manage tags" turned off: <see cref="TagManagers"/> holds in every team.</summary>
    public bool TagManagersFixed { get; set; }
}

/// <summary>Who manages the tags of teams (T-895); the first is Microsoft's default.</summary>
public enum TagManagers
{
    OwnersAndMembers,
    OwnersMembersAndGuests,
    Owners,

    /// <summary>"Not enabled": no tags in the organisation's teams.</summary>
    Disabled,
}

public enum UserStatus
{
    Active,
    Locked,
    Deleted,
}

/// <summary>
/// org.users_cache: read-only copy of a BlueID user (spec §2.1, §5). Filled from validated access-token claims on
/// each sign-in and, once BlueID publishes its directory API (docs/00 Z1, B3), from the directory sync.
/// </summary>
public sealed class UserCache : Entity
{
    /// <summary>Subject in BlueID (<c>sub</c>).</summary>
    public required string BlueIdUserId { get; set; }

    public required string DisplayName { get; set; }

    public string? Email { get; set; }

    /// <summary>The version (etag) of their photo in BlueID (T-968); null without one.</summary>
    public string? AvatarKey { get; set; }

    public UserStatus Status { get; set; } = UserStatus.Active;

    public bool IsGuest { get; set; }

    /// <summary>
    /// A person of another organisation met through external access (docs/00 D88): their own BlueChat tenant. Kept here only so this
    /// organisation's copy of a chat with them has a member; never a member of this organisation (not searched, counted or given policies).
    /// </summary>
    public Guid? ExternalTenantId { get; set; }

    /// <summary>A bot's identity in its personal chats (docs/00 D91); never a member of the organisation.</summary>
    public Guid? BotId { get; set; }

    /// <summary>
    /// An organisation's application managing teams with its own token (role Team.Manage.All, T-215): the name its changes are shown
    /// under; never a member of the organisation.
    /// </summary>
    public string? ApplicationClientId { get; set; }

    public string? Department { get; set; }

    public string? JobTitle { get; set; }

    public Guid? ManagerId { get; set; }

    public DateTimeOffset UpdatedFromBlueIdAt { get; set; }
}

/// <summary>org.user_settings: one JSON document per user (theme, density, language, time zone, …).</summary>
public sealed class UserSettings : Entity
{
    public Guid UserId { get; set; }

    /// <summary>jsonb, validated against <c>UserSettingsDocument</c> in the application layer.</summary>
    public string Settings { get; set; } = "{}";
}

public enum ConversationType
{
    OneOnOne,
    Group,
    Self,
    Meeting,
    ChannelThread,
}

public enum ConversationMemberRole
{
    Owner,
    Member,
    Guest,

    /// <summary>
    /// The audience of a town hall or webinar (BUG-079): in the event's chat only to reach its call — they neither read nor
    /// write the organisers' chat and see only the organisers and presenters among its members.
    /// </summary>
    Audience,
}

public enum MessageKind
{
    Text,
    System,
    Card,
    CallEvent,
    MeetingEvent,
    Poll,
}

public enum MessageImportance
{
    Normal,
    Important,
    Urgent,
}

/// <summary>chat.conversations. Direct and self identifiers make their one-conversation rules enforceable in PostgreSQL.</summary>
public sealed class Conversation : Entity
{
    public ConversationType Type { get; set; }

    public string? Title { get; set; }

    public string? AvatarKey { get; set; }

    /// <summary>Smaller member id of a one-to-one conversation; null for all other types.</summary>
    public Guid? DirectUserOneId { get; set; }

    /// <summary>Larger member id of a one-to-one conversation; null for all other types.</summary>
    public Guid? DirectUserTwoId { get; set; }

    /// <summary>Owner of a self conversation; null for all other types.</summary>
    public Guid? SelfUserId { get; set; }

    /// <summary>The sequence allocated to the next message. Allocation happens only in IMessageStore.</summary>
    public long NextSequence { get; set; } = 1;

    /// <summary>The change number given to the next created, edited, deleted or reacted-to message. Clients that miss a
    /// realtime event catch up by asking for changes after the last number they hold.</summary>
    public long NextChangeSequence { get; set; } = 1;

    public DateTimeOffset? LastMessageAt { get; set; }

    /// <summary>An external chat (docs/00 D88): the same id on each organisation's own copy of it; null for every other chat.</summary>
    public Guid? FederationId { get; set; }

    /// <summary>Started while the organisation supervises chats (T-673): its people's chat permission roles apply to who joins and leaves it.</summary>
    public bool Supervised { get; set; }

    /// <summary>Team of a channel post (<see cref="ConversationType.ChannelThread"/>); null for all other types.</summary>
    public Guid? TeamId { get; set; }

    /// <summary>Channel of a channel post; null for all other types. Message 1 of the post is the post itself, the rest
    /// are replies (docs/00 D19).</summary>
    public Guid? ChannelId { get; set; }

    /// <summary>A channel announcement's banner colour (T-079); null for an ordinary post. The headline is <see cref="Title"/>.</summary>
    public string? AnnouncementColor { get; set; }

    /// <summary>An announcement's uploaded banner image (T-079), a file of the post; shown instead of the colour.</summary>
    public Guid? AnnouncementImageId { get; set; }

    /// <summary>Only the writer of this channel post and the channel's moderators may reply (T-987); chosen when it is posted.</summary>
    public bool RepliesLimited { get; set; }

    /// <summary>A channel message that is also a reply in this thread ("Thread and channel", T-078): it leads back there.</summary>
    public Guid? RepliedInPostId { get; set; }

    /// <summary>A group chat's join link (T-642): people of the organisation who open it join the chat; null while "Allow join via link"
    /// is off. Turning it off and on again makes a new one.</summary>
    public string? JoinLinkToken { get; set; }

    /// <summary>The posts of one cross-post share this (T-080): its channels are added and removed by editing.</summary>
    public Guid? CrossPostId { get; set; }
}

/// <summary>chat.conversation_members. A member that left remains for history and audit but cannot read or send.</summary>
public sealed class ConversationMember : Entity
{
    public Guid ConversationId { get; set; }

    public Guid UserId { get; set; }

    public ConversationMemberRole Role { get; set; } = ConversationMemberRole.Member;

    public DateTimeOffset JoinedAt { get; set; }

    /// <summary>First sequence this member may read; zero means the complete history.</summary>
    public long HistoryFromSequence { get; set; }

    public long LastReadSequence { get; set; }

    /// <summary>The read position others may see as read receipts. It only moves while this member has receipts on, so
    /// reading done with receipts off is never revealed later.</summary>
    public long VisibleReadSequence { get; set; }

    public long LastDeliveredSequence { get; set; }

    public DateTimeOffset? LeftAt { get; set; }

    /// <summary>Last sequence a member that left or was removed may still read; null while the member is active.</summary>
    public long? HistoryToSequence { get; set; }

    /// <summary>Position among this member's pinned chats (ascending); null when not pinned.</summary>
    public int? PinnedOrder { get; set; }

    /// <summary>Hidden from this member's chat list until someone posts a new message.</summary>
    public bool Hidden { get; set; }

    /// <summary>Notifications are muted until this time (<see cref="DateTimeOffset.MaxValue"/> for no end).</summary>
    public DateTimeOffset? MutedUntil { get; set; }

    /// <summary>Set by "mark as unread"; cleared when the member next reads the chat.</summary>
    public bool MarkedUnread { get; set; }

    /// <summary>A meeting chat muted (1), or muted and hidden (2), because of the person's answer to the meeting (T-550); cleared once they
    /// send a message, join the call, or (hidden) are @mentioned.</summary>
    public int RsvpMuted { get; set; }

    /// <summary>Someone a meeting was forwarded to (T-553) keeps its chat only until the meeting (or the series) ends.</summary>
    public DateTimeOffset? AccessEndsAt { get; set; }

    /// <summary>Brought into a meeting that was going on (T-554): in its chat only until that call ends.</summary>
    public bool UntilCallEnds { get; set; }

    /// <summary>In a chat someone of another organisation started (T-239, D88): a message request until accepted, or blocked.</summary>
    public ExternalChatState ExternalState { get; set; }

    /// <summary>The message request may be someone posing as this organisation or one of its people (T-330, D116): shown as high risk.</summary>
    public bool ImpersonationSuspected { get; set; }
}

/// <summary>A person's answer to a chat started by someone of another organisation (T-239): Microsoft Support "Accept or block a
/// message request in a one-on-one chat".</summary>
public enum ExternalChatState
{
    None,
    /// <summary>A message request: its messages are shown, but the person answers only once they accept.</summary>
    Pending,
    /// <summary>"They can't send you messages in Teams. They also can't view your status."</summary>
    Blocked,
}

/// <summary>chat.messages. CreatedAt is the server-assigned send time; clients never supply an ordering timestamp.</summary>
public sealed class ChatMessage : Entity
{
    public Guid ConversationId { get; set; }

    public long Sequence { get; set; }

    public Guid SenderId { get; set; }

    /// <summary>UUID generated once by the client; unique per sender for idempotent resend after a disconnect.</summary>
    public Guid ClientMessageId { get; set; }

    public MessageKind Kind { get; set; } = MessageKind.Text;

    /// <summary>Safe HTML generated on the server from the restricted plain-text Phase 2 input.</summary>
    public required string BodyHtml { get; set; }

    public required string BodyText { get; set; }

    public MessageImportance Importance { get; set; } = MessageImportance.Normal;

    /// <summary>jsonb for <see cref="MessageKind.System"/> rows: the event and the user ids it refers to. Clients render
    /// it in the reader's language, so no display text is stored.</summary>
    public string? EventData { get; set; }

    public DateTimeOffset? EditedAt { get; set; }

    /// <summary>Conversation change number of the latest create, edit, delete, restore or reaction of this message.</summary>
    public long ChangeSequence { get; set; }

    /// <summary>jsonb: the people (or everyone) named with @ in the body, as validated when the message was stored.</summary>
    public string? Mentions { get; set; }

    /// <summary>The message in the same conversation this one answers; shown as a live quote.</summary>
    public Guid? ReplyToMessageId { get; set; }

    /// <summary>jsonb: copies of up to five forwarded messages, taken when forwarding, because readers of this
    /// conversation may not be allowed to read the source conversation.</summary>
    public string? ForwardedFrom { get; set; }

    /// <summary>jsonb: an Adaptive Card (the checked subset, docs/00 D48) shown with the message.</summary>
    public string? Card { get; set; }

    /// <summary>The app the sender used (an incoming webhook's name, T-210): shown as "via …".</summary>
    public string? Via { get; set; }

    /// <summary>The app named in <see cref="Via"/> wrote this itself (an outgoing webhook's answer, a bot's message in a channel,
    /// T-211): stored under the person who added the app, shown as the app's, and not theirs to edit or delete.</summary>
    public bool ByApp { get; set; }

    /// <summary>Written in a meeting's chat by someone without an account (T-1001): the name they gave. <see cref="SenderId"/> is then
    /// their pass's id, not a person of the directory.</summary>
    public string? GuestName { get; set; }

    /// <summary>Removed by a retention policy (T-250): body, card and versions are gone for good; readers no longer see it.</summary>
    public DateTimeOffset? PurgedAt { get; set; }
}

[Flags]
public enum RetentionLocations
{
    None = 0,

    /// <summary>One-to-one, group and meeting chats.</summary>
    Chats = 1,

    /// <summary>Posts and replies in channels (standard, private and shared).</summary>
    ChannelMessages = 2,

    /// <summary>Files shared in chats (in Microsoft 365 they live in the sender's OneDrive, a location of its own).</summary>
    ChatFiles = 4,

    /// <summary>Files shared in channels (in Microsoft 365 the team's SharePoint site).</summary>
    ChannelFiles = 8,
}

public enum RetentionAction
{
    /// <summary>Kept for the period even if people delete them (nothing is purged before it ends).</summary>
    Retain,

    /// <summary>Removed when older than the period.</summary>
    Delete,

    /// <summary>Kept for the period, then removed.</summary>
    RetainThenDelete,
}

/// <summary>compliance.retention_policies (T-250, docs/00 D57): what happens to messages of some locations after a period.</summary>
public sealed class RetentionPolicy : Entity
{
    public required string Name { get; set; }

    public RetentionLocations Locations { get; set; }

    public RetentionAction Action { get; set; }

    /// <summary>Counted from the message's creation.</summary>
    public int Days { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>jsonb: the people whose chats the policy covers; with <see cref="TeamIds"/> both empty it covers everyone (T-250,
    /// Purview's static scope "included users").</summary>
    public string UserIds { get; set; } = "[]";

    /// <summary>jsonb: the teams whose channel messages the policy covers.</summary>
    public string TeamIds { get; set; } = "[]";
}

/// <summary>compliance.segments (T-253, docs/00 D59): a named group of people information barriers refer to.</summary>
public sealed class Segment : Entity
{
    public required string Name { get; set; }

    /// <summary>jsonb: its people.</summary>
    public string UserIds { get; set; } = "[]";
}

/// <summary>compliance.barriers (T-253): people of the two segments cannot find, chat with or call each other (both ways).</summary>
public sealed class InformationBarrier : Entity
{
    public Guid SegmentA { get; set; }

    public Guid SegmentB { get; set; }
}

[Flags]
public enum SensitiveInfoTypes
{
    None = 0,

    /// <summary>13–19 digits (spaces or dashes allowed) passing the Luhn check.</summary>
    CreditCard = 1,

    /// <summary>Vietnamese citizen identity number (CCCD): 12 digits, starting with a province code 001–096.</summary>
    VnCitizenId = 2,

    /// <summary>International bank account number: country letters, two check digits, then 11–30 letters or digits (groups of four
    /// may be spaced), passing the ISO 13616 check (mod 97 = 1). Microsoft's IBAN type needs the pattern and the checksum.</summary>
    Iban = 4,
}

/// <summary>compliance.dlp_policies (T-254, docs/00 D59): messages with these kinds of data or words are blocked before they are posted.</summary>
public sealed class DlpPolicy : Entity
{
    public required string Name { get; set; }

    public SensitiveInfoTypes Types { get; set; }

    /// <summary>jsonb: words or phrases that also count (matched as whole words, accents and case aside).</summary>
    public string Keywords { get; set; } = "[]";

    public RetentionLocations Locations { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>People may still send after giving a reason (Purview's "override with business justification"); each override
    /// is audited (T-254).</summary>
    public bool AllowOverride { get; set; }
}

/// <summary>
/// compliance.legal_holds (T-251, docs/00 D57): people and teams whose messages nothing may remove for good while the hold
/// is on — chats any held person is or was in, channels of a held team.
/// </summary>
public sealed class LegalHold : Entity
{
    public required string Name { get; set; }

    /// <summary>jsonb: held people.</summary>
    public string UserIds { get; set; } = "[]";

    /// <summary>jsonb: held teams.</summary>
    public string TeamIds { get; set; } = "[]";

    public DateTimeOffset? ReleasedAt { get; set; }
}

/// <summary>
/// team.outgoing_webhooks (T-211, docs/00 D50): a service called when someone @mentions the webhook's name in a standard
/// channel of its team; its answer is posted in the same thread. The HMAC key is kept sealed (Data Protection).
/// </summary>
public sealed class OutgoingWebhook : Entity
{
    public Guid TeamId { get; set; }

    public required string Name { get; set; }

    public string? Description { get; set; }

    public required string CallbackUrl { get; set; }

    public required string SealedKey { get; set; }
}

public enum OutgoingWebhookCallStatus
{
    Pending,
    Done,
    Failed,
}

/// <summary>chat.outgoing_webhook_calls: one mention to deliver to one outgoing webhook (sent once, like Teams: no retries).</summary>
public sealed class OutgoingWebhookCall : Entity
{
    public Guid WebhookId { get; set; }

    public Guid MessageId { get; set; }

    public Guid PostId { get; set; }

    public OutgoingWebhookCallStatus Status { get; set; } = OutgoingWebhookCallStatus.Pending;

    public string? Error { get; set; }
}

/// <summary>
/// chat.incoming_webhooks (T-210, docs/00 D48): a secret URL that posts into one chat or channel on behalf of its owner, as
/// Teams' Workflows webhooks do. Only the SHA-256 of the secret is kept.
/// </summary>
public sealed class IncomingWebhook : Entity
{
    public required string Name { get; set; }

    public Guid OwnerId { get; set; }

    /// <summary>A chat, or null for a channel.</summary>
    public Guid? ConversationId { get; set; }

    public Guid? TeamId { get; set; }

    public Guid? ChannelId { get; set; }

    public required byte[] SecretHash { get; set; }

    public bool Enabled { get; set; } = true;

    public DateTimeOffset? LastUsedAt { get; set; }
}

/// <summary>What starts a workflow.</summary>
public enum WorkflowStart
{
    Schedule,
    /// <summary>Someone reacts to a message there with the chosen emoji (T-912).</summary>
    Reaction,
    /// <summary>A new message there has one of the chosen words (T-913).</summary>
    Keyword,
    /// <summary>Its owner runs it on a message, in any chat or channel (T-914).</summary>
    Message,
}

/// <summary>chat.workflow_runs (T-912): a reaction, or a message with a keyword (T-913), that started a workflow. Unique per workflow, message
/// and person (nobody when it runs once a message), so taking a reaction away and adding it again starts nothing.</summary>
public sealed class WorkflowRun : Entity
{
    public Guid WorkflowId { get; set; }

    /// <summary>The chat, or the channel post, holding the message.</summary>
    public Guid ConversationId { get; set; }

    public Guid MessageId { get; set; }

    public Guid ReactorId { get; set; }

    public DateTimeOffset? RanAt { get; set; }
}

/// <summary>chat.workflows (T-911): a message posted into one chat or channel, as its owner, on a schedule or after a reaction.</summary>
public sealed class Workflow : Entity
{
    public required string Name { get; set; }

    public Guid OwnerId { get; set; }

    /// <summary>A chat, or null for a channel.</summary>
    public Guid? ConversationId { get; set; }

    public Guid? TeamId { get; set; }

    public Guid? ChannelId { get; set; }

    public required string Text { get; set; }

    /// <summary>Bit 0 = Monday … bit 6 = Sunday; 0 when it runs on a day of the month.</summary>
    public int Weekdays { get; set; }

    /// <summary>1–31; the last day of a shorter month.</summary>
    public int? DayOfMonth { get; set; }

    public int MinuteOfDay { get; set; }

    public required string TimeZone { get; set; }

    public WorkflowStart Start { get; set; }

    /// <summary>The reaction that starts it (an emoji or a custom emoji's key).</summary>
    public string? Emoji { get; set; }

    /// <summary>The words a new message is looked through for, separated by commas.</summary>
    public string? Keywords { get; set; }

    /// <summary>Only the first such reaction to a message; otherwise once for each person.</summary>
    public bool FirstOnly { get; set; }

    /// <summary>Who else may see, change, turn off and delete it (T-916). It posts as its owner: who saved it last.</summary>
    public List<Guid> CoOwnerIds { get; set; } = [];

    /// <summary>Anyone's reaction or message, not only the owner's.</summary>
    public bool Anyone { get; set; }

    /// <summary>Where the message reacted to is forwarded (a chat, or a channel); null: the text answers it where it is.</summary>
    public Guid? ForwardConversationId { get; set; }

    public Guid? ForwardTeamId { get; set; }

    public Guid? ForwardChannelId { get; set; }

    public bool Enabled { get; set; } = true;

    public DateTimeOffset NextRunAt { get; set; }

    /// <summary>Set while a run waits to be tried again after an outage.</summary>
    public DateTimeOffset? RetryAt { get; set; }

    public DateTimeOffset? LastRunAt { get; set; }

    /// <summary>Refused runs in a row.</summary>
    public int FailureCount { get; set; }
}

/// <summary>chat.tabs: a website tab added to a chat (T-043, docs/00 D31): it opens its page in a new browser tab; or a tab of one of
/// the organisation's apps (T-086, D87), framed in the chat like a channel's.</summary>
public sealed class ChatTab : Entity
{
    public Guid ConversationId { get; set; }

    public required string Name { get; set; }

    public required string Url { get; set; }

    public int SortOrder { get; set; }

    /// <summary>Set for a tab of one of the organisation's apps: shown framed at the app's content address, with SSO.</summary>
    public Guid? AppId { get; set; }
}

/// <summary>chat.chat_notes: the page the people of a group chat write together (T-1023); <c>Version</c> grows with every save.</summary>
public sealed class ChatNote : Entity
{
    public Guid ConversationId { get; set; }

    public string Html { get; set; } = "";

    public string Text { get; set; } = "";

    public int Version { get; set; }
}

/// <summary>chat.pins: the one message pinned for everyone in a chat. Unpinning or replacing soft-deletes the row.</summary>
public sealed class MessagePin : Entity
{
    public Guid ConversationId { get; set; }

    public Guid MessageId { get; set; }
}

/// <summary>chat.drafts: the unsent text of one person in one chat, kept across devices. Sending or clearing it
/// soft-deletes the row.</summary>
public sealed class Draft : Entity
{
    public Guid UserId { get; set; }

    public Guid ConversationId { get; set; }

    /// <summary>jsonb: text, the message it replies to and the chosen importance.</summary>
    public string Body { get; set; } = "{}";
}

/// <summary>What someone has written in a channel and not sent (T-943): one per person and place.</summary>
public sealed class ChannelDraft : Entity
{
    public Guid UserId { get; set; }

    public Guid ChannelId { get; set; }

    /// <summary>The post it replies to; <see cref="Guid.Empty"/> for a new post.</summary>
    public Guid PostId { get; set; }

    /// <summary>jsonb: subject, text, attached files and what else was chosen for the post.</summary>
    public string Body { get; set; } = "{}";
}

public enum ScheduledMessageStatus
{
    Pending,
    Sent,
    Failed,
    Cancelled,
}

/// <summary>chat.scheduled_messages: a message its sender asked to be sent later. Only the sender sees it before it is
/// sent. <c>ClientMessageId</c> is fixed when scheduling, so a send retried after a crash cannot create a second message.</summary>
public sealed class ScheduledMessage : Entity
{
    /// <summary>The chat it goes to. For a channel (T-986): the post it replies to, or the channel itself for a new post.</summary>
    public Guid ConversationId { get; set; }

    /// <summary>The channel of a scheduled post or reply (T-986) and the team it lives in; null for a chat message.</summary>
    public Guid? ChannelId { get; set; }

    public Guid? TeamId { get; set; }

    public Guid SenderId { get; set; }

    public Guid ClientMessageId { get; set; } = Guid.CreateVersion7();

    /// <summary>jsonb: text, importance and the message it replies to.</summary>
    public string Draft { get; set; } = "{}";

    public DateTimeOffset SendAt { get; set; }

    public ScheduledMessageStatus Status { get; set; } = ScheduledMessageStatus.Pending;

    public Guid? SentMessageId { get; set; }

    /// <summary>Error code when sending failed (for example the sender left the chat).</summary>
    public string? FailureCode { get; set; }
}

/// <summary>chat.urgent_notifications: the reminders still due for one recipient of an urgent message. Finished rows
/// are soft-deleted.</summary>
public sealed class UrgentNotification : Entity
{
    public Guid MessageId { get; set; }

    public Guid ConversationId { get; set; }

    public long Sequence { get; set; }

    public Guid RecipientId { get; set; }

    public DateTimeOffset NextAt { get; set; }

    public int Remaining { get; set; }
}

public enum LinkPreviewStatus
{
    Ok,
    /// <summary>Not fetched: the address is not public, not http(s) on port 80/443, or not an HTML page.</summary>
    Refused,
    Failed,
}

/// <summary>chat.link_previews: what the server read from a public web page, cached per tenant by URL hash, with a copy of
/// its preview image in BlueChat's store.</summary>
public sealed class LinkPreview : Entity
{
    /// <summary>Lower-case hex SHA-256 of the URL.</summary>
    public required string UrlHash { get; set; }

    public required string Url { get; set; }

    public string? Title { get; set; }

    public string? Description { get; set; }

    public string? SiteName { get; set; }

    public string? ImageUrl { get; set; }

    /// <summary>Object key of the copy of the preview image in BlueChat's own store; viewers load it from BlueChat, never
    /// from the third-party site.</summary>
    public string? ImageKey { get; set; }

    public string? ImageContentType { get; set; }

    /// <summary>PostgreSQL <c>xmin</c>, the concurrency token of a refresh.</summary>
    public uint Version { get; set; }

    public LinkPreviewStatus Status { get; set; }

    public DateTimeOffset FetchedAt { get; set; }
}

/// <summary>chat.sections: a person's own named group in the chat list (T-014).</summary>
public sealed class ChatSection : Entity
{
    public Guid UserId { get; set; }

    public required string Name { get; set; }

    public int SortOrder { get; set; }
}

/// <summary>chat.section_items: a chat placed in one of the person's sections; a chat is in at most one section per
/// person ("Move to"). Channels join in Phase 3.</summary>
public sealed class ChatSectionItem : Entity
{
    public Guid SectionId { get; set; }

    public Guid UserId { get; set; }

    public Guid ConversationId { get; set; }

    public int SortOrder { get; set; }
}

public enum FileStatus
{
    Uploading,
    Ready,
    /// <summary>Refused by the inspection (a program or script); the stored bytes are deleted.</summary>
    Blocked,
    /// <summary>Deleted for people while a legal hold covered it (BUG-341): the bytes stay in the store until the hold is over.</summary>
    Kept,
}

/// <summary>files.files: a file uploaded into a conversation. While <see cref="FileStatus.Uploading"/>, the upload state
/// (S3 multipart id, received bytes, finished parts) lives on the row so any API node can continue a resumed upload.</summary>
public sealed class FileItem : Entity
{
    public Guid ConversationId { get; set; }

    /// <summary>A file uploaded for a channel post (T-083). Until it is sent, <see cref="ConversationId"/> holds the channel id;
    /// sending binds it to the post's conversation. Readers are the channel's readers.</summary>
    public Guid? ChannelId { get; set; }

    /// <summary>When the file was put straight into its channel's Files tab, without a post (T-083: "upload files … directly to the
    /// Files tab"). Such a file keeps the channel id as its <see cref="ConversationId"/> and is read by the channel's readers.</summary>
    public DateTimeOffset? LibraryAt { get; set; }

    /// <summary>The Files tab folder a file put straight into the tab is in (<see cref="ChannelFolder"/>); null at the top.</summary>
    public Guid? FolderId { get; set; }

    public Guid UploadedBy { get; set; }

    public required string Name { get; set; }

    public long Size { get; set; }

    /// <summary>Detected from the bytes once the upload is complete.</summary>
    public string ContentType { get; set; } = "application/octet-stream";

    public bool Inline { get; set; }

    public string? Sha256 { get; set; }

    public required string ObjectKey { get; set; }

    public FileStatus Status { get; set; } = FileStatus.Uploading;

    public string? UploadId { get; set; }

    public long ReceivedBytes { get; set; }

    /// <summary>jsonb: finished multipart parts (number, ETag).</summary>
    public string Parts { get; set; } = "[]";

    /// <summary>Bytes received after the last full part, kept as a separate object until the next part is full.</summary>
    public int TailLength { get; set; }

    /// <summary>T-122: the number of the content this row holds. A file starts at 1; each new version adds one.</summary>
    public int Version { get; set; } = 1;

    /// <summary>T-122: set on a row that keeps an earlier version of another file (that file's id). Such a row is read through
    /// the file it belongs to and is never listed on its own.</summary>
    public Guid? VersionOf { get; set; }

    /// <summary>T-122: who put this content in (null: <see cref="UploadedBy"/>), and when (null: <see cref="Entity.CreatedAt"/>).</summary>
    public Guid? VersionBy { get; set; }

    public DateTimeOffset? VersionAt { get; set; }

    /// <summary>T-707: an image's alternative text, at most <c>240</c> characters, set by the uploader while composing or after sending.</summary>
    public string? AltText { get; set; }

    /// <summary>T-924: a small picture of the image or video is kept beside the content, made by the app that uploaded it.</summary>
    public bool HasPreview { get; set; }

    public string PreviewKey => $"{ObjectKey}.preview";
}

/// <summary>files.file_opens: when a person last opened a file (T-708), for "the list of recently opened files" when attaching.</summary>
public sealed class FileOpen : Entity
{
    public Guid UserId { get; set; }

    public Guid FileId { get; set; }

    public DateTimeOffset OpenedAt { get; set; }
}

/// <summary>files.file_favorites: a file a person marked as a favourite (T-735), for the Files screen's Favorites.</summary>
public sealed class FileFavorite : Entity
{
    public Guid UserId { get; set; }

    public Guid FileId { get; set; }

    public DateTimeOffset AddedAt { get; set; }
}

/// <summary>chat.attachments: a file sent with a message.</summary>
public sealed class MessageAttachment : Entity
{
    public Guid MessageId { get; set; }

    public Guid FileId { get; set; }

    public Guid ConversationId { get; set; }

    public int SortOrder { get; set; }
}

/// <summary>chat.saved_messages: a person's bookmark of a message they can read.</summary>
public sealed class SavedMessage : Entity
{
    public Guid UserId { get; set; }

    public Guid ConversationId { get; set; }

    public Guid MessageId { get; set; }
}

/// <summary>
/// chat.message_reminders: a person's own reminder about a chat or channel message (T-046). Private to that person: nobody else sees or
/// is told of it. Due at <see cref="DueAt"/>; told once (<see cref="NotifiedAt"/>); kept as completed when marked so.
/// </summary>
public sealed class MessageReminder : Entity
{
    public Guid UserId { get; set; }

    public Guid ConversationId { get; set; }

    public Guid MessageId { get; set; }

    public DateTimeOffset DueAt { get; set; }

    public DateTimeOffset? NotifiedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>Why a person reported a message (T-324).</summary>
public enum MessageReportReason
{
    Spam = 0,
    Phishing = 1,
    Harmful = 2,
    Other = 3,
}

public enum MessageReportStatus
{
    Open = 0,
    /// <summary>Looked at; nothing wrong with the message.</summary>
    Dismissed = 1,
    /// <summary>Looked at and acted on (the note says how).</summary>
    Actioned = 2,
}

public static class MessageReportRules
{
    /// <summary>The reporter's note and the reviewer's note.</summary>
    public const int MaxNote = 500;

    /// <summary>Participants one meeting report may name (T-820).</summary>
    public const int MaxReported = 20;

    /// <summary>How much of the message text is copied into the report.</summary>
    public const int MaxText = 4000;
}

/// <summary>What a security detection caught (T-525).</summary>
public enum SecurityDetectionKind
{
    /// <summary>A file of a type the organisation blocks (T-493) was refused.</summary>
    BlockedFileType,
    /// <summary>A message request from another organisation looked like someone posing as this one or its people (T-330).</summary>
    ExternalImpersonation,
    /// <summary>A meeting guest looked automated and was held in the lobby (T-515).</summary>
    SuspectedBot,
    /// <summary>A meeting guest looked automated and was refused (T-515).</summary>
    BlockedBot,
}

public static class SecurityDetectionRules
{
    public const int MaxSubject = 300;
    public const int MaxDetail = 500;
}

/// <summary>chat.praises (T-537): praise someone sent to people in a chat or channel, kept for each one's praise history.</summary>
public sealed class Praise : Entity
{
    public Guid SenderId { get; set; }

    public List<Guid> RecipientIds { get; set; } = [];

    /// <summary>One of BlueChat's badges (PraiseBadges in the application layer).</summary>
    public required string Badge { get; set; }

    public string? Note { get; set; }

    /// <summary>The message that carries it: in a chat, or a channel post.</summary>
    public Guid ConversationId { get; set; }

    public Guid MessageId { get; set; }

    public Guid? TeamId { get; set; }

    public Guid? ChannelId { get; set; }
}

/// <summary>chat.security_detections (T-525): one row per thing a protection caught, for the administrators' detections report.</summary>
public sealed class SecurityDetection : Entity
{
    public SecurityDetectionKind Kind { get; set; }

    /// <summary>The person of this organisation it concerns: who sent the file, or who got the message request.</summary>
    public Guid? UserId { get; set; }

    /// <summary>The file name, the outside sender's name or the guest's name.</summary>
    public required string Subject { get; set; }

    /// <summary>The outside sender's e-mail or the guest's browser.</summary>
    public string? Detail { get; set; }

    public Guid? ConversationId { get; set; }

    public Guid? CallId { get; set; }

    public static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}

/// <summary>chat.message_reports: a message a reader flagged as suspicious, for the compliance officers to review (T-324). The text is
/// copied when reported, so the review sees what was reported even if the message changes later.</summary>
public sealed class MessageReport : Entity
{
    public Guid ReporterId { get; set; }

    public Guid ConversationId { get; set; }

    /// <summary>The reported message; null when a call is reported.</summary>
    public Guid? MessageId { get; set; }

    /// <summary>The reported call (T-328); null when a message is reported.</summary>
    public Guid? CallId { get; set; }

    /// <summary>Who sent the message, or who started the call.</summary>
    public Guid? SenderId { get; set; }

    public MessageReportReason Reason { get; set; }

    public string? Note { get; set; }

    public required string Text { get; set; }

    public MessageReportStatus Status { get; set; }

    public Guid? ReviewedBy { get; set; }

    public DateTimeOffset? ReviewedAt { get; set; }

    public string? ReviewNote { get; set; }

    /// <summary>The participants a meeting's report names (T-820, "Report participants (optional)").</summary>
    public List<Guid> ReportedUserIds { get; set; } = [];
}

/// <summary>chat.message_versions: every earlier body of an edited message, kept for compliance; members only see the
/// current body and the edited mark. <c>CreatedAt</c>/<c>CreatedBy</c> say when and by whom it was replaced.</summary>
public sealed class MessageVersion : Entity
{
    public Guid MessageId { get; set; }

    public int Version { get; set; }

    public required string BodyHtml { get; set; }

    public required string BodyText { get; set; }
}

/// <summary>chat.reactions. Removing a reaction soft-deletes the row, so the same emoji can be added again.</summary>
public sealed class Reaction : Entity
{
    public Guid MessageId { get; set; }

    public Guid ConversationId { get; set; }

    public Guid UserId { get; set; }

    public required string Emoji { get; set; }
}

public enum PolicyType
{
    Messaging,
    Meeting,
    Calling,
    LiveEvents,
    AppPermission,
    AppSetup,
    Guest,
    ExternalAccess,
    Teams,
    Update,
}

/// <summary>The kind of BlueChat client a person used (T-241, device usage): the Windows app, a browser on a computer, a phone.</summary>
public enum ClientPlatform
{
    Windows,
    Web,
    Android,
    Ios,
}

/// <summary>admin.device_activity: that a person was active in a kind of client on a day (UTC), once per day and kind.</summary>
public sealed class DeviceActivity : Entity
{
    public Guid UserId { get; set; }

    public DateOnly Day { get; set; }

    public ClientPlatform Platform { get; set; }
}

/// <summary>admin.network_sites: one network of the tenant's building data (T-242, docs/00 D53), uploaded by an admin, so call
/// quality can be read by building.</summary>
public sealed class NetworkSite : Entity
{
    /// <summary>The network's first address, IPv4 or IPv6.</summary>
    public string NetworkIp { get; set; } = "";

    /// <summary>Prefix length (the file's NetworkRange).</summary>
    public int NetworkRange { get; set; }

    public string NetworkName { get; set; } = "";

    public string BuildingName { get; set; } = "";

    public string? City { get; set; }

    public string? Country { get; set; }

    /// <summary>Inside the organisation's network (as opposed to a home or public one).</summary>
    public bool InsideCorp { get; set; }

    /// <summary>The egress address the network reaches the internet through, when known.</summary>
    public string? PublicIp { get; set; }
}

/// <summary>admin.policies: a named set of settings of one type. Each type has at most one tenant default; users
/// without an assignment get the default, and without a default the platform values in code apply.</summary>
public sealed class Policy : Entity
{
    public PolicyType Type { get; set; }

    public required string Name { get; set; }

    public bool IsDefault { get; set; }

    /// <summary>jsonb: only the keys that differ from the platform values.</summary>
    public string Settings { get; set; } = "{}";
}

/// <summary>admin.policy_assignments: a policy assigned directly to a user; it wins over group assignments (D86).</summary>
public sealed class PolicyAssignment : Entity
{
    public Guid PolicyId { get; set; }

    public Guid UserId { get; set; }

    public PolicyType Type { get; set; }
}

/// <summary>
/// admin.apps: a tab app the organisation's admins added (T-213, D87), like a custom app in Teams. Its page is framed in a tab and
/// asks BlueChat for the person's token through the tab bridge; BlueChat trades it at BlueID for <c>api://{BlueIdClientId}</c>
/// (contract 9.1), which the app's BlueID registration pre-authorizes for BlueChat.
/// </summary>
public sealed class TenantApp : Entity
{
    public required string Name { get; set; }

    public string? Description { get; set; }

    /// <summary>The app's BlueID client id: its API is <c>api://{BlueIdClientId}</c>.</summary>
    public required string BlueIdClientId { get; set; }

    /// <summary>The https page shown in the tab.</summary>
    public required string ContentUrl { get; set; }

    /// <summary>Hosts the tab may load and talk to BlueChat from (exact, or <c>*.</c> for one label), besides the content's own host.</summary>
    public List<string> ValidDomains { get; set; } = [];

    /// <summary>Off: the app cannot be added and its tabs neither show nor get tokens (the organisation-wide block).</summary>
    public bool Enabled { get; set; } = true;
}

public enum AppSubmissionStatus
{
    Pending,
    Published,
    Rejected,
}

/// <summary>
/// admin.app_submissions: a custom app a person sent for the organisation's approval (T-214, docs/00 D87), new or an update of a
/// published app. Nothing of it is used until an admin publishes it; a rejected update leaves the published app as it was.
/// </summary>
public sealed class AppSubmission : Entity
{
    /// <summary>The published app this updates; null for a new app.</summary>
    public Guid? AppId { get; set; }

    public Guid SubmittedBy { get; set; }

    public required string Name { get; set; }

    public string? Description { get; set; }

    public required string BlueIdClientId { get; set; }

    public required string ContentUrl { get; set; }

    public List<string> ValidDomains { get; set; } = [];

    public AppSubmissionStatus Status { get; set; }

    public Guid? DecidedBy { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>The admin's reason, when rejected.</summary>
    public string? Reason { get; set; }
}

/// <summary>admin.policy_group_assignments: a policy assigned to a directory group (T-238, D86). Per type the group with the
/// lowest <see cref="Rank"/> (1 = highest) that a person directly belongs to gives their policy, unless one is assigned to them.</summary>
public sealed class PolicyGroupAssignment : Entity
{
    public Guid PolicyId { get; set; }

    public Guid GroupId { get; set; }

    public PolicyType Type { get; set; }

    public int Rank { get; set; }
}

/// <summary>org.directory_groups: a group of the organisation's BlueID directory (groups/delta, contract 8.5).</summary>
public sealed class DirectoryGroup : Entity
{
    public required string BlueIdGroupId { get; set; }

    public required string DisplayName { get; set; }

    public string? Mail { get; set; }

    /// <summary>BlueID's kind of group (SECURITY, DISTRIBUTION, COLLABORATION…); kinds BlueChat does not know are kept as they are.</summary>
    public string? Type { get; set; }

    /// <summary>PUBLIC or PRIVATE.</summary>
    public string? Visibility { get; set; }

    /// <summary>Who owns a collaboration group (docs/00 D156); not read for other kinds.</summary>
    public List<Guid> OwnerIds { get; set; } = [];

    /// <summary>When <see cref="OwnerIds"/> was read; null while the group changed since.</summary>
    public DateTimeOffset? OwnersReadAt { get; set; }

    /// <summary>Whether guests in a collaboration group may see what is in it (contract 1.89; docs/00 D157).</summary>
    public bool GuestAccess { get; set; } = true;
}

/// <summary>org.directory_group_members: a person who is a direct member of a directory group (nested groups are not
/// followed, as in Teams' group policy assignment).</summary>
public sealed class DirectoryGroupMember : Entity
{
    public Guid GroupId { get; set; }

    public Guid UserId { get; set; }
}

/// <summary>Built-in administrative roles of BlueChat (spec §7.2). Permissions per role are defined in code.</summary>
public enum AdminRole
{
    TenantAdmin,
    ComplianceOfficer,
    PlatformAdmin,
}

/// <summary>admin.role_assignments: which user holds which BlueChat admin role in a tenant.</summary>
public sealed class RoleAssignment : Entity
{
    public Guid UserId { get; set; }

    public AdminRole Role { get; set; }
}

/// <summary>admin.custom_roles (T-527): a role the organisation's administrators made from chosen permissions.</summary>
public sealed class CustomAdminRole : Entity
{
    public const int MaxName = 64;
    public const int MaxDescription = 300;

    public required string Name { get; set; }

    public string? Description { get; set; }

    /// <summary>Permission names (<see cref="Permissions"/>); only <see cref="Permissions.Grantable"/> ones count.</summary>
    public List<string> Permissions { get; set; } = [];
}

/// <summary>admin.custom_role_assignments (T-527): who holds a custom role.</summary>
public sealed class CustomRoleAssignment : Entity
{
    public Guid RoleId { get; set; }

    public Guid UserId { get; set; }
}

public enum AuditResult
{
    Success,
    Denied,
    Failed,
}

/// <summary>audit.audit_logs: append-only, hash chain (spec §5, §10.2). Not an <see cref="Entity"/>: never updated or deleted.</summary>
public sealed class AuditLog
{
    public long Id { get; set; }

    public Guid? TenantId { get; set; }

    public Guid? UserId { get; set; }

    public string? Actor { get; set; }

    public string? Ip { get; set; }

    public string? UserAgent { get; set; }

    public required string Action { get; set; }

    public string? Entity { get; set; }

    public string? EntityId { get; set; }

    public string? OldValue { get; set; }

    public string? NewValue { get; set; }

    public AuditResult Result { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public byte[] PrevHash { get; set; } = [];

    public byte[] Hash { get; set; } = [];
}

/// <summary>chat.custom_emojis: one of the organisation's own emojis (T-062), used as <c>:Name:</c> and in reactions as
/// <c>custom:&lt;id&gt;</c>. The image lives in the object store under <c>ObjectKey</c>.</summary>
/// <summary>An image of the organisation's sticker library (T-019, T-062, docs/00 D82), sent as a message of its own.</summary>
public sealed class Sticker : Entity
{
    public required string Name { get; set; }

    public required string ObjectKey { get; set; }

    public required string ContentType { get; set; }
}

/// <summary>meeting.branded_reactions (T-341): the organisation's own reactions in meetings, beside BlueChat's five.</summary>
/// <summary>meeting.event_templates: one person's saved event template (T-862); `Content` is jsonb of what it keeps of a webinar.</summary>
public sealed class EventTemplate : Entity
{
    public Guid OwnerId { get; set; }

    public required string Name { get; set; }

    public string? Description { get; set; }

    public required string Content { get; set; }
}

/// <summary>meeting.holidays: a holiday of the organisation (T-857), on a date or on the same day every year.</summary>
public sealed class Holiday : Entity
{
    public required string Name { get; set; }

    public DateOnly Date { get; set; }

    public bool Yearly { get; set; }
}

public sealed class BrandedReaction : Entity
{
    public required string Name { get; set; }

    public required string ObjectKey { get; set; }

    public required string ContentType { get; set; }
}

/// <summary>meeting.templates: a meeting template (T-608): option values (a JSON object of meeting options) and which of them are locked or hidden.</summary>
/// <summary>Who may send e-mail to a channel's address (T-754).</summary>
public enum ChannelEmailSenders
{
    Anyone,
    Organization,
    Domains,
}

/// <summary>teams.channel_emails: a channel's e-mail address (T-754): its random local part, who got it, who may send to it.</summary>
public sealed class ChannelEmail : Entity
{
    public Guid TeamId { get; set; }

    public Guid ChannelId { get; set; }

    /// <summary>The person who got the address; mail is posted in their name, marked as from the sender.</summary>
    public Guid OwnerId { get; set; }

    public required string LocalPart { get; set; }

    public ChannelEmailSenders Senders { get; set; }

    public List<string> Domains { get; set; } = [];
}

public sealed class MeetingTemplate : Entity
{
    /// <summary>A personal template's owner (T-753); null for the organisation's templates.</summary>
    public Guid? OwnerId { get; set; }

    public required string Name { get; set; }

    public string? Description { get; set; }

    public string Values { get; set; } = "{}";

    public List<string> Locked { get; set; } = [];

    public List<string> Hidden { get; set; } = [];
}

/// <summary>meeting.labels: a sensitivity label for meetings (T-607): the options it sets (JSON) and whether new meetings get it.</summary>
public sealed class MeetingLabel : Entity
{
    public required string Name { get; set; }

    public string? Description { get; set; }

    public bool IsDefault { get; set; }

    public string Settings { get; set; } = "{}";
}

/// <summary>meeting.themes: an organisation's meeting theme (T-606): a colour, and a logo and brand image in the object store.</summary>
public sealed class MeetingTheme : Entity
{
    public required string Name { get; set; }

    /// <summary>"#rrggbb", dark enough for white text.</summary>
    public required string Color { get; set; }

    public string? LogoKey { get; set; }

    public string? LogoType { get; set; }

    public string? ImageKey { get; set; }

    public string? ImageType { get; set; }
}

/// <summary>How someone says their name (T-751): a short recording of at most ten seconds, one per person, played from their profile card.</summary>
public sealed class NamePronunciation : Entity
{
    public Guid UserId { get; set; }

    public required string ObjectKey { get; set; }

    public required string ContentType { get; set; }
}

public sealed class CustomEmoji : Entity
{
    public required string Name { get; set; }

    public required string ObjectKey { get; set; }

    public required string ContentType { get; set; }
}

public enum ActivityKind
{
    Mention,
    TeamMention,
    ChannelMention,
    TagMention,
    EveryoneMention,
    Reply,
    Reaction,
    AddedToTeam,
    MadeTeamOwner,
    /// <summary>A new post in a channel the person gets all new posts of.</summary>
    NewPost,
    /// <summary>A reply in a post the person follows (or a channel whose replies they all get).</summary>
    ThreadReply,

    /// <summary>A call in a chat that rang and nobody answered on this person's devices (T-133).</summary>
    MissedCall,

    /// <summary>Invited to a meeting by its organiser (T-090, "meeting invitations" in the feed).</summary>
    MeetingInvite,

    /// <summary>A member asked to add people to a team this person owns (T-056): the request waits for an owner.</summary>
    TeamJoinRequest,

    /// <summary>An installed app (bot) notified this person (T-090, docs/00 D91): its reason in <c>Detail</c>, its text in
    /// <c>Preview</c>; the actor is the bot's own user.</summary>
    AppNotification,

    /// <summary>A reminder the person set on a message came due (T-046); the entry opens that message.</summary>
    Reminder,

    /// <summary>An invitee forwarded this person's meeting to others (T-458): their names in <c>Preview</c>.</summary>
    MeetingForwarded,

    /// <summary>The actor made this person one of their delegates (T-530): "They're notified".</summary>
    AddedAsDelegate,

    /// <summary>An invitee answered this person's meeting (T-549): the answer (as a number) and the title in <c>Detail</c>
    /// ("1|Title"), their note in <c>Preview</c>.</summary>
    MeetingResponse,

    /// <summary>The organiser changed a meeting this person is invited to (T-567): the title in <c>Detail</c>.</summary>
    MeetingUpdated,

    /// <summary>The organiser cancelled a meeting this person is invited to (T-567): the title in <c>Detail</c>.</summary>
    MeetingCancelled,

    /// <summary>Someone started "Meet now" in a channel this person reads (T-706): the title in <c>Detail</c>; the entry opens its post.</summary>
    MeetingStarted,

    /// <summary>A team this person owns expires soon (T-741): the days left in <c>Detail</c>; the entry opens the team.</summary>
    TeamExpiring,

    /// <summary>Someone shared a meeting's recap with this person (T-881): the title in <c>Detail</c>; the entry opens the recap.</summary>
    RecapShared,

    /// <summary>Someone asked for this organiser's meeting recap (T-882): the title in <c>Detail</c>; the entry opens the recap to answer.</summary>
    RecapAccessRequested,

    /// <summary>Someone shared a recording with this person (T-883): the meeting's or chat's title in <c>Detail</c>; the entry opens it.</summary>
    RecordingShared,

    /// <summary>Nobody checked in to the room of this organiser's meeting, so it was released (T-1049): room and title in <c>Detail</c>.</summary>
    RoomReleased,
}

/// <summary>activity.items: one entry of a person's activity feed (spec 8.4). What it points at (conversation, message,
/// team, channel) is shown only while the person may still read it; entries go after 30 days.</summary>
public sealed class ActivityItem : Entity
{
    public Guid UserId { get; set; }

    public ActivityKind Kind { get; set; }

    public Guid? ActorId { get; set; }

    public Guid? ConversationId { get; set; }

    public Guid? MessageId { get; set; }

    public Guid? TeamId { get; set; }

    public Guid? ChannelId { get; set; }

    /// <summary>The emoji of a reaction.</summary>
    public string? Detail { get; set; }

    /// <summary>An app notification's preview text (Teams "shows the first 150 characters").</summary>
    public string? Preview { get; set; }

    /// <summary>An app notification's chainId: a later one from the same app with the same chain replaces it ("Used to override a previous
    /// notification").</summary>
    public long? ChainId { get; set; }

    /// <summary>The meeting a recap share points at (T-881).</summary>
    public Guid? MeetingId { get; set; }

    /// <summary>The recording a recording share points at (T-883).</summary>
    public Guid? RecordingId { get; set; }

    public DateTimeOffset? ReadAt { get; set; }
}

/// <summary>activity.seen: when a person last opened their feed; newer items make the badge count.</summary>
public sealed class ActivitySeen : Entity
{
    public Guid UserId { get; set; }

    public DateTimeOffset SeenAt { get; set; }
}

/// <summary>The availability people see (spec 8.5). Automatic call, meeting and presenting states come with Phases 6–7.</summary>
public enum PresenceAvailability
{
    Available,
    Busy,
    DoNotDisturb,
    BeRightBack,
    Away,
    /// <summary>Offline; as a status a person sets, "Appear offline".</summary>
    Offline,
}

/// <summary>presence.settings: what a person set about their presence. Live device activity is in Valkey, not here.</summary>
public sealed class PresenceSettings : Entity
{
    public Guid UserId { get; set; }

    public PresenceAvailability? Status { get; set; }

    /// <summary>Null with a status: until the person changes it ("Appear offline" lasts "Indefinitely").</summary>
    public DateTimeOffset? StatusUntil { get; set; }

    public string? Message { get; set; }

    public DateTimeOffset? MessageUntil { get; set; }

    public bool ShowMessageWhenMessaging { get; set; }

    public DateTimeOffset? OutOfOfficeStart { get; set; }

    public DateTimeOffset? OutOfOfficeEnd { get; set; }

    public string? OutOfOfficeMessage { get; set; }

    /// <summary>jsonb array of user ids who get through Do not disturb.</summary>
    public string PriorityAccess { get; set; } = "[]";

    /// <summary>Where the person works today (T-476), until <see cref="WorkLocationUntil"/> (the end of their day).</summary>
    public WorkLocation? WorkLocation { get; set; }

    public DateTimeOffset? WorkLocationUntil { get; set; }

    /// <summary>My usual week (T-479): jsonb array of seven work locations (or null), Sunday first, read in
    /// <see cref="WorkPlanTimeZone"/>; a location set for today wins over it.</summary>
    public string? WorkPlan { get; set; }

    public string? WorkPlanTimeZone { get; set; }

    /// <summary>My work hours (T-482), in <see cref="WorkPlanTimeZone"/>: start and end of day (minutes after midnight) and the days
    /// they hold, a bit per day with Sunday as bit 0; null when not set.</summary>
    public int? WorkStartMinute { get; set; }

    public int? WorkEndMinute { get; set; }

    public int? WorkDays { get; set; }

    /// <summary>Different hours each day (T-490): JSON of 14 numbers, start and end minute per day from Sunday; null when every day
    /// keeps <see cref="WorkStartMinute"/>–<see cref="WorkEndMinute"/>.</summary>
    public string? WorkHoursByDay { get; set; }

    /// <summary>"In Share your location > People in my organization, choose the work plan details you want to share" (T-776): true keeps my
    /// work location to myself.</summary>
    public bool HideWorkLocation { get; set; }
}

/// <summary>Where someone works for the day (T-476). Microsoft: set "your work location for the day" from the profile picture; it lasts
/// for the rest of the day (support.microsoft.com/en-us/teams/notifications-settings/set-your-work-location-in-microsoft-teams, read
/// 2026-12-14).</summary>
public enum WorkLocation
{
    Office = 1,
    Remote = 2,
}

/// <summary>push.subscriptions: one browser's Web Push subscription (RFC 8030): where to send and the keys to encrypt with.</summary>
public sealed class PushSubscription : Entity
{
    public Guid UserId { get; set; }

    public required string Endpoint { get; set; }

    /// <summary>The browser's P-256 public key, base64url (RFC 8291 "p256dh").</summary>
    public required string P256dh { get; set; }

    /// <summary>The 16-octet authentication secret, base64url.</summary>
    public required string Auth { get; set; }

    public DateTimeOffset? LastSuccessAt { get; set; }
}

public enum PushKind
{
    Activity,
    Message,

    /// <summary>An incoming call (T-132): rings on devices where BlueChat is not open; lives only as long as the ringing.</summary>
    Call,

    /// <summary>A reminder of an urgent message not read yet (T-032): alerts again under the message's own notification.</summary>
    UrgentReminder,

    /// <summary>A person's own message reminder came due (T-046), as a banner whether or not the feed has it.</summary>
    Reminder,
}

/// <summary>push.messages: a push waiting to go out (outbox), written with what caused it.</summary>
public sealed class PushMessage : Entity
{
    public Guid UserId { get; set; }

    public PushKind Kind { get; set; }

    public Guid? ActorId { get; set; }

    public Guid? ActivityId { get; set; }

    public Guid? MessageId { get; set; }

    /// <summary>The chat a call push opens (<see cref="PushKind.Call"/>).</summary>
    public Guid? ConversationId { get; set; }

    public DateTimeOffset NextAt { get; set; }

    public int Attempts { get; set; }
}

/// <summary>activity.digests: when a person was last sent a missed activity email.</summary>
public sealed class ActivityDigest : Entity
{
    public Guid UserId { get; set; }

    public DateTimeOffset LastSentAt { get; set; }
}

/// <summary>chat.polls: a poll sent as a message (T-041), in a chat or a channel post. <c>Options</c> is a JSON array of
/// { id, text }.</summary>
public sealed class Poll : Entity
{
    public Guid MessageId { get; set; }

    public Guid ConversationId { get; set; }

    public required string Question { get; set; }

    public string Options { get; set; } = "[]";

    public bool MultipleSelections { get; set; }

    /// <summary>"Record names of respondents": only the creator sees who chose what.</summary>
    public bool RecordNames { get; set; }

    /// <summary>"Share aggregated results with respondents".</summary>
    public bool ShareResults { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    /// <summary>The deadline the creator set (T-041): from then on the poll takes no votes, as if closed.</summary>
    public DateTimeOffset? ClosesAt { get; set; }
}

/// <summary>chat.poll_votes: one person's choice in a poll (a JSON array of option ids); changed until the poll closes.</summary>
public sealed class PollVote : Entity
{
    public Guid PollId { get; set; }

    public Guid UserId { get; set; }

    public string Choices { get; set; } = "[]";
}

public enum CallState
{
    /// <summary>Started; the others' devices ring until someone joins or 30 s pass (docs/00 D34).</summary>
    Ringing,
    Active,
    Ended,
}

/// <summary>chat.calls: an audio or video call in a chat (T-130, T-131). One unfinished call per chat at a time.</summary>
public sealed class Call : Entity
{
    public Guid ConversationId { get; set; }

    public bool Video { get; set; }

    /// <summary>Started to share a screen from the chat (T-477, T-481): the others are asked to watch it rather than rung for a call.</summary>
    public bool ScreenShare { get; set; }

    public Guid StartedBy { get; set; }

    public CallState State { get; set; } = CallState.Ringing;

    /// <summary>The media node hosting the call (docs/00 D33).</summary>
    public required string NodeId { get; set; }

    public DateTimeOffset? AnsweredAt { get; set; }

    /// <summary>How long a one-on-one call rings before it goes unanswered (T-762): the person called's own setting; null is 30 s.</summary>
    public int? RingSeconds { get; set; }

    /// <summary>Simultaneous ring with a delay (T-764): the people rung as well, from <see cref="AlsoRingAt"/>, for <see cref="AlsoRingFor"/>.</summary>
    public List<Guid> AlsoRingUserIds { get; set; } = [];

    public DateTimeOffset? AlsoRingAt { get; set; }

    public Guid? AlsoRingFor { get; set; }

    /// <summary>A call group rung "In the order below" (T-765): <see cref="AlsoRingUserIds"/> is the queue, one member at a time.</summary>
    public bool AlsoRingInOrder { get; set; }

    /// <summary>"If unanswered" to someone else (T-766): when <see cref="AlsoRingAt"/> comes, the person called stops ringing and
    /// <see cref="AlsoRingUserIds"/> are rung for them.</summary>
    public bool AlsoRingUnanswered { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>The last time the node reported someone in the call; an answered call with nobody for 30 s ends.</summary>
    public DateTimeOffset? LastOccupiedAt { get; set; }

    /// <summary>Locked by a delegator in it (T-533): delegates may not join it.</summary>
    public bool DelegatesLocked { get; set; }

    /// <summary>Recorded under the organiser's ExplicitRecordingConsent (T-768): whoever has not agreed is muted, camera and sharing off.</summary>
    public bool ConsentRequired { get; set; }

    /// <summary>A timer on the meeting stage (T-746): how long it was set for; null when there is none.</summary>
    public int? TimerSeconds { get; set; }

    /// <summary>When a running timer reaches zero; null while it is paused (or none).</summary>
    public DateTimeOffset? TimerEndsAt { get; set; }

    /// <summary>What a paused timer has left.</summary>
    public int? TimerRemainingSeconds { get; set; }

    /// <summary>Parked (T-535): the code that picks it up, who parked it and when (it rings them again after five minutes).</summary>
    public string? ParkCode { get; set; }

    public Guid? ParkedBy { get; set; }

    public DateTimeOffset? ParkedAt { get; set; }

    /// <summary>A transfer with "Ring back if there's no answer" (T-780): who transferred it, to whom and when; the one who transferred it is rung
    /// again when the other does not answer in time.</summary>
    public Guid? RingBackTo { get; set; }

    public Guid? TransferredTo { get; set; }

    public DateTimeOffset? TransferredAt { get; set; }

    /// <summary>"Transfer to their work voicemail" (T-781): the one left on the call (<see cref="VoicemailFrom"/>) leaves a message for
    /// <see cref="VoicemailFor"/>, from <see cref="VoicemailAt"/> on.</summary>
    public Guid? VoicemailFrom { get; set; }

    public Guid? VoicemailFor { get; set; }

    public DateTimeOffset? VoicemailAt { get; set; }

    /// <summary>Call context (T-784): what the one who transferred the call (<see cref="ContextFrom"/>) told <see cref="ContextFor"/> about it.</summary>
    public Guid? ContextFor { get; set; }

    public Guid? ContextFrom { get; set; }

    public string? ContextTopic { get; set; }

    public string? ContextSummary { get; set; }

    /// <summary>"Call merge" (T-786): the people of this call were brought into that one; their devices move over.</summary>
    public Guid? MergedInto { get; set; }

    /// <summary>End-to-end encrypted (T-790): a one-on-one call where both people turned "End-to-end encrypted calls" on and their calling
    /// policies let them. The node forwards frames it cannot read; recording, transfer, merge, park and adding people are off.</summary>
    public bool EndToEnd { get; set; }

    /// <summary>An end-to-end encrypted meeting (T-791): the group key's generation, raised each time its holder hands out a new one.</summary>
    public int E2eeEpoch { get; set; }

    /// <summary>Who made the current group key: the earliest of those in the meeting, who wraps it for each of the others.</summary>
    public Guid? E2eeLeader { get; set; }
}

public enum CallResponse
{
    Pending,
    Joined,
    Declined,
    Missed,

    /// <summary>Waiting in a meeting's lobby (T-151) for an organiser or presenter to let them in.</summary>
    Lobby,

    /// <summary>Let in from the lobby; joins with the next ticket.</summary>
    Admitted,

    /// <summary>Turned away from the lobby; no ticket for this call.</summary>
    Denied,
}

/// <summary>Someone's role in a meeting's room (T-152); plain calls have none.</summary>
public enum CallRole
{
    Organizer,
    Presenter,
    Attendee,

    /// <summary>Chosen by the organiser among the invitees (T-152): runs the meeting with them.</summary>
    CoOrganizer,
}

public enum MeetingType
{
    Scheduled,
    MeetNow,
    Channel,

    /// <summary>A breakout room of another meeting (T-168): a meeting of its own with its own chat and call.</summary>
    Breakout,

    /// <summary>A webinar (T-185): people register; presenters and attendees are apart.</summary>
    Webinar,

    /// <summary>A town hall (T-189): a large view-only audience; presenters meet first, attendees come in when it starts.</summary>
    TownHall,
}

/// <summary>meeting.webinars (T-185, docs/00 D60): a webinar's registration, one per webinar meeting.</summary>
public sealed class Webinar : Entity
{
    public Guid MeetingId { get; set; }

    /// <summary>"Anyone can register for a public webinar. Members of an organizer's org can register for private webinars."</summary>
    public bool Public { get; set; }

    /// <summary>Registrations accepted at most; null: no limit.</summary>
    public int? Capacity { get; set; }

    public bool RequireApproval { get; set; }

    /// <summary>With a capacity: people past it wait, and move up when someone cancels.</summary>
    public bool Waitlist { get; set; }

    /// <summary>jsonb: registration questions [{id, label, required, kind?, choices?, preset?}] (T-648).</summary>
    public string Questions { get; set; } = "[]";

    public bool RegistrationOpen { get; set; } = true;

    /// <summary>When "Publish site" made the event page discoverable (T-860); null: a draft only its organiser sees.</summary>
    public DateTimeOffset? PublishedAt { get; set; }

    /// <summary>When registration closes (T-649); null: "registration is open until the event ends".</summary>
    public DateTimeOffset? RegistrationEndsAt { get; set; }

    /// <summary>When registration opens (T-650); null: at once.</summary>
    public DateTimeOffset? RegistrationStartsAt { get; set; }

    /// <summary>How many hours before the start the first reminder goes (T-653); null: a day.</summary>
    public int? ReminderHours { get; set; }

    /// <summary>The recording published to registrants (T-654); null: none.</summary>
    public Guid? RecordingId { get; set; }

    /// <summary>jsonb: the organiser's wording of registrant mails (T-655), by kind: {"reminder": {"subject": …, "body": …}, …}.</summary>
    public string MailTemplates { get; set; } = "{}";

    /// <summary>"Enable attendee emails" (T-659): off, registrants get no mail at all, "including cancellation and event recording emails".</summary>
    public bool AttendeeMails { get; set; } = true;

    /// <summary>How many times the event site was opened by people not running it (T-870), counted once per browser session.</summary>
    public int PageViews { get; set; }

    /// <summary>"Allow sharing to social media from event site" (T-867), on by default.</summary>
    public bool SocialSharing { get; set; } = true;

    /// <summary>jsonb (T-865): the presenters' order on the event site and those hidden from attendees, {"order":[id],"hidden":[id]}.</summary>
    public string SitePresenters { get; set; } = "{}";
}

public enum RegistrationStatus
{
    Registered,

    /// <summary>Waiting for the organiser's approval.</summary>
    Pending,
    Waitlisted,
    Rejected,
    Cancelled,
}

/// <summary>meeting.webinar_registrations (T-185): one person's registration; the join link's secret is kept as its SHA-256.</summary>
public sealed class WebinarRegistration : Entity
{
    public Guid MeetingId { get; set; }

    public required string Name { get; set; }

    public required string Email { get; set; }

    /// <summary>Someone of the organisation (private webinars); null for others.</summary>
    public Guid? UserId { get; set; }

    /// <summary>jsonb: answers to the custom questions {id: text}.</summary>
    public string Answers { get; set; } = "{}";

    public RegistrationStatus Status { get; set; }

    public required byte[] TokenHash { get; set; }

    /// <summary>The join link's secret, sealed (Data Protection), so reminders carry the same link.</summary>
    public string? SealedToken { get; set; }

    /// <summary>When the day-before and the hour-before reminders were queued (T-186).</summary>
    public DateTimeOffset? RemindedDayAt { get; set; }

    public DateTimeOffset? RemindedHourAt { get; set; }

    /// <summary>An external presenter (T-864): their own link lets them in as a presenter, past the lobby; no seat, not on the registration list.</summary>
    public bool Presenter { get; set; }
}

/// <summary>meeting.notes: a meeting's notes, written together (T-173); one per meeting.</summary>
public sealed class MeetingNote : Entity
{
    public Guid MeetingId { get; set; }

    public string Html { get; set; } = "";

    public string Text { get; set; } = "";

    public int Version { get; set; }
}

/// <summary>meeting.breakout_rooms: one breakout room of a meeting (T-168–T-170); its call is that of its own meeting.</summary>
public sealed class BreakoutRoom : Entity
{
    /// <summary>The meeting the room belongs to.</summary>
    public Guid MeetingId { get; set; }

    /// <summary>The room's own meeting (<see cref="MeetingType.Breakout"/>), whose chat and call the room uses.</summary>
    public Guid RoomMeetingId { get; set; }

    public int Number { get; set; }

    public required string Name { get; set; }

    public bool Open { get; set; }

    /// <summary>When an open room closes by itself (the organiser's timer, T-169).</summary>
    public DateTimeOffset? ClosesAt { get; set; }

    /// <summary>People choose their room themselves (T-168): every room of a set shares the setting.</summary>
    public bool SelfSelect { get; set; }

    /// <summary>"Automatically move people to rooms" is off (T-713): people are asked to join their open room, and choose to go back or
    /// leave when it closes. Every room of a set shares the setting.</summary>
    public bool ManualMove { get; set; }
}

/// <summary>meeting.breakout_assignments: who is in which room; one room per person per meeting.</summary>
public sealed class BreakoutAssignment : Entity
{
    public Guid MeetingId { get; set; }

    public Guid RoomId { get; set; }

    public Guid UserId { get; set; }
}

/// <summary>
/// meeting.meetings (spec §5, §9.2; T-140): a meeting someone organises — title, time in a time zone, optional RFC 5545
/// recurrence, its own chat, a join code and a passcode (stored hashed) for joining by code, and the iCalendar UID and
/// SEQUENCE its email invitations carry (an update or a cancellation raises SEQUENCE).
/// </summary>
public sealed class Meeting : Entity
{
    public Guid OrganizerId { get; set; }

    public required string Title { get; set; }

    public string? DescriptionHtml { get; set; }

    /// <summary>Where people meet, as the organiser wrote it (T-1006); a booked room (<see cref="RoomId"/>) is kept apart.</summary>
    public string? Location { get; set; }

    public DateTimeOffset StartAt { get; set; }

    public DateTimeOffset EndAt { get; set; }

    /// <summary>IANA time zone the organiser scheduled in (a recurrence repeats in it, across DST changes).</summary>
    public required string TimeZone { get; set; }

    /// <summary>It lasts whole days (T-1008): <see cref="StartAt"/> is the beginning of its first day in <see cref="TimeZone"/> and
    /// <see cref="EndAt"/> the beginning of the day after its last.</summary>
    public bool AllDay { get; set; }

    /// <summary>RFC 5545 RRULE value (without "RRULE:"), null for a single meeting.</summary>
    public string? Recurrence { get; set; }

    public MeetingType Type { get; set; } = MeetingType.Scheduled;

    /// <summary>Started with "Meet now": its end is only a guess until its call ends, which sets it (BUG-212).</summary>
    public bool Instant { get; set; }

    public Guid? ChannelId { get; set; }

    /// <summary>12 digits, unique across the installation: joining by code (with the passcode).</summary>
    public required string JoinCode { get; set; }

    public required string PasscodeHash { get; set; }

    /// <summary>SHA-256 of the secret in the meeting's shared link (T-1000, docs/00 D154); null until it has one.</summary>
    public byte[]? LinkHash { get; set; }

    /// <summary>The passcode and the link's secret, sealed (Data Protection), to show them again to those who may share the meeting.</summary>
    public string? SealedJoin { get; set; }

    public required string IcsUid { get; set; }

    /// <summary>Presenters the organiser made breakout room managers (T-714): they run the rooms as the organisers do.</summary>
    public List<Guid> BreakoutManagerIds { get; set; } = [];

    /// <summary>Who has taken control of the breakout rooms (T-714: "Only one breakout manager can take control of breakout rooms at a time");
    /// nobody: the organisers.</summary>
    public Guid? BreakoutControllerId { get; set; }

    public int IcsSequence { get; set; }

    /// <summary>Meeting options (lobby, presenters, mic/camera, chat, reactions…), JSON; Phase 7 fills them in.</summary>
    public string Options { get; set; } = "{}";

    /// <summary>The meeting's chat (ConversationType.Meeting).</summary>
    public Guid ConversationId { get; set; }

    public DateTimeOffset? CancelledAt { get; set; }

    /// <summary>A town hall's start (T-189): until then only its organisers and presenters are in (the green room).</summary>
    public DateTimeOffset? EventStartedAt { get; set; }

    /// <summary>When the event was last restarted (T-658): a recording that ended at this very moment was stopped by the restart and
    /// starts again, as a separate recording, when the event does.</summary>
    public DateTimeOffset? EventRestartedAt { get; set; }

    /// <summary>The recording of a town hall published to the people it was open to (T-1044); null: none.</summary>
    public Guid? PublishedRecordingId { get; set; }

    /// <summary>An event's theming (T-337, webinars and town halls): banner and logo images (files uploaded to the event's chat) and the
    /// colour of its buttons and links, on its page and in its mails. Null: BlueChat's own.</summary>
    public Guid? BannerFileId { get; set; }

    public Guid? LogoFileId { get; set; }

    /// <summary>An event's group chat for its organisers, co-organisers and presenters (T-497), made when one of them first opens it.</summary>
    public Guid? EventChatId { get; set; }

    public string? ThemeColor { get; set; }

    /// <summary>
    /// With hidden attendee names (T-508): a random key, known only to the server, from which each hidden attendee's stand-in id in the
    /// meeting chat is derived (HMAC), so that nobody can work out from someone's real id which stand-in is theirs.
    /// </summary>
    public byte[]? NameMaskKey { get; set; }

    /// <summary>"Provide CART captions" (T-793): the secret in the link the organiser sends the captioner; null while the option is off.</summary>
    public string? CartToken { get; set; }

    /// <summary>The organisation's meeting room booked for it (T-511), or none.</summary>
    public Guid? RoomId { get; set; }
}

/// <summary>
/// A meeting room of the organisation that meetings can book (T-511; Exchange room mailboxes: a name, an optional capacity, grouped by
/// building). A room is booked by one meeting at a time: a meeting overlapping another booking of it is refused.
/// </summary>
public sealed class BookableRoom : Entity
{
    public required string Name { get; set; }

    public string? Building { get; set; }

    public int? Capacity { get; set; }

    /// <summary>Released when nobody of a meeting checked in this many minutes after its start (T-1049); null: never.</summary>
    public int? ReleaseAfterMinutes { get; set; }
}

public enum RoomCheckInState
{
    /// <summary>The meeting chat was asked for someone to check in.</summary>
    Asked,
    CheckedIn,

    /// <summary>Nobody did: the room is free for others at that time.</summary>
    Released,
}

/// <summary>meeting.room_check_ins: whether someone of a meeting is in its room (T-1049), for one time the meeting takes place.</summary>
public sealed class RoomCheckIn : Entity
{
    public Guid MeetingId { get; set; }

    public Guid RoomId { get; set; }

    /// <summary>When the meeting, or that occurrence of it, starts: moved, it is asked again.</summary>
    public DateTimeOffset StartAt { get; set; }

    public RoomCheckInState State { get; set; }

    /// <summary>Who checked in.</summary>
    public Guid? UserId { get; set; }
}

/// <summary>How a desk is used (T-1047).</summary>
public enum DeskMode
{
    Reservable,

    /// <summary>For whoever comes first; not reserved in advance.</summary>
    DropIn,

    /// <summary>One person's.</summary>
    Assigned,
    Unavailable,
}

/// <summary>meeting.desks: a desk of the organisation, or a pool of several seats (T-1047), with its place in a building.</summary>
public sealed class Desk : Entity
{
    public required string Name { get; set; }

    public string? Building { get; set; }

    public string? Floor { get; set; }

    public string? Section { get; set; }

    /// <summary>What it has, in words ("two screens, height-adjustable").</summary>
    public string? Features { get; set; }

    public DeskMode Mode { get; set; }

    public Guid? AssignedTo { get; set; }

    public int Seats { get; set; } = 1;
}

/// <summary>meeting.desk_reservations: one seat at a desk, one person's from a time to another (T-1047).</summary>
public sealed class DeskReservation : Entity
{
    public Guid DeskId { get; set; }

    public Guid UserId { get; set; }

    public DateTimeOffset StartAt { get; set; }

    public DateTimeOffset EndAt { get; set; }
}

public enum MeetingResponse
{
    None,
    Accepted,
    Tentative,
    Declined,

    /// <summary>"Follow" (T-550): not attending, but keeps the meeting; its chat stays muted like tentative.</summary>
    Follow,
}

/// <summary>meeting.invitees: someone invited, from the organisation (UserId) or outside it (Email); required or optional.</summary>
/// <summary>How a meeting shows in one person's availability (T-349, "Show as"); no row means Busy.</summary>
public enum MeetingShowAs
{
    Busy,
    Free,
    Tentative,
    OutOfOffice,
}

/// <summary>When someone is reminded of a meeting (T-1005).</summary>
public static class MeetingReminders
{
    public const int None = -1;

    /// <summary>Microsoft Support "Change the default reminder time" (read 2026-12-27): "By default, reminders occur 15 minutes before the start of
    /// these calendar items."</summary>
    public const int Default = 15;

    /// <summary>The times offered, in minutes before the start: ten minutes to a week. A meeting is announced five minutes before in any case (T-350).</summary>
    public static readonly IReadOnlyList<int> Choices = [None, 10, 15, 30, 60, 120, 1440, 10080];
}

/// <summary>meeting.show_as: one person's own "Show as" for one meeting (organiser or invitee).</summary>
public sealed class MeetingShowAsChoice : Entity
{
    public Guid MeetingId { get; set; }

    public Guid UserId { get; set; }

    public MeetingShowAs ShowAs { get; set; }

    /// <summary>How many minutes before it starts I am reminded of this meeting (T-1005), <see cref="MeetingReminders.None"/> for never; null as my
    /// settings say.</summary>
    public int? ReminderMinutes { get; set; }
}

/// <summary>
/// meeting.categories: one person's own colour categories for one meeting (T-727; Microsoft Support "Schedule a meeting in Microsoft Teams",
/// read 2026-12-16: "You can also categorize a meeting when you schedule it by selecting Category at the top of the scheduling form.").
/// Comma-separated keys of <see cref="MeetingCategories.All"/>.
/// </summary>
public sealed class MeetingCategoryChoice : Entity
{
    public Guid MeetingId { get; set; }

    public Guid UserId { get; set; }

    public string Categories { get; set; } = "";
}

/// <summary>The colour categories a person files meetings under (T-727).</summary>
public static class MeetingCategories
{
    public static readonly IReadOnlyList<string> All = ["red", "orange", "yellow", "green", "blue", "purple"];
}

public sealed class MeetingInvitee : Entity
{
    public Guid MeetingId { get; set; }

    public Guid? UserId { get; set; }

    public string? Email { get; set; }

    public bool Required { get; set; } = true;

    public MeetingResponse Response { get; set; } = MeetingResponse.None;

    /// <summary>The invitee took the cancelled meeting off their own calendar (T-456).</summary>
    public bool RemovedFromCalendar { get; set; }

    /// <summary>Invited to one occurrence of a recurring meeting only (T-747: forwarded "this occurrence"): its original start; null for all.</summary>
    public DateTimeOffset? OnlyOccurrence { get; set; }

    /// <summary>The other single occurrences they are invited to (T-1014); empty unless <see cref="OnlyOccurrence"/> is set. Replaced, never changed in
    /// place.</summary>
    public List<DateTimeOffset> AlsoOccurrences { get; set; } = [];

    /// <summary>Occurrences of the series they were taken off on their own (T-1013): their original starts (UTC). Replaced, never changed in place.</summary>
    public List<DateTimeOffset> NotOccurrences { get; set; } = [];

    /// <summary>Whether they are invited to the occurrence the rule puts at <paramref name="original"/>.</summary>
    public bool IsInvitedTo(DateTimeOffset original) =>
        (OnlyOccurrence is null || OnlyOccurrence == original || AlsoOccurrences.Contains(original)) && !NotOccurrences.Contains(original);

    /// <summary>The single occurrences they are invited to, in order; none for someone invited to the series.</summary>
    public IReadOnlyList<DateTimeOffset> Singles() => OnlyOccurrence is { } first ? [.. AlsoOccurrences.Append(first).Order()] : [];

    /// <summary>Invited to these occurrences alone; at least one.</summary>
    public void SetSingles(IEnumerable<DateTimeOffset> originals)
    {
        var all = originals.Distinct().Order().ToList();
        OnlyOccurrence = all[0];
        AlsoOccurrences = all[1..];
    }

    /// <summary>Invited to this occurrence as well: another single one, or one of the series they had been taken off.</summary>
    public void Include(DateTimeOffset original)
    {
        if (OnlyOccurrence is null)
        {
            NotOccurrences = [.. NotOccurrences.Where(o => o != original)];
        }
        else
        {
            SetSingles([.. Singles(), original]);
        }
    }

    /// <summary>The secret part of the address their calendar app sends its answer to (T-977, docs/00 D141); null when their invitations name the
    /// organiser's own address.</summary>
    public string? ReplyToken { get; set; }

    /// <summary>When their latest answer by calendar reply was written (its DTSTAMP): an older or repeated one changes nothing.</summary>
    public DateTimeOffset? RepliedAt { get; set; }

    /// <summary>Another time they propose with their answer (T-1007): from here to <see cref="ProposedEnd"/>. Gone with their next answer, and when
    /// the meeting moves.</summary>
    public DateTimeOffset? ProposedStart { get; set; }

    public DateTimeOffset? ProposedEnd { get; set; }
}

/// <summary>
/// meeting.invitation_mails: an iCalendar invitation (iTIP REQUEST) or cancellation (CANCEL) waiting to go to one address,
/// sent with retries (outbox). The passcode rides only on a meeting's first request and is cleared once sent (docs/00 D36).
/// </summary>
public sealed class MeetingMail : Entity
{
    public Guid MeetingId { get; set; }

    public required string Email { get; set; }

    public string? Name { get; set; }

    /// <summary>"REQUEST", "CANCEL", "REMINDER", "VERIFY", or a webinar registration notice (<see cref="MeetingMailMethods"/>).</summary>
    public required string Method { get; set; }

    public int Sequence { get; set; }

    public string? Passcode { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }

    public DateTimeOffset? SentAt { get; set; }

    public string? LastError { get; set; }

    /// <summary>For one occurrence of a recurring meeting (T-141): its original start (iTIP RECURRENCE-ID); null for the series.</summary>
    public DateTimeOffset? OccurrenceStart { get; set; }

    /// <summary>A webinar registrant's own join link (T-186): used instead of the meeting's code and passcode.</summary>
    public string? JoinUrl { get; set; }
}

/// <summary>Webinar registration notices without a calendar entry (T-652).</summary>
public static class MeetingMailMethods
{
    public const string Pending = "PENDING";
    public const string Waitlisted = "WAITLISTED";
    public const string Rejected = "REJECTED";

    /// <summary>The webinar's recording is published (T-654); the mail's JoinUrl is the registrant's own recording link.</summary>
    public const string Recording = "RECORDING";

    public static bool IsNotice(string method) => method is Pending or Waitlisted or Rejected or Recording;

    /// <summary>The registrant mail kinds an organiser may word (T-655).</summary>
    public static readonly string[] TemplateKinds = ["confirmation", "update", "cancellation", "reminder", "pending", "waitlisted", "rejected", "recording"];

    /// <summary>The kind of a registrant mail, for its template; null for mails that are not a webinar registrant's.</summary>
    public static string? TemplateKind(string method, int sequence, bool registrant) => method switch
    {
        Pending or Waitlisted or Rejected or Recording => method.ToLowerInvariant(),
        _ when !registrant => null,
        "REQUEST" => sequence == 0 ? "confirmation" : "update",
        "CANCEL" => "cancellation",
        "REMINDER" => "reminder",
        _ => null,
    };
}

/// <summary>An organiser's wording of one registrant mail kind (T-655): the subject instead of the usual one, and a message above the details;
/// the sender's name shown instead of the service's (T-875; the address stays the service's own).</summary>
public sealed record WebinarMailTemplate(string? Subject, string? Body, string? SenderName = null);

public static class WebinarMailTemplates
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    public static Dictionary<string, WebinarMailTemplate> Read(string json) =>
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, WebinarMailTemplate>>(json, Json) ?? [];

    public static string Write(IReadOnlyDictionary<string, WebinarMailTemplate> templates) => System.Text.Json.JsonSerializer.Serialize(templates, Json);
}

/// <summary>meeting.occurrences: one occurrence of a recurring meeting moved or cancelled on its own (T-141).</summary>
public sealed class MeetingOccurrence : Entity
{
    public Guid MeetingId { get; set; }

    /// <summary>When the rule puts it (UTC): the occurrence's identity (iTIP RECURRENCE-ID).</summary>
    public DateTimeOffset OriginalStart { get; set; }

    public DateTimeOffset StartAt { get; set; }

    public DateTimeOffset EndAt { get; set; }

    public bool Cancelled { get; set; }

    /// <summary>This occurrence's own title (T-960); null follows the series.</summary>
    public string? Title { get; set; }

    /// <summary>This occurrence's own details (T-960): null follows the series, empty has none.</summary>
    public string? DescriptionHtml { get; set; }

    /// <summary>This occurrence's own place (T-1006): null follows the series, empty has none.</summary>
    public string? Location { get; set; }
}

/// <summary>meeting.occurrence_responses: an invitee's own answer to one occurrence of a recurring meeting (T-552), over their answer to
/// the series.</summary>
public sealed class MeetingOccurrenceResponse : Entity
{
    public Guid MeetingId { get; set; }

    public Guid UserId { get; set; }

    /// <summary>The occurrence's identity: when the rule puts it (UTC).</summary>
    public DateTimeOffset OriginalStart { get; set; }

    public MeetingResponse Response { get; set; }

    /// <summary>When it was written, for an answer by calendar reply (T-977).</summary>
    public DateTimeOffset? RepliedAt { get; set; }
}

/// <summary>chat.lobby_messages (T-711): what a meeting's organisers write to the people waiting in its lobby. Kept for the organisers;
/// each person waiting sees what was sent while they waited, and none of it once let in.</summary>
public sealed class LobbyMessage : Entity
{
    public const int MaxText = 1000;

    public Guid CallId { get; set; }

    public Guid SenderId { get; set; }

    public required string Text { get; set; }

    public DateTimeOffset SentAt { get; set; }
}

/// <summary>chat.call_participants: one row per person invited to a call (the caller included, as joined).</summary>
public sealed class CallParticipant : Entity
{
    public Guid CallId { get; set; }

    /// <summary>"More actions > Remove from view" (T-788): gone from this person's call history on all their devices.</summary>
    public bool RemovedFromHistory { get; set; }

    /// <summary>An end-to-end encrypted call (T-790): this person's public key for it (ECDH P-256, SPKI, base64), for the other to agree a key.</summary>
    public string? E2eeKey { get; set; }

    /// <summary>An end-to-end encrypted meeting (T-791): the current group key, wrapped for this person by <see cref="Call.E2eeLeader"/>.</summary>
    public string? E2eeWrapped { get; set; }

    /// <summary>Rung for someone else's one-on-one call (T-528): forwarded to, or also rung for, this person.</summary>
    public Guid? OnBehalfOf { get; set; }

    /// <summary>The call was transferred to this person by that one (T-836), and when: the transferor's suggested transfer targets.</summary>
    public Guid? TransferredBy { get; set; }

    public DateTimeOffset? TransferredAt { get; set; }

    /// <summary>Put the call on hold (T-541), so a delegate can resume it for them.</summary>
    public DateTimeOffset? HeldAt { get; set; }

    /// <summary>The delegate who resumed this person's held call (T-541): their own leg ends there.</summary>
    public Guid? HandedOverTo { get; set; }

    /// <summary>When this person agreed to the meeting's consent message (T-494); a new ticket for the same call does not ask again.</summary>
    public DateTimeOffset? ConsentedAt { get; set; }

    public Guid UserId { get; set; }

    public CallResponse Response { get; set; } = CallResponse.Pending;

    public DateTimeOffset? JoinedAt { get; set; }

    /// <summary>In a meeting's room: the role the last ticket was issued for.</summary>
    public CallRole? Role { get; set; }

    /// <summary>An anonymous guest's name (T-178): <see cref="UserId"/> is then their pass's id, not a person of the directory.</summary>
    /// <summary>The organiser set this role during the meeting: a new ticket keeps it instead of the options' role (BUG-079).</summary>
    public bool RoleSetInMeeting { get; set; }

    /// <summary>Those running the meeting turned this person's microphone off for the meeting (T-164): they cannot turn it on.</summary>
    public bool MicDisabled { get; set; }

    /// <summary>The same for the camera.</summary>
    public bool CameraDisabled { get; set; }

    /// <summary>What this person's own policies take away (call permission flags: microphone, camera, screen sharing — the meeting
    /// policy's AllowIPAudio, AllowIPVideo, ScreenSharingMode and the guest access settings, T-232), worked out when they join so that
    /// rights given again by new meeting options never hand them back.</summary>
    public int PolicyDenied { get; set; }

    /// <summary>When they last began waiting in the meeting's lobby (T-711): they see the lobby chat from then on.</summary>
    public DateTimeOffset? LobbyAt { get; set; }

    /// <summary>Joined a meeting that prevents screen captures from an app that cannot (T-592): voices only, no video or shared screens,
    /// kept for this join so that later option changes do not lift it ("it will take effect after everyone leaves and rejoins").</summary>
    public bool AudioOnly { get; set; }

    /// <summary>Came in after the meeting was full (T-719): watches and listens only, for as long as the call lasts.</summary>
    public bool ViewOnly { get; set; }

    public string? GuestName { get; set; }

    /// <summary>The meeting chat's next message when this guest was let in (T-1001): they read from it on.</summary>
    public long? ChatFromSequence { get; set; }

    /// <summary>The guest's browser showed signs of being driven by a program (T-515): kept apart in the lobby and marked in the meeting
    /// until an organiser says it is not a bot.</summary>
    public bool SuspectedBot { get; set; }

    /// <summary>An interpreter's language now (T-598): interpreters "can switch between interpreting one language into the other"; null is
    /// the language set in the meeting's options.</summary>
    public string? InterpretingInto { get; set; }

    /// <summary>An attendee brought on screen (T-602) where attendees watch what is managed: they get mic and camera until taken off.</summary>
    public bool BroughtOnScreen { get; set; }

    /// <summary>Explicit recording consent (T-768): recorded while they have not agreed, so no mic, camera or sharing until they say Yes.</summary>
    public bool ConsentNeeded { get; set; }

    /// <summary>Their answer to "consent to be included in the meeting recording and transcription" (T-768): null not asked.</summary>
    public bool? RecordingConsent { get; set; }

    /// <summary>The name this person gave themselves in this meeting (T-664; Microsoft Tech Community "Edit your display name in Teams meetings", updated 2025-03-19, read 2026-12-15: "Name changes will remain in place for the
    /// duration of the meeting only"); null is their own name. Attendance reports keep the original.</summary>
    public string? MeetingName { get; set; }
}

public enum QuestionState
{
    /// <summary>Moderated Q&amp;A: waiting for the organiser; only its author and the organiser see it.</summary>
    Pending,
    Published,
    Dismissed,
}

/// <summary>
/// meeting.guest_verifications: a guest's address checked with a one-time code (T-605; Microsoft Support "Meeting options in Microsoft Teams", read 2026-12-15: "Require unverified participants
/// to verify their info before joining"). Only the code's hash is kept; it lasts ten minutes and five tries.
/// </summary>
/// <summary>chat.voicemail_greetings: the greeting a caller hears before leaving me a voicemail (T-761).</summary>
public sealed class VoicemailGreeting : Entity
{
    public Guid UserId { get; set; }

    public required string ObjectKey { get; set; }

    public required string ContentType { get; set; }
}

/// <summary>chat.voicemails: an audio message left by the caller of a one-on-one call that went unanswered (T-760).</summary>
public sealed class Voicemail : Entity
{
    public Guid CallId { get; set; }

    public Guid ConversationId { get; set; }

    public Guid CallerId { get; set; }

    public Guid RecipientId { get; set; }

    public required string ObjectKey { get; set; }

    public required string ContentType { get; set; }

    public int DurationSeconds { get; set; }

    public DateTimeOffset? ReadAt { get; set; }
}

/// <summary>meeting.guest_captchas: the CAPTCHA a guest without an account is asked to solve before joining (T-758).</summary>
public sealed class GuestCaptcha : Entity
{
    public Guid MeetingId { get; set; }

    /// <summary>The guest's id from their pass.</summary>
    public Guid GuestId { get; set; }

    public required byte[] AnswerHash { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset? PassedAt { get; set; }
}

public sealed class GuestVerification : Entity
{
    public Guid MeetingId { get; set; }

    /// <summary>The guest's id from their pass.</summary>
    public Guid GuestId { get; set; }

    public required string Email { get; set; }

    public required byte[] CodeHash { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset? VerifiedAt { get; set; }
}

/// <summary>meeting.questions: a question asked in a meeting's Q&amp;A (T-172).</summary>
public sealed class MeetingQuestion : Entity
{
    public Guid MeetingId { get; set; }

    public Guid AuthorId { get; set; }

    public required string Text { get; set; }

    public QuestionState State { get; set; } = QuestionState.Published;

    public bool Answered { get; set; }

    /// <summary>Posted anonymously (T-172): nobody is shown who asked, organisers included; only the author sees it is theirs.</summary>
    public bool Anonymous { get; set; }

    /// <summary>Taken out of the feed by those who manage the Q&amp;A (T-1021); null: in the feed.</summary>
    public DateTimeOffset? ArchivedAt { get; set; }
}

/// <summary>meeting.question_votes: one person's vote for a question (one per person, T-172).</summary>
public sealed class MeetingQuestionVote : Entity
{
    public Guid QuestionId { get; set; }

    public Guid UserId { get; set; }
}

/// <summary>meeting.question_reactions: one person's emoji on a Q&amp;A question (T-873); several emojis each, one of each.</summary>
/// <summary>meeting.recap_shares: someone a meeting's recap was shared with (T-881); they may open the recap, not the meeting.</summary>
public sealed class MeetingRecapShare : Entity
{
    public Guid MeetingId { get; set; }

    public Guid UserId { get; set; }

    public Guid SharedBy { get; set; }
}

/// <summary>chat.recording_shares: someone a recording was shared with directly (T-883); they watch it without being in the call's chat.</summary>
public sealed class RecordingShare : Entity
{
    public Guid RecordingId { get; set; }

    public Guid UserId { get; set; }

    public Guid SharedBy { get; set; }
}

/// <summary>meeting.recap_access_requests: someone without the recap asked for it (T-882), until an organiser answers.</summary>
public sealed class MeetingRecapAccessRequest : Entity
{
    public Guid MeetingId { get; set; }

    public Guid UserId { get; set; }
}

public sealed class MeetingQuestionReaction : Entity
{
    public Guid QuestionId { get; set; }

    public Guid UserId { get; set; }

    public required string Emoji { get; set; }
}

/// <summary>meeting.poll_drafts: a poll prepared before the meeting, launched into its chat when the time comes (T-171).</summary>
public sealed class MeetingPollDraft : Entity
{
    public Guid MeetingId { get; set; }

    public required string Question { get; set; }

    /// <summary>The answers, a JSON array of strings.</summary>
    public string Options { get; set; } = "[]";

    public bool MultipleSelections { get; set; }

    public bool RecordNames { get; set; }

    public bool ShareResults { get; set; } = true;

    /// <summary>The poll's message once launched (a draft is launched once).</summary>
    public Guid? LaunchedMessageId { get; set; }
}

/// <summary>meeting.question_replies: a written answer under a published question (T-172).</summary>
public sealed class MeetingQuestionReply : Entity
{
    public Guid QuestionId { get; set; }

    public Guid AuthorId { get; set; }

    public string Text { get; set; } = "";

    /// <summary>Someone running the meeting answered "as Organizer" rather than under their own name.</summary>
    public bool AsOrganizer { get; set; }

    /// <summary>Written while the question waited for review (T-1021): between those who manage the Q&amp;A and the person who asked.</summary>
    public bool Private { get; set; }

    /// <summary>Posted anonymously (T-1021): nobody is shown who wrote it, organisers included.</summary>
    public bool Anonymous { get; set; }
}

public enum RecordingStatus
{
    /// <summary>The recorder is receiving the call's streams.</summary>
    Recording,

    /// <summary>Asked to stop: the recorder is finishing and uploading the files.</summary>
    Stopping,

    Ready,
    Failed,

    /// <summary>Past its expiry: the files are deleted, the row stays so the chat's notice says so.</summary>
    Expired,

    /// <summary>Deleted with the meeting's recap content (T-340): the files are gone, the row stays so the chat's notice says so.</summary>
    Deleted,

    /// <summary>Deleted by itself (T-884): in the recycle bin since <see cref="Recording.TrashedAt"/>, files kept, restorable for
    /// <c>RecordingExpiry.TrashDays</c> days; then the files go and it becomes <see cref="Deleted"/>.</summary>
    Trashed,
}

/// <summary>chat.rewinds: a live town hall being kept so that its audience can rewind (T-1020); its files go when it is over, then this row.</summary>
public sealed class Rewind : Entity
{
    public Guid CallId { get; set; }

    public required string RecorderId { get; set; }

    /// <summary>The event ended or was restarted: nobody reads it any more.</summary>
    public DateTimeOffset? EndedAt { get; set; }
}

/// <summary>chat.recordings: one recording of a call (spec §6.7, T-174); its files are in the recordings bucket.</summary>
public sealed class Recording : Entity
{
    public Guid CallId { get; set; }

    /// <summary>The call's chat: who may watch it, and where it shows when ready.</summary>
    public Guid ConversationId { get; set; }

    public Guid StartedBy { get; set; }

    public RecordingStatus Status { get; set; } = RecordingStatus.Recording;

    public required string RecorderId { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    public long DurationMs { get; set; }

    /// <summary>jsonb: the recorder's manifest (its streams and their places in time) once ready.</summary>
    public string Manifest { get; set; } = "{}";

    public string? Error { get; set; }

    /// <summary>When it expires (meeting policy, set when recording starts and not changed later); null: never.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>When it went to the recycle bin (T-884); null: not there.</summary>
    public DateTimeOffset? TrashedAt { get; set; }

    /// <summary>Audio only (T-885): "Choose what to record" when it started.</summary>
    public bool AudioOnly { get; set; }

    /// <summary>The meeting's sensitivity label when recording started (T-612): "If the meeting label changes later, the inherited
    /// label doesn't automatically change".</summary>
    public string? Label { get; set; }
}

public enum StreamQuality
{
    Good,
    Poor,

    /// <summary>Too few packets to judge (a muted listener, a very short window).</summary>
    Unclassified,
}

/// <summary>
/// chat.call_ratings (T-803): "Rate My Call", one person's answer to the call quality survey after a call (Microsoft Learn "Use CQD to
/// manage call and meeting quality in Microsoft Teams": thumbs down read as 1, thumbs up as 5, with optional verbatim feedback).
/// </summary>
public sealed class CallRating : Entity
{
    public const int MaxComment = 1000;

    public Guid CallId { get; set; }

    public Guid UserId { get; set; }

    /// <summary>1 (thumbs down) or 5 (thumbs up), as Call Quality Dashboard reads them; 0 when the survey was sent without a rating.</summary>
    public int Rating { get; set; }

    public string? Comment { get; set; }
}

/// <summary>
/// chat.call_quality_reports (T-242, docs/00 D53): one person's connection to a call over about a minute, as their browser
/// measured it (getStats), classified on arrival.
/// </summary>
public sealed class CallQualityReport : Entity
{
    public Guid CallId { get; set; }

    public Guid UserId { get; set; }

    public DateTimeOffset From { get; set; }

    public DateTimeOffset To { get; set; }

    public int AudioPackets { get; set; }

    public double? RttMsAvg { get; set; }

    public double? RttMsMax { get; set; }

    public double? LossUpAvg { get; set; }

    public double? LossDownAvg { get; set; }

    public double? JitterMsAvg { get; set; }

    /// <summary>The person's audio over the last minute as the media node received it (T-242): loss fraction and jitter (ms).
    /// Null when the node had nothing (no audio sent, or no live node).</summary>
    public double? NodeLossUpAvg { get; set; }

    public double? NodeJitterUpMsAvg { get; set; }

    /// <summary>udp, tcp or relay.</summary>
    public string? Connection { get; set; }

    /// <summary>wired, wifi, mobile or vpn, when the browser tells (spec 10.2 "dây/Wi-Fi/di động").</summary>
    public string? Network { get; set; }

    /// <summary>Of the audio received.</summary>
    public StreamQuality Quality { get; set; }

    /// <summary>Video (cameras and shared screens) received in the window.</summary>
    public int VideoPackets { get; set; }

    /// <summary>Share of received video frames not shown (dropped before or at display), 0–1.</summary>
    public double? VideoFrameLossAvg { get; set; }

    /// <summary>Share of video packets lost on the way down, 0–1.</summary>
    public double? VideoLossAvg { get; set; }

    public StreamQuality VideoQuality { get; set; } = StreamQuality.Unclassified;

    /// <summary>Times received video froze in the window (webrtc-stats freezeCount), and for how long in all, when the browser counts.</summary>
    public int? VideoFreezes { get; set; }

    public double? VideoFreezeMs { get; set; }

    /// <summary>The building of the network the report came from (admin.network_sites), null when on no known network.</summary>
    public string? Building { get; set; }

    /// <summary>The range the report came from as the Internet sees it: the address's /24 (IPv4) or /48 (IPv6), never the address (P-CHAT-17).</summary>
    public string? NetworkRange { get; set; }
}

/// <summary>chat.call_attendance: one stretch of someone in a call's room, as its media node saw it (T-176).</summary>
public sealed class CallAttendance : Entity
{
    public Guid CallId { get; set; }

    public Guid UserId { get; set; }

    public DateTimeOffset JoinedAt { get; set; }

    /// <summary>Null while they are still in.</summary>
    public DateTimeOffset? LeftAt { get; set; }

    /// <summary>Sharing their screen now, as the media node last reported (presence "Presenting", T-101).</summary>
    public bool Presenting { get; set; }
}

/// <summary>
/// chat.federation_outbox (docs/00 D88): something a person did in their organisation's copy of an external chat, waiting to be done
/// in the other organisation's copy by the person's stand-in there. <c>tenant_id</c> is the organisation it happened in.
/// </summary>
public sealed class FederationOutboxItem : Entity
{
    public Guid FederationId { get; set; }

    public Guid TargetTenantId { get; set; }

    /// <summary>The person who did it (their BlueID <c>sub</c>).</summary>
    public required string ActorSubject { get; set; }

    /// <summary>send, edit, delete or react.</summary>
    public required string Kind { get; set; }

    /// <summary>The message it is about, by the client id both copies share.</summary>
    public Guid ClientMessageId { get; set; }

    /// <summary>JSON: the text and HTML, importance, the quoted message, the emoji, deleted or restored.</summary>
    public string Payload { get; set; } = "{}";

    public int Attempts { get; set; }

    public DateTimeOffset DueAt { get; set; }

    public string? Error { get; set; }

    public bool Done { get; set; }
}

/// <summary>
/// chat.change_subscriptions (T-215, docs/00 D90): an application asked, for a person, to hear of messages created, updated or deleted
/// in one chat or one channel, at its HTTPS address, until <see cref="ExpiresAt"/> (at most an hour; renewed by PATCH).
/// </summary>
public sealed class ChangeSubscription : Entity
{
    /// <summary>The person it acts for: notifications stop when they can no longer read the place. Null for the organisation's
    /// application-level subscriptions (/chats/getAllMessages, /teams/getAllMessages), which act for no one.</summary>
    public Guid? UserId { get; set; }

    /// <summary>The application (<c>client_id</c> of its token).</summary>
    public required string ClientId { get; set; }

    /// <summary>As the application wrote it: /chats/{id}/messages or /teams/{id}/channels/{id}/messages.</summary>
    public required string Resource { get; set; }

    /// <summary>The chat; null for a channel or for all the person's chats.</summary>
    public Guid? ConversationId { get; set; }

    /// <summary>/users/{id}/chats/getAllMessages: every chat the person is in at the time of each change; without a person
    /// (/chats/getAllMessages), every chat of the organisation.</summary>
    public bool AllChats { get; set; }

    /// <summary>/teams/getAllMessages: every channel message of the organisation (application only).</summary>
    public bool AllChannels { get; set; }

    /// <summary>Members instead of messages: /chats/{id}/members, or /chats/getAllMembers with <see cref="AllChats"/> (application only).</summary>
    public bool Members { get; set; }

    /// <summary>Channels themselves (created, renamed, deleted): /teams/{id}/channels, or /teams/getAllChannels with <see cref="AllChannels"/>.</summary>
    public bool ChannelObjects { get; set; }

    /// <summary>Teams themselves (created, changed, archived, deleted): /teams/{id}, or /teams with <see cref="AllChannels"/> (application only).</summary>
    public bool TeamObjects { get; set; }

    /// <summary>Chats themselves (created, renamed, given a picture): /chats/{id}, /users/{id}/chats or /chats (with <see cref="AllChats"/>).</summary>
    public bool ChatObjects { get; set; }

    /// <summary>With <see cref="ChatObjects"/> (<c>?notifyOnUserSpecificProperties=true</c>): the person's own view of the chat (hidden, read up
    /// to) is sent along, and its changes are notified too.</summary>
    public bool UserSpecific { get; set; }

    /// <summary>The teams a shared channel (<see cref="ChannelId"/>) is shared with: /teams/{id}/channels/{id}/sharedWithTeams.</summary>
    public bool SharedWithTeams { get; set; }

    /// <summary>Meeting (or call) recordings once ready: …/onlineMeetings/getAllRecordings, …/adhocCalls/getAllRecordings,
    /// /communications/onlineMeetings/{id}/recordings.</summary>
    public bool Recordings { get; set; }

    /// <summary>With <see cref="Recordings"/>: calls outside meetings instead of meetings.</summary>
    public bool AdhocCalls { get; set; }

    /// <summary>A meeting's call events (Graph <c>communications/onlineMeetings(joinWebUrl='…')/meetingCallEvents</c>) for
    /// <see cref="MeetingId"/>: the call started or ended, people joined, left or wait in the lobby.</summary>
    public bool MeetingCalls { get; set; }

    /// <summary>With <see cref="Recordings"/>: one meeting.</summary>
    public Guid? MeetingId { get; set; }

    /// <summary>With <see cref="Recordings"/>: meetings organised (or calls started) by this person (/users/{id}/…).</summary>
    public Guid? OrganiserId { get; set; }

    /// <summary>Presence instead of messages (/communications/presences/{id} or ?$filter=id in (…)): the people watched, comma-separated.</summary>
    public string? PresenceOf { get; set; }

    /// <summary>What was last told of each watched person ("availability/activity" by id, JSON), so only a change is notified.</summary>
    public string? PresenceSeen { get; set; }

    /// <summary><c>?$search=</c>: only messages whose text holds this (any case).</summary>
    public string? Search { get; set; }

    /// <summary><c>?$filter=mentions/any(u: u/mentioned/user/id eq '…')</c>: only messages naming this person with @.</summary>
    public Guid? MentionedUserId { get; set; }

    public Guid? TeamId { get; set; }

    public Guid? ChannelId { get; set; }

    /// <summary>Comma-separated: created, updated, deleted.</summary>
    public required string ChangeTypes { get; set; }

    public required string NotificationUrl { get; set; }

    /// <summary>Sent back in every notification so the application can tell them from forgeries.</summary>
    public string? ClientState { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Where lifecycle notifications go (reauthorizationRequired, subscriptionRemoved); set only when subscribing. With it a
    /// subscription may last up to three days.</summary>
    public string? LifecycleNotificationUrl { get; set; }

    /// <summary>When the last reauthorizationRequired was queued, or the application last reauthorised.</summary>
    public DateTimeOffset? ChallengedAt { get; set; }

    /// <summary>Notifications carry the changed message, encrypted with <see cref="EncryptionCertificate"/>'s public key.</summary>
    public bool IncludeResourceData { get; set; }

    /// <summary>The application's X.509 certificate (base64 DER, RSA 2048–4096 bits); only its public key is used.</summary>
    public string? EncryptionCertificate { get; set; }

    /// <summary>The application's own name for the certificate, sent back with every encrypted notification.</summary>
    public string? EncryptionCertificateId { get; set; }
}

/// <summary>chat.change_notifications (docs/00 D90): one notification waiting to be delivered, tried again for up to four hours.</summary>
public sealed class ChangeNotification : Entity
{
    public Guid SubscriptionId { get; set; }

    /// <summary>created, updated, deleted, or "lifecycle" with <see cref="LifecycleEvent"/>.</summary>
    public required string ChangeType { get; set; }

    /// <summary>reauthorizationRequired or subscriptionRemoved, sent to the lifecycle address.</summary>
    public string? LifecycleEvent { get; set; }

    /// <summary>The changed message as a resource path (/chats/{id}/messages/{id}, or the channel's with the post).</summary>
    public required string Resource { get; set; }

    public Guid MessageId { get; set; }

    /// <summary>For a members subscription: the person added or removed (the system message is <see cref="MessageId"/>).</summary>
    public Guid? MemberUserId { get; set; }

    /// <summary>A meeting call event as it is sent (JSON, Graph callEvent), fixed when it happened.</summary>
    public string? EventData { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset DueAt { get; set; }

    public bool Done { get; set; }

    public string? Error { get; set; }
}

/// <summary>
/// admin.bots (T-212, docs/00 D91): a bot of the organisation. BlueChat sends it activities, signed with its key, at its HTTPS endpoint;
/// it calls BlueChat with BlueID application tokens (<c>idtyp = app</c>, role <c>Chat.Bot</c>) of its client.
/// </summary>
public sealed class Bot : Entity
{
    public required string Name { get; set; }

    public string? Description { get; set; }

    public required string BlueIdClientId { get; set; }

    /// <summary>Where activities are sent (https).</summary>
    public required string Endpoint { get; set; }

    /// <summary>The HMAC key, sealed with Data Protection; shown once when made.</summary>
    public required string SealedKey { get; set; }

    /// <summary>The bot's user (<see cref="UserCache.BotId"/>): the sender of its messages in personal chats.</summary>
    public Guid UserId { get; set; }

    public bool Enabled { get; set; } = true;
}

/// <summary>chat.bot_installations (D91): where a bot was installed — a team (by an owner) or one person's chat with it.</summary>
public sealed class BotInstallation : Entity
{
    public Guid BotId { get; set; }

    public Guid? TeamId { get; set; }

    /// <summary>The person of a personal installation.</summary>
    public Guid? UserId { get; set; }

    /// <summary>The personal chat with the bot, or (no <see cref="UserId"/>) the group chat it was added to.</summary>
    public Guid? ConversationId { get; set; }

    /// <summary>Who installed it: a team's or group chat's installation posts as them, "via" the bot.</summary>
    public Guid InstalledBy { get; set; }
}

/// <summary>chat.bot_activities (D91): an activity waiting to be sent to a bot; sent once, a failure is kept with why.</summary>
public sealed class BotActivity : Entity
{
    public Guid BotId { get; set; }

    public string Payload { get; set; } = "{}";

    public bool Done { get; set; }

    public string? Error { get; set; }
}

public enum FeedbackKind
{
    Praise,
    Problem,
    Suggestion,
}

/// <summary>
/// admin.product_feedback (P-CHAT-14, docs/00 D81): what a person sent from the app to their organisation's administrators. The sender
/// is kept only when they allowed the administrators to contact them; otherwise the row names nobody.
/// </summary>
public sealed class ProductFeedback : Entity
{
    public FeedbackKind Kind { get; set; }

    /// <summary>1–5, or none.</summary>
    public int? Rating { get; set; }

    public required string Text { get; set; }

    /// <summary>One of <c>FeedbackAreas.All</c>.</summary>
    public required string Area { get; set; }

    /// <summary>web, desktop, android or ios.</summary>
    public required string Platform { get; set; }

    public string? AppVersion { get; set; }

    public bool ContactAllowed { get; set; }

    /// <summary>The sender, only when <see cref="ContactAllowed"/>.</summary>
    public Guid? UserId { get; set; }
}
