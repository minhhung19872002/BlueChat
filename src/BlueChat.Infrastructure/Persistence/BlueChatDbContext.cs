using BlueChat.Domain;
using BlueChat.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BlueChat.Infrastructure.Persistence;

/// <summary>
/// One PostgreSQL database `bluechat` with schemas per area (spec §0.1, §5). Tenant-owned rows are filtered by the
/// current tenant and by soft delete; unique indexes are filtered on deleted_at IS NULL.
/// </summary>
public sealed class BlueChatDbContext(DbContextOptions<BlueChatDbContext> options, ITenantContext tenant) : DbContext(options)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();

    public DbSet<UserCache> Users => Set<UserCache>();

    public DbSet<UserSettings> UserSettings => Set<UserSettings>();

    public DbSet<RoleAssignment> RoleAssignments => Set<RoleAssignment>();

    public DbSet<CustomAdminRole> CustomAdminRoles => Set<CustomAdminRole>();

    public DbSet<CustomRoleAssignment> CustomRoleAssignments => Set<CustomRoleAssignment>();

    public DbSet<Conversation> Conversations => Set<Conversation>();

    public DbSet<FederationOutboxItem> FederationOutbox => Set<FederationOutboxItem>();

    public DbSet<ChangeSubscription> ChangeSubscriptions => Set<ChangeSubscription>();

    public DbSet<ChangeNotification> ChangeNotifications => Set<ChangeNotification>();

    public DbSet<Bot> Bots => Set<Bot>();

    public DbSet<BotInstallation> BotInstallations => Set<BotInstallation>();

    public DbSet<BotActivity> BotActivities => Set<BotActivity>();

    public DbSet<ConversationMember> ConversationMembers => Set<ConversationMember>();

    public DbSet<ChatMessage> Messages => Set<ChatMessage>();

    public DbSet<MessageVersion> MessageVersions => Set<MessageVersion>();

    public DbSet<Reaction> Reactions => Set<Reaction>();

    public DbSet<MessagePin> Pins => Set<MessagePin>();

    public DbSet<SavedMessage> SavedMessages => Set<SavedMessage>();

    public DbSet<MessageReminder> MessageReminders => Set<MessageReminder>();

    public DbSet<MessageReport> MessageReports => Set<MessageReport>();

    public DbSet<SecurityDetection> SecurityDetections => Set<SecurityDetection>();

    public DbSet<Draft> Drafts => Set<Draft>();

    public DbSet<ChannelDraft> ChannelDrafts => Set<ChannelDraft>();

    public DbSet<FileItem> Files => Set<FileItem>();

    public DbSet<FileOpen> FileOpens => Set<FileOpen>();

    public DbSet<FileFavorite> FileFavorites => Set<FileFavorite>();

    public DbSet<ChannelPinnedPost> ChannelPinnedPosts => Set<ChannelPinnedPost>();

    public DbSet<MessageAttachment> Attachments => Set<MessageAttachment>();

    public DbSet<ChatSection> Sections => Set<ChatSection>();

    public DbSet<ChatSectionItem> SectionItems => Set<ChatSectionItem>();

    public DbSet<LinkPreview> LinkPreviews => Set<LinkPreview>();

    public DbSet<ScheduledMessage> ScheduledMessages => Set<ScheduledMessage>();

    public DbSet<UrgentNotification> UrgentNotifications => Set<UrgentNotification>();

    public DbSet<Policy> Policies => Set<Policy>();

    public DbSet<PolicyAssignment> PolicyAssignments => Set<PolicyAssignment>();

    public DbSet<PolicyGroupAssignment> PolicyGroupAssignments => Set<PolicyGroupAssignment>();

    public DbSet<TenantApp> Apps => Set<TenantApp>();

    public DbSet<AppSubmission> AppSubmissions => Set<AppSubmission>();

    public DbSet<DirectoryGroup> DirectoryGroups => Set<DirectoryGroup>();

    public DbSet<DirectoryGroupMember> DirectoryGroupMembers => Set<DirectoryGroupMember>();

    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    public DbSet<Team> Teams => Set<Team>();

    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();

    public DbSet<Channel> Channels => Set<Channel>();

    public DbSet<TeamJoinRequest> TeamJoinRequests => Set<TeamJoinRequest>();

    public DbSet<ChannelPreference> ChannelPreferences => Set<ChannelPreference>();

    public DbSet<ChannelMember> ChannelMembers => Set<ChannelMember>();

    public DbSet<TeamTag> TeamTags => Set<TeamTag>();

    public DbSet<ChannelNote> ChannelNotes => Set<ChannelNote>();

    public DbSet<ChannelShare> ChannelShares => Set<ChannelShare>();

    public DbSet<ChannelExternalShare> ChannelExternalShares => Set<ChannelExternalShare>();

    public DbSet<TeamTemplate> TeamTemplates => Set<TeamTemplate>();

    public DbSet<CustomEmoji> CustomEmojis => Set<CustomEmoji>();
    public DbSet<NamePronunciation> NamePronunciations => Set<NamePronunciation>();

    public DbSet<BrandedReaction> BrandedReactions => Set<BrandedReaction>();

    public DbSet<Holiday> Holidays => Set<Holiday>();

    public DbSet<EventTemplate> EventTemplates => Set<EventTemplate>();

    public DbSet<MeetingTheme> MeetingThemes => Set<MeetingTheme>();

    public DbSet<MeetingLabel> MeetingLabels => Set<MeetingLabel>();

    public DbSet<TeamLabel> TeamLabels => Set<TeamLabel>();

    public DbSet<MeetingTemplate> MeetingTemplates => Set<MeetingTemplate>();

    public DbSet<ChannelEmail> ChannelEmails => Set<ChannelEmail>();
    public DbSet<BookableRoom> BookableRooms => Set<BookableRoom>();

    public DbSet<RoomCheckIn> RoomCheckIns => Set<RoomCheckIn>();

    public DbSet<Desk> Desks => Set<Desk>();

    public DbSet<DeskReservation> DeskReservations => Set<DeskReservation>();

    public DbSet<Sticker> Stickers => Set<Sticker>();

    public DbSet<ActivityItem> ActivityItems => Set<ActivityItem>();

    public DbSet<ActivitySeen> ActivitySeen => Set<ActivitySeen>();

    public DbSet<PresenceSettings> PresenceSettings => Set<PresenceSettings>();

    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();

    public DbSet<PushMessage> PushMessages => Set<PushMessage>();

    public DbSet<PostFollow> PostFollows => Set<PostFollow>();
    public DbSet<PostReadMark> PostReadMarks => Set<PostReadMark>();

    public DbSet<ActivityDigest> ActivityDigests => Set<ActivityDigest>();

    public DbSet<Poll> Polls => Set<Poll>();

    public DbSet<Praise> Praises => Set<Praise>();

    public DbSet<ChannelTab> ChannelTabs => Set<ChannelTab>();

    public DbSet<ChatTab> ChatTabs => Set<ChatTab>();

    public DbSet<ChatNote> ChatNotes => Set<ChatNote>();

    public DbSet<DeviceActivity> DeviceActivity => Set<DeviceActivity>();

    public DbSet<NetworkSite> NetworkSites => Set<NetworkSite>();

    public DbSet<ChannelFolder> ChannelFolders => Set<ChannelFolder>();

    public DbSet<Call> Calls => Set<Call>();

    public DbSet<CallParticipant> CallParticipants => Set<CallParticipant>();
    public DbSet<LobbyMessage> LobbyMessages => Set<LobbyMessage>();

    public DbSet<CallAttendance> CallAttendance => Set<CallAttendance>();

    public DbSet<Recording> Recordings => Set<Recording>();

    public DbSet<Rewind> Rewinds => Set<Rewind>();

    public DbSet<IncomingWebhook> IncomingWebhooks => Set<IncomingWebhook>();

    public DbSet<Workflow> Workflows => Set<Workflow>();

    public DbSet<WorkflowRun> WorkflowRuns => Set<WorkflowRun>();

    public DbSet<RetentionPolicy> RetentionPolicies => Set<RetentionPolicy>();

    public DbSet<LegalHold> LegalHolds => Set<LegalHold>();

    public DbSet<Segment> Segments => Set<Segment>();

    public DbSet<Webinar> Webinars => Set<Webinar>();

    public DbSet<WebinarRegistration> WebinarRegistrations => Set<WebinarRegistration>();

    public DbSet<InformationBarrier> InformationBarriers => Set<InformationBarrier>();

    public DbSet<DlpPolicy> DlpPolicies => Set<DlpPolicy>();

    public DbSet<CallQualityReport> CallQualityReports => Set<CallQualityReport>();
    public DbSet<CallRating> CallRatings => Set<CallRating>();

    public DbSet<ProductFeedback> ProductFeedback => Set<ProductFeedback>();

    public DbSet<OutgoingWebhook> OutgoingWebhooks => Set<OutgoingWebhook>();

    public DbSet<OutgoingWebhookCall> OutgoingWebhookCalls => Set<OutgoingWebhookCall>();

    public DbSet<MeetingQuestion> MeetingQuestions => Set<MeetingQuestion>();

    public DbSet<MeetingOccurrence> MeetingOccurrences => Set<MeetingOccurrence>();
    public DbSet<MeetingOccurrenceResponse> MeetingOccurrenceResponses => Set<MeetingOccurrenceResponse>();

    public DbSet<BreakoutRoom> BreakoutRooms => Set<BreakoutRoom>();

    public DbSet<MeetingNote> MeetingNotes => Set<MeetingNote>();

    public DbSet<BreakoutAssignment> BreakoutAssignments => Set<BreakoutAssignment>();

    public DbSet<MeetingQuestionVote> MeetingQuestionVotes => Set<MeetingQuestionVote>();
    public DbSet<MeetingQuestionReaction> MeetingQuestionReactions => Set<MeetingQuestionReaction>();
    public DbSet<MeetingRecapShare> MeetingRecapShares => Set<MeetingRecapShare>();
    public DbSet<RecordingShare> RecordingShares => Set<RecordingShare>();
    public DbSet<MeetingRecapAccessRequest> MeetingRecapAccessRequests => Set<MeetingRecapAccessRequest>();

    public DbSet<MeetingQuestionReply> MeetingQuestionReplies => Set<MeetingQuestionReply>();

    public DbSet<MeetingPollDraft> MeetingPollDrafts => Set<MeetingPollDraft>();

    public DbSet<Meeting> Meetings => Set<Meeting>();

    public DbSet<MeetingInvitee> MeetingInvitees => Set<MeetingInvitee>();
    public DbSet<MeetingShowAsChoice> MeetingShowAs => Set<MeetingShowAsChoice>();
    public DbSet<MeetingCategoryChoice> MeetingCategoryChoices => Set<MeetingCategoryChoice>();

    public DbSet<MeetingMail> MeetingMails => Set<MeetingMail>();

    public DbSet<GuestVerification> GuestVerifications => Set<GuestVerification>();

    public DbSet<GuestCaptcha> GuestCaptchas => Set<GuestCaptcha>();

    public DbSet<Voicemail> Voicemails => Set<Voicemail>();

    public DbSet<VoicemailGreeting> VoicemailGreetings => Set<VoicemailGreeting>();

    public DbSet<PollVote> PollVotes => Set<PollVote>();

    public DbSet<TeamTagMember> TeamTagMembers => Set<TeamTagMember>();

    /// <summary>chat.bc_fold: lower case without accents ("Đặng" → "dang"), immutable so it can back a trigram index.</summary>
    public static string Fold(string value) => throw new NotSupportedException("Only for queries.");

    /// <summary>Read by the query filters at execution time (EF Core parameterises member access on the context).</summary>
    public Guid? CurrentTenantId => tenant.TenantId;

    protected override void OnModelCreating(ModelBuilder b)
    {
        // Multilingual search (spec §0.2, §1): accent folding and trigram indexes.
        b.HasPostgresExtension("unaccent");
        b.HasPostgresExtension("pg_trgm");
        b.HasDbFunction(typeof(BlueChatDbContext).GetMethod(nameof(Fold))!).HasName("bc_fold").HasSchema("chat");

        b.Entity<Tenant>(e =>
        {
            e.ToTable("tenants", "tenant");
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.BlueIdTenantId).HasMaxLength(200);
            e.Property(x => x.Plan).HasMaxLength(50);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.DefaultLocale).HasMaxLength(35);
            e.Property(x => x.DefaultTimeZone).HasMaxLength(64);
            e.Property(x => x.DataRegion).HasMaxLength(50);
            e.Property(x => x.Limits).HasColumnType("jsonb");
            e.HasIndex(x => x.BlueIdTenantId).IsUnique().HasFilter("deleted_at IS NULL");
            // A tenant sees only itself.
            e.HasQueryFilter(x => x.Id == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<UserCache>(e =>
        {
            e.ToTable("users_cache", "org");
            e.Property(x => x.BlueIdUserId).HasMaxLength(200);
            e.Property(x => x.DisplayName).HasMaxLength(256);
            e.Property(x => x.Email).HasMaxLength(320);
            e.Property(x => x.AvatarKey).HasMaxLength(200);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Department).HasMaxLength(200);
            e.Property(x => x.JobTitle).HasMaxLength(200);
            e.Property(x => x.ApplicationClientId).HasMaxLength(200);
            // "Only one cached user per BlueID subject per tenant" is a database rule (lesson 1).
            e.HasIndex(x => new { x.TenantId, x.BlueIdUserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.Email });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<UserSettings>(e =>
        {
            e.ToTable("user_settings", "org");
            e.Property(x => x.Settings).HasColumnType("jsonb");
            e.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<CustomAdminRole>(e =>
        {
            e.ToTable("custom_roles", "admin");
            e.Property(x => x.Name).HasMaxLength(CustomAdminRole.MaxName);
            e.Property(x => x.Description).HasMaxLength(CustomAdminRole.MaxDescription);
            e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<CustomRoleAssignment>(e =>
        {
            e.ToTable("custom_role_assignments", "admin");
            e.HasIndex(x => new { x.TenantId, x.RoleId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.UserId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<RoleAssignment>(e =>
        {
            e.ToTable("role_assignments", "admin");
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(40);
            e.HasIndex(x => new { x.TenantId, x.UserId, x.Role }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Conversation>(e =>
        {
            e.ToTable("conversations", "chat", t =>
            {
                t.HasCheckConstraint("ck_conversations_direct_members", "(type <> 'OneOnOne') OR (direct_user_one_id IS NOT NULL AND direct_user_two_id IS NOT NULL AND direct_user_one_id < direct_user_two_id)");
                t.HasCheckConstraint("ck_conversations_self_member", "(type <> 'Self') OR self_user_id IS NOT NULL");
            });
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.AvatarKey).HasMaxLength(200);
            e.Property(x => x.AnnouncementColor).HasMaxLength(20);
            e.Property(x => x.JoinLinkToken).HasMaxLength(64);
            e.HasIndex(x => x.JoinLinkToken).IsUnique().HasFilter("join_link_token IS NOT NULL");
            e.Property(x => x.NextSequence).HasDefaultValue(1L);
            e.Property(x => x.NextChangeSequence).HasDefaultValue(1L);
            e.HasIndex(x => new { x.TenantId, x.FederationId }).IsUnique().HasFilter("federation_id IS NOT NULL");
            e.HasIndex(x => new { x.TenantId, x.DirectUserOneId, x.DirectUserTwoId }).IsUnique()
                .HasFilter("type = 'OneOnOne' AND deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.SelfUserId }).IsUnique()
                .HasFilter("type = 'Self' AND deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.LastMessageAt });
            e.HasIndex(x => new { x.TenantId, x.CrossPostId }).HasFilter("cross_post_id IS NOT NULL");
            e.HasIndex(x => new { x.TenantId, x.ChannelId, x.LastMessageAt }).HasFilter("channel_id IS NOT NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ConversationMember>(e =>
        {
            e.ToTable("conversation_members", "chat");
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.ExternalState).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.ConversationId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.UserId, x.LeftAt });
            e.HasIndex(x => new { x.TenantId, x.UserId, x.PinnedOrder }).HasFilter("pinned_order IS NOT NULL AND deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChatMessage>(e =>
        {
            e.ToTable("messages", "chat");
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.BodyHtml).HasColumnType("text");
            e.Property(x => x.BodyText).HasColumnType("text");
            e.Property(x => x.Importance).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.EventData).HasColumnType("jsonb");
            e.Property(x => x.ForwardedFrom).HasColumnType("jsonb");
            e.Property(x => x.Mentions).HasColumnType("jsonb");
            e.Property(x => x.Card).HasColumnType("jsonb");
            e.Property(x => x.Via).HasMaxLength(80);
            e.Property(x => x.GuestName).HasMaxLength(64);
            // These two invariants are deliberately not filtered: a deleted message must never free a sequence or idempotency key.
            e.HasIndex(x => new { x.TenantId, x.ConversationId, x.Sequence }).IsUnique();
            e.HasIndex(x => new { x.TenantId, x.SenderId, x.ClientMessageId }).IsUnique();
            e.HasIndex(x => new { x.TenantId, x.ConversationId, x.ChangeSequence });
            // A deleted message stays in the timeline as a placeholder its sender can restore, so the filter is tenant
            // only; readers blank the body of rows with deleted_at set.
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId);
        });

        b.Entity<MessageVersion>(e =>
        {
            e.ToTable("message_versions", "chat");
            e.Property(x => x.BodyHtml).HasColumnType("text");
            e.Property(x => x.BodyText).HasColumnType("text");
            e.HasIndex(x => new { x.TenantId, x.MessageId, x.Version }).IsUnique();
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MessagePin>(e =>
        {
            e.ToTable("pins", "chat");
            // One pinned message per chat (Microsoft: "Only one message can be pinned at a time").
            e.HasIndex(x => new { x.TenantId, x.ConversationId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<LinkPreview>(e =>
        {
            e.ToTable("link_previews", "chat");
            e.Property(x => x.UrlHash).HasMaxLength(64);
            e.Property(x => x.Url).HasMaxLength(2048);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.SiteName).HasMaxLength(200);
            e.Property(x => x.ImageUrl).HasMaxLength(2048);
            e.Property(x => x.ImageKey).HasMaxLength(200);
            e.Property(x => x.ImageContentType).HasMaxLength(50);
            // Two readers may refresh the same row; the one that saves second is told and keeps the first one's result.
            e.Property(x => x.Version).IsRowVersion();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.TenantId, x.UrlHash }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Team>(e =>
        {
            e.ToTable("teams", "team");
            e.Property(x => x.Name).HasMaxLength(256);
            e.Property(x => x.Description).HasMaxLength(1024);
            e.Property(x => x.Visibility).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.AvatarKey).HasMaxLength(200);
            e.Property(x => x.Settings).HasColumnType("jsonb");
            e.HasIndex(x => new { x.TenantId, x.Visibility });
            e.Property(x => x.JoinCode).HasMaxLength(16);
            e.Property(x => x.BlueIdGroupId).HasMaxLength(64);
            // One team per collaboration group, a deleted one included: a restored group gets its own team back (D156).
            e.HasIndex(x => new { x.TenantId, x.BlueIdGroupId }).IsUnique().HasFilter("blue_id_group_id IS NOT NULL");
            // A code names one live team of the organisation (lesson 1: uniqueness is a database rule).
            e.HasIndex(x => new { x.TenantId, x.JoinCode }).IsUnique().HasFilter("join_code IS NOT NULL AND deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<TeamMember>(e =>
        {
            e.ToTable("team_members", "team");
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            // One active membership per person and team is a database rule (lesson 1).
            e.HasIndex(x => new { x.TeamId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.UserId });
            e.HasIndex(x => x.TenantId).HasFilter("kept_out");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ActivityItem>(e =>
        {
            e.ToTable("items", "activity");
            e.Property(x => x.Detail).HasMaxLength(64);
            e.Property(x => x.Preview).HasMaxLength(150);
            e.HasIndex(x => new { x.TenantId, x.UserId, x.CreatedAt });
            e.HasIndex(x => x.CreatedAt);
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Call>(e =>
        {
            e.ToTable("calls", "chat");
            e.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.NodeId).HasMaxLength(100);
            // Lesson 1: one unfinished call per chat is a unique constraint, not a check in code.
            e.HasIndex(x => new { x.TenantId, x.ConversationId }).IsUnique().HasFilter("state <> 'Ended' AND deleted_at IS NULL");
            e.HasIndex(x => new { x.State, x.CreatedAt });
            e.Property(x => x.ParkCode).HasMaxLength(6);
            // A park code picks up one call in the organisation (T-535).
            e.HasIndex(x => new { x.TenantId, x.ParkCode }).IsUnique().HasFilter("park_code IS NOT NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<CallParticipant>(e =>
        {
            e.ToTable("call_participants", "chat");
            e.Property(x => x.Response).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.GuestName).HasMaxLength(64);
            e.Property(x => x.InterpretingInto).HasMaxLength(16);
            e.HasIndex(x => new { x.TenantId, x.CallId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.UserId, x.CreatedAt });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<LobbyMessage>(e =>
        {
            e.ToTable("lobby_messages", "chat");
            e.Property(x => x.Text).HasMaxLength(LobbyMessage.MaxText);
            e.HasIndex(x => new { x.TenantId, x.CallId, x.SentAt });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingNote>(e =>
        {
            e.ToTable("notes", "meeting");
            e.HasIndex(x => new { x.TenantId, x.MeetingId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<BreakoutRoom>(e =>
        {
            e.ToTable("breakout_rooms", "meeting");
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.Number }).IsUnique().HasFilter("deleted_at IS NULL");
            // The timer sweep looks for open rooms due to close, across tenants.
            e.HasIndex(x => x.ClosesAt).HasFilter("open AND closes_at IS NOT NULL AND deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<BreakoutAssignment>(e =>
        {
            e.ToTable("breakout_assignments", "meeting");
            // One room per person per meeting: a constraint (lesson 1).
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.RoomId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingOccurrence>(e =>
        {
            e.ToTable("occurrences", "meeting");
            e.Property(x => x.Title).HasMaxLength(256);
            e.Property(x => x.Location).HasMaxLength(256);
            // One exception per occurrence: a constraint (lesson 1).
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.OriginalStart }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingOccurrenceResponse>(e =>
        {
            e.ToTable("occurrence_responses", "meeting");
            // One answer per person and occurrence: a constraint (lesson 1).
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.UserId, x.OriginalStart }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingQuestion>(e =>
        {
            e.ToTable("questions", "meeting");
            e.Property(x => x.Text).HasMaxLength(1000);
            e.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.CreatedAt });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingQuestionVote>(e =>
        {
            e.ToTable("question_votes", "meeting");
            // One vote per person: a constraint, not a check in code (lesson 1).
            e.HasIndex(x => new { x.TenantId, x.QuestionId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingRecapShare>(e =>
        {
            e.ToTable("recap_shares", "meeting");
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<RecordingShare>(e =>
        {
            e.ToTable("recording_shares", "chat");
            e.HasIndex(x => new { x.TenantId, x.RecordingId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingRecapAccessRequest>(e =>
        {
            e.ToTable("recap_access_requests", "meeting");
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingQuestionReaction>(e =>
        {
            e.ToTable("question_reactions", "meeting");
            e.Property(x => x.Emoji).HasMaxLength(64);
            // One of each emoji per person: a constraint (lesson 1).
            e.HasIndex(x => new { x.TenantId, x.QuestionId, x.UserId, x.Emoji }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingPollDraft>(e =>
        {
            e.ToTable("poll_drafts", "meeting");
            e.Property(x => x.Question).HasMaxLength(500);
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.CreatedAt });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingQuestionReply>(e =>
        {
            e.ToTable("question_replies", "meeting");
            e.Property(x => x.Text).HasMaxLength(1000);
            e.HasIndex(x => new { x.TenantId, x.QuestionId, x.CreatedAt });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<OutgoingWebhook>(e =>
        {
            e.ToTable("outgoing_webhooks", "team");
            e.Property(x => x.Name).HasMaxLength(40);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.CallbackUrl).HasMaxLength(2048);
            // One name per team: it is what people @mention.
            e.HasIndex(x => new { x.TenantId, x.TeamId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<OutgoingWebhookCall>(e =>
        {
            e.ToTable("outgoing_webhook_calls", "chat");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Error).HasMaxLength(500);
            e.HasIndex(x => new { x.Status, x.CreatedAt }).HasFilter("status = 'Pending'");
            e.HasIndex(x => new { x.TenantId, x.WebhookId, x.MessageId }).IsUnique();
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ProductFeedback>(e =>
        {
            e.ToTable("product_feedback", "admin");
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Text).HasMaxLength(4000);
            e.Property(x => x.Area).HasMaxLength(30);
            e.Property(x => x.Platform).HasMaxLength(10);
            e.Property(x => x.AppVersion).HasMaxLength(40);
            e.HasIndex(x => new { x.TenantId, x.CreatedAt });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<CallRating>(e =>
        {
            e.ToTable("call_ratings", "chat");
            e.Property(x => x.Comment).HasMaxLength(CallRating.MaxComment);
            e.HasIndex(x => new { x.TenantId, x.CallId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.CreatedAt });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<CallQualityReport>(e =>
        {
            e.ToTable("call_quality_reports", "chat");
            e.Property(x => x.Connection).HasMaxLength(10);
            e.Property(x => x.Quality).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.VideoQuality).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Building).HasMaxLength(200);
            e.Property(x => x.NetworkRange).HasMaxLength(50);
            e.Property(x => x.Network).HasMaxLength(10);
            e.HasIndex(x => new { x.TenantId, x.From });
            e.HasIndex(x => new { x.TenantId, x.CallId, x.UserId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<RetentionPolicy>(e =>
        {
            e.ToTable("retention_policies", "compliance");
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.UserIds).HasColumnType("jsonb");
            e.Property(x => x.TeamIds).HasColumnType("jsonb");
            e.Property(x => x.Locations).HasConversion<int>();
            e.Property(x => x.Action).HasConversion<string>().HasMaxLength(30);
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Webinar>(e =>
        {
            e.ToTable("webinars", "meeting");
            e.Property(x => x.Questions).HasColumnType("jsonb");
            e.Property(x => x.MailTemplates).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            e.HasIndex(x => new { x.TenantId, x.MeetingId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.Property(x => x.SitePresenters).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<WebinarRegistration>(e =>
        {
            e.ToTable("webinar_registrations", "meeting");
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Email).HasMaxLength(320);
            e.Property(x => x.Answers).HasColumnType("jsonb");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.TokenHash).HasMaxLength(32);
            // One live registration per address (a cancelled one may register again).
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.Email }).IsUnique().HasFilter("status <> 'Cancelled' AND deleted_at IS NULL");
            e.HasIndex(x => x.TokenHash);
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Segment>(e =>
        {
            e.ToTable("segments", "compliance");
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.UserIds).HasColumnType("jsonb");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<InformationBarrier>(e =>
        {
            e.ToTable("barriers", "compliance");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<DlpPolicy>(e =>
        {
            e.ToTable("dlp_policies", "compliance");
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Types).HasConversion<int>();
            e.Property(x => x.Locations).HasConversion<int>();
            e.Property(x => x.Keywords).HasColumnType("jsonb");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<LegalHold>(e =>
        {
            e.ToTable("legal_holds", "compliance");
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.UserIds).HasColumnType("jsonb");
            e.Property(x => x.TeamIds).HasColumnType("jsonb");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<IncomingWebhook>(e =>
        {
            e.ToTable("incoming_webhooks", "chat");
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.SecretHash).HasMaxLength(32);
            e.HasIndex(x => new { x.TenantId, x.OwnerId });
            e.HasIndex(x => new { x.TenantId, x.ConversationId });
            e.HasIndex(x => new { x.TenantId, x.ChannelId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Workflow>(e =>
        {
            e.ToTable("workflows", "chat");
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Text).HasMaxLength(4000);
            e.Property(x => x.TimeZone).HasMaxLength(64);
            e.Property(x => x.Start).HasConversion<string>().HasMaxLength(20).HasDefaultValue(WorkflowStart.Schedule).HasSentinel(WorkflowStart.Schedule);
            e.Property(x => x.Emoji).HasMaxLength(64);
            e.Property(x => x.Keywords).HasMaxLength(300);
            e.Property(x => x.CoOwnerIds).HasDefaultValueSql("'{}'");
            e.HasIndex(x => new { x.TenantId, x.OwnerId });
            e.HasIndex(x => x.NextRunAt).HasFilter("enabled AND deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.ConversationId, x.ChannelId }).HasFilter("start <> 'Schedule' AND enabled AND deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<WorkflowRun>(e =>
        {
            e.ToTable("workflow_runs", "chat");
            e.HasIndex(x => new { x.TenantId, x.WorkflowId, x.MessageId, x.ReactorId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => x.CreatedAt).HasFilter("ran_at IS NULL AND deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Recording>(e =>
        {
            e.Property(x => x.Label).HasMaxLength(64);
            e.ToTable("recordings", "chat");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.RecorderId).HasMaxLength(100);
            e.Property(x => x.Manifest).HasColumnType("jsonb");
            e.Property(x => x.Error).HasMaxLength(500);
            // One recording at a time per call: a constraint, not a check in code (lesson 1).
            e.HasIndex(x => new { x.TenantId, x.CallId }).IsUnique().HasFilter("status IN ('Recording', 'Stopping') AND deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.ConversationId, x.CreatedAt });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Rewind>(e =>
        {
            e.ToTable("rewinds", "chat");
            e.Property(x => x.RecorderId).HasMaxLength(100);
            // One at a time per call: a constraint, not a check in code.
            e.HasIndex(x => new { x.TenantId, x.CallId }).IsUnique().HasFilter("ended_at IS NULL AND deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<CallAttendance>(e =>
        {
            e.ToTable("call_attendance", "chat");
            e.HasIndex(x => new { x.TenantId, x.CallId, x.UserId });
            // The sweep looks for stretches still open, across tenants.
            e.HasIndex(x => x.CallId).HasFilter("left_at IS NULL AND deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Meeting>(e =>
        {
            e.ToTable("meetings", "meeting");
            e.Property(x => x.Title).HasMaxLength(256);
            e.Property(x => x.Location).HasMaxLength(256);
            e.Property(x => x.DescriptionHtml).HasMaxLength(32_000);
            e.Property(x => x.TimeZone).HasMaxLength(64);
            e.Property(x => x.Recurrence).HasMaxLength(512);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.JoinCode).HasMaxLength(12);
            e.Property(x => x.PasscodeHash).HasMaxLength(200);
            e.Property(x => x.LinkHash).HasMaxLength(32);
            e.Property(x => x.SealedJoin).HasMaxLength(1000);
            e.Property(x => x.IcsUid).HasMaxLength(200);
            e.Property(x => x.Options).HasColumnType("jsonb");
            e.Property(x => x.ThemeColor).HasMaxLength(7);
            // Joining by code finds the meeting before any tenant is known: unique across the installation.
            e.HasIndex(x => x.JoinCode).IsUnique().HasFilter("deleted_at IS NULL");
            // A captioner's link finds the meeting before any tenant is known (T-793).
            e.Property(x => x.CartToken).HasMaxLength(64);
            e.HasIndex(x => x.CartToken).IsUnique().HasFilter("cart_token IS NOT NULL");
            e.HasIndex(x => new { x.TenantId, x.StartAt });
            e.HasIndex(x => new { x.TenantId, x.ConversationId });
            // Every chat request asks whether its chat is a meeting's hiding attendee names (T-508): only those few are indexed.
            e.HasIndex(x => x.ConversationId).HasFilter("name_mask_key IS NOT NULL").HasDatabaseName("ix_meetings_conversation_id_name_mask");
            e.HasIndex(x => x.RoomId).HasFilter("room_id IS NOT NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingMail>(e =>
        {
            e.ToTable("invitation_mails", "meeting");
            e.Property(x => x.Email).HasMaxLength(320);
            e.Property(x => x.Name).HasMaxLength(256);
            e.Property(x => x.Method).HasMaxLength(10);
            // "VERIFY" carries a guest's one-time code (T-605) in Passcode until it is sent.
            e.Property(x => x.Passcode).HasMaxLength(16);
            e.Property(x => x.LastError).HasMaxLength(500);
            // The sender looks across tenants for what is due.
            e.HasIndex(x => x.NextAttemptAt).HasFilter("sent_at IS NULL AND deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.MeetingId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<VoicemailGreeting>(e =>
        {
            e.ToTable("voicemail_greetings", "chat");
            e.Property(x => x.ObjectKey).HasMaxLength(200);
            e.Property(x => x.ContentType).HasMaxLength(64);
            e.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Voicemail>(e =>
        {
            e.ToTable("voicemails", "chat");
            e.Property(x => x.ObjectKey).HasMaxLength(200);
            e.Property(x => x.ContentType).HasMaxLength(64);
            e.HasIndex(x => new { x.TenantId, x.CallId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.RecipientId, x.CreatedAt });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<GuestCaptcha>(e =>
        {
            e.ToTable("guest_captchas", "meeting");
            e.Property(x => x.AnswerHash).HasMaxLength(32);
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.GuestId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<GuestVerification>(e =>
        {
            e.ToTable("guest_verifications", "meeting");
            e.Property(x => x.Email).HasMaxLength(320);
            e.Property(x => x.CodeHash).HasMaxLength(32);
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.GuestId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingShowAsChoice>(e =>
        {
            e.ToTable("show_as", "meeting");
            e.Property(x => x.ShowAs).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingCategoryChoice>(e =>
        {
            e.ToTable("categories", "meeting");
            e.Property(x => x.Categories).HasMaxLength(100);
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingInvitee>(e =>
        {
            e.ToTable("invitees", "meeting");
            e.Property(x => x.Email).HasMaxLength(320);
            e.Property(x => x.ReplyToken).HasMaxLength(32);
            e.Property(x => x.NotOccurrences).HasDefaultValueSql("'{}'");
            e.Property(x => x.AlsoOccurrences).HasDefaultValueSql("'{}'");
            e.Property(x => x.Response).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.UserId }).IsUnique().HasFilter("user_id IS NOT NULL AND deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.MeetingId, x.Email }).IsUnique().HasFilter("email IS NOT NULL AND deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.UserId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChannelFolder>(e =>
        {
            e.ToTable("channel_folders", "team");
            e.Property(x => x.Name).HasMaxLength(ChannelFolderRules.MaxName);
            e.HasIndex(x => new { x.TenantId, x.ChannelId, x.ParentId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<DeviceActivity>(e =>
        {
            e.ToTable("device_activity", "admin");
            e.Property(x => x.Platform).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(x => new { x.TenantId, x.UserId, x.Day, x.Platform }).IsUnique();
            e.HasIndex(x => new { x.TenantId, x.Day });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<NetworkSite>(e =>
        {
            e.ToTable("network_sites", "admin");
            e.Property(x => x.NetworkIp).HasMaxLength(45);
            e.Property(x => x.NetworkName).HasMaxLength(200);
            e.Property(x => x.BuildingName).HasMaxLength(200);
            e.Property(x => x.City).HasMaxLength(100);
            e.Property(x => x.Country).HasMaxLength(100);
            e.Property(x => x.PublicIp).HasMaxLength(45);
            e.HasIndex(x => new { x.TenantId, x.NetworkIp, x.NetworkRange });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChatNote>(e =>
        {
            e.ToTable("chat_notes", "chat");
            e.Property(x => x.Html).HasColumnType("text");
            e.Property(x => x.Text).HasColumnType("text");
            e.HasIndex(x => x.ConversationId).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChatTab>(e =>
        {
            e.ToTable("tabs", "chat");
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.Url).HasMaxLength(2048);
            e.HasIndex(x => new { x.TenantId, x.ConversationId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChannelTab>(e =>
        {
            e.ToTable("channel_tabs", "team");
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.Url).HasMaxLength(2048);
            e.HasIndex(x => new { x.TenantId, x.ChannelId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Poll>(e =>
        {
            e.ToTable("polls", "chat");
            e.Property(x => x.Options).HasColumnType("jsonb");
            e.HasIndex(x => new { x.TenantId, x.MessageId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<PollVote>(e =>
        {
            e.ToTable("poll_votes", "chat");
            e.Property(x => x.Choices).HasColumnType("jsonb");
            e.HasIndex(x => new { x.TenantId, x.PollId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ActivityDigest>(e =>
        {
            e.ToTable("digests", "activity");
            e.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChannelPinnedPost>(e =>
        {
            e.ToTable("channel_pinned_posts", "team");
            e.HasIndex(x => new { x.TenantId, x.ChannelId, x.PostId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.ChannelId, x.PinnedAt });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<PostFollow>(e =>
        {
            e.ToTable("post_follows", "team");
            e.HasIndex(x => new { x.TenantId, x.PostId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<PostReadMark>(e =>
        {
            e.ToTable("post_read_marks", "team");
            e.HasIndex(x => new { x.TenantId, x.PostId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<PushSubscription>(e =>
        {
            e.ToTable("subscriptions", "push");
            e.Property(x => x.Endpoint).HasMaxLength(2048);
            e.HasIndex(x => new { x.TenantId, x.Endpoint }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.UserId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<PushMessage>(e =>
        {
            e.ToTable("messages", "push");
            // The sender scans due rows of every tenant.
            e.HasIndex(x => x.NextAt).HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<PresenceSettings>(e =>
        {
            e.ToTable("settings", "presence");
            e.Property(x => x.Message).HasMaxLength(280);
            e.Property(x => x.OutOfOfficeMessage).HasMaxLength(280);
            e.Property(x => x.PriorityAccess).HasColumnType("jsonb");
            e.Property(x => x.WorkPlan).HasColumnType("jsonb");
            e.Property(x => x.WorkHoursByDay).HasColumnType("jsonb");
            e.Property(x => x.WorkPlanTimeZone).HasMaxLength(64);
            e.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ActivitySeen>(e =>
        {
            e.ToTable("seen", "activity");
            e.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Desk>(e =>
        {
            e.ToTable("desks", "meeting");
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Building).HasMaxLength(100);
            e.Property(x => x.Floor).HasMaxLength(100);
            e.Property(x => x.Section).HasMaxLength(100);
            e.Property(x => x.Features).HasMaxLength(300);
            e.HasIndex(x => new { x.TenantId, x.Name });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<DeskReservation>(e =>
        {
            e.ToTable("desk_reservations", "meeting");
            e.HasOne<Desk>().WithMany().HasForeignKey(x => x.DeskId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.DeskId, x.EndAt }).HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.UserId, x.EndAt }).HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<RoomCheckIn>(e =>
        {
            e.ToTable("room_check_ins", "meeting");
            e.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.MeetingId, x.RoomId, x.StartAt }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<BookableRoom>(e =>
        {
            e.ToTable("rooms", "meeting");
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Building).HasMaxLength(100);
            e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<EventTemplate>(e =>
        {
            e.ToTable("event_templates", "meeting");
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.Content).HasColumnType("jsonb");
            e.HasIndex(x => new { x.TenantId, x.OwnerId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Holiday>(e =>
        {
            e.ToTable("holidays", "meeting");
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => new { x.TenantId, x.Date, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<BrandedReaction>(e =>
        {
            e.ToTable("branded_reactions", "meeting");
            e.Property(x => x.Name).HasMaxLength(32);
            e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChannelEmail>(e =>
        {
            e.ToTable("channel_emails", "teams");
            e.Property(x => x.LocalPart).HasMaxLength(32);
            e.Property(x => x.Senders).HasConversion<string>().HasMaxLength(16);
            // The address is found before the tenant is known, so its local part is unique everywhere.
            e.HasIndex(x => x.LocalPart).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.ChannelId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingTemplate>(e =>
        {
            e.ToTable("templates", "meeting");
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.Description).HasMaxLength(256);
            e.Property(x => x.Values).HasColumnType("jsonb");
            // Names are unique among the organisation's templates, and among each person's own (T-753).
            e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL AND owner_id IS NULL");
            e.HasIndex(x => new { x.TenantId, x.OwnerId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL AND owner_id IS NOT NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<TeamLabel>(e =>
        {
            e.ToTable("labels", "team");
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.Description).HasMaxLength(256);
            e.Property(x => x.Privacy).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Sharing).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingLabel>(e =>
        {
            e.ToTable("labels", "meeting");
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.Description).HasMaxLength(256);
            e.Property(x => x.Settings).HasColumnType("jsonb");
            e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MeetingTheme>(e =>
        {
            e.ToTable("themes", "meeting");
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.Color).HasMaxLength(7);
            e.Property(x => x.LogoKey).HasMaxLength(200);
            e.Property(x => x.LogoType).HasMaxLength(64);
            e.Property(x => x.ImageKey).HasMaxLength(200);
            e.Property(x => x.ImageType).HasMaxLength(64);
            e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<NamePronunciation>(e =>
        {
            e.ToTable("name_pronunciations", "presence");
            e.Property(x => x.ObjectKey).HasMaxLength(200);
            e.Property(x => x.ContentType).HasMaxLength(64);
            e.HasIndex(x => new { x.TenantId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<CustomEmoji>(e =>
        {
            e.ToTable("custom_emojis", "chat");
            e.Property(x => x.Name).HasMaxLength(32);
            e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Sticker>(e =>
        {
            e.ToTable("stickers", "chat");
            e.Property(x => x.Name).HasMaxLength(40);
            e.Property(x => x.ObjectKey).HasMaxLength(200);
            e.Property(x => x.ContentType).HasMaxLength(40);
            e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<TeamTemplate>(e =>
        {
            e.ToTable("templates", "team");
            e.Property(x => x.Settings).HasColumnType("jsonb");
            e.Property(x => x.Channels).HasColumnType("jsonb");
            e.HasIndex(x => x.TenantId);
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChannelShare>(e =>
        {
            e.ToTable("channel_shares", "team");
            e.HasIndex(x => new { x.ChannelId, x.SharedWithTeamId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.SharedWithTeamId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChannelExternalShare>(e =>
        {
            e.ToTable("channel_external_shares", "team");
            e.Property(x => x.OwnerSubject).HasMaxLength(200);
            e.Property(x => x.OwnerName).HasMaxLength(200);
            e.Property(x => x.PartnerTeamName).HasMaxLength(256);
            e.HasIndex(x => new { x.ChannelId, x.PartnerTenantId, x.OwnerSubject }).IsUnique().HasFilter("deleted_at IS NULL");
            // Read across organisations by the partner (its invites, its teams' channels).
            e.HasIndex(x => new { x.PartnerTenantId, x.PartnerTeamId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChannelNote>(e =>
        {
            e.ToTable("channel_notes", "team");
            e.Property(x => x.Html).HasColumnType("text");
            e.Property(x => x.Text).HasColumnType("text");
            e.HasIndex(x => x.ChannelId).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<TeamTag>(e =>
        {
            // The unique live name per team, ignoring case, is an expression index in the migration (ux_tags_team_name).
            e.ToTable("tags", "team");
            e.Property(x => x.Name).HasMaxLength(50);
            e.Property(x => x.Description).HasMaxLength(200);
            e.HasIndex(x => new { x.TenantId, x.TeamId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<TeamTagMember>(e =>
        {
            e.ToTable("tag_members", "team");
            e.HasIndex(x => new { x.TagId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.TeamId, x.UserId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChannelMember>(e =>
        {
            e.ToTable("channel_members", "team");
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.ChannelId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.TeamId, x.UserId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChannelPreference>(e =>
        {
            e.ToTable("channel_preferences", "team");
            // Who follows a channel's new posts, asked at each post and reply (T-981).
            e.HasIndex(x => new { x.TenantId, x.ChannelId }).HasFilter("follow_new_posts_since IS NOT NULL AND deleted_at IS NULL");
            e.HasIndex(x => new { x.UserId, x.ChannelId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.UserId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<TeamJoinRequest>(e =>
        {
            e.ToTable("join_requests", "team");
            // One open request per person and team.
            e.HasIndex(x => new { x.TeamId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Channel>(e =>
        {
            // The unique live name per team, ignoring case, is an expression index created in the migration
            // (ux_channels_team_name).
            e.ToTable("channels", "team");
            e.Property(x => x.Name).HasMaxLength(50);
            e.Property(x => x.Description).HasMaxLength(1024);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Layout).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Moderation).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb");
            e.Property(x => x.AutoAddTags).HasColumnType("uuid[]").HasDefaultValueSql("'{}'::uuid[]");
            e.HasIndex(x => new { x.TenantId, x.TeamId, x.SortOrder });
            e.HasIndex(x => new { x.TeamId }).IsUnique().HasFilter("is_general AND deleted_at IS NULL").HasDatabaseName("ux_channels_team_general");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChatSection>(e =>
        {
            e.ToTable("sections", "chat");
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => new { x.TenantId, x.UserId, x.SortOrder });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChatSectionItem>(e =>
        {
            e.ToTable("section_items", "chat");
            e.HasIndex(x => new { x.TenantId, x.UserId, x.ConversationId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.SectionId, x.SortOrder });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<FileItem>(e =>
        {
            e.ToTable("files", "files");
            e.Property(x => x.Name).HasMaxLength(255);
            e.Property(x => x.ContentType).HasMaxLength(200);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.ObjectKey).HasMaxLength(300);
            e.Property(x => x.UploadId).HasMaxLength(300);
            e.Property(x => x.AltText).HasMaxLength(240);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Parts).HasColumnType("jsonb");
            e.HasIndex(x => new { x.TenantId, x.ConversationId, x.CreatedAt });
            e.HasIndex(x => new { x.TenantId, x.VersionOf }).HasFilter("version_of IS NOT NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MessageAttachment>(e =>
        {
            e.ToTable("attachments", "chat");
            // A file goes out with one message only.
            e.HasIndex(x => new { x.TenantId, x.FileId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.MessageId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Draft>(e =>
        {
            e.ToTable("drafts", "chat");
            e.Property(x => x.Body).HasColumnType("jsonb");
            e.HasIndex(x => new { x.TenantId, x.UserId, x.ConversationId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChannelDraft>(e =>
        {
            e.ToTable("channel_drafts", "chat");
            e.Property(x => x.Body).HasColumnType("jsonb");
            e.HasIndex(x => new { x.TenantId, x.UserId, x.ChannelId, x.PostId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ScheduledMessage>(e =>
        {
            e.ToTable("scheduled_messages", "chat");
            e.Property(x => x.Draft).HasColumnType("jsonb");
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.FailureCode).HasMaxLength(100);
            // The send worker scans pending rows of every tenant by time.
            e.HasIndex(x => x.SendAt).HasFilter("status = 'Pending' AND deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.SenderId, x.ConversationId, x.Status });
            // One person's scheduled channel posts, in every channel (T-986).
            e.HasIndex(x => new { x.TenantId, x.SenderId, x.Status }).HasFilter("channel_id IS NOT NULL AND deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<UrgentNotification>(e =>
        {
            e.ToTable("urgent_notifications", "chat");
            // The reminder worker scans due rows of every tenant.
            e.HasIndex(x => x.NextAt).HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.MessageId, x.RecipientId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<SavedMessage>(e =>
        {
            e.ToTable("saved_messages", "chat");
            e.HasIndex(x => new { x.TenantId, x.UserId, x.MessageId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.UserId, x.CreatedAt });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<FileOpen>(e =>
        {
            e.ToTable("file_opens", "files");
            e.HasIndex(x => new { x.TenantId, x.UserId, x.FileId }).IsUnique();
            e.HasIndex(x => new { x.TenantId, x.UserId, x.OpenedAt });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<FileFavorite>(e =>
        {
            e.ToTable("file_favorites", "files");
            e.HasIndex(x => new { x.TenantId, x.UserId, x.FileId }).IsUnique();
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MessageReminder>(e =>
        {
            e.ToTable("message_reminders", "chat");
            e.HasIndex(x => new { x.TenantId, x.UserId, x.MessageId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => x.DueAt).HasFilter("deleted_at IS NULL AND notified_at IS NULL AND completed_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Praise>(e =>
        {
            e.ToTable("praises", "chat");
            e.Property(x => x.Badge).HasMaxLength(30);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasIndex(x => new { x.TenantId, x.SenderId, x.CreatedAt });
            e.HasIndex(x => x.RecipientIds).HasMethod("gin");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<SecurityDetection>(e =>
        {
            e.ToTable("security_detections", "chat");
            e.Property(x => x.Subject).HasMaxLength(SecurityDetectionRules.MaxSubject);
            e.Property(x => x.Detail).HasMaxLength(SecurityDetectionRules.MaxDetail);
            e.HasIndex(x => new { x.TenantId, x.CreatedAt });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<MessageReport>(e =>
        {
            e.ToTable("message_reports", "chat");
            e.Property(x => x.Note).HasMaxLength(MessageReportRules.MaxNote);
            e.Property(x => x.ReviewNote).HasMaxLength(MessageReportRules.MaxNote);
            e.HasIndex(x => new { x.TenantId, x.ReporterId, x.MessageId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.ReporterId, x.CallId }).IsUnique().HasFilter("deleted_at IS NULL AND call_id IS NOT NULL");
            e.HasIndex(x => new { x.TenantId, x.Status, x.CreatedAt }).HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Reaction>(e =>
        {
            e.ToTable("reactions", "chat");
            e.Property(x => x.Emoji).HasMaxLength(64);
            e.HasIndex(x => new { x.TenantId, x.MessageId, x.UserId, x.Emoji }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.ConversationId, x.MessageId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Policy>(e =>
        {
            e.ToTable("policies", "admin");
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(30);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Settings).HasColumnType("jsonb");
            e.HasIndex(x => new { x.TenantId, x.Type, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
            // At most one default per policy type and tenant.
            e.HasIndex(x => new { x.TenantId, x.Type }).IsUnique().HasFilter("is_default AND deleted_at IS NULL")
                .HasDatabaseName("ix_policies_tenant_id_type_default");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<PolicyAssignment>(e =>
        {
            e.ToTable("policy_assignments", "admin");
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(30);
            e.HasIndex(x => new { x.TenantId, x.UserId, x.Type }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => x.PolicyId);
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<PolicyGroupAssignment>(e =>
        {
            e.ToTable("policy_group_assignments", "admin");
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(30);
            e.HasIndex(x => new { x.TenantId, x.GroupId, x.Type }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.Type, x.Rank });
            e.HasIndex(x => x.PolicyId);
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<Bot>(e =>
        {
            e.ToTable("bots", "admin");
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.BlueIdClientId).HasMaxLength(100);
            e.Property(x => x.Endpoint).HasMaxLength(2048);
            e.Property(x => x.SealedKey).HasMaxLength(1000);
            e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.BlueIdClientId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<BotInstallation>(e =>
        {
            e.ToTable("bot_installations", "chat");
            e.HasIndex(x => new { x.TenantId, x.BotId, x.TeamId }).IsUnique().HasFilter("deleted_at IS NULL AND team_id IS NOT NULL");
            e.HasIndex(x => new { x.TenantId, x.BotId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL AND user_id IS NOT NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<BotActivity>(e =>
        {
            e.ToTable("bot_activities", "chat");
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.Property(x => x.Error).HasMaxLength(500);
            e.HasIndex(x => x.CreatedAt).HasFilter("done = false");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChangeSubscription>(e =>
        {
            e.ToTable("change_subscriptions", "chat");
            e.Property(x => x.ClientId).HasMaxLength(200);
            e.Property(x => x.Resource).HasMaxLength(30000);
            e.Property(x => x.ChangeTypes).HasMaxLength(40);
            e.Property(x => x.NotificationUrl).HasMaxLength(2048);
            e.Property(x => x.ClientState).HasMaxLength(128);
            e.Property(x => x.LifecycleNotificationUrl).HasMaxLength(2048);
            e.Property(x => x.Search).HasMaxLength(100);
            e.Property(x => x.EncryptionCertificate).HasMaxLength(8192);
            e.Property(x => x.EncryptionCertificateId).HasMaxLength(128);
            e.HasIndex(x => new { x.TenantId, x.ConversationId });
            e.HasIndex(x => new { x.TenantId, x.ChannelId });
            e.HasIndex(x => new { x.TenantId, x.UserId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<ChangeNotification>(e =>
        {
            e.ToTable("change_notifications", "chat");
            e.Property(x => x.ChangeType).HasMaxLength(20);
            e.Property(x => x.LifecycleEvent).HasMaxLength(40);
            e.Property(x => x.Resource).HasMaxLength(400);
            e.Property(x => x.Error).HasMaxLength(500);
            e.Property(x => x.EventData).HasMaxLength(4000);
            e.HasIndex(x => x.DueAt).HasFilter("done = false");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<FederationOutboxItem>(e =>
        {
            e.ToTable("federation_outbox", "chat");
            e.Property(x => x.ActorSubject).HasMaxLength(200);
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Payload).HasColumnType("jsonb");
            e.Property(x => x.Error).HasMaxLength(500);
            e.HasIndex(x => x.DueAt).HasFilter("done = false");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<TenantApp>(e =>
        {
            e.ToTable("apps", "admin");
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.BlueIdClientId).HasMaxLength(100);
            e.Property(x => x.ContentUrl).HasMaxLength(2048);
            e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<AppSubmission>(e =>
        {
            e.ToTable("app_submissions", "admin");
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.BlueIdClientId).HasMaxLength(100);
            e.Property(x => x.ContentUrl).HasMaxLength(2048);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Reason).HasMaxLength(500);
            e.HasIndex(x => new { x.TenantId, x.Status });
            e.HasIndex(x => new { x.TenantId, x.SubmittedBy });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<DirectoryGroup>(e =>
        {
            e.ToTable("directory_groups", "org");
            e.Property(x => x.BlueIdGroupId).HasMaxLength(64);
            e.Property(x => x.DisplayName).HasMaxLength(256);
            e.Property(x => x.Mail).HasMaxLength(320);
            e.Property(x => x.Type).HasMaxLength(32);
            e.Property(x => x.Visibility).HasMaxLength(20);
            e.Property(x => x.OwnerIds).HasDefaultValueSql("'{}'");
            e.Property(x => x.GuestAccess).HasDefaultValue(true);
            e.HasIndex(x => new { x.TenantId, x.BlueIdGroupId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<DirectoryGroupMember>(e =>
        {
            e.ToTable("directory_group_members", "org");
            e.HasIndex(x => new { x.TenantId, x.GroupId, x.UserId }).IsUnique().HasFilter("deleted_at IS NULL");
            e.HasIndex(x => new { x.TenantId, x.UserId });
            e.HasQueryFilter(x => x.TenantId == CurrentTenantId && x.DeletedAt == null);
        });

        b.Entity<AuditLog>(e =>
        {
            e.ToTable("audit_logs", "audit");
            e.Property(x => x.Id).UseIdentityAlwaysColumn();
            e.Property(x => x.Action).HasMaxLength(100);
            e.Property(x => x.Actor).HasMaxLength(320);
            e.Property(x => x.Ip).HasMaxLength(64);
            e.Property(x => x.UserAgent).HasMaxLength(512);
            e.Property(x => x.Entity).HasMaxLength(100);
            e.Property(x => x.EntityId).HasMaxLength(100);
            e.Property(x => x.OldValue).HasColumnType("jsonb");
            e.Property(x => x.NewValue).HasColumnType("jsonb");
            e.Property(x => x.Result).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.TenantId, x.OccurredAt });
        });

        foreach (var type in b.Model.GetEntityTypes().Where(t => typeof(Entity).IsAssignableFrom(t.ClrType)))
        {
            b.Entity(type.ClrType).Property(nameof(Entity.Id)).ValueGeneratedNever();
            b.Entity(type.ClrType).HasIndex(nameof(Entity.TenantId));
        }
    }
}

/// <summary>
/// Fills created/updated columns and the tenant of new rows from the unit of work; refuses writes to another tenant's
/// rows and hard deletes of business rows (soft delete only, spec §5).
/// </summary>
public sealed class AuditColumnsInterceptor(ITenantContext tenant, TimeProvider clock) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Apply(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Apply(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void Apply(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        if (!BlueChat.Infrastructure.Chat.MessageWriteScope.Active && context.ChangeTracker.Entries<ChatMessage>()
                .Any(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Chat messages are written only through IMessageStore.");
        }

        var now = clock.GetUtcNow();
        foreach (var entry in context.ChangeTracker.Entries<Entity>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    if (entry.Entity.TenantId == Guid.Empty)
                    {
                        entry.Entity.TenantId = entry.Entity is Tenant t ? t.Id
                            : tenant.TenantId ?? throw new InvalidOperationException("No tenant in this unit of work.");
                    }

                    EnsureTenant(entry.Entity);
                    entry.Entity.CreatedAt = now;
                    entry.Entity.CreatedBy = tenant.UserId;
                    entry.Entity.UpdatedAt = now;
                    entry.Entity.UpdatedBy = tenant.UserId;
                    break;
                case EntityState.Modified:
                    EnsureTenant(entry.Entity);
                    entry.Entity.UpdatedAt = now;
                    entry.Entity.UpdatedBy = tenant.UserId;
                    break;
                case EntityState.Deleted:
                    throw new InvalidOperationException(
                        $"Hard delete of {entry.Entity.GetType().Name} is not allowed; set DeletedAt (soft delete).");
            }
        }
    }

    private void EnsureTenant(Entity e)
    {
        if (tenant.TenantId is { } current && e.TenantId != current && e is not Tenant)
        {
            throw new InvalidOperationException("Cross-tenant write refused.");
        }
    }
}
