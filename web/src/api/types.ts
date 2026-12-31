// Wire types of /api/v1 (camelCase JSON).

export type ThemeName = "light" | "dark" | "contrast";
/** The theme setting: one of the themes, or "system" to follow the operating system (T-729). */
export type ThemeChoice = ThemeName | "system";
export type Density = "comfortable" | "compact";
export const fontScales = [0.875, 1, 1.125, 1.25, 1.5] as const;
export type FontScale = (typeof fontScales)[number];
export type HourCycle = "h12" | "h23";

export type VoicemailAnswerRule = "record" | "recordOrTransfer" | "endWithoutGreeting" | "greetingThenEnd" | "transfer";

export interface UserSettings {
  theme: ThemeChoice;
  density: Density;
  fontScale: FontScale;
  /** null = follow the browser's language. */
  language: string | null;
  /** IANA zone; null = the browser's zone. */
  timeZone: string | null;
  hourCycle: HourCycle | null;
  /** 0 = Sunday … 6 = Saturday; null = locale default. */
  weekStart: number | null;
  /** Chats and channels apart (Chat and Teams apps) or together in the chat list (T-015). */
  chatLayout: "separate" | "combined";
  readReceiptsEnabled: boolean;
  /** "Identify me in attendance reports" (T-705). */
  identifyInAttendance?: boolean;
  /** Call quality surveys after calls (T-803), where my policy lets me opt out. */
  callSurveys?: boolean;
  /** Do not disturb while I share my screen (T-892); on unless turned off. */
  doNotDisturbWhenSharing?: boolean;
  /** A sound with notifications shown inside the app (T-094). */
  notificationSound: boolean;
  /** Quiet time (T-095): no pushes in these hours ("HH:mm", may pass midnight) or on these days (0 = Sunday). */
  quietHours: { enabled: boolean; start: string; end: string; days: number[] };
  /** Missed activity emails (T-097). */
  missedActivityEmail: "hourly" | "daily" | "off";
  /** While I am in a call (T-233), when my calling policy lets me choose: ring me, a busy signal, or treat as unanswered. */
  busyOnBusy?: "Disabled" | "Enabled" | "Unanswered";
  /** Call handling (T-528): one-on-one calls ring me, are forwarded, or also ring a contact or my call group. */
  callHandling?: "ring" | "forward" | "alsoRing";
  /** Unanswered calls go to voicemail (T-760), on by default. */
  voicemail?: boolean;
  /** "Ring for this many seconds before redirecting" (T-762): 10 to 60, 30 by default. */
  ringSeconds?: number;
  /** Simultaneous ring delay (T-764): 0 (no delay), 5, 10, 15 or 20 seconds. */
  alsoRingDelaySeconds?: number;
  /** Call group ring order (T-765): "Everyone at once" or "In the order below". */
  callGroupOrder?: "everyone" | "inOrder";
  /** "If unanswered" (T-766): voicemail (or a missed call when voicemail is off), a contact, my call group or my delegates. */
  unansweredTarget?: "voicemail" | "person" | "callGroup" | "delegates";
  unansweredTargetUserId?: string | null;
  /** How each call group I am in notifies me (T-767), by its owner: ring (default), banner (no ringing) or mute. */
  callGroupNotifications?: Record<string, "ring" | "banner" | "mute">;
  callTarget?: "person" | "callGroup" | "delegates" | "voicemail";
  /** My delegates (T-529): a choice for forwarding and also ringing. */
  delegates?: string[];
  /** "Announce when delegates join the call" (T-534). */
  announceDelegateJoins?: boolean;
  /** Delegates I let change my call and delegate settings (T-540); some of <c>delegates</c>. */
  delegatesWhoManage?: string[];
  /** Delegates who may not pick up my held calls (T-545); some of <c>delegates</c>. */
  delegatesWithoutHeldPickUp?: string[];
  /** People I share my calendar with and how much they see (T-557). */
  calendarShares?: Record<string, CalendarAccess>;
  /** What everyone else in my organisation sees of my calendar (T-558). */
  calendarOrgAccess?: "none" | "busy" | "titles" | "details";
  /** Meeting chat notifications for meetings I accepted, and for tentative or unanswered ones (T-565). */
  meetingChatAccepted?: MeetingChatChoice;
  meetingChatTentative?: MeetingChatChoice;
  /** People whose becoming available I am told of, on every device (T-578). */
  availabilityAlerts?: { userId: string; name: string }[];
  /** Chat and channel notifications (T-576): where each kind shows. */
  chatNotifications?: Partial<Record<"mentions" | "teamMentions" | "tags" | "replies" | "reactions" | "followed", "both" | "feed" | "off">>;
  /** Calendar notifications (T-567): where invites, updates, cancellations and forwards of my meetings show. */
  calendarNotifications?: Partial<Record<CalendarNotificationKind, "both" | "feed" | "off">>;
  /** The sound of each kind of notification (T-574). */
  notificationSounds?: Partial<Record<"messages" | "activity" | "urgent" | "meetings", "chime" | "bright" | "low" | "tap">>;
  /** "Mute all notifications (except for calls and meetings)" (T-572). */
  muteAllNotifications?: boolean;
  /** All notifications paused until then (T-850), ISO time; null or past when not paused. */
  notificationsPausedUntil?: string | null;
  /** Urgent messages' sound, and the sound of calls, requests to join and meeting starts (T-571). */
  urgentSound?: boolean;
  callSounds?: boolean;
  /** Banner position and size (T-570). */
  bannerPosition?: "bottomRight" | "topRight" | "bottomLeft" | "topLeft";
  bannerSize?: "comfy" | "compact";
  /** "Meeting start notifications" (T-566). */
  meetingStartNotifications?: boolean;
  /** Minutes before a meeting that I am reminded of it (T-1005), -1 for never. */
  meetingReminder?: number;
  /** "Meet now start notifications" (T-706). */
  meetNowStartNotifications?: boolean;
  /** The chat list's system sections (T-823): "Muted chats" (on by default) and "Meeting chats" (off by default), and their order. */
  mutedChatsSection?: boolean;
  meetingChatsSection?: boolean;
  systemSectionOrder?: ("meetings" | "muted")[];
  /** What the Discover feed leaves out (T-840). */
  discoverHiddenPosts?: string[];
  discoverHiddenPeople?: string[];
  discoverHiddenChannels?: string[];
  callTargetUserId?: string | null;
  callGroup?: string[];
  /** Rung for the call groups I am in (off by default). */
  callGroupCalls?: boolean;
  /** My own app bar (T-237), while my app setup policy allows user pinning: apps I pinned (my order) and admin pins I removed. */
  pinnedApps?: string[];
  unpinnedApps?: string[];
  /** Apps (bots) whose activity notifications I turned off (T-090). */
  mutedApps?: string[];
  /** Apps whose notifications show only in Activity (T-575). */
  feedOnlyApps?: string[];
  /** How a message reminder that comes due is told (T-046). */
  reminderNotifications?: "both" | "feed" | "banner";
  /** What Enter does in a compose box (T-339): send (Shift+Enter: new line) or a new line (Ctrl+Enter sends). */
  enterKey?: "send" | "newline";
  /** My quick reactions (T-427), in my order; empty: BlueChat's own six. */
  quickReactions?: string[];
  /** The emoji skin tone (T-429): 0 the default form, 1-5 light to dark. */
  skinTone?: number;
  /** Hold Ctrl+Space to unmute for a moment in a call (T-432); off until turned on. */
  keyboardUnmute?: boolean;
  /** The call screen always dark (T-585); off until turned on. */
  darkCalls?: boolean;
  /** My single-character shortcuts on a selected message (T-536): action → key, "" off; missing ones keep the default. */
  messageShortcuts?: Record<string, string>;
  /** The newest message's first words in the chat list (T-359). */
  chatListPreviews?: boolean;
  /** Names under the app bar's icons (T-365); off shows the icons only. */
  appBarLabels?: boolean;
  /** Collapse the app bar to its icons after I select an app (T-775); pointing at it shows the names again. */
  autoCollapseAppBar?: boolean;
  /** Message text in notifications (T-358). */
  notificationPreview?: boolean;
  /** The ring for calls to me (T-357). */
  ringtone?: "classic" | "rise" | "pulse" | "soft";
  /** The ring for calls forwarded to me (T-771). */
  forwardedRingtone?: "classic" | "rise" | "pulse" | "soft";
  /** "Viewing incoming calls": a small or a large window (T-771). */
  incomingCallWindow?: "small" | "large";
  /** Typed voicemail greetings (T-772): read aloud to callers; the out-of-office one while I am out of office. */
  voicemailGreetingText?: string;
  /** "Choose a language for your default greeting" (T-848); null follows my language. */
  greetingLanguage?: string | null;
  /** "Call answer rules" (T-849). */
  voicemailAnswerRule?: VoicemailAnswerRule;
  voicemailTransferUserId?: string | null;
  outOfOfficeGreetingText?: string;
  outOfOfficeGreeting?: "outOfOffice" | "never";
  /** Quick views of the chat list (T-047): display choice per view, order, and whether the section is collapsed. */
  quickViews?: Record<string, "auto" | "always" | "unread" | "hide">;
  quickViewOrder?: string[];
  quickViewsCollapsed?: boolean;
  /** Side chats in the meeting chat window (T-048). */
  meetingSideChats?: boolean;
  /** Suggest scheduling while the other person is outside their work hours (T-487). */
  scheduleSendSuggestions?: boolean;
  /** "Show notifications during calls and meetings" (T-501); on unless turned off. */
  notificationsDuringCalls?: boolean;
  /** "Play sounds while I'm busy or in a meeting" (T-774): the call waiting beep. */
  callWaitingBeep?: boolean;
  /** "End-to-end encrypted calls" (T-790), in Settings > Privacy when my calling policy allows it. */
  endToEndEncryptedCalls?: boolean;
  /** Sign language mode (T-498): my preferred signers stay on the meeting stage. */
  signLanguage?: boolean;
  preferredSigners?: string[];
}

export const defaultSettings: UserSettings = {
  theme: "light",
  density: "comfortable",
  fontScale: 1,
  language: null,
  timeZone: null,
  hourCycle: null,
  weekStart: null,
  chatLayout: "separate",
  readReceiptsEnabled: true,
  notificationSound: true,
  quietHours: { enabled: false, start: "22:00", end: "07:00", days: [] },
  missedActivityEmail: "hourly",
  busyOnBusy: "Disabled",
};

export interface Me {
  userId: string;
  tenantId: string;
  tenantName: string;
  displayName: string;
  email: string | null;
  isGuest: boolean;
  permissions: string[];
  settings: UserSettings;
  /** BlueChat's apps the person's app permission policy blocks (T-237). */
  blockedApps?: string[];
  /** The calling policy lets the person choose their busy option in Settings (T-233). */
  chooseBusyOption?: boolean;
  /** I choose whether unanswered calls go to voicemail (T-760, the calling policy's AllowVoicemail is UserOverride). */
  chooseVoicemail?: boolean;
  /** My calling policy does not turn voicemail off (T-763): "Forward to voicemail" may be chosen. */
  voicemailAllowed?: boolean;
  /** My meeting policy lets me turn on language interpretation (T-770). */
  interpretation?: boolean;
  /** My calling policy lets me turn on end-to-end encrypted calls (T-790). */
  endToEndCalls?: boolean;
  /** My meeting policy lets me turn on end-to-end encryption for my meetings (T-791). */
  endToEndMeetings?: boolean;
  /** My meeting policy lets me provide CART captions (T-797). */
  cartCaptions?: boolean;
  /** My meeting policy's "Include attendees in the report" (T-800). */
  attendanceTracking?: "EnabledUserOverride" | "DisabledUserOverride" | "Always" | "Never";
  /** My calling policy's ReceiveSurveysMode (T-803). */
  callSurveys?: "Enabled" | "EnabledUserOverride" | "Disabled";
  /** A sound when recording starts or stops in my calls (T-806). */
  recordingAudioNotification?: boolean;
  /** "Report a concern" in meetings (T-820): off when the organisation turns ReportMeeting off. */
  reportMeeting?: boolean;
  /** The app setup policy (T-237): the admin's pinned apps in order, and whether the person pins their own. */
  appSetup?: { pinnedApps: string[]; userPinning: boolean; uploadCustomApps?: boolean };
  /** The messaging policy lets the person remove people from group chats (T-006). */
  removeGroupChatMembers?: boolean;
  /** The messaging policy lets the person edit, delete (and restore) their sent messages and send urgent ones (BUG-133). */
  editSentMessages?: boolean;
  deleteSentMessages?: boolean;
  urgentMessages?: boolean;
  /** Calling, meeting and events policies (BUG-134): calls, meet now, scheduling, recording, webinars and town halls. */
  privateCalling?: boolean;
  meetNow?: boolean;
  /** A sensitivity label on every meeting I schedule, while the organisation has labels (T-610). */
  requireMeetingLabel?: boolean;
  /** A sensitivity label on every team I create, while the organisation has team labels (T-923). */
  requireTeamLabel?: boolean;
  /** Reactions in the meetings I organise (meeting policy, T-614). */
  meetingReactions?: boolean;
  /** Writing meetings' shared notes (meeting policy, T-616). */
  sharedNotes?: boolean;
  /** Attendance reports of the meetings I organise (meeting policy, T-617): Enabled, Disabled or ForceEnabled. */
  engagementReport?: string;
  /** The same for my webinars and town halls (events policy, T-646): Enabled, Disabled, ForceEnabled or ForceDisabled. */
  eventEngagementReport?: string;
  /** Whether I may turn on my town halls' attendee chat (events policy, T-647). */
  townhallChat?: boolean;
  /** Which registration questions my webinars may have (events policy, T-648): AllQuestions, DefaultAndPredefinedOnly or DefaultOnly. */
  registrationQuestions?: string;
  /** Whether I may word my webinars' registrant mails (events policy AllowEmailEditing, T-655). */
  eventEmailEditing?: boolean;
  /** Whether my meetings may let people edit their display name (meeting policy ParticipantNameChange, T-664). */
  participantNameChange?: boolean;
  /** Whether my meetings may ask guests to verify their address with a one-time code (meeting policy AnonymousUserAuthenticationMethod, T-668). */
  guestVerification?: boolean;
  /** Whether my meetings may turn on "Prevent copying" (meeting policy, T-619). */
  copyRestriction?: boolean;
  /** Whether my meetings have Q&A (meeting policy, T-620). */
  meetingQa?: boolean;
  /** Meet now from the calendar (meeting policy, T-622); meetNow is the channels'. */
  privateMeetNow?: boolean;
  /** Writing in meetings' chats (meeting policy, T-623). */
  meetingChat?: boolean;
  /** "Record automatically" offered in the meetings I organise (meeting policy, T-624). */
  autoRecording?: boolean;
  /** Whether I may change who records my meetings (meeting policy, T-625). */
  chooseRecorders?: boolean;
  /** Whether my meetings may hide attendee names (meeting policy, T-626). */
  hideAttendeeNames?: boolean;
  /** Whether my meetings may watermark shared content and video (meeting policy, T-627). */
  watermarkSharedContent?: boolean;
  watermarkVideo?: boolean;
  scheduleMeetings?: boolean;
  scheduleChannelMeetings?: boolean;
  cloudRecording?: boolean;
  webinars?: boolean;
  townHalls?: boolean;
  /** The events policy lets this person open webinars / town halls to anyone with the link (BUG-145). */
  publicWebinars?: boolean;
  publicTownHalls?: boolean;
  /** The teams policy: creating teams, private and shared channels (BUG-146). */
  createTeams?: boolean;
  privateChannels?: boolean;
  sharedChannels?: boolean;
  /** The messaging policy lets the person send feedback to the administrators (P-CHAT-14). */
  feedback?: boolean;
  /** The messaging policy offers the reading view on messages (T-475). */
  readingView?: boolean;
  /** Whether I may delete chats for myself (messaging policy, T-629). */
  deleteChat?: boolean;
  /** Whether I may delete others' messages in the teams I own (messaging policy, T-630). */
  ownerDeleteMessages?: boolean;
  /** Whether I may delete messages sent by bots (messaging policy, T-631). */
  deleteBotMessages?: boolean;
  /** A supervisor deletes anyone's group and meeting chat messages (T-674). */
  deleteAnyChatMessage?: boolean;
  /** Priority account chat control (T-743): I may block colleagues' one-on-one chats. */
  priorityChatControl?: boolean;
  /** Name pronunciation on profile cards is on for the organisation (T-751). */
  namePronunciation?: boolean;
  /** Whether I may set and see group chat images (messaging policy, T-632). */
  groupChatImages?: boolean;
  /** Video (and screen) clips, and where audio clips may be sent (messaging policy, T-633). */
  videoMessages?: boolean;
  audioMessages?: "ChatsAndChannels" | "ChatsOnly" | "Disabled";
  /** Whether I may chat at all (messaging policy, T-634). */
  chat?: boolean;
  /** Whether I may start chats with directory groups (messaging policy, T-635). */
  chatWithGroups?: boolean;
  /** Forwarding and simultaneous ring to a person, call groups and delegates (calling policy, T-636). */
  callForwarding?: boolean;
  callGroups?: boolean;
  delegation?: boolean;
  /** Recording one-on-one calls (calling policy, T-637); meetings and group calls follow cloudRecording. */
  callRecording?: boolean;
  /** Reporting messages as spam or phishing, and as harmful or for another reason (messaging policy, T-641). */
  reportSecurity?: boolean;
  reportCompliance?: boolean;
  /** Turning on a group chat's join link (messaging policy, T-642). */
  groupChatJoinLinks?: boolean;
  /** Pasting images copied from web pages into a compose box (messaging policy, T-643). */
  pasteInternetImage?: boolean;
  /** The messaging policy allows suggestions to schedule a message (T-488). */
  scheduleSendSuggestions?: boolean;
}

export interface Conversation {
  id: string;
  type: number;
  title: string | null;
  /** A group chat nobody named (T-938): the title lists its people. */
  unnamed?: boolean;
  directUserOneId: string | null;
  directUserTwoId: string | null;
  lastReadSequence: number;
  unreadCount: number;
  lastMessageAt: string | null;
  /** Where a chat without messages stands in the list (BUG-202). */
  createdAt?: string | null;
  /** The newest text message the person can see (T-359): who sent it and its first words. */
  lastSenderId?: string | null;
  lastSenderName?: string | null;
  lastPreview?: string | null;
  /** The newest message carries an app's card (T-359). */
  lastCard?: boolean;
  /** True after the user left or was removed: past messages stay readable, sending is not possible. */
  hasLeft: boolean;
  /** Position among the user's pinned chats; null when not pinned. */
  pinnedOrder: number | null;
  hidden: boolean;
  /** Notifications muted until this time (year 9999 for no end); null when not muted. */
  mutedUntil: string | null;
  markedUnread: boolean;
  /** An unread message names the reader with @ (T-322). */
  mentionedUnread?: boolean;
  /** Changes when the group chat image changes; null without an image. */
  imageVersion: string | null;
  /** A meeting chat whose organiser turned off forwarding (T-148). */
  forwardingOff?: boolean;
  /** The meeting turned off copying its chat (T-595): no copying, copy link or forwarding. */
  copyOff?: boolean;
  /** A chat with a person of another organisation (external access, D88): each organisation keeps its own copy; no files. */
  external?: boolean;
  /** For an external chat (T-239): 1 a message request to accept or block, 2 the other person blocked. */
  externalState?: number;
  /** The request may be someone posing as this organisation or one of its people (T-330): high risk. */
  impersonationSuspected?: boolean;
}

/** Conversation types as numbered by the server. */
export const ConversationType = { OneOnOne: 0, Group: 1, Self: 2, Meeting: 3, ChannelThread: 4 } as const;

/** Message kinds as numbered by the server. */
export const MessageKind = { Text: 0, System: 1 } as const;

/** Payload of a system message; the client renders it in the reader's language. */
export interface SystemEvent {
  type: "members.added" | "member.removed" | "member.left" | "conversation.renamed" | "conversation.imageChanged"
    | "call.missed" | "call.declined" | "call.ended" | "recording.ready" | "recording.failed" | "members.autoAdded" | "members.autoRemoved"
    | "member.joinedByLink" | "team.settingsChanged" | "room.checkIn" | "room.checkedIn" | "room.released";
  actorId: string;
  /** An actor the readers may not know, such as an admin outside the team (T-919). */
  actorName?: string | null;
  userIds: string[];
  title: string | null;
}

export interface ChatMessage {
  id: string;
  conversationId: string;
  sequence: number;
  /** Conversation change number of the latest create, edit, delete, restore or reaction. */
  changeSequence: number;
  senderId: string;
  clientMessageId: string;
  kind: number;
  bodyHtml: string;
  bodyText: string;
  importance: number;
  event: SystemEvent | null;
  reactions: Reaction[];
  sentAt: string;
  editedAt: string | null;
  /** Deleted messages keep their place with an empty body; the sender may restore them. */
  isDeleted: boolean;
  /** The message this one answers, as it is now. */
  replyTo: QuotedMessage | null;
  /** Copies of forwarded messages, as they were when forwarded. */
  forwarded: ForwardedMessage[] | null;
  /** People (or everyone) named with @, as validated by the server. */
  mentions: { kind: "user" | "everyone"; userId: string | null }[];
  attachments: Attachment[];
  /** A poll sent as this message (T-041). */
  poll?: import("./polls").PollInfo | null;
  /** An Adaptive Card an app sent (T-042), as the server checked it. */
  card?: Record<string, unknown> | null;
  /** The app the sender used, e.g. an incoming webhook's name (T-210). */
  via?: string | null;
  /** The app in `via` wrote it itself (an outgoing webhook's answer, a bot in a channel): shown as the app's (T-211). */
  byApp?: boolean;
  /** Removed by a retention policy (T-250): gone for good, it cannot be restored. */
  purged?: boolean;
  /** Written in a meeting by someone without an account (T-1001): the name they gave; `senderId` is then nobody of the directory. */
  guestName?: string | null;
}

/** A file shared in a chat, for its Files tab. */
/** A profile card's person with their place in the organisation (T-344): managers nearest first, direct reports. */
export interface OrgPerson { userId: string; displayName: string; jobTitle: string | null }
export interface PersonProfile { userId: string; displayName: string; email: string | null; isGuest: boolean; department: string | null;
  jobTitle: string | null; managers: OrgPerson[]; directReports: OrgPerson[];
  /** Their time zone (T-480): their own setting, else their organisation's. */
  timeZone?: string | null;
  /** Their work hours (T-484), in the time zone they set them in. */
  workHours?: { startMinute: number; endMinute: number; days: number; timeZone: string; byDay?: number[] | null } | null;
  /** They recorded how they say their name (T-751). */
  namePronunciation?: boolean }

/** A link shared in a chat or channel (T-345). */
export interface SharedLink { url: string; messageId: string; sequence: number; conversationId: string; sentBy: string; sentAt: string }

export interface SharedFile {
  fileId: string;
  name: string;
  size: number;
  contentType: string;
  inline: boolean;
  /** Null for a file put straight into a channel's Files tab (T-083). */
  messageId: string | null;
  sequence: number | null;
  sentBy: string;
  sentAt: string;
}

/** A file sent with a message. `inline` files (safe images, PDF, audio, video) may be shown in the page. */
export interface Attachment {
  fileId: string;
  name: string;
  size: number;
  contentType: string;
  inline: boolean;
  /** T-707. */
  altText?: string | null;
}

/** One of the user's own sections of the chat list, with its chats in order. */
export interface ChatSection {
  id: string;
  name: string;
  sortOrder: number;
  conversationIds: string[];
}

/** Someone in the organisation, found by name or e-mail. */
export interface Person {
  userId: string;
  displayName: string;
  email: string | null;
  isGuest: boolean;
}

/** A current member of a chat with the name BlueID gave them. */
export interface ConversationMember {
  userId: string;
  displayName: string;
  email: string | null;
  role: number;
  isGuest: boolean;
  /** From another organisation through external access (T-329 trust badge). */
  external?: boolean;
}

export interface QuotedMessage {
  id: string;
  sequence: number;
  senderId: string;
  preview: string;
  isDeleted: boolean;
  /** Written by someone without an account (T-1001): the name they gave. */
  guestName?: string | null;
}

/** Where a message stands; the team and channel only for a post or reply, whose conversation is the post. */
export interface MessagePlace { conversationId: string; messageId: string; sequence: number; teamId: string | null; channelId: string | null }

export interface ForwardedMessage {
  conversationId: string;
  messageId: string;
  senderId: string;
  sentAt: string;
  bodyHtml: string;
  bodyText: string;
  /** The writer's name when forwarded; the chat it went to may not know the writer (BUG-102). */
  senderName?: string | null;
  /** The headline of a channel post (T-980). */
  subject?: string | null;
  /** An app wrote it; `senderName` is the app's. */
  byApp?: boolean;
}

/** Message importance as numbered by the server. */
export const Importance = { Normal: 0, Important: 1, Urgent: 2 } as const;

/** The signed-in user's unsent text in one chat, shared across their devices. */
export interface Draft {
  conversationId: string;
  text: string;
  replyToMessageId: string | null;
  importance: number;
  updatedAt: string;
  /** Rich body as typed, reopened in the editor. */
  html: string | null;
}

/** A message the signed-in user scheduled; status 0 pending, 1 sent, 2 failed, 3 cancelled. */
export interface ScheduledMessage {
  id: string;
  conversationId: string;
  text: string;
  importance: number;
  replyToMessageId: string | null;
  sendAt: string;
  status: number;
  sentMessageId: string | null;
  failureCode: string | null;
  /** Why it was not sent, in the person's language. */
  failureReason?: string | null;
  /** Rich body as written by the author (sanitised when sent); null for plain text. */
  html?: string | null;
}

/** Text preview of the first web link in a message. */
export interface LinkPreview {
  url: string;
  title: string | null;
  description: string | null;
  siteName: string | null;
  /** The page's image can be loaded from BlueChat (link-preview/image). */
  hasImage?: boolean;
}

/** Read receipts of a chat for the signed-in user; seenUpTo is the last sequence every other member has read. */
export interface ReadReceipts {
  available: boolean;
  seenUpTo: number | null;
}

export interface PinnedMessage {
  message: ChatMessage;
  pinnedBy: string;
  pinnedAt: string;
}

/** A channel post the person follows (T-047, "Followed threads"). */
/** A post of the Discover feed (T-840). */
export interface DiscoverPost {
  teamId: string; teamName: string; channelId: string; channelName: string; postId: string; subject: string | null; text: string;
  authorId: string; authorName: string; lastActivityAt: string; replies: number; following: boolean;
}

export interface FollowedPost {
  teamId: string; teamName: string; channelId: string; channelName: string; postId: string; subject: string | null; text: string;
  authorId: string; lastActivityAt: string; unread: number;
  /** Others replied, so it can be marked as unread (T-972). */
  hasReplies?: boolean;
  /** Followed through the channel's setting (T-981): its replies have no activity entries. */
  byChannel?: boolean;
}

/** A post or reply in a channel whose new posts the person follows (T-981): the followed posts may have changed. */
export const isFollowedActivity = (event: { type: string; payload?: unknown }) =>
  event.type === "channel.activity" && (event.payload as { followed?: boolean } | null | undefined)?.followed === true;

/** Status of a message reminder (T-046). */
export const ReminderStatus = { Due: 0, Upcoming: 1, Completed: 2 } as const;

/** The caller's own reminder on a chat or channel message (T-046). */
export interface MessageReminder {
  id: string;
  messageId: string;
  conversationId: string;
  teamId?: string | null;
  channelId?: string | null;
  dueAt: string;
  completedAt?: string | null;
  status: number;
  message: ChatMessage;
}

export interface SavedMessage {
  conversationId: string;
  savedAt: string;
  message: ChatMessage;
  /** Set for a channel message (T-027); its conversation is the post. */
  teamId?: string | null;
  channelId?: string | null;
}

export interface Reaction {
  emoji: string;
  userIds: string[];
}

export interface MessagePage {
  messages: ChatMessage[];
  hasMore: boolean;
  lastSequence: number;
  changeCursor: number;
  /** Newest sequence the user may read in this chat. */
  newestSequence: number;
}

export interface MessageChanges {
  messages: ChatMessage[];
  hasMore: boolean;
  changeCursor: number;
}

/** Event pushed by the Gateway to every open session of the user. */
export interface UserEvent {
  id: string;
  tenantId: string;
  userId: string;
  type: string;
  payload: unknown;
  occurredAt: string;
}

/** Team visibility as the API numbers it: public, private, org-wide. */
export const TeamVisibility = { Public: 0, Private: 1, OrgWide: 2 } as const;
/** Team role as the API numbers it. */
export const TeamRole = { Owner: 0, Member: 1, Guest: 2 } as const;

export interface TeamChannel {
  id: string;
  name: string;
  description: string | null;
  isGeneral: boolean;
  sortOrder: number;
  /** The user's own list state: hidden from their list, or pinned at a place. */
  hidden: boolean;
  pinnedOrder: number | null;
  /** Channel type as the API numbers it (see ChannelType). */
  type: number;
  /** The user's role in a private channel (see ChannelRole); null for standard channels. */
  myChannelRole: number | null;
  /** 0 posts, 1 threads. */
  layout: number;
  /** A shared channel listed under one of the user's teams it is shared with: the team it lives in, for every call. */
  hostTeamId?: string | null;
  /** When the channel last had a post or reply (T-015 "Channels only" by recent activity). */
  lastActivityAt?: string | null;
  /** A meeting in one of the channel's posts is going on now (T-326). */
  meetingLive?: boolean;
  /** When the user last opened the channel (T-471); null if never. */
  lastVisitedAt?: string | null;
  /** Archived and read only (T-738). */
  archived?: boolean;
  /** Team owners recommend it (T-740). */
  recommended?: boolean;
  /** Something from others since the last visit, and an unread mention of the user or their tag (T-954). */
  unread?: boolean;
  mentioned?: boolean;
  /** The user's notifications for this channel (T-082). */
  notifications?: { newPosts: boolean; banner: boolean; includeThreadReplies: boolean; muted?: boolean; tagMentions?: boolean;
    /** Every new post is followed, without activity entries (T-981). */ followNewPosts?: boolean } | null;
}

/** Channel type as the API numbers it. */
export const ChannelType = { Standard: 0, Private: 1, Shared: 2 } as const;
/** Role in a private channel as the API numbers it. */
export const ChannelRole = { Owner: 0, Member: 1 } as const;

export interface TeamSettings {
  membersCanCreateUpdateChannels: boolean;
  /** Guest permissions (T-060): off until an owner turns them on. */
  guestsCanCreateUpdateChannels?: boolean;
  guestsCanDeleteChannels?: boolean;
  /** Guests manage tags too (T-895). */
  guestsCanManageTags?: boolean;
  membersCanDeleteRestoreChannels: boolean;
  membersCanCreatePrivateChannels: boolean;
  membersCanManageTags: boolean;
  /** Members add and remove channel tabs (T-085). */
  membersCanManageTabs?: boolean;
  /** Members add and remove the team's apps (owners always may, guests never). */
  membersCanAddRemoveApps?: boolean;
  /** Members and guests edit / delete their own channel messages (owners always may). */
  membersCanEditMessages?: boolean;
  membersCanDeleteMessages?: boolean;
  /** Members may use @team / @channel in posts (owners always may). */
  membersCanMentionTeam: boolean;
  membersCanMentionChannel: boolean;
}

/** A named group of team members to @mention together. */
export interface TeamTag {
  id: string;
  name: string;
  description?: string | null;
  members: TeamMember[];
}

export interface Team {
  id: string;
  name: string;
  description: string | null;
  visibility: number;
  myRole: number;
  settings: TeamSettings;
  channels: TeamChannel[];
  /** Read only: no posts, replies or channel and settings changes; owners still manage people. */
  archived: boolean;
  /** The team code, shown to owners only; null when there is none. */
  joinCode?: string | null;
  /** Changes whenever the team image does; null without an image. */
  imageKey?: string | null;
  /** The user is not in this team, only in some of its shared channels. */
  sharedOnly?: boolean;
  /** When the team expires under the organisation's expiration policy (T-741); null when expiration is off. */
  expiresAt?: string | null;
  /** Tags are on in the organisation, and whether its choice of who manages them holds in every team (T-895). */
  tagsEnabled?: boolean;
  tagsLocked?: boolean;
  /** The team's sensitivity label (T-918). */
  label?: import("./teamLabels").TeamLabel | null;
  /** A directory group decides the team's name, privacy and people (docs/00 D156). */
  managedByGroup?: boolean;
}

/** One team in the analytics across teams (T-593). */
export interface TeamAnalyticsRow {
  teamId: string;
  name: string;
  private: boolean;
  people: number;
  activeUsers: number;
  activeGuests: number;
  posts: number;
  replies: number;
}

/** One channel of a team's analytics (T-593). */
export interface ChannelAnalytics {
  channelId: string;
  name: string;
  type: number;
  users: number;
  activeUsers: number;
  posts: number;
  replies: number;
  mentions: number;
  reactions: number;
  meetings: number;
}

/** A team's analytics for the last `days` days (T-593): counted in the channels I read. */
export interface TeamAnalytics {
  teamId: string;
  name: string;
  days: number;
  users: number;
  activeUsers: number;
  activeGuests: number;
  posts: number;
  replies: number;
  mentions: number;
  reactions: number;
  meetings: number;
  channels: ChannelAnalytics[];
}

export interface TeamMember {
  userId: string;
  displayName: string;
  email: string | null;
  role: number;
}

export interface PublicTeam {
  id: string;
  name: string;
  description: string | null;
  /** A private team found with "Discover private teams" (T-812): joining asks its owners. */
  private?: boolean;
  memberCount: number;
}

export interface DeletedChannel {
  id: string;
  name: string;
  deletedAt: string;
  restoreUntil: string;
}

/** A channel post with its newest replies (or all of them when one post is asked for). */
export interface ChannelPost {
  postId: string;
  subject: string | null;
  post: ChatMessage;
  replyCount: number;
  lastActivityAt: string;
  replies: ChatMessage[];
  /** Set for an announcement, whose headline is the subject. */
  announcementColor?: string | null;
  /** An announcement's uploaded banner image (T-079). */
  announcementImageId?: string | null;
  /** The user follows this post: its replies land in their feed. */
  following?: boolean;
  /** The post announces a channel meeting (T-146); its thread is the meeting's chat. */
  meetingId?: string | null;
  /** The meeting's room is open now. */
  meetingLive?: boolean;
  /** The team's sensitivity label, or the meeting the post announces, keeps its messages from being forwarded (T-980). */
  forwardingOff?: boolean;
  /** Only its writer and the channel's moderators may reply (T-987), and whether that includes the person. */
  repliesLimited?: boolean;
  youMayReply?: boolean;
  /** A channel message that is also a reply in that post's thread ("Thread and channel", T-078). */
  repliedInPostId?: string | null;
}

/** A member's request to add someone to a team, waiting for an owner. */
/** A folder of a channel's Files tab (T-083). */
export interface ChannelFolder { id: string; name: string; parentId: string | null }

/** What a team code did (T-056): joined a public team, or asked a private team's owners to approve. */
/** What a link to a team shows (T-056). */
export interface TeamLink { id: string; name: string; description: string | null; visibility: number; member: boolean; requested: boolean }

export interface TeamCodeJoin {
  team: Team | null;
  requestedTeamId: string | null;
  requestedTeamName: string | null;
}

export interface TeamJoinRequest {
  userId: string;
  displayName: string;
  email: string | null;
  requestedBy: string;
  requestedByName: string;
  requestedAt: string;
}

/** Who comes into a private or shared channel by themselves (T-1033). */
export interface ChannelAutoAdd { newMembers: boolean; tagIds: string[] }

export interface PrivateChannelMember {
  userId: string;
  displayName: string;
  email: string | null;
  role: number;
  /** A person of another organisation (cross-tenant shared channel, D92). */
  external?: boolean;
}

/** A private channel as team owners see it under Manage team. */
export interface PrivateChannelSummary {
  id: string;
  name: string;
  memberCount: number;
  myRole: number | null;
}

/** Channel moderation: with it on, moderators (team owners and the chosen people) start posts, or everyone except guests. */
export interface ChannelModeration {
  enabled: boolean;
  everyoneExceptGuestsCanPost: boolean;
  membersCanReply: boolean;
  moderators: string[];
  youModerate: boolean;
  /** Bots and incoming webhooks (connectors) may post while moderation is on; both start allowed. */
  botsCanPost?: boolean;
  connectorsCanPost?: boolean;
  /** "Allow members to pin channel messages" (T-736): with moderation on, members pin posts too. */
  membersCanPin?: boolean;
}

/** A pinned post of a channel (T-736). */
export interface PinnedPost { postId: string; subject: string | null; text: string; authorId: string; authorName: string | null; pinnedAt: string; pinnedBy: string }

/** The channel details pane (T-737). */
export interface ChannelDetails {
  description: string | null;
  memberCount: number;
  /** Owners first (T-739). */
  members: { userId: string; displayName: string | null; owner?: boolean }[];
  recentContributors: { userId: string; displayName: string | null }[];
  /** The three newest pins; pinnedCount says how many there are. */
  pinned: PinnedPost[];
  pinnedCount: number;
  updates: { kind: "memberAdded" | "channelCreated"; userId: string | null; displayName: string | null; at: string }[];
}

/** A channel's pinned posts, newest pin first, and whether I may pin or unpin. */
export interface ChannelPins { posts: PinnedPost[]; youMayPin: boolean }

/** A channel's shared note page; saves name the version they started from. */
export interface ChannelNote {
  html: string;
  text: string;
  version: number;
  updatedBy: string | null;
  updatedAt: string | null;
}

/** A team a shared channel is shared with. */
export interface ChannelShare {
  teamId: string;
  teamName: string;
  memberCount: number;
  /** 0 active, 1 waiting for the invited team's owners, 2 accepted and waiting for a channel owner. */
  status: number;
  /** Until when the current step may be taken; null once active. */
  expiresAt: string | null;
}

export const ChannelShareStatus = { Active: 0, Invited: 1, Accepted: 2 } as const;

/** An invite for one of the user's teams to join a shared channel. */
export interface ChannelInvite {
  teamId: string;
  teamName: string;
  channelId: string;
  channelName: string;
  invitedByName: string | null;
  expiresAt: string;
}

/** A team template (T-051): BlueChat's own (builtIn) or the organisation's. */
export interface TeamTemplate {
  id: string;
  name: string;
  description: string | null;
  visibility: number;
  channels: { name: string; description: string | null }[];
  builtIn: boolean;
  /** What a team made from it starts with (member rights and the like). */
  settings?: TeamSettings;
}

/** Who a channel post may mention: its readers, and groups by the key the editor sends (team, channel, tag:<id>). */
export interface ChannelMentions {
  people: { userId: string; displayName: string | null }[];
  groups: { key: string; kind: string; label: string }[];
}

/** Activity kinds as the API numbers them. */
export const ActivityKind = { Mention: 0, TeamMention: 1, ChannelMention: 2, TagMention: 3, EveryoneMention: 4, Reply: 5, Reaction: 6, AddedToTeam: 7, MadeTeamOwner: 8, NewPost: 9, ThreadReply: 10, MissedCall: 11, MeetingInvite: 12, TeamJoinRequest: 13, AppNotification: 14, Reminder: 15, MeetingForwarded: 16, AddedAsDelegate: 17, MeetingResponse: 18, MeetingUpdated: 19, MeetingCancelled: 20, MeetingStarted: 21, TeamExpiring: 22, RecapShared: 23, RecapAccessRequested: 24, RecordingShared: 25, RoomReleased: 26 } as const;

/** One entry of the activity feed (spec 8.4). */
export interface ActivityEntry {
  id: string;
  kind: number;
  actorId: string | null;
  actorName: string | null;
  conversationId: string | null;
  messageId: string | null;
  teamId: string | null;
  channelId: string | null;
  /** A channel post to open in context. */
  postId: string | null;
  preview: string | null;
  /** The chat, or "team · channel". */
  place: string | null;
  detail: string | null;
  createdAt: string;
  read: boolean;
  /** The message's place in its chat, to jump to it. */
  sequence: number | null;
  /** A shared recap's meeting (T-881). */
  meetingId?: string | null;
  /** A shared recording (T-883). */
  recordingId?: string | null;
}

/** A file of a message the user may read, with where it was sent (spec 8.7). */
/** One version of a file (T-122); `current` is the content the file has now. */
export interface FileVersion { id: string; version: number; size: number; contentType: string; by: string; at: string; current: boolean }

export interface FileHit {
  fileId: string;
  name: string;
  size: number;
  messageId: string;
  conversationId: string;
  sequence: number;
  teamId: string | null;
  channelId: string | null;
  sentAt: string;
  place: string | null;
  /** The type the server found in the bytes; inline when it is safe to show in the page (images, PDF, video, audio). */
  contentType?: string | null;
  inline?: boolean;
  /** Set by the attach picker's loader (T-708): among the files I opened lately. */
  recentlyOpened?: boolean;
  /** Who sent the message the file came with (T-362). */
  senderId?: string | null;
  /** I marked it as a favorite (T-735). */
  favorite?: boolean;
  senderName?: string | null;
}

/** Feedback a person sends to their organisation's administrators (P-CHAT-14). */
export interface FeedbackBody {
  /** 0 praise, 1 problem, 2 suggestion. */
  kind: number;
  rating: number | null;
  text: string;
  area: string;
  platform: "web" | "desktop" | "android" | "ios";
  appVersion: string;
  /** The administrators may contact the sender; only then is the sender kept. */
  contactAllowed: boolean;
}

/** How much of my calendar someone sees (T-557): busy times, titles and locations, or all details. */
export type CalendarAccess = "busy" | "titles" | "details" | "edit" | "delegate";

export type MeetingChatChoice = "on" | "muteUntilJoin" | "mute";

export type CalendarNotificationKind = "invites" | "updates" | "cancellations" | "forwarded";

/** A group chat's join link (T-642): whether it is on, and its token. */
export interface ChatJoinLink { on: boolean; token: string | null }

/** What a join link leads to, before joining (T-642). */
export interface ChatJoinPreview { conversationId: string; title: string | null; people: string[]; count: number; member: boolean }
