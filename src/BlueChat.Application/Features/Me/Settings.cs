using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.Application.Features.Me;

/// <summary>
/// Personal settings (spec §5 org.user_settings, §7.1 theme/density/font size, §0.2 language/time zone/12-24h/week
/// start, §8.1 read receipts). Null = follow the browser. Stored as one JSON document per user.
/// </summary>
/// <summary>A person whose availability I am told of (T-578), with the name shown in Settings.</summary>
public sealed record AlertPersonDto(Guid UserId, string Name);

public sealed record UserSettingsDto
{
    /// <summary>"light", "dark" or "contrast" (high contrast).</summary>
    public string Theme { get; init; } = "light";

    /// <summary>"comfortable" or "compact".</summary>
    public string Density { get; init; } = "comfortable";

    public decimal FontScale { get; init; } = 1m;

    public string? Language { get; init; }

    public string? TimeZone { get; init; }

    public string? HourCycle { get; init; }

    public int? WeekStart { get; init; }

    /// <summary>"separate" (Chat and Teams apart) or "combined" (channels in the chat list, T-015, docs/00 D66).</summary>
    public string ChatLayout { get; init; } = "separate";

    public bool ReadReceiptsEnabled { get; init; } = true;

    /// <summary>"Identify me in attendance reports" (T-705; Microsoft Support "Manage meeting attendance reports in Microsoft Teams", read
    /// 2026-12-16: "You can decide whether you want your identity shown in attendance reports."): off, reports show my attendance without
    /// my name or email. Not chosen (null), the meeting policy's "Include attendees in the report" decides (T-800).</summary>
    public bool? IdentifyInAttendance { get; init; }

    /// <summary>Call quality surveys after calls (T-803), where my calling policy lets me opt out (ReceiveSurveysMode EnabledUserOverride).</summary>
    public bool CallSurveys { get; init; } = true;

    /// <summary>"Set my status to Do not disturb when I'm sharing my screen" (T-892; Microsoft Support "Change your status in Microsoft
    /// Teams", read 2026-12-22: on by default; off "will allow you to keep receiving notifications while screensharing").</summary>
    public bool DoNotDisturbWhenSharing { get; init; } = true;

    /// <summary>A sound with notifications shown inside the app (T-094).</summary>
    public bool NotificationSound { get; init; } = true;

    /// <summary>T-571 (Microsoft Support "Manage notifications in Microsoft Teams", read 2026-12-15): "Play sounds with urgent and priority
    /// contact notifications" — urgent messages sound even with the other sounds off.</summary>
    public bool UrgentSound { get; init; } = true;

    /// <summary>The sound of each kind of notification (T-574): keys "messages", "activity", "urgent", "meetings"; values BlueChat's own
    /// "chime" (the default), "bright", "low" or "tap".</summary>
    public IReadOnlyDictionary<string, string> NotificationSounds { get; init; } = new Dictionary<string, string>();

    /// <summary>"Mute all notifications (except for calls and meetings)" (T-572; Microsoft Support "Manage notifications in Microsoft
    /// Teams", read 2026-12-15).</summary>
    public bool MuteAllNotifications { get; init; }

    /// <summary>All notifications paused until then (T-850; Microsoft 365 Roadmap 569205: "Users can now temporarily pause all
    /// notifications to minimize interruptions", "without changing their existing notification settings"); calls and meetings still come,
    /// as with <see cref="MuteAllNotifications"/>. At most a week ahead.</summary>
    public DateTimeOffset? NotificationsPausedUntil { get; init; }

    /// <summary>T-571: "Play sound with incoming calls, requests to join, and meeting start notifications".</summary>
    public bool CallSounds { get; init; } = true;

    /// <summary>T-1005: minutes before a meeting starts that I am reminded of it, unless the meeting says otherwise; -1 for never.</summary>
    public int MeetingReminder { get; init; } = MeetingReminders.Default;

    /// <summary>The newest message's first words under each chat in the chat list (T-359).</summary>
    public bool ChatListPreviews { get; init; } = true;

    /// <summary>Names under the app bar's icons (T-365); off leaves the icons alone, their names in tooltips.</summary>
    public bool AppBarLabels { get; init; } = true;

    /// <summary>"Auto collapse app bar ... to automatically collapse the app bar after you select an app" (T-775): off until turned on.</summary>
    public bool AutoCollapseAppBar { get; init; }

    /// <summary>Message text in notifications (T-358): off, a notification says who wrote and where, never what (pushes and pop-ups
    /// in the app). Teams' "Show message preview" in notification settings (used as a user, not compared again).</summary>
    public bool NotificationPreview { get; init; } = true;

    /// <summary>"Show notifications during calls and meetings" (T-501; Microsoft Support "Mute notifications during a meeting in Microsoft
    /// Teams", read 2026-12-14): off, pop-ups and sounds wait while I am in a call; calls, meeting starts and urgent messages still come.</summary>
    public bool NotificationsDuringCalls { get; init; } = true;

    /// <summary>Call waiting beep (T-774; Microsoft Support "Manage your call settings in Microsoft Teams": "a less intrusive tone when you're
    /// in a call and a second call comes in"; "A tone plays every 5 seconds"; "Play sounds while I'm busy or in a meeting"): on unless turned off.</summary>
    public bool CallWaitingBeep { get; init; } = true;

    /// <summary>"Select Privacy on the left and then select the toggle next to End-to-end encrypted calls" (T-790): off unless turned on, and
    /// only used when the calling policy lets people turn it on.</summary>
    public bool EndToEndEncryptedCalls { get; init; }

    /// <summary>Quiet time (T-095): no pushes in these hours or on these days, in <see cref="TimeZone"/>.</summary>
    public QuietHoursDto QuietHours { get; init; } = new();

    /// <summary>Missed activity emails (T-097): "hourly" (Microsoft's default), "daily" or "off".</summary>
    public string MissedActivityEmail { get; init; } = "hourly";

    /// <summary>
    /// Speed dial (T-138): people to call in one click, in my order. Changed only through /me/speed-dial
    /// (<see cref="SetSpeedDial"/>); saving the other settings keeps it as stored.
    /// </summary>
    public IReadOnlyList<Guid> SpeedDial { get; init; } = [];

    /// <summary>My contact groups (T-489), kept apart like <see cref="SpeedDial"/> (<see cref="SetContactGroups"/>).</summary>
    public IReadOnlyList<StoredContactGroup> ContactGroups { get; init; } = [];

    /// <summary>My busy option while in a call (T-233), used when my calling policy lets me choose (BusyOnBusy "UserOverride"):
    /// "Disabled" (ring me), "Enabled" (busy signal) or "Unanswered" (missed, the caller is not told busy).</summary>
    public string BusyOnBusy { get; init; } = "Disabled";

    /// <summary>Call handling (T-528; Microsoft Support "Call forwarding, call groups, and simultaneous ring in Microsoft Teams", read
    /// 2026-12-14): for one-on-one calls to me, "ring" (only me), "forward" (ring <see cref="CallTarget"/> instead of me) or "alsoRing"
    /// (ring me and them at once).</summary>
    public string CallHandling { get; init; } = "ring";

    /// <summary>"Unanswered calls are forwarded to voicemail" (T-760; Microsoft Learn "Configure call forwarding and delegation settings",
    /// updated 2026-12-07): on by default; used when my calling policy's AllowVoicemail is UserOverride.</summary>
    public bool Voicemail { get; init; } = true;

    /// <summary>"Ring for this many seconds before redirecting" (T-762, same page): how long one-on-one calls to me ring before they go
    /// unanswered (to voicemail, or missed); Set-CsUserCallingSettings' UnansweredDelay values (updated 2026-10-30): "00:00:05, 00:00:10,
    /// 00:00:15, 00:00:20, 00:00:30, 00:00:40, 00:00:50 and 00:01:00".</summary>
    public int RingSeconds { get; init; } = DefaultRingSeconds;

    public const int DefaultRingSeconds = 30;

    /// <summary>"If unanswered" (T-766; Set-CsUserCallingSettings, updated 2026-10-30, UnansweredTargetType "Voicemail, SingleTarget,
    /// MyDelegates, and Group"): "voicemail" (voicemail, or a missed call when <see cref="Voicemail"/> is off: "If unanswered Do nothing"),
    /// "person" (<see cref="UnansweredTargetUserId"/>), "callGroup" or "delegates".</summary>
    public string UnansweredTarget { get; init; } = "voicemail";

    /// <summary>Typed greetings (T-772; Microsoft Support "Manage your call settings in Microsoft Teams": "Set up text-to-speech customized
    /// greeting by typing your greeting in the text box. If you've recorded a greeting, it will override this setting."; "Manage your
    /// out-of-office voicemail by selecting when you want your greeting to play. You can also type your custom out-of-office greeting").
    /// The caller's device reads them aloud.</summary>
    public string VoicemailGreetingText { get; init; } = "";

    public string OutOfOfficeGreetingText { get; init; } = "";

    /// <summary>When the out-of-office greeting plays: "outOfOffice" (while my out of office is on) or "never".</summary>
    public string OutOfOfficeGreeting { get; init; } = "outOfOffice";

    public const int MaxGreetingText = 500;

    /// <summary>"Choose a language for your default greeting" (T-848): the language callers hear the default greeting in when I recorded
    /// and typed none; null follows my own language (<see cref="Language"/>).</summary>
    public string? GreetingLanguage { get; init; }

    /// <summary>"Call answer rules" (T-849; Microsoft Support "Manage your call settings in Microsoft Teams": "By default, Teams plays your
    /// voicemail greeting and lets the caller record a message."): "record", "recordOrTransfer", "endWithoutGreeting", "greetingThenEnd"
    /// or "transfer" (to <see cref="VoicemailTransferUserId"/>, "Where should they be transferred?").</summary>
    public string VoicemailAnswerRule { get; init; } = "record";

    public Guid? VoicemailTransferUserId { get; init; }

    public static readonly string[] VoicemailAnswerRules = ["record", "recordOrTransfer", "endWithoutGreeting", "greetingThenEnd", "transfer"];

    public Guid? UnansweredTargetUserId { get; init; }

    /// <summary>How long the unanswered target rings before the call ends missed.</summary>
    public const int UnansweredTargetRingSeconds = 30;

    /// <summary>Simultaneous ring delay (T-764; Microsoft Support "Call forwarding, call groups, and simultaneous ring in Microsoft Teams":
    /// "Select the number of seconds you'd like to delay the call from the dropdown menu, up to 20 seconds"; "This setting defaults to
    /// No delay"): with "alsoRing", how long only I am rung before the others are; 0, 5, 10, 15 or 20.</summary>
    public int AlsoRingDelaySeconds { get; init; }

    /// <summary>Call group ring order (T-765): "everyone" ("Everyone at once") or "inOrder" ("In the order below": <see cref="CallGroup"/>'s order,
    /// one member at a time for <see cref="InOrderRingSeconds"/> each).</summary>
    public string CallGroupOrder { get; init; } = "everyone";

    /// <summary>How long each call group member rings in turn (BlueChat's; Microsoft's page gives none).</summary>
    public const int InOrderRingSeconds = 10;

    /// <summary>Who <see cref="CallHandling"/> rings: "person" (<see cref="CallTargetUserId"/>), "callGroup" (<see cref="CallGroup"/>) or
    /// "delegates" (<see cref="Delegates"/>, T-529).</summary>
    public string CallTarget { get; init; } = "person";

    public Guid? CallTargetUserId { get; init; }

    /// <summary>My call group: "Call group members can receive calls on your behalf"; "up to 25 people", of my organisation.</summary>
    public IReadOnlyList<Guid> CallGroup { get; init; } = [];

    /// <summary>Rung for the call groups I am in: "call group notifications are off by default".</summary>
    public bool CallGroupCalls { get; init; }

    /// <summary>How each call group I am in notifies me (T-767; Set-CsUserCallingSettings, updated 2026-10-30: "the notification setting
    /// for a member for a particular call group is defined on the member"; Ring, Mute and Banner), by the group's owner: "ring" (the
    /// default), "banner" (shown without ringing) or "mute" (not rung).</summary>
    public IReadOnlyDictionary<Guid, string> CallGroupNotifications { get; init; } = new Dictionary<Guid, string>();

    /// <summary>"You can only use InOrder, if the call group has 5 or less members." (T-767)</summary>
    public const int MaxInOrderCallGroup = 5;

    /// <summary>My delegates (T-529; Microsoft Support "Share a phone line with a delegate in Microsoft Teams", read 2026-12-14): people
    /// who "make and receive calls on someone else's behalf"; the list "will be a selection in your call forwarding and simultaneous
    /// ring options".</summary>
    public IReadOnlyList<Guid> Delegates { get; init; } = [];

    public const int MaxDelegates = 25;

    /// <summary>"Announce when delegates join the call" (T-534): a tone in my calls when one of my delegates joins.</summary>
    public bool AnnounceDelegateJoins { get; init; }

    /// <summary>Delegates I let change my call and delegate settings (T-540; the permission "Change call and delegate settings").
    /// Always some of <see cref="Delegates"/>.</summary>
    public IReadOnlyList<Guid> DelegatesWhoManage { get; init; } = [];

    /// <summary>Delegates I took "Pick up held calls" away from (T-545): they cannot resume my held calls. Some of <see cref="Delegates"/>.</summary>
    public IReadOnlyList<Guid> DelegatesWithoutHeldPickUp { get; init; } = [];

    /// <summary>People in my organisation I share my calendar with (T-557), and how much they see: "busy", "titles" (title and
    /// location) or "details".</summary>
    public IReadOnlyDictionary<Guid, string> CalendarShares { get; init; } = new Dictionary<Guid, string>();

    /// <summary>What everyone else in my organisation sees of my calendar (T-558): "none", or a level as above.</summary>
    public string CalendarOrgAccess { get; init; } = "none";

    public const int MaxCalendarShares = 100;
    public static readonly string[] CalendarAccessLevels = ["busy", "titles", "details", "edit", "delegate"];

    public const int MaxCallGroup = 25;

    /// <summary>My own app bar (T-237), used while my app setup policy allows user pinning: apps I pinned, in my order, below the
    /// admin's; and admin-pinned apps I unpinned.</summary>
    public IReadOnlyList<string> PinnedApps { get; init; } = [];

    public IReadOnlyList<string> UnpinnedApps { get; init; } = [];

    /// <summary>Apps (bots) whose activity notifications I turned off (T-090). Microsoft Graph "Send activity feed notifications"
    /// (updated 2026-11-26, read 2026-12-13): "Notification settings become available after the app sends its first
    /// notification", and a person can turn an app's notifications off.</summary>
    public IReadOnlyList<Guid> MutedApps { get; init; } = [];

    /// <summary>People whose becoming available I am told of (T-578, T-360; Microsoft Support "Manage notifications in Microsoft Teams",
    /// read 2026-12-15: Presence, "Manage notifications", enter contact names, "Turn off" next to a name): on every device.</summary>
    public IReadOnlyList<AlertPersonDto> AvailabilityAlerts { get; init; } = [];

    public const int MaxAvailabilityAlerts = 50;

    /// <summary>Apps whose notifications show only in Activity, without a banner (T-575; Microsoft Support "Manage notifications in Microsoft
    /// Teams", read 2026-12-15: "show notifications in Activity, in Activity and banner, or to turn these notifications off").</summary>
    public IReadOnlyList<Guid> FeedOnlyApps { get; init; } = [];

    /// <summary>How a message reminder that comes due is told (T-046; Microsoft Support "Set reminders for messages in Microsoft Teams",
    /// read 2026-12-13: "the Activity feed, a banner, or both"): "both", "feed" or "banner".</summary>
    public string ReminderNotifications { get; init; } = "both";

    /// <summary>What Enter does in a compose box (T-339; Microsoft Support "What's new in Microsoft Teams", March 2026, read 2026-12-13:
    /// "Customize the Enter key function in Teams chat", in Settings): "send" (Shift+Enter starts a new line, the default) or "newline"
    /// (Enter starts a new line, Ctrl+Enter sends).</summary>
    public string EnterKey { get; init; } = "send";

    /// <summary>My quick reactions (T-427; Microsoft Support "Like or react to messages in Microsoft Teams", read 2026-12-14: "You can
    /// choose up to five of your favorite emoji to use as quick reactions"): the emoji offered first when reacting, in my order; empty
    /// means BlueChat's own six. Up to <see cref="MaxQuickReactions"/>, each an emoji or an organisation emoji key.</summary>
    public IReadOnlyList<string> QuickReactions { get; init; } = [];

    public const int MaxQuickReactions = 6;

    /// <summary>The skin tone the emoji choice uses (T-429; Microsoft Support "Like or react to messages in Microsoft Teams", read
    /// 2026-12-14: "Choose the skin tone that you want to use, then select Save."): 0 the default (yellow) form, 1-5 light to dark.</summary>
    public int SkinTone { get; init; }

    /// <summary>Holding Ctrl+Space unmutes for a moment in a call (T-381, T-432; Microsoft Support "Keyboard shortcuts for Microsoft
    /// Teams", read 2026-12-14: "Temporarily unmute." Ctrl+Spacebar, once "Keyboard shortcut to unmute" is turned on in Settings &gt;
    /// Privacy): off until I turn it on.</summary>
    public bool KeyboardUnmute { get; init; }

    /// <summary>"Always use dark theme for calls and meetings" (T-585; Microsoft Support "Change settings in Microsoft Teams", read
    /// 2026-12-15, Settings &gt; Appearance): the call screen is dark whatever the app's theme. Off until I turn it on.</summary>
    public bool DarkCalls { get; init; }

    /// <summary>My single-character shortcuts on a selected message (T-536; Microsoft Support "What's new in Microsoft Teams",
    /// August-September 2026, read 2026-12-14: "Predefine single-character shortcuts in Teams to quickly take common messaging actions,
    /// like editing, deleting, replying, and more"). Action → key; an action left out keeps its default, "" turns it off.</summary>
    public IReadOnlyDictionary<string, string> MessageShortcuts { get; init; } = new Dictionary<string, string>();

    /// <summary>The actions and their keys before I change them.</summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultMessageShortcuts = new Dictionary<string, string>
    {
        ["reply"] = "r", ["edit"] = "e", ["delete"] = "Delete", ["save"] = "s", ["forward"] = "f",
    };

    public static string[] MessageShortcutActions => [.. DefaultMessageShortcuts.Keys];

    /// <summary>The keys in effect: mine over the defaults.</summary>
    public static Dictionary<string, string> EffectiveShortcuts(IReadOnlyDictionary<string, string> mine) =>
        DefaultMessageShortcuts.ToDictionary(pair => pair.Key, pair => mine.TryGetValue(pair.Key, out var key) ? key : pair.Value);

    /// <summary>Quick views at the top of the chat list (T-047; Microsoft Support "Explore the new chat and channels experience in Microsoft
    /// Teams", read 2026-12-13: "Always", "When unread", "Hide"; "Drag sections in Quick views to rearrange"; MC1234574: by default a view
    /// shows "only when a user has at least one message associated with that view", the section "will be collapsible"). Each view of
    /// <see cref="QuickViewKeys"/>: "auto" (when it has something, the default), "always", "unread" or "hide".</summary>
    public IReadOnlyDictionary<string, string> QuickViews { get; init; } = new Dictionary<string, string>();

    /// <summary>The order of the quick views; ones left out follow in <see cref="QuickViewKeys"/> order.</summary>
    public IReadOnlyList<string> QuickViewOrder { get; init; } = [];

    public bool QuickViewsCollapsed { get; init; }

    /// <summary>Side chats in the meeting chat window (T-048; MC1523090: "Users can turn off the side-chat tab experience").</summary>
    public bool MeetingSideChats { get; init; } = true;

    /// <summary>"Meeting chat notifications for meetings I've accepted" (T-565): "on" (the default), "muteUntilJoin" or "mute".</summary>
    public string MeetingChatAccepted { get; init; } = "on";

    /// <summary>"Meeting chat notifications for meetings marked as tentative or no response" (T-565): "muteUntilJoin" (the default,
    /// "Mute until I join or send a message"), "on" or "mute".</summary>
    public string MeetingChatTentative { get; init; } = "muteUntilJoin";

    public static readonly string[] MeetingChatChoices = ["on", "muteUntilJoin", "mute"];

    /// <summary>Calendar notifications (T-567; Microsoft Support "Manage notifications in Microsoft Teams", read 2026-12-15: "meeting invites,
    /// updates, cancellations, and when meetings you organized have been forwarded to others", each where to see it "or select Off"):
    /// keys "invites", "updates", "cancellations", "forwarded"; values "both" (banner and feed, the default), "feed" or "off".</summary>
    public IReadOnlyDictionary<string, string> CalendarNotifications { get; init; } = new Dictionary<string, string>();

    public static readonly string[] CalendarNotificationKinds = ["invites", "updates", "cancellations", "forwarded"];

    /// <summary>Chat and channel notifications (T-576): where each kind shows — keys "mentions", "teamMentions" (team, channel and
    /// everyone), "tags", "replies" (to my channel posts), "reactions", "followed" (replies to followed threads and posts, T-577); values "both" (the default), "feed" or "off".</summary>
    public IReadOnlyDictionary<string, string> ChatNotifications { get; init; } = new Dictionary<string, string>();

    public static readonly string[] ChatNotificationKinds = ["mentions", "teamMentions", "tags", "replies", "reactions", "followed"];

    /// <summary>Where banners show (T-570): "Position on the screen", "Bottom right, Top right, Bottom left or Top left".</summary>
    public string BannerPosition { get; init; } = "bottomRight";

    /// <summary>Banner size (T-570): "Comfy or Compact".</summary>
    public string BannerSize { get; init; } = "comfy";

    /// <summary>"Meeting start notifications" (T-566): "can be turned on or off using the toggle".</summary>
    public bool MeetingStartNotifications { get; init; } = true;

    /// <summary>"Turn on or off Meet now start notifications." (T-706; Microsoft Support "Manage notifications in Microsoft Teams", read
    /// 2026-12-16): someone starting "Meet now" in a channel I read.</summary>
    public bool MeetNowStartNotifications { get; init; } = true;

    /// <summary>The "Muted chats" system section of the chat list (T-823; Message Center MC1269864, updated 2026-11-05: "Enabled by default",
    /// "Users can enable/disable and reorder these sections"). Off, muted chats stay among the others.</summary>
    public bool MutedChatsSection { get; init; } = true;

    /// <summary>The "Meeting chats" system section (T-823; MC1269864: "Disabled by default", "When enabled by the user, meeting chats that
    /// are not in Favorites or user-created sections automatically move to this section").</summary>
    public bool MeetingChatsSection { get; init; }

    /// <summary>The order of the two system sections below the chat list (T-823): "Users can drag and drop these sections to reorder them".</summary>
    public IReadOnlyList<string> SystemSectionOrder { get; init; } = ["meetings", "muted"];

    public static readonly IReadOnlyList<string> SystemSections = ["meetings", "muted"];

    /// <summary>What the Discover feed leaves out (T-840; Microsoft Support "First things to know about Teams Discover Feed", read 2026-12-21:
    /// "You can choose not to show the specific post again, or not to show posts from a person or channel"; "Select the X next to the posts
    /// you'd like to unhide."): posts, people and channels, each by id.</summary>
    public IReadOnlyList<Guid> DiscoverHiddenPosts { get; init; } = [];

    public IReadOnlyList<Guid> DiscoverHiddenPeople { get; init; } = [];

    public IReadOnlyList<Guid> DiscoverHiddenChannels { get; init; } = [];

    public const int MaxDiscoverHidden = 500;

    /// <summary>Suggest scheduling a message while the other person is outside their work hours (T-486, T-487); Microsoft Support
    /// "Schedule send suggestions in Teams chat": people can turn the suggestions off.</summary>
    public bool ScheduleSendSuggestions { get; init; } = true;

    /// <summary>The ring for calls to me (T-357), one of <see cref="Ringtones"/>: BlueChat's own tones, made in the browser.
    /// Teams has a ringtone choice under Settings › Calls (used as a user, not compared again).</summary>
    public string Ringtone { get; init; } = "classic";

    public static readonly IReadOnlyList<string> Ringtones = ["classic", "rise", "pulse", "soft"];

    /// <summary>The ring for calls forwarded to me (T-771; Microsoft Support "Manage your call settings in Microsoft Teams": "Choose a ringtone
    /// to select ringtones for your normal calls and forwarded calls"): one of <see cref="Ringtones"/>.</summary>
    public string ForwardedRingtone { get; init; } = "classic";

    /// <summary>"Under Viewing incoming calls, select Large window or Small window." (T-771): "small" or "large".</summary>
    public string IncomingCallWindow { get; init; } = "small";

    /// <summary>Sign language mode (T-498; Microsoft Support "Use Sign Language Mode in Microsoft Teams meetings", read 2026-12-14): in
    /// meetings my preferred signers with their camera on (two at most) stay on the stage at high quality. Mine only.</summary>
    public bool SignLanguage { get; init; }

    /// <summary>"Manage preferred signers": the interpreters I work with, kept for every meeting.</summary>
    public IReadOnlyList<Guid> PreferredSigners { get; init; } = [];

    public const int MaxPreferredSigners = 20;

    public static readonly IReadOnlyList<string> QuickViewKeys = ["mentions", "tagMentions", "followed", "drafts", "saved", "reminders", "discover"];

    public static readonly IReadOnlyList<string> QuickViewModes = ["auto", "always", "unread", "hide"];

    public const int MaxMutedApps = 100;

    public static readonly UserSettingsDto Default = new();

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

/// <summary><c>Start</c>/<c>End</c> "HH:mm" (a window may pass midnight); <c>Days</c> whole quiet days, 0 = Sunday.</summary>
public sealed record QuietHoursDto
{
    public bool Enabled { get; init; }

    public string Start { get; init; } = "22:00";

    public string End { get; init; } = "07:00";

    public IReadOnlyList<int> Days { get; init; } = [];
}

public sealed record GetMySettings : IRequest<UserSettingsDto>;

/// <summary>An app that notified me, or whose notifications I turned off: what Settings lists to turn them on or off.</summary>
public sealed record NotifyingAppDto(Guid BotId, string Name, bool Muted);

public sealed record GetNotifyingApps : IRequest<IReadOnlyList<NotifyingAppDto>>;

public sealed class GetNotifyingAppsHandler(BlueChatDbContext db, ICurrentUser me, TimeProvider clock) : IRequestHandler<GetNotifyingApps, IReadOnlyList<NotifyingAppDto>>
{
    public async Task<IReadOnlyList<NotifyingAppDto>> Handle(GetNotifyingApps request, CancellationToken ct)
    {
        var json = await db.UserSettings.Where(s => s.UserId == me.UserId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        Guid[] muted = json is null ? [] : [.. JsonSerializer.Deserialize<UserSettingsDto>(json, UserSettingsDto.Json)!.MutedApps];
        var from = clock.GetUtcNow() - BlueChat.Infrastructure.Activity.ActivityFeed.Retention;
        var senders = db.ActivityItems.Where(item => item.UserId == me.UserId && item.Kind == ActivityKind.AppNotification && item.CreatedAt > from)
            .Select(item => item.ActorId);
        var bots = await db.Bots.AsNoTracking().Where(bot => senders.Contains(bot.UserId) || muted.Contains(bot.Id))
            .OrderBy(bot => bot.Name).Select(bot => new { bot.Id, bot.Name }).ToListAsync(ct);
        return bots.Select(bot => new NotifyingAppDto(bot.Id, bot.Name, muted.Contains(bot.Id))).ToList();
    }
}

public sealed record UpdateMySettings(UserSettingsDto Settings) : IRequest<UserSettingsDto>;

public sealed class UpdateMySettingsValidator : AbstractValidator<UpdateMySettings>
{
    private static bool IsTime(string? value) =>
        value is { Length: 5 } && TimeOnly.TryParseExact(value, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _);

    public static readonly decimal[] FontScales = [0.875m, 1m, 1.125m, 1.25m, 1.5m];

    public UpdateMySettingsValidator()
    {
        RuleFor(x => x.Settings).NotNull();
        // One printable character or Delete per action, none used twice, nothing the message list moves with (arrows, Tab, Enter).
        RuleFor(x => x.Settings.MessageShortcuts).Must(map => map is not null
            && map.Keys.All(UserSettingsDto.MessageShortcutActions.Contains)
            && map.Values.All(key => key == "" || key == "Delete" || (key.Length == 1 && !char.IsWhiteSpace(key[0]) && !char.IsControl(key[0]) && key == key.ToLowerInvariant()))
            && UserSettingsDto.EffectiveShortcuts(map).Values.Where(key => key != "") is var keys && keys.Distinct().Count() == keys.Count())
            .WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.Theme).Must(t => t is "light" or "dark" or "contrast" or "system").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.Density).Must(d => d is "comfortable" or "compact").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.FontScale).Must(v => FontScales.Contains(v)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.NotificationsPausedUntil).Must(until => until is null || until <= DateTimeOffset.UtcNow.AddDays(8))
            .WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.VoicemailAnswerRule).Must(value => UserSettingsDto.VoicemailAnswerRules.Contains(value)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.GreetingLanguage)
            .Must(l => l is null || JsonStringLocalizerFactory.Languages.Contains(l, StringComparer.OrdinalIgnoreCase))
            .WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.Language)
            .Must(l => l is null || JsonStringLocalizerFactory.Languages.Contains(l, StringComparer.OrdinalIgnoreCase))
            .WithErrorCode("unknown_language");
        RuleFor(x => x.Settings.TimeZone)
            .Must(tz => tz is null || (tz.Length <= 64 && TimeZoneInfo.TryFindSystemTimeZoneById(tz, out _)))
            .WithErrorCode("unknown_time_zone");
        RuleFor(x => x.Settings.MeetingReminder).Must(m => MeetingReminders.Choices.Contains(m)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.HourCycle).Must(h => h is null or "h12" or "h23").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.WeekStart).InclusiveBetween(0, 6).When(x => x.Settings.WeekStart is not null)
            .WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.QuietHours).NotNull().Must(q => q is not null && IsTime(q.Start) && IsTime(q.End)
                && q.Days is not null && q.Days.All(day => day is >= 0 and <= 6) && q.Days.Distinct().Count() == q.Days.Count)
            .WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.MissedActivityEmail).Must(value => value is "hourly" or "daily" or "off").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.QuickViews).Must(views => views is not null && views.All(view => UserSettingsDto.QuickViewKeys.Contains(view.Key)
            && UserSettingsDto.QuickViewModes.Contains(view.Value))).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.QuickViewOrder).Must(order => order is not null && order.Count <= UserSettingsDto.QuickViewKeys.Count
            && order.Distinct().Count() == order.Count && order.All(UserSettingsDto.QuickViewKeys.Contains)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.ReminderNotifications).Must(value => value is "both" or "feed" or "banner").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.EnterKey).Must(value => value is "send" or "newline").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.SkinTone).InclusiveBetween(0, 5).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.QuickReactions).Must(list => list is not null && list.Count <= UserSettingsDto.MaxQuickReactions
            && list.Distinct().Count() == list.Count && list.All(emoji => !string.IsNullOrWhiteSpace(emoji) && emoji.Length <= 64))
            .WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.DiscoverHiddenPosts).Must(list => list is not null && list.Count <= UserSettingsDto.MaxDiscoverHidden).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.DiscoverHiddenPeople).Must(list => list is not null && list.Count <= UserSettingsDto.MaxDiscoverHidden).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.DiscoverHiddenChannels).Must(list => list is not null && list.Count <= UserSettingsDto.MaxDiscoverHidden).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.SystemSectionOrder).Must(order => order is not null && order.Count == UserSettingsDto.SystemSections.Count
            && UserSettingsDto.SystemSections.All(order.Contains)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.Ringtone).Must(value => UserSettingsDto.Ringtones.Contains(value)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.ForwardedRingtone).Must(value => UserSettingsDto.Ringtones.Contains(value)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.IncomingCallWindow).Must(value => value is "small" or "large").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.PreferredSigners).Must(ids => ids is not null && ids.Count <= UserSettingsDto.MaxPreferredSigners
            && ids.Distinct().Count() == ids.Count && !ids.Contains(Guid.Empty)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.ChatLayout).Must(value => value is "separate" or "combined").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.CallHandling).Must(value => value is "ring" or "forward" or "alsoRing").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.RingSeconds).Must(value => value is 5 or 15 || (value is >= 10 and <= 60 && value % 10 == 0)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.VoicemailGreetingText).NotNull().MaximumLength(UserSettingsDto.MaxGreetingText).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.OutOfOfficeGreetingText).NotNull().MaximumLength(UserSettingsDto.MaxGreetingText).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.OutOfOfficeGreeting).Must(value => value is "outOfOffice" or "never").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.UnansweredTarget).Must(value => value is "voicemail" or "person" or "callGroup" or "delegates").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.CallGroupOrder).Must(value => value is "everyone" or "inOrder").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings).Must(s => s.CallGroupOrder != "inOrder" || s.CallGroup.Count <= UserSettingsDto.MaxInOrderCallGroup)
            .WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.CallGroupNotifications).Must(map => map.Count <= 200 && map.Values.All(v => v is "ring" or "banner" or "mute"))
            .WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.AlsoRingDelaySeconds).Must(value => value is >= 0 and <= 20 && value % 5 == 0).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.CallTarget).Must(value => value is "person" or "callGroup" or "delegates" or "voicemail").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.DelegatesWithoutHeldPickUp).Must((request, ids) => ids is not null && ids.Distinct().Count() == ids.Count
            && ids.All(id => request.Settings.Delegates.Contains(id))).WithErrorCode("settings_invalid");
        // Editing or acting for me is given to named people only, never to the whole organisation (T-560).
        RuleFor(x => x.Settings.CalendarOrgAccess).Must(value => value is "none" or "busy" or "titles" or "details")
            .WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.AvailabilityAlerts).Must(list => list is not null && list.Count <= UserSettingsDto.MaxAvailabilityAlerts
            && list.All(p => p is not null && p.UserId != Guid.Empty && p.Name is { Length: <= 200 }) && list.DistinctBy(p => p.UserId).Count() == list.Count)
            .WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.ChatNotifications).Must(map => map is not null && map.All(e => UserSettingsDto.ChatNotificationKinds.Contains(e.Key)
            && e.Value is "both" or "feed" or "off")).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.CalendarNotifications).Must(map => map is not null && map.All(e => UserSettingsDto.CalendarNotificationKinds.Contains(e.Key)
            && e.Value is "both" or "feed" or "off")).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.NotificationSounds).Must(map => map is not null && map.All(e => e.Key is "messages" or "activity" or "urgent" or "meetings"
            && e.Value is "chime" or "bright" or "low" or "tap")).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.BannerPosition).Must(value => value is "bottomRight" or "topRight" or "bottomLeft" or "topLeft").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.BannerSize).Must(value => value is "comfy" or "compact").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.MeetingChatAccepted).Must(value => UserSettingsDto.MeetingChatChoices.Contains(value)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.MeetingChatTentative).Must(value => UserSettingsDto.MeetingChatChoices.Contains(value)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.CalendarShares).Must(shares => shares is not null && shares.Count <= UserSettingsDto.MaxCalendarShares
            && shares.All(s => s.Key != Guid.Empty && UserSettingsDto.CalendarAccessLevels.Contains(s.Value))).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.DelegatesWhoManage).Must((request, ids) => ids is not null && ids.Distinct().Count() == ids.Count
            && ids.All(id => request.Settings.Delegates.Contains(id))).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.Delegates).Must(ids => ids is not null && ids.Count <= UserSettingsDto.MaxDelegates && ids.Distinct().Count() == ids.Count
            && !ids.Contains(Guid.Empty)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.CallGroup).Must(ids => ids is not null && ids.Count <= UserSettingsDto.MaxCallGroup && ids.Distinct().Count() == ids.Count
            && !ids.Contains(Guid.Empty)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.BusyOnBusy).Must(value => value is "Disabled" or "Enabled" or "Unanswered").WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.PinnedApps).Must(RailApps.Valid).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.UnpinnedApps).Must(RailApps.Valid).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.MutedApps).Must(apps => apps is not null && apps.Count <= UserSettingsDto.MaxMutedApps && apps.Distinct().Count() == apps.Count
            && !apps.Contains(Guid.Empty)).WithErrorCode("settings_invalid");
        RuleFor(x => x.Settings.FeedOnlyApps).Must(apps => apps is not null && apps.Count <= UserSettingsDto.MaxMutedApps && apps.Distinct().Count() == apps.Count
            && !apps.Contains(Guid.Empty)).WithErrorCode("settings_invalid");
    }
}

public sealed class GetMySettingsHandler(BlueChatDbContext db, ICurrentUser me) : IRequestHandler<GetMySettings, UserSettingsDto>
{
    public async Task<UserSettingsDto> Handle(GetMySettings request, CancellationToken ct)
    {
        var json = await db.UserSettings.Where(s => s.UserId == me.UserId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        return json is null ? UserSettingsDto.Default : JsonSerializer.Deserialize<UserSettingsDto>(json, UserSettingsDto.Json)!;
    }
}

/// <summary>Saves, then tells the user's other open sessions (spec §2.2: publish only after the commit).</summary>
public sealed class UpdateMySettingsHandler(BlueChatDbContext db, ICurrentUser me, IUserEventPublisher events, TimeProvider clock,
    BlueChat.Infrastructure.Activity.ActivityFeed activity)
    : IRequestHandler<UpdateMySettings, UserSettingsDto>
{
    public async Task<UserSettingsDto> Handle(UpdateMySettings request, CancellationToken ct)
    {
        var row = await db.UserSettings.FirstOrDefaultAsync(s => s.UserId == me.UserId, ct);
        var stored = row is null ? UserSettingsDto.Default : JsonSerializer.Deserialize<UserSettingsDto>(row.Settings, UserSettingsDto.Json)!;
        var settings = request.Settings with { SpeedDial = stored.SpeedDial, ContactGroups = stored.ContactGroups };
        var json = JsonSerializer.Serialize(settings, UserSettingsDto.Json);
        if (row is null)
        {
            db.UserSettings.Add(new UserSettings { UserId = me.UserId, Settings = json });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException e) when (IdentityResolver.IsUniqueViolation(e))
            {
                // A parallel first save created the row: update it instead (one settings row per user, lesson 1).
                db.ChangeTracker.Clear();
                row = await db.UserSettings.FirstAsync(s => s.UserId == me.UserId, ct);
                row.Settings = json;
                await db.SaveChangesAsync(ct);
            }
        }
        else
        {
            row.Settings = json;
            await db.SaveChangesAsync(ct);
        }

        // New delegates hear of it (T-530), people of this organisation only.
        var added = settings.Delegates.Except(stored.Delegates).ToList();
        if (added.Count > 0)
        {
            foreach (var userId in await db.Users.AsNoTracking().Where(u => added.Contains(u.Id) && u.Status == UserStatus.Active && u.ExternalTenantId == null
                && !u.IsGuest && u.BotId == null && u.ApplicationClientId == null).Select(u => u.Id).ToListAsync(ct))
            {
                activity.AddedAsDelegate(userId);
            }

            await db.SaveChangesAsync(ct);
            await activity.PublishAsync(ct);
        }

        await events.PublishAsync(new UserEvent(Guid.CreateVersion7(), me.TenantId, me.UserId, "settings.changed",
            JsonSerializer.SerializeToElement(settings, UserSettingsDto.Json), clock.GetUtcNow()), ct);
        return settings;
    }
}

/// <summary>Someone on my speed dial, with the name the directory gives them now.</summary>
public sealed record SpeedDialEntry(Guid UserId, string DisplayName);

public sealed record GetSpeedDial : IRequest<IReadOnlyList<SpeedDialEntry>>;

/// <summary>Replaces my speed dial (T-138) with these people, in this order.</summary>
public sealed record SetSpeedDial(IReadOnlyList<Guid> UserIds) : IRequest<IReadOnlyList<SpeedDialEntry>>;

public sealed class SetSpeedDialValidator : AbstractValidator<SetSpeedDial>
{
    public const int Max = 20;

    public SetSpeedDialValidator()
    {
        RuleFor(x => x.UserIds).NotNull()
            .Must(ids => ids is not null && ids.Count <= Max && ids.All(id => id != Guid.Empty) && ids.Distinct().Count() == ids.Count)
            .WithErrorCode("speed_dial_invalid");
    }
}

public sealed class GetSpeedDialHandler(BlueChatDbContext db, ICurrentUser me) : IRequestHandler<GetSpeedDial, IReadOnlyList<SpeedDialEntry>>
{
    public async Task<IReadOnlyList<SpeedDialEntry>> Handle(GetSpeedDial request, CancellationToken ct)
    {
        var json = await db.UserSettings.Where(s => s.UserId == me.UserId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var ids = json is null ? [] : JsonSerializer.Deserialize<UserSettingsDto>(json, UserSettingsDto.Json)!.SpeedDial;
        return await SpeedDialPeople.ResolveAsync(db, ids, ct);
    }
}

public sealed class SetSpeedDialHandler(BlueChatDbContext db, ICurrentUser me, IMediator mediator) : IRequestHandler<SetSpeedDial, IReadOnlyList<SpeedDialEntry>>
{
    public async Task<IReadOnlyList<SpeedDialEntry>> Handle(SetSpeedDial request, CancellationToken ct)
    {
        // Only active people of my organisation (the tenant filter keeps it to mine), and never myself.
        var known = await db.Users.Where(u => request.UserIds.Contains(u.Id) && u.Status == UserStatus.Active && u.Id != me.UserId)
            .Select(u => u.Id).ToListAsync(ct);
        if (known.Count != request.UserIds.Count)
        {
            throw AppException.NotFound("user_not_found");
        }

        var row = await db.UserSettings.FirstOrDefaultAsync(s => s.UserId == me.UserId, ct);
        var stored = row is null ? UserSettingsDto.Default : JsonSerializer.Deserialize<UserSettingsDto>(row.Settings, UserSettingsDto.Json)!;
        var json = JsonSerializer.Serialize(stored with { SpeedDial = request.UserIds.ToList() }, UserSettingsDto.Json);
        if (row is null)
        {
            db.UserSettings.Add(new UserSettings { UserId = me.UserId, Settings = json });
        }
        else
        {
            row.Settings = json;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (IdentityResolver.IsUniqueViolation(e))
        {
            // A parallel first save created the row: write into it (one settings row per user).
            db.ChangeTracker.Clear();
            return await mediator.Send(request, ct);
        }

        return await SpeedDialPeople.ResolveAsync(db, request.UserIds, ct);
    }
}

/// <summary>A contact group as stored: its name and the people in it, in my order.</summary>
public sealed record StoredContactGroup(string Name, IReadOnlyList<Guid> UserIds);

/// <summary>A contact group with the names the directory gives its people now.</summary>
public sealed record ContactGroupDto(string Name, IReadOnlyList<SpeedDialEntry> People);

public sealed record GetContactGroups : IRequest<IReadOnlyList<ContactGroupDto>>;

/// <summary>
/// Replaces my contact groups (T-489). Microsoft Support "Create, edit, or delete a contact group in Teams" (read 2026-12-14): "You can
/// create up to 64 contact groups"; "Add a contact to this group"; the groups follow me to every device. At most 100 people a group
/// (BlueChat's limit), names unique.
/// </summary>
public sealed record SetContactGroups(IReadOnlyList<StoredContactGroup> Groups) : IRequest<IReadOnlyList<ContactGroupDto>>;

public sealed class SetContactGroupsValidator : AbstractValidator<SetContactGroups>
{
    public const int MaxGroups = 64;
    public const int MaxPeople = 100;

    public SetContactGroupsValidator()
    {
        RuleFor(x => x.Groups).NotNull()
            .Must(groups => groups is not null && groups.Count <= MaxGroups
                && groups.All(g => g is not null && g.Name?.Trim() is { Length: >= 1 and <= 64 } && g.UserIds is not null && g.UserIds.Count <= MaxPeople
                    && g.UserIds.All(id => id != Guid.Empty) && g.UserIds.Distinct().Count() == g.UserIds.Count)
                && groups.Select(g => g.Name.Trim().ToUpperInvariant()).Distinct().Count() == groups.Count)
            .WithErrorCode("contact_groups_invalid");
    }
}

public sealed class GetContactGroupsHandler(BlueChatDbContext db, ICurrentUser me) : IRequestHandler<GetContactGroups, IReadOnlyList<ContactGroupDto>>
{
    public async Task<IReadOnlyList<ContactGroupDto>> Handle(GetContactGroups request, CancellationToken ct)
    {
        var json = await db.UserSettings.Where(s => s.UserId == me.UserId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
        var groups = json is null ? [] : JsonSerializer.Deserialize<UserSettingsDto>(json, UserSettingsDto.Json)!.ContactGroups;
        return await ContactGroupPeople.ResolveAsync(db, groups, ct);
    }
}

public sealed class SetContactGroupsHandler(BlueChatDbContext db, ICurrentUser me, IMediator mediator)
    : IRequestHandler<SetContactGroups, IReadOnlyList<ContactGroupDto>>
{
    public async Task<IReadOnlyList<ContactGroupDto>> Handle(SetContactGroups request, CancellationToken ct)
    {
        var groups = request.Groups.Select(g => new StoredContactGroup(g.Name.Trim(), g.UserIds.ToList())).ToList();
        var everyone = groups.SelectMany(g => g.UserIds).Distinct().ToList();
        // Only active people of my organisation (the tenant filter keeps it to mine), and never myself.
        var known = await db.Users.Where(u => everyone.Contains(u.Id) && u.Status == UserStatus.Active && u.Id != me.UserId).CountAsync(ct);
        if (known != everyone.Count)
        {
            throw AppException.NotFound("user_not_found");
        }

        var row = await db.UserSettings.FirstOrDefaultAsync(s => s.UserId == me.UserId, ct);
        var stored = row is null ? UserSettingsDto.Default : JsonSerializer.Deserialize<UserSettingsDto>(row.Settings, UserSettingsDto.Json)!;
        var json = JsonSerializer.Serialize(stored with { ContactGroups = groups }, UserSettingsDto.Json);
        if (row is null)
        {
            db.UserSettings.Add(new UserSettings { UserId = me.UserId, Settings = json });
        }
        else
        {
            row.Settings = json;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (IdentityResolver.IsUniqueViolation(e))
        {
            // A parallel first save created the row: write into it (one settings row per user).
            db.ChangeTracker.Clear();
            return await mediator.Send(request, ct);
        }

        return await ContactGroupPeople.ResolveAsync(db, groups, ct);
    }
}

internal static class ContactGroupPeople
{
    /// <summary>In my order; people who have since left the organisation drop out of every group.</summary>
    public static async Task<IReadOnlyList<ContactGroupDto>> ResolveAsync(BlueChatDbContext db, IReadOnlyList<StoredContactGroup> groups, CancellationToken ct)
    {
        var ids = groups.SelectMany(g => g.UserIds).Distinct().ToList();
        var names = ids.Count == 0 ? [] : await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.Status == UserStatus.Active)
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        return groups.Select(g => new ContactGroupDto(g.Name, g.UserIds.Where(names.ContainsKey).Select(id => new SpeedDialEntry(id, names[id])).ToList()))
            .ToList();
    }
}

internal static class SpeedDialPeople
{
    /// <summary>In my order; people who have since left the organisation drop out.</summary>
    public static async Task<IReadOnlyList<SpeedDialEntry>> ResolveAsync(BlueChatDbContext db, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id) && u.Status == UserStatus.Active)
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        return ids.Where(names.ContainsKey).Select(id => new SpeedDialEntry(id, names[id])).ToList();
    }
}

/// <summary>Someone who made me one of their delegates (T-530), and whom they are on a call with now (T-532): "Delegates can see when
/// you're on a call and who it's with" (Microsoft Support, share-a-phone-line-with-a-delegate, read 2026-12-14). Calls only, not meetings.</summary>
public sealed record DelegatorDto(Guid UserId, string DisplayName, IReadOnlyList<DelegatorCallPerson>? OnCallWith = null,
    /// <summary>That call, to join it (T-533), and whether it is locked against delegates.</summary>
    Guid? CallId = null, bool CallLocked = false,
    /// <summary>They let me change their call and delegate settings (T-540).</summary>
    bool CanManage = false,
    /// <summary>They put that call on hold (T-541): I can resume it for them.</summary>
    bool OnHold = false,
    /// <summary>They let me pick up their held calls (T-545).</summary>
    bool CanPickUpHeld = true);

public sealed record DelegatorCallPerson(Guid UserId, string DisplayName);

/// <summary>The people I take calls for: those whose delegates include me.</summary>
/// <summary>Someone whose call group I am in (T-767): "In [number] call groups", each with how it notifies me.</summary>
public sealed record CallGroupMembershipDto(Guid UserId, string DisplayName);

public sealed record GetMyCallGroupMemberships : IRequest<IReadOnlyList<CallGroupMembershipDto>>;

public sealed class GetMyCallGroupMembershipsHandler(BlueChatDbContext db, ICurrentUser me)
    : IRequestHandler<GetMyCallGroupMemberships, IReadOnlyList<CallGroupMembershipDto>>
{
    public async Task<IReadOnlyList<CallGroupMembershipDto>> Handle(GetMyCallGroupMemberships request, CancellationToken ct)
    {
        var mine = me.UserId.ToString();
        var owners = await db.UserSettings.FromSqlInterpolated($"SELECT * FROM org.user_settings WHERE settings -> 'callGroup' ? {mine}")
            .AsNoTracking().Select(s => s.UserId).ToListAsync(ct);
        return await db.Users.AsNoTracking().Where(u => owners.Contains(u.Id) && u.Status == UserStatus.Active).OrderBy(u => u.DisplayName)
            .Select(u => new CallGroupMembershipDto(u.Id, u.DisplayName)).ToListAsync(ct);
    }
}

public sealed record GetMyDelegators : IRequest<IReadOnlyList<DelegatorDto>>;

public sealed class GetMyDelegatorsHandler(BlueChatDbContext db, ICurrentUser me) : IRequestHandler<GetMyDelegators, IReadOnlyList<DelegatorDto>>
{
    public async Task<IReadOnlyList<DelegatorDto>> Handle(GetMyDelegators request, CancellationToken ct)
    {
        var mine = me.UserId.ToString();
        var owners = await db.UserSettings.FromSqlInterpolated($"SELECT * FROM org.user_settings WHERE settings -> 'delegates' ? {mine}")
            .AsNoTracking().Select(s => s.UserId).ToListAsync(ct);
        var managing = await db.UserSettings.FromSqlInterpolated($"SELECT * FROM org.user_settings WHERE settings -> 'delegatesWhoManage' ? {mine}")
            .AsNoTracking().Select(s => s.UserId).ToListAsync(ct);
        var noPickUp = await db.UserSettings.FromSqlInterpolated($"SELECT * FROM org.user_settings WHERE settings -> 'delegatesWithoutHeldPickUp' ? {mine}")
            .AsNoTracking().Select(s => s.UserId).ToListAsync(ct);
        var people = await db.Users.AsNoTracking().Where(u => owners.Contains(u.Id) && u.Status == UserStatus.Active).OrderBy(u => u.DisplayName)
            .Select(u => new { u.Id, u.DisplayName }).ToListAsync(ct);
        var ids = people.Select(p => p.Id).ToList();
        // Their calls going on (one-on-one or group chats; meetings are not shared), with the others in them.
        var inCalls = await db.CallParticipants.AsNoTracking().Where(p => ids.Contains(p.UserId) && p.Response == CallResponse.Joined && p.HandedOverTo == null)
            .Join(db.Calls.AsNoTracking().Where(c => c.State != CallState.Ended), p => p.CallId, c => c.Id,
                (p, c) => new { p.UserId, c.Id, c.ConversationId, c.DelegatesLocked, Held = p.HeldAt != null })
            .Where(x => db.Conversations.Any(c => c.Id == x.ConversationId && (c.Type == ConversationType.OneOnOne || c.Type == ConversationType.Group)))
            .ToListAsync(ct);
        var callIds = inCalls.Select(x => x.Id).Distinct().ToList();
        var joined = await db.CallParticipants.AsNoTracking().Where(p => callIds.Contains(p.CallId) && p.Response == CallResponse.Joined && p.HandedOverTo == null)
            .Join(db.Users.AsNoTracking(), p => p.UserId, u => u.Id, (p, u) => new { p.CallId, u.Id, u.DisplayName }).ToListAsync(ct);
        return people.Select(p =>
        {
            var call = inCalls.FirstOrDefault(x => x.UserId == p.Id);
            return new DelegatorDto(p.Id, p.DisplayName, call is null ? null
                : joined.Where(j => j.CallId == call.Id && j.Id != p.Id).Select(j => new DelegatorCallPerson(j.Id, j.DisplayName)).ToList(),
                call?.Id, call?.DelegatesLocked == true, managing.Contains(p.Id), call?.Held == true, !noPickUp.Contains(p.Id));
        }).ToList();
    }
}

/// <summary>A delegator's call and delegate settings (T-540), as a delegate they let manage them reads and changes them: "Delegates can
/// manage call handling and forwarding, call group and call delegation settings" (Microsoft Support, share-a-phone-line-with-a-delegate,
/// read 2026-12-14). Changed as the delegator would change them, with the same checks and notices.</summary>
public sealed record DelegatorCallSettingsDto(string CallHandling, string CallTarget, Guid? CallTargetUserId, IReadOnlyList<Guid> CallGroup,
    IReadOnlyList<Guid> Delegates, IReadOnlyList<Guid> DelegatesWhoManage, bool AnnounceDelegateJoins, IReadOnlyList<Guid>? DelegatesWithoutHeldPickUp = null)
{
    public static DelegatorCallSettingsDto From(UserSettingsDto s) =>
        new(s.CallHandling, s.CallTarget, s.CallTargetUserId, s.CallGroup, s.Delegates, s.DelegatesWhoManage, s.AnnounceDelegateJoins, s.DelegatesWithoutHeldPickUp);
}

public sealed record GetDelegatorCallSettings(Guid DelegatorId) : IRequest<DelegatorCallSettingsDto>;

public sealed record UpdateDelegatorCallSettings(Guid DelegatorId, DelegatorCallSettingsDto Settings) : IRequest<DelegatorCallSettingsDto>;

public sealed class DelegatorSettingsAccess(BlueChatDbContext db, ICurrentUser me, IServiceScopeFactory scopes)
{
    /// <summary>Runs <paramref name="work"/> as the delegator, once they let me manage their settings; as if they did not exist otherwise.</summary>
    public async Task<T> AsDelegatorAsync<T>(Guid delegatorId, Func<IMediator, Task<T>> work, CancellationToken ct)
    {
        var mine = me.UserId.ToString();
        var allowed = await db.UserSettings.FromSqlInterpolated($"SELECT * FROM org.user_settings WHERE settings -> 'delegatesWhoManage' ? {mine}")
            .AsNoTracking().AnyAsync(s => s.UserId == delegatorId, ct)
            && await db.Users.AnyAsync(u => u.Id == delegatorId && u.Status == UserStatus.Active, ct);
        if (!allowed)
        {
            throw AppException.NotFound("user_not_found");
        }

        await using var scope = scopes.CreateAsyncScope();
        if (await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(me.TenantId, delegatorId, ct) != ResolveFailure.None)
        {
            throw AppException.NotFound("user_not_found");
        }

        return await work(scope.ServiceProvider.GetRequiredService<IMediator>());
    }
}

public sealed class GetDelegatorCallSettingsHandler(DelegatorSettingsAccess access) : IRequestHandler<GetDelegatorCallSettings, DelegatorCallSettingsDto>
{
    public Task<DelegatorCallSettingsDto> Handle(GetDelegatorCallSettings request, CancellationToken ct) =>
        access.AsDelegatorAsync(request.DelegatorId, async mediator => DelegatorCallSettingsDto.From(await mediator.Send(new GetMySettings(), ct)), ct);
}

public sealed class UpdateDelegatorCallSettingsHandler(DelegatorSettingsAccess access)
    : IRequestHandler<UpdateDelegatorCallSettings, DelegatorCallSettingsDto>
{
    public Task<DelegatorCallSettingsDto> Handle(UpdateDelegatorCallSettings request, CancellationToken ct) =>
        access.AsDelegatorAsync(request.DelegatorId, async mediator =>
        {
            // Only the call and delegate settings: the rest of theirs stays as it is.
            var theirs = await mediator.Send(new GetMySettings(), ct);
            var s = request.Settings;
            var changed = theirs with
            {
                CallHandling = s.CallHandling, CallTarget = s.CallTarget, CallTargetUserId = s.CallTargetUserId, CallGroup = s.CallGroup ?? [],
                Delegates = s.Delegates ?? [], DelegatesWhoManage = s.DelegatesWhoManage ?? [], AnnounceDelegateJoins = s.AnnounceDelegateJoins,
                DelegatesWithoutHeldPickUp = s.DelegatesWithoutHeldPickUp ?? theirs.DelegatesWithoutHeldPickUp.Where(id => (s.Delegates ?? []).Contains(id)).ToList(),
            };
            return DelegatorCallSettingsDto.From(await mediator.Send(new UpdateMySettings(changed), ct));
        }, ct);
}
