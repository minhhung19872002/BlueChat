using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Me;

public sealed record MeDto(
    Guid UserId, Guid TenantId, string TenantName, string DisplayName, string? Email, bool IsGuest,
    IReadOnlyList<string> Permissions, UserSettingsDto Settings, IReadOnlyList<string>? BlockedApps = null, bool ChooseBusyOption = false,
    BlueChat.Infrastructure.Policies.AppSetupPolicySettings? AppSetup = null, bool RemoveGroupChatMembers = false,
    bool EditSentMessages = true, bool DeleteSentMessages = true, bool UrgentMessages = true,
    bool PrivateCalling = true, bool MeetNow = true, bool ScheduleMeetings = true, bool ScheduleChannelMeetings = true, bool CloudRecording = true,
    bool Webinars = true, bool TownHalls = true, bool PublicWebinars = true, bool PublicTownHalls = true,
    bool CreateTeams = true, bool PrivateChannels = true, bool SharedChannels = true, bool Feedback = true, bool ReadingView = true,
    bool ScheduleSendSuggestions = true, bool RequireMeetingLabel = false, bool RequireTeamLabel = false,
    bool MeetingReactions = true, bool SharedNotes = true, string EngagementReport = "Enabled",
    bool CopyRestriction = true, bool MeetingQa = true, bool PrivateMeetNow = true,
    bool MeetingChat = true, bool AutoRecording = true, bool ChooseRecorders = true,
    bool HideAttendeeNames = true, bool WatermarkSharedContent = true, bool WatermarkVideo = true, bool DeleteChat = true,
    bool OwnerDeleteMessages = true, bool DeleteBotMessages = false,
    bool GroupChatImages = true, bool VideoMessages = true, string AudioMessages = "ChatsAndChannels",
    bool Chat = true, bool ChatWithGroups = false,
    bool CallForwarding = true, bool CallGroups = true, bool Delegation = true, bool CallRecording = true,
    bool ReportSecurity = true, bool ReportCompliance = true, bool GroupChatJoinLinks = false, bool PasteInternetImage = true,
    string EventEngagementReport = "Enabled", bool TownhallChat = true, string RegistrationQuestions = "AllQuestions",
    bool EventEmailEditing = true, bool ParticipantNameChange = false, bool GuestVerification = true,
    bool DeleteAnyChatMessage = false, bool PriorityChatControl = false, bool NamePronunciation = true,
    /// <summary>The calling policy's AllowVoicemail is UserOverride (T-760): I choose in Settings whether unanswered calls go to voicemail.</summary>
    bool ChooseVoicemail = true,
    /// <summary>My calling policy does not turn voicemail off (T-763): "Forward to voicemail" may be chosen.</summary>
    bool VoicemailAllowed = true,
    /// <summary>My meeting policy lets me turn on language interpretation (T-770).</summary>
    bool Interpretation = true,
    /// <summary>My calling policy lets me turn on end-to-end encrypted calls (T-790).</summary>
    bool EndToEndCalls = false,
    /// <summary>My meeting policy lets me turn on end-to-end encryption for my meetings (T-791).</summary>
    bool EndToEndMeetings = false,
    /// <summary>My meeting policy lets me provide CART captions in my meetings (T-797).</summary>
    bool CartCaptions = true,
    /// <summary>My meeting policy's "Include attendees in the report" (T-800): EnabledUserOverride, DisabledUserOverride, Always or Never.</summary>
    string AttendanceTracking = "EnabledUserOverride",
    /// <summary>My calling policy's ReceiveSurveysMode (T-803): Enabled, EnabledUserOverride (I may opt out in Settings) or Disabled.</summary>
    string CallSurveys = "Enabled",
    /// <summary>A sound when recording starts or stops in my calls (T-806, RecordingAndTranscriptionAudioNotification).</summary>
    bool RecordingAudioNotification = false,
    /// <summary>"Report a concern" in meetings (T-820, the organisation's ReportMeeting).</summary>
    bool ReportMeeting = true);

public sealed record GetMe : IRequest<MeDto>;

public sealed class GetMeHandler(BlueChatDbContext db, ICurrentUser me, IMediator mediator, BlueChat.Infrastructure.Policies.IPolicyResolver policies)
    : IRequestHandler<GetMe, MeDto>
{
    public async Task<MeDto> Handle(GetMe request, CancellationToken ct)
    {
        var tenantName = await db.Tenants.Select(t => t.Name).FirstAsync(ct);
        var isGuest = await db.Users.Where(u => u.Id == me.UserId).Select(u => u.IsGuest).FirstAsync(ct);
        if (!isGuest)
        {
            // The bots the app setup policy installs (T-237): "on behalf of users when they use Teams".
            await mediator.Send(new BlueChat.Application.Features.Apps.InstallPolicyBots(), ct);
        }

        var settings = await mediator.Send(new GetMySettings(), ct);
        var messaging = await policies.MessagingAsync(me.UserId, ct);
        var calling = await policies.CallingAsync(me.UserId, ct);
        var meeting = await policies.MeetingAsync(me.UserId, ct);
        var events = await policies.EventsAsync(me.UserId, ct);
        var teams = await policies.TeamsAsync(me.UserId, ct);
        return new MeDto(me.UserId, me.TenantId, tenantName, me.DisplayName, me.Email, isGuest,
            me.Permissions.OrderBy(p => p, StringComparer.Ordinal).ToList(), settings,
            (await policies.AppsAsync(me.UserId, ct)).BlockedApps.Intersect(BlueChat.Infrastructure.Policies.BuiltInApps.All).ToList(),
            // The calling policy lets the person pick their own busy option in Settings (T-233, BusyOnBusy "UserOverride").
            calling.BusyOnBusy == BlueChat.Infrastructure.Policies.BusyOnBusyMode.UserOverride,
            // The app bar (T-237): the admin's pins and whether I may pin my own (my pins are in Settings).
            await policies.AppSetupAsync(me.UserId, ct),
            // The messaging policy's "remove people from group chats" (T-006): without it the remove action is not offered (BUG-097).
            messaging.AllowRemoveGroupChatMembers,
            // Editing, deleting and urgent messages the policy turns off are not offered either (BUG-133); the server refuses them anyway.
            messaging.AllowEditSentMessages, messaging.AllowDeleteSentMessages, messaging.AllowUrgentMessages,
            // Calling, meeting and events policies: what they turn off is not offered (BUG-134).
            calling.AllowPrivateCalling, meeting.AllowMeetNow, meeting.AllowPrivateMeetingScheduling, meeting.AllowChannelMeetingScheduling,
            meeting.AllowCloudRecording, events.AllowWebinars, events.AllowTownhalls,
            // Events kept to the organisation offer no public choice (BUG-145).
            events.EventAccessType == BlueChat.Infrastructure.Policies.EventAccess.Everyone,
            events.TownhallEventAttendeeAccess == BlueChat.Infrastructure.Policies.EventAccess.Everyone,
            // The teams policy: creating teams, private and shared channels (BUG-146).
            teams.AllowCreateTeams, teams.AllowPrivateChannelCreation, teams.AllowSharedChannelCreation,
            // Feedback to the administrators (P-CHAT-14).
            messaging.AllowUserFeedback,
            // The reading view on messages (T-475).
            messaging.AllowReadingView,
            // Suggestions to schedule while the other person is outside their work hours (T-488).
            messaging.AllowScheduleSendSuggestions,
            // A sensitivity label on every meeting I schedule (T-610).
            meeting.RequireMeetingLabel,
            // A sensitivity label on every team I create (T-923).
            teams.RequireTeamLabel,
            // Reactions in the meetings I organise (T-614).
            meeting.AllowMeetingReactions,
            // Writing meetings' shared notes (T-616).
            meeting.AllowSharedNotes,
            // Attendance reports of the meetings I organise (T-617).
            meeting.AllowEngagementReport.ToString(),
            // "Prevent copying" and Q&A in the meetings I organise (T-619, T-620).
            meeting.CopyRestriction, meeting.QnAEngagementMode == BlueChat.Infrastructure.Policies.QnAEngagementMode.Enabled,
            // Meet now from the calendar (T-622).
            meeting.AllowPrivateMeetNow,
            // Writing in meetings' chats (T-623).
            meeting.MeetingChatEnabled,
            // Automatic recording and choosing who records in the meetings I organise (T-624, T-625).
            meeting.AutoRecording, meeting.WhoCanRecordAndTranscribeAllowOverride,
            // "Hide attendee names" in the meetings I organise (T-626).
            meeting.AttendeeIdentityMasking,
            // Watermarks in the meetings I organise (T-627).
            meeting.AllowWatermarkForScreenSharing, meeting.AllowWatermarkForCameraVideo,
            // Deleting chats for myself (T-629).
            messaging.AllowUserDeleteChat,
            // Deleting others' messages in the channels of teams I own (T-630).
            messaging.AllowOwnerDeleteMessage,
            // Deleting bots' messages (T-631).
            messaging.UsersCanDeleteBotMessages,
            // Group chat images (T-632).
            messaging.AllowCustomGroupChatAvatars,
            // Video and audio clips (T-633).
            messaging.AllowVideoMessages, messaging.AudioMessageEnabledType.ToString(),
            // Chatting at all (T-634).
            messaging.AllowUserChat,
            // Starting chats with directory groups (T-635).
            messaging.AllowChatWithGroup,
            // Where calls to me may be routed (T-636).
            calling.AllowCallForwardingToUser, calling.AllowCallGroups, calling.AllowDelegation, calling.AllowCloudRecordingForCalls,
            // Which reasons I may report messages for (T-641).
            messaging.AllowSecurityEndUserReporting, messaging.AllowCommunicationComplianceEndUserReporting,
            // Group chat join links (T-642).
            messaging.AllowGroupChatJoinLinks,
            // Pasting images copied from web pages (T-643).
            messaging.AllowPasteInternetImage,
            // Attendance and engagement reports of my webinars and town halls (T-646).
            events.AllowEngagementReport.ToString(),
            // Turning on my town halls' attendee chat (T-647).
            events.TownhallChatExperience == BlueChat.Infrastructure.Policies.TownhallChat.Optimized,
            // Which questions my webinars' registration forms may have (T-648).
            events.AllowedQuestionTypesInRegistrationForm.ToString(),
            // Wording my webinars' registrant mails (T-655).
            events.AllowEmailEditing,
            // "Let people edit their display name" in the meetings I organise (T-664).
            meeting.ParticipantNameChange,
            // Asking guests of my meetings to verify their address (T-668).
            meeting.AnonymousUserAuthenticationMethod == BlueChat.Infrastructure.Policies.AnonymousAuthentication.OneTimePasscode,
            // Deleting anyone's group and meeting chat messages as a supervisor (T-674).
            messaging is { AllowFullChatPermissionUserToDeleteAnyMessage: true, ChatPermissionRole: BlueChat.Infrastructure.Policies.ChatPermissionRole.Full }
                && await policies.GuestAsync(me.UserId, ct) is null && await policies.ChatsSupervisedAsync(ct),
            // Blocking colleagues' one-on-one chats (T-743).
            messaging.AllowPriorityAccountChatControl && await db.Tenants.AsNoTracking().Select(t => t.PriorityChatControl).FirstOrDefaultAsync(ct),
            // Name pronunciation on profile cards (T-751).
            await BlueChat.Application.Features.People.NamePronunciationRules.OnAsync(db, ct),
            calling.AllowVoicemail == BlueChat.Infrastructure.Policies.VoicemailMode.UserOverride,
            calling.AllowVoicemail != BlueChat.Infrastructure.Policies.VoicemailMode.AlwaysDisabled,
            meeting.LiveInterpretationEnabledType != BlueChat.Infrastructure.Policies.LiveInterpretationMode.Disabled,
            calling.CallingEndtoEndEncryptionEnabledType == BlueChat.Infrastructure.Policies.EndToEndCallMode.DisabledUserOverride,
            meeting.MeetingEndToEndEncryption == BlueChat.Infrastructure.Policies.EndToEndCallMode.DisabledUserOverride,
            meeting.AllowCartCaptionsScheduling != BlueChat.Infrastructure.Policies.CartCaptionsMode.Disabled,
            meeting.AllowTrackingInReport.ToString(),
            calling.ReceiveSurveysMode.ToString(),
            calling.RecordingAndTranscriptionAudioNotification == BlueChat.Infrastructure.Policies.AudioNotificationMode.Enabled,
            !await db.Tenants.AsNoTracking().Select(t => t.MeetingReportsOff).FirstOrDefaultAsync(ct));
    }
}
