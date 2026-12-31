using System.Text.Json;
using System.Text.Json.Serialization;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace BlueChat.Infrastructure.Policies;

/// <summary>Messaging policy settings (spec §10.2). Property defaults are the platform values used when neither an
/// assigned policy nor the tenant default sets a key.</summary>
public sealed record MessagingPolicySettings
{
    /// <summary>Members of a group chat may remove each other. Off by default: Microsoft documents that an admin has to
    /// turn this on (support.microsoft.com/en-us/teams/chat/leave-or-remove-someone-from-a-group-chat-in-microsoft-teams,
    /// read 2026-11-29).</summary>
    public bool AllowRemoveGroupChatMembers { get; init; }

    /// <summary>Senders may edit their messages. Microsoft: "If you can't edit or delete sent messages, it may be due to
    /// settings set by your IT admin" (support.microsoft.com/en-us/teams/chat/edit-or-delete-a-sent-message-in-microsoft-teams,
    /// read 2026-11-29), so the platform value is on and a policy can turn it off.</summary>
    public bool AllowEditSentMessages { get; init; } = true;

    /// <summary>Senders may delete and restore their messages; same source as <see cref="AllowEditSentMessages"/>.</summary>
    public bool AllowDeleteSentMessages { get; init; } = true;

    /// <summary>Custom emojis (T-062), Microsoft Learn teams-custom-emojis (updated 2026-10-07, read 2026-11-30): the tenant
    /// switch "use custom emojis" (on by default) is the Global policy's value here; "Upload custom emojis" is "enabled for all
    /// users by default"; "Delete custom emojis" for admins only, who also hold the admin permission.</summary>
    public bool AllowCustomEmojis { get; init; } = true;

    public bool AllowUploadCustomEmojis { get; init; } = true;

    public bool AllowDeleteCustomEmojis { get; init; }

    /// <summary>"Stickers in conversations: If you turn this ON, users can include Stickers in chat conversations with other
    /// people" (Microsoft Learn messaging-policies-in-teams, updated 2026-02-04, read 2026-12-07; Set-CsTeamsMessagingPolicy
    /// <c>AllowStickers</c>: "access and post stickers"). Microsoft gives no default; BlueChat's platform value is on. The stickers
    /// are the organisation's own library (docs/00 D82).</summary>
    public bool AllowStickers { get; init; } = true;

    /// <summary>Adding to the organisation's sticker library (BlueChat's own, docs/00 D82): on by default, like custom emojis.</summary>
    public bool AllowUploadStickers { get; init; } = true;

    /// <summary>Microsoft Learn, messaging policies (learn.microsoft.com/microsoftteams/messaging-policies-in-teams,
    /// read 2026-11-29): "User controlled" (default on in the app, users may turn it off), "Turned on for everyone",
    /// "Turned off for everyone".</summary>
    public ReadReceiptsMode ReadReceipts { get; init; } = ReadReceiptsMode.UserControlled;

    /// <summary>"Priority notifications": urgent messages notify "every 2 minutes for 20 minutes" until read; on by default
    /// (learn.microsoft.com/microsoftteams/teams-add-on-licensing/pri-message and
    /// learn.microsoft.com/microsoft-365/frontline/messaging-policies-hc, read 2026-11-29).</summary>
    public bool AllowUrgentMessages { get; init; } = true;

    /// <summary>"URL previews … On … Controls automatic URL previewing in messages"
    /// (learn.microsoft.com/microsoftteams/settings-policies-reference, read 2026-11-29).</summary>
    public bool AllowUrlPreviews { get; init; } = true;

    /// <summary>Largest file a person may upload into a chat; BlueChat's target from docs/doi-chieu-teams.md (Z6):
    /// 100 MB, which a tenant policy may raise.</summary>
    public int MaxChatFileMegabytes { get; init; } = 100;

    /// <summary>People may send feedback to their administrators (P-CHAT-14). Microsoft Learn feedback-manage (updated 2026-10-23, read
    /// 2026-12-08): "Allow users to submit feedback to Microsoft"; "When the following policies are set to Not Configured, it has the same
    /// effect as if you set the policies to Enabled" — so on by default. Teams keeps it in a feedback policy of its own; BlueChat keeps it
    /// with the messaging policy.</summary>
    public bool AllowUserFeedback { get; init; } = true;

    /// <summary>"Immersive reader for messages … Turn this setting ON to let users view messages in Microsoft Immersive Reader"
    /// (learn.microsoft.com/microsoftteams/messaging-policies-in-teams, read 2026-12-14): BlueChat's reading view (T-355, T-474,
    /// T-475). On by default; a policy can turn it off.</summary>
    public bool AllowReadingView { get; init; } = true;

    /// <summary>"AllowUserDeleteChat" (T-629; learn.microsoft.com Set-CsTeamsMessagingPolicy, read 2026-12-15): "allow users to permanently
    /// delete their 1:1, group chat, and meeting chat as participants (this deletes the chat only for them, not other users in the chat)".
    /// Off: no "Remove chat history" (T-478) and no removing history on leaving (T-588). Default TRUE, as on that page.</summary>
    public bool AllowUserDeleteChat { get; init; } = true;

    /// <summary>"Owners can delete sent messages" (T-630; learn.microsoft.com/microsoftteams/messaging-policies-in-teams, updated 2026-02-04,
    /// read 2026-12-15): "allow owners to delete messages or posts sent by users, excluding their own" — team owners, in their team's
    /// channels. The page gives no default; BlueChat allows it.</summary>
    public bool AllowOwnerDeleteMessage { get; init; } = true;

    /// <summary>"UsersCanDeleteBotMessages" (T-631; learn.microsoft.com Set-CsTeamsMessagingPolicy, read 2026-12-15): "Determines whether a user
    /// is allowed to delete messages sent by bots" — "in all communications across Teams, including 1:1 chats, group chats, all channels, and
    /// meeting chats" (messaging-policies-in-teams). Default False, as on that page.</summary>
    public bool UsersCanDeleteBotMessages { get; init; }

    /// <summary>"AllowCustomGroupChatAvatars" (T-632; Set-CsTeamsMessagingPolicy, read 2026-12-15): "enables, disables updating or fetching
    /// custom group chat avatars for the users included in the messaging policy." Off: this person neither sets nor sees group chat
    /// images (T-004). The page gives no default; BlueChat allows it, as before.</summary>
    public bool AllowCustomGroupChatAvatars { get; init; } = true;

    /// <summary>"AllowVideoMessages" (T-633; Set-CsTeamsMessagingPolicy, read 2026-12-15): "This setting determines if users can create and
    /// send video messages" — BlueChat's video and screen clips (T-462, T-464).</summary>
    public bool AllowVideoMessages { get; init; } = true;

    /// <summary>"AllowUserChat" (T-634; Set-CsTeamsMessagingPolicy, read 2026-12-15): "Set this to TRUE to allow a user to chat across private
    /// chat, group chat and in meetings. Set this to FALSE to prohibit all chat." Off: no new one-on-one or group chats and no messages in
    /// chats or meeting chats (channels are not chats); old chats stay readable.</summary>
    public bool AllowUserChat { get; init; } = true;

    /// <summary>"Chat with groups" (T-635; learn.microsoft.com/microsoftteams/chat-with-distribution-lists, updated 2026-02-04, read
    /// 2026-12-15): "Once the Chat with groups setting is enabled, users can search, select the group, and start chatting with the members
    /// of the group"; "Users can add up to 250 members to their recipient list." Off until an admin turns it on, as that page has it.</summary>
    public bool AllowChatWithGroup { get; init; }

    /// <summary>"AllowGroupChatJoinLinks" (T-642; Set-CsTeamsMessagingPolicy, updated 2025-11-06): "This setting determines if users in a group
    /// chat can create and share join links for other users within the organization to join that chat." The page gives no default;
    /// BlueChat's is off, as work accounts have had no such links.</summary>
    public bool AllowGroupChatJoinLinks { get; init; }

    /// <summary>"AllowSecurityEndUserReporting" (T-641; Set-CsTeamsMessagingPolicy, updated 2025-11-06, read 2026-12-15): "This setting
    /// determines if users can report any security concern posted in message to their admin." In BlueChat: reporting a message as spam or
    /// phishing (T-324).</summary>
    public bool AllowSecurityEndUserReporting { get; init; } = true;

    /// <summary>"Priority account chat control" (T-743; Microsoft Learn "Block incoming chats from people inside your organization",
    /// updated 2026-02-04, read 2026-12-20): "When someone initiates a chat, users who have this policy assigned to them can block that
    /// person"; "This feature only affects 1:1 chats from other people inside your organization." The page names no PowerShell
    /// parameter; off unless an admin turns it on.</summary>
    public bool AllowPriorityAccountChatControl { get; init; }

    /// <summary>"AllowCommunicationComplianceEndUserReporting" (T-641): "This setting determines if users can report offensive messages to
    /// their admin for Communication Compliance." In BlueChat: reporting a message as harmful or for another reason.</summary>
    public bool AllowCommunicationComplianceEndUserReporting { get; init; } = true;

    /// <summary>"AllowPasteInternetImage" (T-643; Set-CsTeamsMessagingPolicy, updated 2025-11-06, read 2026-12-15): "Determines if a user is
    /// allowed to paste internet-based images in compose." No default on the page; BlueChat's is on, as before. The compose box tells an
    /// image copied from a web page (the clipboard carries the page's &lt;img&gt; with an http(s) address) from a screenshot.</summary>
    public bool AllowPasteInternetImage { get; init; } = true;

    /// <summary>"ChatPermissionRole" (T-673; Set-CsTeamsMessagingPolicy, updated 2025-11-06, read 2026-12-15): "Determines the Supervised Chat
    /// role of the user." "Set this to Full to allow the user to supervise chats." "Set this to Limited to allow the user to initiate
    /// conversations with Full and Limited permissioned users, but not Restricted." "Set this to Restricted to block chat creation with anyone
    /// other than Full permissioned users." Default "Restricted" — it matters only once the organisation supervises chats.</summary>
    public ChatPermissionRole ChatPermissionRole { get; init; } = ChatPermissionRole.Restricted;

    /// <summary>"AllowRoleBasedChatPermissions" (T-673; Learn "Use supervised chats", updated 2026-10-08, read 2026-12-15): "Supervised chat is
    /// disabled by default for your tenant." "Supervised chat must be enabled for all users in the tenant and cannot be enabled for only a
    /// portion of your users" — read from the organisation's default messaging policy only.</summary>
    public bool AllowRoleBasedChatPermissions { get; init; }

    /// <summary>"AllowFullChatPermissionUserToDeleteAnyMessage" (T-674; Set-CsTeamsMessagingPolicy, updated 2025-11-06, read 2026-12-15): "This
    /// setting determines if users with the 'Full permissions' role can delete any group or meeting chat message within their tenant." No
    /// default on the page; BlueChat's is off. Only while the organisation supervises chats (T-673).</summary>
    public bool AllowFullChatPermissionUserToDeleteAnyMessage { get; init; }

    /// <summary>Whether this policy lets its people report a message for <paramref name="reason"/> (T-641).</summary>
    public bool MayReport(BlueChat.Domain.MessageReportReason reason) =>
        reason is BlueChat.Domain.MessageReportReason.Spam or BlueChat.Domain.MessageReportReason.Phishing
            ? AllowSecurityEndUserReporting : AllowCommunicationComplianceEndUserReporting;

    /// <summary>"AudioMessageEnabledType" (T-633): "Determines whether a user is allowed to send audio messages. Possible values are:
    /// ChatsAndChannels, ChatsOnly, Disabled." — BlueChat's audio clips.</summary>
    public AudioMessages AudioMessageEnabledType { get; init; } = AudioMessages.ChatsAndChannels;

    /// <summary>Microsoft Support "Schedule send suggestions in Teams chat" (read 2026-12-14): an admin can turn the suggestions off
    /// for the organisation. BlueChat keeps it with the messaging policy (T-488); on by default.</summary>
    public bool AllowScheduleSendSuggestions { get; init; } = true;

    /// <summary>File types the organisation blocks on top of BlueChat's own (T-493). Microsoft Tech Community "What's New in Microsoft
    /// Teams | October - December 2026" (read 2026-12-14): "Weaponizable File Protection" — admins can customize "which file extensions
    /// are blocked in Teams". BlueChat's list of programs and scripts (<c>FileInspector</c>) stays blocked whatever this says.</summary>
    public IReadOnlyList<string> BlockedFileExtensions { get; init; } = [];

    public const int MaxBlockedFileExtensions = 200;

    /// <summary>An extension as written in the policy: letters and digits, with or without the leading dot.</summary>
    public static bool IsExtension(string value) => System.Text.RegularExpressions.Regex.IsMatch(value ?? "", "^\\.?[A-Za-z0-9]{1,15}$");

    /// <summary>Whether a file name ends with one of the blocked extensions.</summary>
    public bool Blocks(string fileName)
    {
        var extension = System.IO.Path.GetExtension(fileName).TrimStart('.');
        return extension.Length > 0 && BlockedFileExtensions.Any(blocked => string.Equals(blocked.TrimStart('.'), extension, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Teams policy settings (spec §10.2). Microsoft: "Your org can restrict who can create teams"
/// (support.microsoft.com/en-us/office/create-a-team-from-scratch-174adf5f-846b-4780-b765-de1a0a737e2b, read 2026-11-29),
/// so the platform value lets everyone create teams and a policy can turn it off.</summary>
public sealed record TeamsPolicySettings
{
    public bool AllowCreateTeams { get; init; } = true;

    /// <summary>Domains website tabs may open (T-085; "example.com" covers its subdomains). Empty: any https site.</summary>
    public IReadOnlyList<string> WebsiteTabDomains { get; init; } = [];

    /// <summary>Team templates hidden from the people of this policy (T-051). Microsoft Learn templates-policies (updated 2026-12-09,
    /// read 2026-12-13): "Within each templates policy, you can designate which templates are shown or hidden"; "Any new templates
    /// are visible by default"; "You can hide a max of 100 templates per policy". Teams keeps it in a policy of its own; BlueChat keeps
    /// it with the Teams policy, assigned to people the same way.</summary>
    public IReadOnlyList<Guid> HiddenTeamTemplates { get; init; } = [];

    public const int MaxHiddenTeamTemplates = 100;

    // Set-CsTeamsChannelsPolicy (learn.microsoft.com/powershell/module/microsoftteams/set-csteamschannelspolicy, updated
    // 2026-08-20, read 2026-12-06; T-235, docs/00 D75). The page states no default; BlueChat's platform value allows both.

    /// <summary>"Determines whether a user is allowed to create a private channel."</summary>
    public bool AllowPrivateChannelCreation { get; init; } = true;

    /// <summary>"Team owners can create shared channels for people within and outside the organization."</summary>
    public bool AllowSharedChannelCreation { get; init; } = true;

    /// <summary>"Discover private teams" (T-812; Microsoft Learn "Teams settings and policies reference", updated 2026-12-03), default Off:
    /// "When On, users can search for private teams." "When they find a private team, they can request to join." (EnablePrivateTeamDiscovery.)</summary>
    public bool EnablePrivateTeamDiscovery { get; init; }

    /// <summary>"AllowOrgWideTeamCreation" (T-812, same page): "Determines whether a user is allowed to create an org-wide team." Org-wide teams
    /// are made by admins only (D84); this keeps them from it too. BlueChat's platform value allows it.</summary>
    public bool AllowOrgWideTeamCreation { get; init; } = true;

    /// <summary>"Invite external users to shared channels" (T-813; Microsoft Learn "Teams settings and policies reference", updated 2026-12-03),
    /// default On: "owners of a shared channel can invite external people in other Microsoft Entra organizations to join the channel".
    /// "If the channel has been shared with an external member or team, they will continue to have access" (Set-CsTeamsChannelsPolicy).</summary>
    public bool AllowChannelSharingToExternalUser { get; init; } = true;

    /// <summary>"Join external shared channels" (T-813, same page), default On: "users and teams can be invited to external shared channels".
    /// "If a team in your organization is part of an external shared channel, new team members will have access to the channel even if this
    /// parameter is set to FALSE."</summary>
    public bool AllowUserToParticipateInExternalSharedChannel { get; init; } = true;

    /// <summary>"Require users to apply a label to their groups and sites" (T-923; Microsoft Learn "Create and configure sensitivity labels and
    /// their policies" and "Learn about sensitivity labels", updated 2026-12-08, read 2026-12-22): "For containers, a label must be assigned at
    /// the time the group or site is created." Off by default; nothing is asked while the organisation has no team label.</summary>
    public bool RequireTeamLabel { get; init; }
}

/// <summary>
/// Meeting policy settings (spec §6.7, §10.2), from Microsoft Learn "Manage Teams recording policies for meetings and events"
/// (learn.microsoft.com/microsoftteams/meeting-recording, updated 2026-11-07, read 2026-12-06) and "Manage the auto-expiration
/// of Teams meeting recordings" (learn.microsoft.com/microsoftteams/manage-teams-recording-expiration-policy, updated
/// 2026-08-31, read 2026-12-06).
/// </summary>
public sealed record MeetingPolicySettings
{
    /// <summary>"Meeting recording" on or off. "Both the organizer and recording initiator need to have recording permissions
    /// to record the meeting or event." Microsoft does not state the default there; BlueChat's platform value is on.</summary>
    public bool AllowCloudRecording { get; init; } = true;

    /// <summary>"Enable pre-meeting participant consent" (learn.microsoft.com/microsoftteams/pre-meeting-consent, read 2026-12-14): people
    /// agree to a message before joining a meeting this policy's organiser holds (T-494). Off by default.</summary>
    public bool RequirePreMeetingConsent { get; init; }

    /// <summary>The organisation's own wording of that message, "up to 1,500 characters"; null: BlueChat's default text.</summary>
    public string? PreMeetingConsentMessage { get; init; }

    /// <summary>Its title (T-1045; the same page, updated 2026-10-02); null: BlueChat's own.</summary>
    public string? PreMeetingConsentTitle { get; init; }

    /// <summary>The title and message for people using BlueChat in English or Vietnamese (T-1045): "Participants see the consent message based on
    /// their device language settings. If a participant's device language isn't configured in the policy, the content from the default language
    /// is shown." The two fields above are that default.</summary>
    public string? PreMeetingConsentTitleEnglish { get; init; }

    public string? PreMeetingConsentMessageEnglish { get; init; }

    public string? PreMeetingConsentTitleVietnamese { get; init; }

    public string? PreMeetingConsentMessageVietnamese { get; init; }

    public const int MaxConsentMessage = 1500;

    public const int MaxConsentTitle = 100;

    public bool ConsentTextsFit() =>
        new[] { PreMeetingConsentMessage, PreMeetingConsentMessageEnglish, PreMeetingConsentMessageVietnamese }.All(m => (m?.Length ?? 0) <= MaxConsentMessage)
        && new[] { PreMeetingConsentTitle, PreMeetingConsentTitleEnglish, PreMeetingConsentTitleVietnamese }.All(t => (t?.Length ?? 0) <= MaxConsentTitle);

    /// <summary>What someone using BlueChat in <paramref name="language"/> reads: a language with a message of its own shows its own title too.</summary>
    public (string? Title, string? Message) ConsentFor(string language)
    {
        var (title, message) = language switch
        {
            "en" => (PreMeetingConsentTitleEnglish, PreMeetingConsentMessageEnglish),
            "vi" => (PreMeetingConsentTitleVietnamese, PreMeetingConsentMessageVietnamese),
            _ => (null, null),
        };
        return string.IsNullOrWhiteSpace(message) ? (PreMeetingConsentTitle, PreMeetingConsentMessage) : (title, message);
    }

    /// <summary>Meeting templates hidden from the people of this policy (T-609). Microsoft Learn "Manage meeting templates in Microsoft
    /// Teams" (read 2026-12-15): in "Viewable templates" "select any templates that you don't want users with this policy to see, and then
    /// select Hide"; the "Global (Org-wide default)" policy "allows users to see all available templates". Teams keeps it in a meeting
    /// template policy; BlueChat keeps it with the meeting policy, assigned the same way.</summary>
    public IReadOnlyList<Guid> HiddenMeetingTemplates { get; init; } = [];

    public const int MaxHiddenMeetingTemplates = 50;

    /// <summary>"Require users to apply a label to their meetings and calendar events" (T-610; Microsoft Learn "Use sensitivity labels to
    /// protect calendar items, Teams meetings, and chat", read 2026-12-15). Teams keeps it in a label policy; BlueChat in the meeting policy.
    /// It only binds while the organisation has labels.</summary>
    public bool RequireMeetingLabel { get; init; }

    /// <summary>"AllowMeetingReactions": "Set to false to disable Meeting Reactions" (T-614; Microsoft Learn "Set-CsTeamsMeetingPolicy",
    /// updated 2026-12-11, read 2026-12-15) — in the meetings this person organises.</summary>
    public bool AllowMeetingReactions { get; init; } = true;

    /// <summary>"RealTimeText" (T-639; Learn "Manage real-time text (RTT) in Teams", updated 2026-07-09): whether this person may use RTT
    /// in meetings and group calls; "This policy setting is on by default."</summary>
    public bool RealTimeText { get; init; } = true;

    /// <summary>"AllowAnnotations" (T-640; Set-CsTeamsMeetingPolicy, updated 2026-12-11): "This setting will allow admins to choose which
    /// users will be able to use the Annotation feature." The page gives no default; BlueChat's is on (T-366 stays as it was).</summary>
    public bool AllowAnnotations { get; init; } = true;

    /// <summary>"AllowBreakoutRooms": "enables or disables Breakout Rooms functionality" (T-615; same page) — in the meetings this person
    /// organises: nobody creates rooms there.</summary>
    public bool AllowBreakoutRooms { get; init; } = true;

    /// <summary>"AllowSharedNotes": "Determines whether users are allowed to take shared Meeting notes" (T-616; same page) — this person
    /// reads a meeting's notes but does not write them.</summary>
    public bool AllowSharedNotes { get; init; } = true;

    /// <summary>"StreamingAttendeeMode" (T-719; Learn "View-only meeting experience", updated 2026-09-03, read 2026-12-16: "If you turn off the
    /// view-only experience, the meeting is limited to the first 1,000 attendees.") — in the meetings this person organises. The page gives
    /// no default; BlueChat's is on.</summary>
    public bool StreamingAttendeeMode { get; init; } = true;

    /// <summary>"AllowEngagementReport" (T-617; same page): "Enabled: allow the meeting organizer to download the report." "Disabled: disable
    /// attendee report generation and prohibit meeting organizer from downloading it." "ForceEnabled: enable attendee report generation and
    /// prohibit meeting organizer from disabling it." — the meeting option "Allow attendance report" (T-369) of this person's meetings.</summary>
    public EngagementReportMode AllowEngagementReport { get; init; } = EngagementReportMode.Enabled;

    /// <summary>"AllowedUsersForMeetingDetails" (T-618; same page): "Controls which users should have ability to see the meeting info details
    /// on join screen. 'None' option should disable the feature completely." — who sees "Show meeting info on join screen" (T-604) in the
    /// meetings this person organises; by default those who bypass the lobby.</summary>
    public MeetingDetailsUsers AllowedUsersForMeetingDetails { get; init; } = MeetingDetailsUsers.UsersAllowedToByPassTheLobby;

    /// <summary>"CopyRestriction" (T-619): "Organizer can restrict participants from copying or forwarding meeting chat messages, live captions,
    /// and transcripts", default On (Microsoft Learn "Teams settings and policies reference", updated 2026-12-03, read 2026-12-15) — off, this
    /// person's meetings cannot turn on "Prevent copying" (T-595).</summary>
    public bool CopyRestriction { get; init; } = true;

    /// <summary>"QnAEngagementMode" (T-620): "Q&amp;A" — "When On, organizers can enable a question and answer experience for their meetings",
    /// default On (same reference) — Disabled, this person's meetings have no Q&amp;A.</summary>
    public QnAEngagementMode QnAEngagementMode { get; init; } = QnAEngagementMode.Enabled;

    /// <summary>"PasscodeComplexity" (T-621): "Allow numeric-only meeting passcodes" — "Controls whether meetings use 8-digit numeric-only
    /// passcodes", default Off (same reference) — for meetings this person schedules from then on.</summary>
    public PasscodeComplexity PasscodeComplexity { get; init; } = PasscodeComplexity.Default;

    /// <summary>"AllowPrivateMeetNow" (T-622): "Meet now in private meetings" — "Controls whether a user can start an instant private
    /// meeting", default On (same reference). BlueChat: Meet now from the calendar (T-514); <see cref="AllowMeetNow"/> stays the channels'.</summary>
    public bool AllowPrivateMeetNow { get; init; } = true;

    /// <summary>"MeetingChatEnabledType" (T-623): "Specifies if users will be able to chat in meetings" (Set-CsTeamsMeetingPolicy); "Meeting chat"
    /// — "Controls which meeting attendees can participate in the meeting chat" (settings reference). Disabled: this person reads meetings'
    /// chats but writes nothing there. Teams' value EnabledExceptAnonymous is <see cref="AnonymousMeetingChat"/>.</summary>
    public bool MeetingChatEnabled { get; init; } = true;

    /// <summary>Whether people without an account read and write the chat of this person's meetings while in them (T-1001; Microsoft Learn "Manage
    /// chat in Teams meetings", updated 2026-07-09, read 2026-12-27: "On for everyone", or "On for everyone but anonymous users" who "can't read
    /// or send any messages"). The organiser's policy decides.</summary>
    public bool AnonymousMeetingChat { get; init; } = true;

    /// <summary>"AutoRecording" (T-624; Set-CsTeamsMeetingPolicy): "If you disable this setting, Record and transcribe automatically is hidden,
    /// preventing organizers from setting any meetings to be auto-recorded."</summary>
    public bool AutoRecording { get; init; } = true;

    /// <summary>"WhoCanRecordAndTranscribeDefaultOption" (T-625; same page): "Sets which meeting roles can start recording or transcription by
    /// default in meetings organized by users assigned this policy."</summary>
    public WhoCanRecord WhoCanRecordAndTranscribeDefaultOption { get; init; } = WhoCanRecord.OrganizersAndPresentersOnly;

    /// <summary>"WhoCanRecordAndTranscribeAllowOverride" (T-625): "Disabled: Organizers can't change the setting. The value of
    /// -WhoCanRecordAndTranscribeDefaultOption is enforced."</summary>
    public bool WhoCanRecordAndTranscribeAllowOverride { get; init; } = true;

    /// <summary>"AttendeeIdentityMasking" (T-626; same page): "Enabled: Hides attendees' identifying information in meetings. Disabled: Does not
    /// allow attendees' to hide identifying information in meetings" — off, this person's meetings cannot turn on "Hide attendee names" (T-507).</summary>
    public bool AttendeeIdentityMasking { get; init; } = true;

    /// <summary>"AllowWatermarkForScreenSharing" (T-627; same page): "This setting allows scheduling meetings with watermarking for screen
    /// sharing enabled." Teams defaults it to False; BlueChat keeps allowing it, as before the policy existed.</summary>
    public bool AllowWatermarkForScreenSharing { get; init; } = true;

    /// <summary>"AllowWatermarkForCameraVideo" (T-627): "This setting allows scheduling meetings with watermarking for video enabled."</summary>
    public bool AllowWatermarkForCameraVideo { get; init; } = true;

    /// <summary>"WatermarkForCameraVideoOpacity" / "WatermarkForScreenSharingOpacity: Allows the transparency of watermark to be customizable."
    /// and the "…Pattern" pair, "Allows the pattern design of watermark to be customizable." (T-759, same page; values not listed there):
    /// how opaque the text is, in percent, and whether it is tiled across the picture or written once across its middle (Centered).</summary>
    public int WatermarkForCameraVideoOpacity { get; init; } = DefaultWatermarkOpacity;

    public WatermarkPattern WatermarkForCameraVideoPattern { get; init; } = WatermarkPattern.Tiled;

    public int WatermarkForScreenSharingOpacity { get; init; } = DefaultWatermarkOpacity;

    public WatermarkPattern WatermarkForScreenSharingPattern { get; init; } = WatermarkPattern.Tiled;

    public const int DefaultWatermarkOpacity = 22, MinWatermarkOpacity = 5, MaxWatermarkOpacity = 80;

    /// <summary>"ParticipantNameChange" (T-664; Microsoft Tech Community "Edit your display name in Teams meetings", updated 2025-03-19, read 2026-12-15: "To access this feature, it must first be enabled by your organization's
    /// admin using this policy. This feature is turned off by default for all tenants."): on, this person's meetings may let people edit
    /// their display name.</summary>
    public bool ParticipantNameChange { get; init; }

    /// <summary>"LimitPresenterRolePermissions" (T-665; Microsoft Learn "Limit presenter role permissions for your org", updated 2026-07-09, read 2026-12-15): "Presenters can't enable or disable attendees' mics and cameras, change
    /// the roles of other participants, lower hands, or remove other participants from the meeting"; False "is the default value". Teams keeps
    /// it in the organisation's meeting configuration, so BlueChat reads it from the organisation's default meeting policy only, for everyone.</summary>
    public bool LimitPresenterRolePermissions { get; init; }

    /// <summary>"ExternalMeetingJoin" (T-666; Microsoft Learn "Prevent users from joining external Microsoft Teams meetings", updated 2026-07-09, read 2026-12-15): "People can join external meetings hosted by" Anyone ("This is the default value"),
    /// Only people in trusted orgs, or No one ("Users with this policy can only join in org meetings").</summary>
    public ExternalMeetingJoin ExternalMeetingJoin { get; init; } = ExternalMeetingJoin.EnabledForAnyone;

    /// <summary>"AnonymousUserAuthenticationMethod" (T-668; Set-CsTeamsMeetingPolicy, updated 2026-12-11, read 2026-12-15): "Determines how anonymous users will be authenticated when joining a
    /// meeting": "OneTimePasscode" (the default) "if you would like anonymous users to be sent a one time passcode to their email", "None, if you
    /// would like to disable authentication for anonymous users joining a meeting" — this person's meetings then never ask guests to verify (T-605).</summary>
    public AnonymousAuthentication AnonymousUserAuthenticationMethod { get; init; } = AnonymousAuthentication.OneTimePasscode;

    /// <summary>"ChannelRecordingDownload" (T-669; Set-CsTeamsMeetingPolicy, updated 2026-12-11, read 2026-12-15): "Controls how channel meeting
    /// recordings are saved, permissioned, and who can download them." "Allow" (the default): the channel's permissions apply; "Block": "Channel
    /// owners will have full rights to the recordings in this folder, but channel members will have read access without the ability to download."
    /// The policy of the meeting's organiser decides.</summary>
    public RecordingDownload ChannelRecordingDownload { get; init; } = RecordingDownload.Allow;

    /// <summary>"MeetingInviteLanguages" (T-628; same page): "Controls how the join information in meeting invitations is displayed by enforcing
    /// a common language or enabling up to two languages to be displayed." Empty: the organisation's language, as before.</summary>
    public IReadOnlyList<string> MeetingInviteLanguages { get; init; } = [];

    /// <summary>The languages BlueChat writes invitations in.</summary>
    public static readonly IReadOnlySet<string> InviteLanguages = new HashSet<string>(StringComparer.Ordinal) { "en", "vi" };

    /// <summary>"a default expiration time of 120 days"; "Minimum value: 1", "Maximum value: 99999", "-1 … never expire".
    /// "Any changes to this setting only affect newly created recordings."</summary>
    public int NewMeetingRecordingExpirationDays { get; init; } = 120;

    /// <summary>"Anonymous users can join a meeting unverified", the organiser's policy (Microsoft Learn "Manage anonymous
    /// participant access to Teams meetings, webinars, and town halls", learn.microsoft.com/microsoftteams/anonymous-users-in-meetings,
    /// updated 2026-11-07, read 2026-12-06). The page does not state the default; BlueChat's platform value is on.</summary>
    public bool AllowAnonymousUsersToJoinMeeting { get; init; } = true;

    /// <summary>"AllowAnonymousUsersToStartMeeting" (T-645; Set-CsTeamsMeetingPolicy, updated 2026-12-11, read 2026-12-15): "Determines whether
    /// anonymous users can initiate a meeting. Set this to TRUE to allow anonymous users to initiate a meeting. Set this to FALSE to
    /// prohibit them from initiating a meeting." No default on the page; BlueChat's is off, as before (they wait for someone of the
    /// organisation). Webinars and town halls are always started by their organisers.</summary>
    public bool AllowAnonymousUsersToStartMeeting { get; init; }

    // The rest from Set-CsTeamsMeetingPolicy (learn.microsoft.com/powershell/module/microsoftteams/set-csteamsmeetingpolicy,
    // updated 2026-12-02, read 2026-12-06), T-232 / docs/00 D81.

    /// <summary>"AllowMeetNow: Determines whether a user can start ad-hoc meetings." (BlueChat: Meet now in a channel.)</summary>
    public bool AllowMeetNow { get; init; } = true;

    /// <summary>"AllowPrivateMeetingScheduling: Determines whether a user can schedule private meetings."</summary>
    public bool AllowPrivateMeetingScheduling { get; init; } = true;

    /// <summary>"AllowChannelMeetingScheduling: Determines whether a user can schedule channel meetings."</summary>
    public bool AllowChannelMeetingScheduling { get; init; } = true;

    /// <summary>Who goes straight into the organiser's new meetings (the organiser can change it in the meeting's options).
    /// BlueChat's platform value keeps its default, people of the organisation.</summary>
    public AutoAdmittedUsers AutoAdmittedUsers { get; init; } = AutoAdmittedUsers.EveryoneInCompany;

    /// <summary>Who presents in the organiser's new meetings by default ("UserOverride": the organiser can change it).</summary>
    public PresenterRoleMode DesignatedPresenterRoleMode { get; init; } = PresenterRoleMode.EveryoneUserOverride;

    /// <summary>"AllowIPAudio: Determines whether audio is enabled in a user's meetings or calls. Set this to FALSE to prohibit the
    /// user from sharing their audio." Default True. The user's own policy: they still hear the others.</summary>
    public bool AllowIPAudio { get; init; } = true;

    /// <summary>"AllowIPVideo: Determines whether video is enabled in a user's meetings or calls. … FALSE to prohibit the user from
    /// sharing their video." They still see the others.</summary>
    public bool AllowIPVideo { get; init; } = true;

    /// <summary>"IPVideoMode" (T-671; Set-CsTeamsMeetingPolicy, updated 2026-12-11, read 2026-12-15): "Determines whether video can be turned on
    /// in meetings and group calls." "Set this to ENABLEDOUTGOINGINCOMING to allow outgoing and incoming video in the meeting." "Set this to
    /// DISABLED to prohibit outgoing and incoming video in the meeting." The person's own policy: they neither show nor see cameras.</summary>
    public IPMediaMode IPVideoMode { get; init; } = IPMediaMode.EnabledOutgoingIncoming;

    /// <summary>"IPAudioMode" (T-672, same page): "Determines whether audio can be turned on in meetings and group calls." "Set this to
    /// ENABLEDOUTGOINGINCOMING to allow outgoing and incoming audio in the meeting." "Set this to DISABLED to prohibit outgoing and incoming audio
    /// in the meeting." The person's own policy: they neither speak nor hear.</summary>
    public IPMediaMode IPAudioMode { get; init; } = IPMediaMode.EnabledOutgoingIncoming;

    /// <summary>"ScreenSharingMode: Determines the mode in which a user can share a screen in calls or meetings": SingleApplication,
    /// EntireScreen, Disabled. The browser lets the person pick what to share, so both share values allow sharing.</summary>
    public ScreenSharingMode ScreenSharingMode { get; init; } = ScreenSharingMode.EntireScreen;

    /// <summary>"Manage external bots and their access to meetings" (learn.microsoft.com/microsoftteams/manage-external-bots, updated
    /// 2026-11-24, read 2026-12-14; T-515): ExternalBotAccessMode, by default "When detected, require approval before joining".</summary>
    public ExternalBotAccessMode ExternalBotAccessMode { get; init; } = ExternalBotAccessMode.RequireApprovalWhenDetected;

    /// <summary>"MediaBitRateKb: Determines the media bit rate for audio/video/app sharing transmissions in meetings." (T-756; learn.microsoft.com
    /// Set-CsTeamsMeetingPolicy, updated 2026-12-11, read 2026-12-20): the most each stream a person sends may use, in kbit/s; null for no cap.</summary>
    public int? MediaBitRateKb { get; init; }

    public const int MinMediaBitRateKb = 30, MaxMediaBitRateKb = 100_000;

    /// <summary>"UsersCanAdmitFromLobby: This policy controls who can admit from the lobby." (T-757, same page): organisers and presenters
    /// (the meeting option's default), or organisers only, which the organiser's meetings then keep.</summary>
    public LobbyAdmitPolicy UsersCanAdmitFromLobby { get; init; } = LobbyAdmitPolicy.OrganizersAndPresenters;

    /// <summary>"CaptchaVerificationForMeetingJoin: Require a verification check for meeting join." (T-758, same page): NotRequired, or
    /// AnonymousUsersAndUntrustedOrganizations, "Anonymous users and people from untrusted organizations must complete a CAPTCHA challenge
    /// to join the meeting."</summary>
    public CaptchaVerification CaptchaVerificationForMeetingJoin { get; init; } = CaptchaVerification.NotRequired;

    /// <summary>"ExplicitRecordingConsent: Set participant agreement and notification for Recording, Transcript" (T-768, same page): Disabled
    /// ("Implicit consent, does not require participant agreement") or Enabled ("Explicit consent, requires participant agreement"), the
    /// organiser's.</summary>
    public RecordingConsentMode ExplicitRecordingConsent { get; init; } = RecordingConsentMode.Disabled;

    /// <summary>"LiveInterpretationEnabledType" (T-770, same page): DisabledUserOverride ("users to be able to use interpretation in meetings
    /// but by default it is disabled", the default) or Disabled ("prevents the option to be enabled in Meeting Options"), the organiser's.</summary>
    public LiveInterpretationMode LiveInterpretationEnabledType { get; init; } = LiveInterpretationMode.DisabledUserOverride;

    /// <summary>"End-to-end meeting encryption" (T-791; learn.microsoft.com "Manage end-to-end encryption for Microsoft Teams meetings and
    /// one-to-one calls", updated 2026-10-06): "Not enabled, but users can enable" (DisabledUserOverride, the default: "For meetings, E2EE is
    /// enabled by default in the Global (Org-wide default) enhanced encryption policy") or "Not enabled". Teams keeps it in its enhanced
    /// encryption policy; here it is part of the meeting policy.</summary>
    public EndToEndCallMode MeetingEndToEndEncryption { get; init; } = EndToEndCallMode.DisabledUserOverride;

    /// <summary>"AllowCartCaptionsScheduling" (T-797; learn.microsoft.com "Set-CsTeamsMeetingPolicy", updated 2026-12-11): "Determines
    /// whether a user can add a URL for captions from a Communications Access Real-Time Translation (CART) captioner": EnabledUserOverride
    /// (on by default in new meetings, may be turned off), DisabledUserOverride (off by default, may be turned on; the default) or
    /// Disabled (no CART captions in the organiser's meetings).</summary>
    public CartCaptionsMode AllowCartCaptionsScheduling { get; init; } = CartCaptionsMode.DisabledUserOverride;

    /// <summary>"Include attendees in the report" (T-800; learn.microsoft.com "Manage the attendance and engagement report for meetings and
    /// events in Microsoft Teams", updated 2026-10-06; PowerShell AllowTrackingInReport): EnabledUserOverride "Yes, but attendees can opt out"
    /// (the default), DisabledUserOverride "No, but attendees can opt in", Always ("attendees can't opt out"), Never ("attendees can't opt
    /// in") — about the attendee who has this policy, through their "Identify me in attendance reports".</summary>
    public AttendanceTracking AllowTrackingInReport { get; init; } = AttendanceTracking.EnabledUserOverride;

    /// <summary>"Attendee information" (T-801; same page): "Show everything" (FullInformation, the default) or "Only show who attended"
    /// (IdentityOnly: "Excludes attendees' join times, leave times, and in-meeting duration"), in the reports of this organiser's meetings;
    /// webinars and town halls follow the events policy's (T-667).</summary>
    public ReportInfo InfoShownInReportMode { get; init; } = ReportInfo.FullInformation;

    /// <summary>"Organizers can chat with lobby participants" (T-802; learn.microsoft.com "Teams settings and policies reference", updated
    /// 2026-12-03, On by default): "When On, Organizers can chat with attendees waiting in the meeting lobby"; "To enable this policy, Meeting
    /// chat policy must be set to On". Set-CsTeamsMeetingPolicy's LobbyChat ("Determines whether chat messages are allowed in the lobby").
    /// The organiser's policy decides for their meetings.</summary>
    public bool LobbyChat { get; init; } = true;
}

[JsonConverter(typeof(JsonStringEnumConverter<LiveInterpretationMode>))]
public enum LiveInterpretationMode
{
    DisabledUserOverride,
    Disabled,
}

[JsonConverter(typeof(JsonStringEnumConverter<AttendanceTracking>))]
public enum AttendanceTracking
{
    EnabledUserOverride,
    DisabledUserOverride,
    Always,
    Never,
}

[JsonConverter(typeof(JsonStringEnumConverter<CartCaptionsMode>))]
public enum CartCaptionsMode
{
    DisabledUserOverride,
    EnabledUserOverride,
    Disabled,
}

[JsonConverter(typeof(JsonStringEnumConverter<RecordingConsentMode>))]
public enum RecordingConsentMode
{
    Disabled,
    Enabled,
}

[JsonConverter(typeof(JsonStringEnumConverter<ExternalBotAccessMode>))]
public enum ExternalBotAccessMode
{
    /// <summary>"Bots aren't detected or marked": they follow the meeting's lobby settings like anyone joining by the link.</summary>
    AllowBots,

    /// <summary>Detected bots wait in the lobby whatever the meeting's lobby settings, until someone lets them in one by one.</summary>
    RequireApprovalWhenDetected,

    /// <summary>Detected bots are turned away; nobody can let them in.</summary>
    BlockDetectedBots,
}

[JsonConverter(typeof(JsonStringEnumConverter<WatermarkPattern>))]
public enum WatermarkPattern
{
    Tiled,
    Centered,
}

[JsonConverter(typeof(JsonStringEnumConverter<CaptchaVerification>))]
public enum CaptchaVerification
{
    NotRequired,
    AnonymousUsersAndUntrustedOrganizations,
}

[JsonConverter(typeof(JsonStringEnumConverter<LobbyAdmitPolicy>))]
public enum LobbyAdmitPolicy
{
    OrganizersAndPresenters,
    OrganizersOnly,
}

[JsonConverter(typeof(JsonStringEnumConverter<AutoAdmittedUsers>))]
public enum AutoAdmittedUsers
{
    OrganizerOnly,
    InvitedUsers,
    EveryoneInCompany,
    Everyone,
}

[JsonConverter(typeof(JsonStringEnumConverter<PresenterRoleMode>))]
public enum PresenterRoleMode
{
    OrganizerOnlyUserOverride,
    EveryoneInCompanyUserOverride,
    EveryoneUserOverride,
}

/// <summary>
/// Calling policy settings for calls in chats (spec §10.2, T-233, docs/00 D56), from Microsoft Learn "Set-CsTeamsCallingPolicy"
/// (learn.microsoft.com/powershell/module/teams/set-csteamscallingpolicy, updated 2026-10-15, read 2026-12-06). Meetings follow
/// the meeting policy instead.
/// </summary>
public sealed record CallingPolicySettings
{
    /// <summary>AllowPrivateCalling: "Controls all calling capabilities in Teams. Turning this off will turn off all calling
    /// functionality in Teams." The page gives no default; BlueChat's platform value is on.</summary>
    public bool AllowPrivateCalling { get; init; } = true;

    /// <summary>"AllowCallForwardingToUser" (T-636; Set-CsTeamsCallingPolicy, updated 2026-12-09, read 2026-12-15): "Enables the user to
    /// configure in the Microsoft Teams client call forwarding or simultaneous ringing of inbound calls to other users in your tenant."</summary>
    public bool AllowCallForwardingToUser { get; init; } = true;

    /// <summary>"AllowCallGroups" (T-636): "Enables the user to configure call groups in the Microsoft Teams client and that inbound calls
    /// should be routed to call groups."</summary>
    public bool AllowCallGroups { get; init; } = true;

    /// <summary>"AllowDelegation" (T-636): "Enables the user to configure delegation in the Microsoft Teams client and that inbound calls to
    /// be routed to delegates".</summary>
    public bool AllowDelegation { get; init; } = true;

    /// <summary>"AllowCloudRecordingForCalls" (T-637; same page): "Determines whether cloud recording is allowed in a user's 1:1 Teams or PSTN
    /// calls. Set this to True to allow the user to be able to record 1:1 calls." The page gives no default; BlueChat's is on, as for
    /// meetings.</summary>
    public bool AllowCloudRecordingForCalls { get; init; } = true;

    /// <summary>"CallRecordingExpirationDays" (T-637): "Sets the expiration of the recorded 1:1 calls. Default is 60 days." -1: never.</summary>
    public int CallRecordingExpirationDays { get; init; } = 60;

    /// <summary>"MusicOnHoldEnabledType" (T-638; same page): "turn on or turn off the music on hold when a caller is placed on hold".
    /// Enabled — "This is the default"; Disabled — "Music on hold is disabled"; UserOverride — "For now, setting the value to UserOverride is
    /// the same as Enabled." It is the policy of the one who puts the call on hold.</summary>
    public MusicOnHold MusicOnHoldEnabledType { get; init; } = MusicOnHold.Enabled;

    /// <summary>"RealTimeText" (T-639): "Allows users to use real time text during a call" — 1:1 calls (meetings and group calls follow
    /// the meeting policy); "This policy setting is on by default."</summary>
    public bool RealTimeText { get; init; } = true;

    /// <summary>BusyOnBusyEnabledType, "how incoming calls are handled when a user is already in a call or conference or has a call placed
    /// on hold": Enabled — "New or incoming calls will be rejected with a busy signal"; Unanswered — "The user's unanswered settings will
    /// take effect" (BlueChat has no voicemail or forwarding: the call is not presented and goes to the person as missed, the caller is
    /// not told busy); Disabled — "presented to the user"; UserOverride — "Users can set their busy options directly from call settings"
    /// (their own setting, presented when they set nothing).</summary>
    public BusyOnBusyMode BusyOnBusy { get; init; } = BusyOnBusyMode.Disabled;

    /// <summary>"AllowVoicemail: Enables inbound calls to be routed to voicemail." (T-760, Set-CsTeamsCallingPolicy, updated 2026-12-09):
    /// AlwaysEnabled — unanswered calls always go to voicemail; AlwaysDisabled — never; UserOverride — as the person's own setting says.</summary>
    public VoicemailMode AllowVoicemail { get; init; } = VoicemailMode.UserOverride;

    /// <summary>"End-to-end call encryption": "Not enabled, but users can enable" (DisabledUserOverride) or "Not enabled" (Disabled); "For
    /// one-to-one calls, E2EE is disabled by default" (T-790; learn.microsoft.com "Manage end-to-end encryption for Microsoft Teams meetings and
    /// one-to-one calls", updated 2026-10-06). Teams keeps it in its own enhanced encryption policy; here it is part of the calling policy.</summary>
    public EndToEndCallMode CallingEndtoEndEncryptionEnabledType { get; init; } = EndToEndCallMode.Disabled;

    /// <summary>"ReceiveSurveysMode" (T-803; learn.microsoft.com "Set-CsTeamsFeedbackPolicy", updated 2025-08-01): Enabled "to allow users
    /// who are assigned the policy to receive the survey" (the default), "EnabledUserOverride to have users receive the survey and allow them
    /// to opt out", or Disabled. Teams keeps it in its feedback policy; here it is part of the calling policy, for the call quality survey.</summary>
    public SurveysMode ReceiveSurveysMode { get; init; } = SurveysMode.Enabled;

    /// <summary>"RecordingAndTranscriptionAudioNotification" (T-806; Set-CsTeamsCallingPolicy, updated 2026-12-09): "whether audio notifications
    /// will be played when recording or transcription starts/stops for applied users/groups"; Enabled or Disabled (the default).</summary>
    public AudioNotificationMode RecordingAndTranscriptionAudioNotification { get; init; } = AudioNotificationMode.Disabled;

    /// <summary>"InboundFederatedCallRoutingTreatment" (T-808; Set-CsTeamsCallingPolicy, updated 2026-12-09): "how inbound federated calls
    /// should be routed": RegularIncoming ("No changes are made to default inbound routing. This is the default setting.") or Unanswered (not
    /// rung; the call rings on for the caller and ends unanswered). Teams' Voicemail value is not offered: BlueChat keeps no voicemail for a
    /// call from another organisation.</summary>
    public FederatedCallTreatment InboundFederatedCallRoutingTreatment { get; init; } = FederatedCallTreatment.RegularIncoming;
}

[JsonConverter(typeof(JsonStringEnumConverter<FederatedCallTreatment>))]
public enum FederatedCallTreatment
{
    RegularIncoming,
    Unanswered,
}

[JsonConverter(typeof(JsonStringEnumConverter<AudioNotificationMode>))]
public enum AudioNotificationMode
{
    Disabled,
    Enabled,
}

[JsonConverter(typeof(JsonStringEnumConverter<SurveysMode>))]
public enum SurveysMode
{
    Enabled,
    EnabledUserOverride,
    Disabled,
}

[JsonConverter(typeof(JsonStringEnumConverter<EndToEndCallMode>))]
public enum EndToEndCallMode
{
    Disabled,
    DisabledUserOverride,
}

[JsonConverter(typeof(JsonStringEnumConverter<VoicemailMode>))]
public enum VoicemailMode
{
    UserOverride,
    AlwaysEnabled,
    AlwaysDisabled,
}

/// <summary>
/// Events policy (webinars and town halls, spec §10.2, T-234, docs/00 D63), the organiser's, from Microsoft Learn
/// "Set-CsTeamsEventsPolicy" (learn.microsoft.com/powershell/module/microsoftteams/set-csteamseventspolicy, updated 2026-08-05,
/// read 2026-12-06) and "Set up webinars and town halls" (learn.microsoft.com/microsoftteams/set-up-events, updated
/// 2026-11-07): "By default, both settings are set to Everyone"; AllowWebinars and AllowTownhalls "Enabled (Default)".
/// </summary>
public sealed record EventsPolicySettings
{
    /// <summary>"governs if a user can create an event up to 1,000 attendees". Off later: "they can't run or start the event".</summary>
    public bool AllowWebinars { get; init; } = true;

    /// <summary>"governs if a user can create an event optimized for large audiences".</summary>
    public bool AllowTownhalls { get; init; } = true;

    /// <summary>Who may register for and join webinars: Everyone (including people without an account) or the organisation only.</summary>
    public EventAccess EventAccessType { get; init; } = EventAccess.Everyone;

    /// <summary>Who may enter a town hall: "Anyone with the join link", or the organisation only.</summary>
    public EventAccess TownhallEventAttendeeAccess { get; init; } = EventAccess.Everyone;

    /// <summary>"Determines whether recording is allowed" (default Enabled), webinars and town halls apart.</summary>
    public bool RecordingForWebinar { get; init; } = true;

    public bool RecordingForTownhall { get; init; } = true;

    /// <summary>"AllowedWebinarTypesForRecordingPublish" (T-809; Set-CsTeamsEventsPolicy, updated 2026-08-05): "which types of events up to 1,000
    /// attendees can have their recordings published": None, InviteOnly, EveryoneInCompanyIncludingGuests, Everyone. Read as the widest
    /// audience whose webinar may publish (the settings reference's "Event types up to 1k that may publish recordings", default "Public"):
    /// a private webinar (the organisation) needs EveryoneInCompanyIncludingGuests or Everyone, a public one Everyone. BlueChat has no
    /// invite-only webinars, so InviteOnly publishes none.</summary>
    public RecordingPublishTypes AllowedWebinarTypesForRecordingPublish { get; init; } = RecordingPublishTypes.Everyone;

    /// <summary>"AllowedTownhallTypesForRecordingPublish" (T-1044): the same for town halls; learn.microsoft.com/microsoftteams/manage-vod-publishing
    /// (updated 2026-11-07) names Everyone as the default.</summary>
    public RecordingPublishTypes AllowedTownhallTypesForRecordingPublish { get; init; } = RecordingPublishTypes.Everyone;

    /// <summary>"BroadcastPremiumApps" (T-811; Set-CsTeamsEventsPolicy, updated 2026-08-05): "whether an organizer of an event optimized for a
    /// large audience may add an app that is accessible by everyone, including attendees"; "only certain apps, such as Polls, are supported for
    /// everyone". Enabled (the default) or Disabled: the town hall's polls reach its attendees only when on.</summary>
    public bool BroadcastPremiumApps { get; init; } = true;

    /// <summary>"TownhallMaxResolution" (T-670; Set-CsTeamsEventsPolicy, updated 2026-08-05, read 2026-12-15): "This policy sets the maximum
    /// video resolution supported in events optimized for a large audience." "Max720p", "Max1080p", and "MicrosoftManaged" (the default): "up
    /// to 720p except for those customers whose networks have been assessed by Microsoft to support up to 1080p" — BlueChat assesses no
    /// networks, so it means 720p.</summary>
    public TownhallResolution TownhallMaxResolution { get; init; } = TownhallResolution.MicrosoftManaged;

    /// <summary>"HighBitrateForTownhall" (T-670, same page): "This policy controls whether high-bitrate streaming is enabled for events optimized
    /// for a large audience." "Enabled", "Disabled" (the default).</summary>
    public FeatureSwitch HighBitrateForTownhall { get; init; } = FeatureSwitch.Disabled;

    /// <summary>"AllowEngagementReport" (T-646; Set-CsTeamsEventsPolicy, updated 2026-08-05, read 2026-12-15): "Controls whether attendance
    /// and engagement reports are allowed for events." Enabled "On, but organizers can turn it off."; Disabled "Off, but organizers can turn
    /// it on."; ForceEnabled "On. Organizers cannot turn off attendance and engagement reports."; ForceDisabled "Off. Organizers cannot view
    /// or download attendance and engagement reports." Default Enabled. Webinars and town halls follow it instead of the meeting policy.</summary>
    public EventEngagementReport AllowEngagementReport { get; init; } = EventEngagementReport.Enabled;

    /// <summary>"InfoShownInReportMode" (T-667; Set-CsTeamsEventsPolicy, updated 2026-08-05, read 2026-12-15): "Controls what information is
    /// shown in attendance reports." "FullInformation: Full attendee information is shown in the report." (the default) "IdentityOnly: Only
    /// attendee identity is shown in the report." — who came (name and address), not when, for how long or in which role.</summary>
    public ReportInfo InfoShownInReportMode { get; init; } = ReportInfo.FullInformation;

    /// <summary>"TownhallChatExperience" (T-647; Microsoft Learn "Manage chat for Teams events", updated 2026-11-07, read 2026-12-15): Optimized
    /// "This is the default value. Organizers with this policy can turn on chat for their attendees."; None "Organizers with this policy can't
    /// turn on chat for their attendees."</summary>
    public TownhallChat TownhallChatExperience { get; init; } = TownhallChat.Optimized;

    /// <summary>"AllowedQuestionTypesInRegistrationForm" (T-648; Microsoft Learn "Manage the registration form for Teams events", updated
    /// 2026-11-07, read 2026-12-15): DefaultOnly "can require attendees to only answer required questions", DefaultAndPredefinedOnly "only answer
    /// standard and required questions", AllQuestions "This is the default value" (standard, required and custom).</summary>
    public RegistrationQuestions AllowedQuestionTypesInRegistrationForm { get; init; } = RegistrationQuestions.AllQuestions;

    /// <summary>"AllowEmailEditing" (T-655; Microsoft Learn "Manage email communications for Teams town halls and webinars", updated 2026-10-06,
    /// read 2026-12-15): Enabled "This is the default value. Organizers and co-organizers can edit all email templates for their events.";
    /// Disabled "Organizers and co-organizers can't edit any email templates for their events."</summary>
    public bool AllowEmailEditing { get; init; } = true;
}

[JsonConverter(typeof(JsonStringEnumConverter<RegistrationQuestions>))]
public enum RegistrationQuestions
{
    AllQuestions,
    DefaultAndPredefinedOnly,
    DefaultOnly,
}

[JsonConverter(typeof(JsonStringEnumConverter<TownhallChat>))]
public enum TownhallChat
{
    Optimized,
    None,
}

[JsonConverter(typeof(JsonStringEnumConverter<EventEngagementReport>))]
public enum EventEngagementReport
{
    Enabled,
    Disabled,
    ForceEnabled,
    ForceDisabled,
}

/// <summary>
/// Guest access (spec §10.2, T-236, docs/00 D64), from Microsoft Learn "Configure guest access in Microsoft Teams"
/// (learn.microsoft.com/microsoftteams/set-up-guests, updated 2026-08-07, read 2026-12-06): "an organization-wide setting" —
/// the organisation's default Guest policy (a guest may also be given another). Applies only to guest accounts (BlueID
/// <c>acct = guest</c>); Microsoft gives no defaults, BlueChat's platform values are on.
/// </summary>
public sealed record GuestPolicySettings
{
    /// <summary>"Guest access": off and "existing guests lose access" (they are kept, and come back when it is on again).</summary>
    public bool AllowGuestAccess { get; init; } = true;

    /// <summary>"Make private calls".</summary>
    public bool AllowPrivateCalling { get; init; } = true;

    /// <summary>"Video conferencing": their camera in calls and meetings.</summary>
    public bool AllowVideo { get; init; } = true;

    /// <summary>"Screen sharing": Not enabled, Single application, Entire screen. The browser lets the person pick what to share,
    /// so BlueChat cannot keep it to one application: both share values allow sharing.</summary>
    public ScreenSharingMode ScreenSharing { get; init; } = ScreenSharingMode.EntireScreen;

    /// <summary>"Meet now in channels".</summary>
    public bool AllowMeetNow { get; init; } = true;

    /// <summary>"Edit sent messages", "Delete sent messages".</summary>
    public bool AllowEditSentMessages { get; init; } = true;

    public bool AllowDeleteSentMessages { get; init; } = true;

    /// <summary>"Chat": chats with people (channel conversations are the team's).</summary>
    public bool AllowChat { get; init; } = true;

    // T-817, Microsoft Learn "Set-CsTeamsGuestMessagingConfiguration" (updated 2026-12-10, read 2026-12-21).
    /// <summary>"AllowStickers": "Determines if stickers are available for use."</summary>
    public bool AllowStickers { get; init; } = true;
    /// <summary>"AllowUserDeleteChat" (default TRUE): "allow users to permanently delete their one-on-one chat, group chat, and meeting chat
    /// as participants (this deletes the chat only for them, not other users in the chat)."</summary>
    public bool AllowUserDeleteChat { get; init; } = true;
    /// <summary>"UsersCanDeleteBotMessages" (default False): "Determines whether a user is allowed to delete messages sent by bots."
    /// Both this and the messaging policy must allow it.</summary>
    public bool UsersCanDeleteBotMessages { get; init; }
}

/// <summary>
/// External access per person (T-239, docs/00 D88), from Microsoft Learn "Manage external meetings and chat with people and
/// organizations using Microsoft identities" (learn.microsoft.com/microsoftteams/trusted-organizations-external-meetings-chat,
/// updated 2026-08-07, read 2026-12-08): "both the organization setting and a user policy must allow it" for people to chat with
/// another organisation. The organisation setting is BlueID's (contract 4.6); this is the person's. On on the platform.
/// </summary>
public sealed record ExternalAccessPolicySettings
{
    /// <summary>Chat (and see presence) with people of other organisations the organisation allows.</summary>
    public bool AllowExternalChat { get; init; } = true;

    /// <summary>"Allow or block external domains" for the people of the policy (T-900, same page, read 2026-12-22): "Use organization
    /// settings … This configuration is the default", "Allow only specific external domains", "Block only specific external domains".
    /// BlueID still decides for the organisations, so a policy narrows what the organisation allows.</summary>
    public ExternalDomainRule CommunicationWithExternalOrgs { get; init; } = ExternalDomainRule.OrganizationDefault;

    public IReadOnlyList<string> AllowedExternalDomains { get; init; } = [];
    public IReadOnlyList<string> BlockedExternalDomains { get; init; } = [];

    /// <summary>"the entries are limited to 100 domains per each policy".</summary>
    public const int MaxDomains = 100;

    /// <summary>Whether the person may chat with someone of another organisation with this e-mail address. A domain does not cover its
    /// subdomains ("By default, when you block domains, subdomains aren't blocked").</summary>
    public bool Allows(string? address)
    {
        var domain = address?.Trim() is { } a && a.LastIndexOf('@') is >= 0 and var at ? a[(at + 1)..] : null;
        return AllowExternalChat && CommunicationWithExternalOrgs switch
        {
            ExternalDomainRule.AllowSpecificExternalDomains => domain is not null && AllowedExternalDomains.Contains(domain, StringComparer.OrdinalIgnoreCase),
            ExternalDomainRule.BlockSpecificExternalDomains => domain is null || !BlockedExternalDomains.Contains(domain, StringComparer.OrdinalIgnoreCase),
            _ => true,
        };
    }

    public static bool AreDomains(IReadOnlyList<string> domains) => domains.Count <= MaxDomains
        && domains.All(d => d is { Length: <= 253 } && d.Contains('.', StringComparison.Ordinal) && Uri.CheckHostName(d) == UriHostNameType.Dns);
}

[JsonConverter(typeof(JsonStringEnumConverter<ExternalDomainRule>))]
public enum ExternalDomainRule
{
    OrganizationDefault,
    AllowSpecificExternalDomains,
    BlockSpecificExternalDomains,
}

/// <summary>
/// App permission policy (T-237, docs/00 D73), from Microsoft Learn "Manage app permission policies in Microsoft Teams"
/// (learn.microsoft.com/microsoftteams/teams-app-permission-policies, updated 2026-02-27, read 2026-12-06): "You control the
/// access on a per-user and per-app basis"; "A user can't interact with any functionality of an app that the user isn't allowed
/// to use". A policy blocks some of BlueChat's own apps (<see cref="BuiltInApps"/>) and of the organisation's tab apps
/// (<see cref="TenantAppKey"/>, D87), Teams' "Block specific apps and allow all others". Nothing is blocked on the platform.
/// </summary>
public sealed record AppPermissionPolicySettings
{
    public IReadOnlyList<string> BlockedApps { get; init; } = [];

    public bool Allows(string app) => !BlockedApps.Contains(app, StringComparer.Ordinal);

    /// <summary>Whether the organisation's app with this id may be used: its tabs shown, added, and its token given.</summary>
    public bool AllowsTenantApp(Guid appId) => Allows(TenantAppKey(appId));

    /// <summary>How an organisation's app is named in <see cref="BlockedApps"/>: <c>app:</c> and its id.</summary>
    public static string TenantAppKey(Guid appId) => "app:" + appId.ToString("D");

    /// <summary>A built-in app's name or <c>app:</c> and an id.</summary>
    public static bool IsKnown(string app) => BuiltInApps.All.Contains(app, StringComparer.Ordinal)
        || (app.StartsWith("app:", StringComparison.Ordinal) && Guid.TryParseExact(app[4..], "D", out var id) && TenantAppKey(id) == app);
}

/// <summary>
/// App setup policy (T-237, docs/00 D73): the apps pinned on the app bar, in this order, and whether people pin their own.
/// Microsoft Learn "Manage agents and app setup policies in Microsoft Teams" (updated 2026-08-18, read 2026-12-07): admins "set the
/// order the apps show up for your users in the Teams app bar"; with "User pinning" users "pin agents and apps and change the order",
/// their pins "display below those pinned by the admins", and they "can unpin an agent or app that is pinned via app setup policy if
/// user pinning is allowed"; turned off, "only the agents and apps pinned by the admins are available in the app bar".
/// </summary>
public sealed record AppSetupPolicySettings
{
    public IReadOnlyList<string> PinnedApps { get; init; } = RailApps.DefaultPinned;

    public bool UserPinning { get; init; } = true;

    /// <summary>The person may send custom apps for the organisation's approval (T-214); off unless an admin turns it on.</summary>
    public bool UploadCustomApps { get; init; }

    /// <summary>The organisation's bots installed for the person (T-237). Microsoft Learn teams-app-setup-policies (updated 2026-08-18,
    /// read 2026-12-13): "Setup policies let you add the allowed agents and apps on behalf of users when they use Teams"; "Users can't
    /// remove an agent or app from their client if an admin adds it". BlueChat installs them the next time the person opens BlueChat.</summary>
    public IReadOnlyList<Guid> InstalledBots { get; init; } = [];

    public const int MaxInstalledBots = 100;
}

/// <summary>The apps of BlueChat's app bar; one not pinned is under "More apps".</summary>
public static class RailApps
{
    public static readonly IReadOnlyList<string> All = ["activity", "chat", "teams", "calendar", "calls", "files", "apps", "events"];

    /// <summary>Pinned until an admin sets the bar up: all but Events (T-834), which waits under "More apps".</summary>
    public static readonly IReadOnlyList<string> DefaultPinned = ["activity", "chat", "teams", "calendar", "calls", "files", "apps"];

    /// <summary>Known apps, each once.</summary>
    public static bool Valid(IReadOnlyList<string>? apps) =>
        apps is not null && apps.All(app => All.Contains(app, StringComparer.Ordinal)) && apps.Distinct(StringComparer.Ordinal).Count() == apps.Count;
}

/// <summary>The apps BlueChat comes with (the Apps page lists them).</summary>
public static class BuiltInApps
{
    public const string IncomingWebhook = "incomingWebhook";
    public const string OutgoingWebhook = "outgoingWebhook";
    public const string Website = "website";
    public const string Polls = "polls";
    public const string Workflows = "workflows";

    public static readonly IReadOnlyList<string> All = [IncomingWebhook, OutgoingWebhook, Website, Polls, Workflows];
}

[JsonConverter(typeof(JsonStringEnumConverter<AudioMessages>))]
public enum AudioMessages
{
    ChatsAndChannels,
    ChatsOnly,
    Disabled,
}

[JsonConverter(typeof(JsonStringEnumConverter<WhoCanRecord>))]
public enum WhoCanRecord
{
    OrganizersAndPresentersOnly,
    OrganizersAndCoOrganizersOnly,
}

[JsonConverter(typeof(JsonStringEnumConverter<PasscodeComplexity>))]
public enum PasscodeComplexity
{
    Default,
    NumericOnly,
}

[JsonConverter(typeof(JsonStringEnumConverter<QnAEngagementMode>))]
public enum QnAEngagementMode
{
    Enabled,
    Disabled,
}

[JsonConverter(typeof(JsonStringEnumConverter<MeetingDetailsUsers>))]
public enum MeetingDetailsUsers
{
    UsersAllowedToByPassTheLobby,
    Everyone,
    None,
}

[JsonConverter(typeof(JsonStringEnumConverter<EngagementReportMode>))]
public enum EngagementReportMode
{
    Enabled,
    Disabled,
    ForceEnabled,
}

/// <summary>Whose meetings a person signed in with their own account joins (T-666). BlueChat's trusted organisations are those external
/// access lets them reach by direct connect (BlueID contract 4.6), the same trust shared channels rely on.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ChatPermissionRole>))]
public enum ChatPermissionRole
{
    Restricted,
    Limited,
    Full,
}

[JsonConverter(typeof(JsonStringEnumConverter<IPMediaMode>))]
public enum IPMediaMode
{
    EnabledOutgoingIncoming,
    Disabled,
}

[JsonConverter(typeof(JsonStringEnumConverter<TownhallResolution>))]
public enum TownhallResolution
{
    MicrosoftManaged,
    Max720p,
    Max1080p,
}

[JsonConverter(typeof(JsonStringEnumConverter<FeatureSwitch>))]
public enum FeatureSwitch
{
    Disabled,
    Enabled,
}

[JsonConverter(typeof(JsonStringEnumConverter<RecordingDownload>))]
public enum RecordingDownload
{
    Allow,
    Block,
}

[JsonConverter(typeof(JsonStringEnumConverter<AnonymousAuthentication>))]
public enum AnonymousAuthentication
{
    OneTimePasscode,
    None,
}

[JsonConverter(typeof(JsonStringEnumConverter<ReportInfo>))]
public enum ReportInfo
{
    FullInformation,
    IdentityOnly,
}

[JsonConverter(typeof(JsonStringEnumConverter<ExternalMeetingJoin>))]
public enum ExternalMeetingJoin
{
    EnabledForAnyone,
    EnabledForTrustedOrgs,
    Disabled,
}

[JsonConverter(typeof(JsonStringEnumConverter<ScreenSharingMode>))]
public enum ScreenSharingMode
{
    Disabled,
    SingleApplication,
    EntireScreen,
}

[JsonConverter(typeof(JsonStringEnumConverter<RecordingPublishTypes>))]
public enum RecordingPublishTypes
{
    None,
    InviteOnly,
    EveryoneInCompanyIncludingGuests,
    Everyone,
}

[JsonConverter(typeof(JsonStringEnumConverter<EventAccess>))]
public enum EventAccess
{
    Everyone,

    /// <summary>EveryoneInCompanyExcludingGuests: "allow only in-tenant users to register and join the event".</summary>
    EveryoneInCompanyExcludingGuests,
}

[JsonConverter(typeof(JsonStringEnumConverter<MusicOnHold>))]
public enum MusicOnHold
{
    Enabled,
    Disabled,
    UserOverride,
}

[JsonConverter(typeof(JsonStringEnumConverter<BusyOnBusyMode>))]
public enum BusyOnBusyMode
{
    Disabled,
    Enabled,
    Unanswered,
    UserOverride,
}

[JsonConverter(typeof(JsonStringEnumConverter<ReadReceiptsMode>))]
public enum ReadReceiptsMode
{
    UserControlled,
    OnForEveryone,
    OffForEveryone,
}

public interface IPolicyResolver
{
    Task<MessagingPolicySettings> MessagingAsync(Guid userId, CancellationToken ct = default);

    Task<TeamsPolicySettings> TeamsAsync(Guid userId, CancellationToken ct = default);

    Task<MeetingPolicySettings> MeetingAsync(Guid userId, CancellationToken ct = default);

    /// <summary>The organisation's "LimitPresenterRolePermissions" (T-665): its default meeting policy, whoever the meeting is for.</summary>
    Task<bool> PresentersLimitedAsync(CancellationToken ct = default);

    /// <summary>Whether the organisation supervises chats (T-673): its default messaging policy, for everyone.</summary>
    Task<bool> ChatsSupervisedAsync(CancellationToken ct = default);

    Task<CallingPolicySettings> CallingAsync(Guid userId, CancellationToken ct = default);

    Task<EventsPolicySettings> EventsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Guest access for a guest account; null for a member (docs/00 D64).</summary>
    Task<GuestPolicySettings?> GuestAsync(Guid userId, CancellationToken ct = default);

    Task<AppPermissionPolicySettings> AppsAsync(Guid userId, CancellationToken ct = default);

    Task<AppSetupPolicySettings> AppSetupAsync(Guid userId, CancellationToken ct = default);

    Task<ExternalAccessPolicySettings> ExternalAccessAsync(Guid userId, CancellationToken ct = default);
}

/// <summary>Resolves the effective policy of a user: the directly assigned policy, else the tenant default, else the
/// platform values. Keys missing from the stored settings keep the platform value.</summary>
public sealed class PolicyResolver(BlueChatDbContext db, Microsoft.Extensions.Caching.Memory.IMemoryCache cache) : IPolicyResolver
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<MessagingPolicySettings> MessagingAsync(Guid userId, CancellationToken ct = default)
    {
        var settings = Parse<MessagingPolicySettings>(await EffectiveSettingsAsync(PolicyType.Messaging, userId, ct));
        // A guest also has the organisation's guest access settings (docs/00 D64).
        return await GuestAsync(userId, ct) is { } guest
            ? settings with
            {
                AllowEditSentMessages = settings.AllowEditSentMessages && guest.AllowEditSentMessages,
                AllowDeleteSentMessages = settings.AllowDeleteSentMessages && guest.AllowDeleteSentMessages,
                AllowStickers = settings.AllowStickers && guest.AllowStickers,
                AllowUserDeleteChat = settings.AllowUserDeleteChat && guest.AllowUserDeleteChat,
                UsersCanDeleteBotMessages = settings.UsersCanDeleteBotMessages && guest.UsersCanDeleteBotMessages,
            }
            : settings;
    }

    public async Task<AppPermissionPolicySettings> AppsAsync(Guid userId, CancellationToken ct = default) =>
        Parse<AppPermissionPolicySettings>(await EffectiveSettingsAsync(PolicyType.AppPermission, userId, ct));

    public async Task<AppSetupPolicySettings> AppSetupAsync(Guid userId, CancellationToken ct = default) =>
        Parse<AppSetupPolicySettings>(await EffectiveSettingsAsync(PolicyType.AppSetup, userId, ct));

    public async Task<GuestPolicySettings?> GuestAsync(Guid userId, CancellationToken ct = default)
    {
        // Whether someone is a guest changes only with their BlueID account (the identity is cached as long), so asked once a
        // minute, not on every message they send (docs/00 D68).
        var key = $"bc:is-guest:{userId}";
        if (!cache.TryGetValue(key, out bool guest))
        {
            guest = await db.Users.AnyAsync(u => u.Id == userId && u.IsGuest, ct);
            cache.Set(key, guest, TimeSpan.FromSeconds(60));
        }

        return guest ? Parse<GuestPolicySettings>(await EffectiveSettingsAsync(PolicyType.Guest, userId, ct)) : null;
    }

    public async Task<ExternalAccessPolicySettings> ExternalAccessAsync(Guid userId, CancellationToken ct = default) =>
        Parse<ExternalAccessPolicySettings>(await EffectiveSettingsAsync(PolicyType.ExternalAccess, userId, ct));

    public async Task<TeamsPolicySettings> TeamsAsync(Guid userId, CancellationToken ct = default) =>
        Parse<TeamsPolicySettings>(await EffectiveSettingsAsync(PolicyType.Teams, userId, ct));

    public async Task<bool> ChatsSupervisedAsync(CancellationToken ct = default) =>
        Parse<MessagingPolicySettings>(await db.Policies.Where(policy => policy.Type == PolicyType.Messaging && policy.IsDefault)
            .Select(policy => policy.Settings).FirstOrDefaultAsync(ct)).AllowRoleBasedChatPermissions;

    public async Task<bool> PresentersLimitedAsync(CancellationToken ct = default) =>
        Parse<MeetingPolicySettings>(await db.Policies.Where(policy => policy.Type == PolicyType.Meeting && policy.IsDefault)
            .Select(policy => policy.Settings).FirstOrDefaultAsync(ct)).LimitPresenterRolePermissions;

    public async Task<MeetingPolicySettings> MeetingAsync(Guid userId, CancellationToken ct = default)
    {
        var settings = Parse<MeetingPolicySettings>(await EffectiveSettingsAsync(PolicyType.Meeting, userId, ct));
        // A guest's "Meet now" is also the organisation's guest access setting (docs/00 D64, BUG-148).
        return await GuestAsync(userId, ct) is { AllowMeetNow: false } ? settings with { AllowMeetNow = false } : settings;
    }

    public async Task<CallingPolicySettings> CallingAsync(Guid userId, CancellationToken ct = default)
    {
        var settings = Parse<CallingPolicySettings>(await EffectiveSettingsAsync(PolicyType.Calling, userId, ct));
        return await GuestAsync(userId, ct) is { AllowPrivateCalling: false } ? settings with { AllowPrivateCalling = false } : settings;
    }

    /// <summary>The events policy is stored as the <see cref="PolicyType.LiveEvents"/> type.</summary>
    public async Task<EventsPolicySettings> EventsAsync(Guid userId, CancellationToken ct = default) =>
        Parse<EventsPolicySettings>(await EffectiveSettingsAsync(PolicyType.LiveEvents, userId, ct));

    private async Task<string?> EffectiveSettingsAsync(PolicyType type, Guid userId, CancellationToken ct)
    {
        var assigned = await (
            from assignment in db.PolicyAssignments
            join policy in db.Policies on assignment.PolicyId equals policy.Id
            where assignment.UserId == userId && assignment.Type == type && policy.Type == type
            select policy.Settings).FirstOrDefaultAsync(ct);
        // Then the highest-ranked group the person is a direct member of (D86), then the organisation's default.
        assigned ??= await (
            from assignment in db.PolicyGroupAssignments
            join member in db.DirectoryGroupMembers on assignment.GroupId equals member.GroupId
            join policy in db.Policies on assignment.PolicyId equals policy.Id
            where member.UserId == userId && assignment.Type == type && policy.Type == type
            orderby assignment.Rank
            select policy.Settings).FirstOrDefaultAsync(ct);
        return assigned ?? await db.Policies.Where(policy => policy.Type == type && policy.IsDefault)
            .Select(policy => policy.Settings).FirstOrDefaultAsync(ct);
    }

    private static T Parse<T>(string? settings) where T : new() =>
        string.IsNullOrWhiteSpace(settings) ? new T() : JsonSerializer.Deserialize<T>(settings, Json) ?? new T();
}
