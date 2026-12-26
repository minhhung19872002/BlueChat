using System.Text.Json;
using BlueChat.Infrastructure.Common;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.Infrastructure.Chat;

/// <summary>The sole write path for chat.messages: it allocates a server sequence for new messages and a change number
/// for every create, edit, delete, restore and reaction, makes client retries idempotent, commits first, then notifies
/// open sessions. Clients recover from any missed realtime event through the sequence and change APIs.</summary>
public interface IMessageStore
{
    Task<StoredMessage> StoreAsync(StoreMessageRequest request, CancellationToken ct = default);

    /// <summary>Writes a system message and, in the same transaction, the state change it reports. <paramref name="apply"/>
    /// receives the allocated sequence and changes tracked entities of the shared unit of work; it must not save.</summary>
    Task<StoredMessage> StoreSystemAsync(Guid conversationId, SystemEvent systemEvent, Func<long, Task> apply,
        CancellationToken ct = default);

    /// <summary>Replaces the body of the caller's own text message and keeps the previous body as a version; a given
    /// <paramref name="importance"/> (normal or important) replaces the delivery option too.</summary>
    Task<StoredMessage> EditAsync(Guid conversationId, Guid messageId, string bodyText, MessageImportance? importance = null,
        string? bodyHtml = null, MentionScope? scope = null, string? dlpOverrideReason = null, CancellationToken ct = default);

    /// <summary>Deletes (<paramref name="deleted"/> true) or restores the caller's own text message.</summary>
    /// <param name="byTeamOwner">A team owner deleting someone else's channel message (T-630); the caller checked the right.</param>
    Task<StoredMessage> SetDeletedAsync(Guid conversationId, Guid messageId, bool deleted, bool byTeamOwner = false, CancellationToken ct = default);

    /// <summary>Adds or removes one emoji reaction of the caller; repeating either is a no-op.</summary>
    Task<StoredMessage> SetReactionAsync(Guid conversationId, Guid messageId, string emoji, bool present, CancellationToken ct = default);

    /// <summary>
    /// Retention (T-250, docs/00 D57): removes these messages of the current organisation for good — body, card, mentions,
    /// forwarded copies and every earlier version — keeping the rows (sequences stay whole) marked purged and deleted.
    /// </summary>
    Task PurgeAsync(Guid tenantId, IReadOnlyList<Guid> messageIds, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>
    /// Something these messages show changed outside them (a file renamed or deleted, T-122): each takes a new change number,
    /// so the change feed hands it out again, and readers are told ("chat.message.updated"). Neither edited nor reordered.
    /// </summary>
    Task RefreshAsync(IReadOnlyCollection<Guid> messageIds, CancellationToken ct = default);
}

/// <summary>
/// Hidden attendee names in a meeting chat (T-508): for someone in <c>conversationId</c>, the id each reader sees for them — a stand-in
/// for readers they are hidden from, otherwise their own. Null when nobody's name is hidden there.
/// </summary>
public interface ISenderMask
{
    Task<Func<Guid, Guid>?> ForAsync(Guid conversationId, Guid userId, CancellationToken ct);
}

/// <summary>Told after a message is created, updated (edit, reaction, restore) or deleted and readers were notified (D90).</summary>
public interface IMessageChangeListener
{
    Task ChangedAsync(StoredMessage message, string changeType, CancellationToken ct);
}

/// <summary>Payload of a system message. <c>Type</c> is one of <see cref="SystemEventTypes"/>. <c>ActorName</c>: an actor the readers
/// may not know, such as an admin outside the team (T-919).</summary>
public sealed record SystemEvent(string Type, Guid ActorId, IReadOnlyList<Guid> UserIds, string? Title = null, string? ActorName = null);

public static class SystemEventTypes
{
    public const string MembersAdded = "members.added";
    public const string MemberRemoved = "member.removed";
    public const string MemberLeft = "member.left";
    public const string Renamed = "conversation.renamed";
    public const string ImageChanged = "conversation.imageChanged";
    /// <summary>An org-wide team's sync added (or removed) these people (T-053).</summary>
    public const string MembersAutoAdded = "members.autoAdded";
    public const string MembersAutoRemoved = "members.autoRemoved";
    /// <summary>Someone joined a group chat through its join link (T-642).</summary>
    public const string MemberJoinedByLink = "member.joinedByLink";
    /// <summary>An admin changed a team's settings (T-919); the title lists them as <c>membersCanMentionTeam=on,…</c>.</summary>
    public const string TeamSettingsChanged = "team.settingsChanged";
}

public static class MessageLimits
{
    /// <summary>Microsoft: "add up to 20 reactions per message"
    /// (support.microsoft.com/en-us/office/like-or-react-to-messages-834681bf-ad45-4c12-a384-82db7208d5c8, read 2026-11-29),
    /// counted per person.</summary>
    public const int MaxReactionsPerPersonAndMessage = 20;

    /// <summary>Microsoft: "You can forward up to five messages at a time"
    /// (support.microsoft.com/en-us/teams/chat/forward-messages-in-microsoft-teams, read 2026-11-29).</summary>
    public const int MaxForwardedMessages = 5;

    /// <summary>Files per message (docs/doi-chieu-teams.md, Z6).</summary>
    public const int MaxAttachments = 10;

    /// <summary>Characters of the replied-to message shown in a quote.</summary>
    public const int QuotePreviewLength = 200;

    /// <summary>Urgent messages remind "every 2 minutes for 20 minutes" until read (Microsoft Learn, read 2026-11-29).</summary>
    public static readonly TimeSpan UrgentReminderInterval = TimeSpan.FromMinutes(2);

    public const int UrgentReminderCount = 10;
}

/// <summary>A new message. <c>ReplyToMessageId</c> quotes a message of the same conversation; <c>Forward</c> copies up
/// to five messages the sender can read, kept in their original order, below the body (which may then be empty).</summary>
public sealed record StoreMessageRequest(
    Guid ConversationId,
    Guid ClientMessageId,
    string BodyText,
    MessageImportance Importance,
    Guid? ReplyToMessageId = null,
    IReadOnlyList<ForwardSource>? Forward = null,
    string? BodyHtml = null,
    IReadOnlyList<Guid>? AttachmentIds = null,
    MentionScope? Scope = null,
    PollDraft? Poll = null,
    string? Card = null,
    string? Via = null,
    string? DlpOverrideReason = null,
    bool ByApp = false);

public sealed record ForwardSource(Guid ConversationId, Guid MessageId);

/// <summary>A forwarded copy: who wrote it and when, with the body as it was when forwarded. The writer's name is kept too:
/// people of the chat it goes to need not know the writer (BUG-102); copies made before it carry none. An app's own message keeps the
/// app's name, not that of the person who added it (<c>ByApp</c>). A channel post keeps its <c>Subject</c> (T-980), but never the team's
/// or the channel's name: people the copy goes to may not know that the channel exists. Attached files do not go with a copy.</summary>
public sealed record ForwardedMessage(Guid ConversationId, Guid MessageId, Guid SenderId, DateTimeOffset SentAt, string BodyHtml,
    string BodyText, string? SenderName = null, string? Subject = null, bool ByApp = false);

/// <summary>A file sent with a message; the bytes are fetched from <c>/api/v1/files/{FileId}/content</c>.</summary>
public sealed record AttachmentView(Guid FileId, string Name, long Size, string ContentType, bool Inline, string? AltText = null);

/// <summary>The message a reply answers, as it is now: edits show, a deleted original shows as deleted.</summary>
public sealed record QuotedMessage(Guid Id, long Sequence, Guid SenderId, string Preview, bool IsDeleted);

public sealed record ReactionSummary(string Emoji, IReadOnlyList<Guid> UserIds);

/// <summary>A message as members see it. A deleted message keeps its place with an empty body and no reactions.</summary>
public sealed record StoredMessage(
    Guid Id,
    Guid ConversationId,
    long Sequence,
    long ChangeSequence,
    Guid SenderId,
    Guid ClientMessageId,
    MessageKind Kind,
    string BodyHtml,
    string BodyText,
    MessageImportance Importance,
    SystemEvent? Event,
    IReadOnlyList<ReactionSummary> Reactions,
    DateTimeOffset SentAt,
    DateTimeOffset? EditedAt,
    bool IsDeleted,
    QuotedMessage? ReplyTo = null,
    IReadOnlyList<ForwardedMessage>? Forwarded = null,
    IReadOnlyList<MessageMention>? Mentions = null,
    IReadOnlyList<AttachmentView>? Attachments = null,
    PollView? Poll = null,
    JsonElement? Card = null,
    string? Via = null,
    bool Purged = false,
    bool ByApp = false);

/// <summary>A poll as it is sent (T-041); the application layer has checked it.</summary>
public sealed record PollDraft(string Question, IReadOnlyList<string> Options, bool MultipleSelections, bool RecordNames, bool ShareResults,
    DateTimeOffset? ClosesAt = null);

public sealed record PollOption(int Id, string Text);

/// <summary>A poll as readers see it on its message; results come from the poll's own endpoint.</summary>
public sealed record PollView(Guid Id, string Question, IReadOnlyList<PollOption> Options, bool MultipleSelections, bool RecordNames, bool ShareResults,
    bool Closed, Guid CreatedBy, DateTimeOffset? ClosesAt = null);

public sealed class MessageStore(
    BlueChatDbContext db,
    ICurrentUser currentUser,
    IUserEventPublisher events,
    IPolicyResolver policies,
    TimeProvider clock,
    Activity.ActivityFeed activity,
    Push.PushOutbox push,
    Compliance.InformationBarriers barriers,
    Compliance.DataLossPrevention dlp,
    Audit.AuditWriter audit,
    IServiceScopeFactory scopes,
    Storage.IObjectStore objects,
    Configuration.BcSettings settings,
    IEnumerable<IMessageChangeListener> listeners,
    IEnumerable<ISenderMask> senderMasks) : IMessageStore
{
    /// <summary>How much of an attached text file DLP reads (T-254); the rest of a larger file is not scanned.</summary>
    public const int DlpFileScanBytes = 1024 * 1024;

    /// <summary>The largest Word, Excel or PowerPoint file DLP opens (T-254); a larger one is not scanned.</summary>
    public const long DlpOfficeFileBytes = 25L * 1024 * 1024;

    /// <summary>
    /// The text of attached files DLP can read (T-254): Microsoft's DLP for Teams covers files shared in chats and channels
    /// (learn.microsoft.com/purview/dlp-microsoft-teams). BlueChat reads plain-text files (text/*, JSON, XML, CSV, by type or
    /// name), up to <see cref="DlpFileScanBytes"/> each, and the text of Word, Excel and PowerPoint files (Office Open XML, up to
    /// <see cref="DlpOfficeFileBytes"/>; <see cref="Compliance.OfficeText"/>); other formats (old binary Office, PDF, images) are not opened.
    /// </summary>
    private async Task<IEnumerable<string>> AttachedTextAsync(IReadOnlyList<Guid> fileIds, CancellationToken ct)
    {
        if (fileIds.Count == 0 || !await db.DlpPolicies.AnyAsync(p => p.Enabled, ct))
        {
            return [];
        }

        var files = await db.Files.AsNoTracking().Where(f => fileIds.Contains(f.Id)).Select(f => new { f.ObjectKey, f.ContentType, f.Name, f.Size }).ToListAsync(ct);
        var texts = new List<string>();
        foreach (var file in files.Where(f => !IsPlainText(f.ContentType, f.Name) && Compliance.OfficeText.IsOffice(f.Name, f.ContentType) && f.Size <= DlpOfficeFileBytes))
        {
            await using var stored = await objects.GetAsync(settings.FilesBucket, file.ObjectKey, ct);
            if (stored is null)
            {
                continue;
            }

            // A ZIP is read from its end: the file is held in memory (at most DlpOfficeFileBytes).
            using var copy = new MemoryStream();
            await stored.Content.CopyToAsync(copy, ct);
            copy.Position = 0;
            texts.Add(file.Name + '\n' + (Compliance.OfficeText.Extract(copy, DlpFileScanBytes) ?? ""));
        }

        foreach (var file in files.Where(f => IsPlainText(f.ContentType, f.Name)))
        {
            await using var part = await objects.GetRangeAsync(settings.FilesBucket, file.ObjectKey, 0, DlpFileScanBytes - 1, ct);
            if (part is null)
            {
                continue;
            }

            using var reader = new StreamReader(part.Content, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            texts.Add(file.Name + '\n' + await reader.ReadToEndAsync(ct));
        }

        return texts;
    }

    private static bool IsPlainText(string contentType, string name)
    {
        var type = contentType.Split(';')[0].Trim().ToLowerInvariant();
        var extension = Path.GetExtension(name).ToLowerInvariant();
        return type.StartsWith("text/", StringComparison.Ordinal) || type is "application/json" or "application/xml" or "application/csv"
            || extension is ".txt" or ".csv" or ".tsv" or ".md" or ".json" or ".xml" or ".log";
    }

    /// <summary>
    /// Compliance before anything is posted (docs/00 D59): a chat between people an information barrier separates is read-only;
    /// text with data a DLP policy covers is refused with the policies it breaks.
    /// </summary>
    private async Task RequireCompliantAsync(Guid conversationId, string text, CancellationToken ct, string? overrideReason = null)
    {
        // A conversation the caller cannot see is refused by the access checks that follow, as before (no 500 here).
        if (await db.Conversations.AsNoTracking().Where(c => c.Id == conversationId).Select(c => (ConversationType?)c.Type).FirstOrDefaultAsync(ct)
            is not { } type)
        {
            return;
        }

        if (type != ConversationType.ChannelThread)
        {
            var members = await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == conversationId && m.LeftAt == null)
                .Select(m => m.UserId).ToListAsync(ct);
            if (await barriers.AnyBlockedAsync(members, ct))
            {
                throw AppException.Forbidden("barrier_blocked");
            }
        }

        var broken = await dlp.BrokenAsync(text, type == ConversationType.ChannelThread ? RetentionLocations.ChannelMessages : RetentionLocations.Chats, ct);
        if (broken.Count == 0)
        {
            return;
        }

        // Every policy broken lets people override with a reason (T-254): ask for one, or send and keep a record of it.
        if (!broken.All(p => p.AllowOverride))
        {
            // A match for the compliance officers (T-254), as Purview lists DLP matches: who, where, which policies — never the
            // text itself. Written on its own connection, since the refusal rolls back whatever this request had begun.
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<Audit.AuditWriter>()
                .WriteAsync(new Audit.AuditEntry("dlp.blocked", AuditResult.Denied, currentUser.TenantId, currentUser.UserId,
                    Entity: "conversation", EntityId: conversationId.ToString(),
                    NewValueJson: JsonSerializer.Serialize(new { policies = broken.Select(p => new { p.Id, p.Name }) })), CancellationToken.None);
            throw new AppException(422, "dlp_blocked");
        }

        var reason = overrideReason?.Trim();
        if (reason is not { Length: > 0 and <= 500 })
        {
            throw new AppException(422, "dlp_override_needed");
        }

        await audit.WriteAsync(new Audit.AuditEntry("dlp.override", AuditResult.Success, currentUser.TenantId, currentUser.UserId,
            Entity: "conversation", EntityId: conversationId.ToString(),
            NewValueJson: JsonSerializer.Serialize(new { policies = broken.Select(p => new { p.Id, p.Name }), reason })), ct);
    }

    public async Task PurgeAsync(Guid tenantId, IReadOnlyList<Guid> messageIds, DateTimeOffset now, CancellationToken ct = default)
    {
        var ids = messageIds.ToList();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.MessageVersions.IgnoreQueryFilters().Where(v => ids.Contains(v.MessageId)).ExecuteDeleteAsync(ct);
        // Deleted messages too: the tenant is checked here since the filter that would check it is bypassed.
        await db.Messages.IgnoreQueryFilters().Where(m => m.TenantId == tenantId && ids.Contains(m.Id)).ExecuteUpdateAsync(s => s
            .SetProperty(m => m.BodyHtml, "").SetProperty(m => m.BodyText, "").SetProperty(m => m.Card, (string?)null)
            .SetProperty(m => m.Mentions, (string?)null).SetProperty(m => m.ForwardedFrom, (string?)null)
            .SetProperty(m => m.PurgedAt, now).SetProperty(m => m.DeletedAt, m => m.DeletedAt ?? now), ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<StoredMessage> StoreAsync(StoreMessageRequest request, CancellationToken ct = default)
    {
        var member = await RequireActiveMemberAsync(request.ConversationId, ct);

        var replay = await FindReplayAsync(request.ClientMessageId, ct);
        if (replay is not null)
        {
            return EnsureSameConversation(replay, request.ConversationId);
        }

        await Meetings.MeetingChatGate.RequireOpenAsync(db, request.ConversationId, ct, policies, currentUser.UserId);
        // "Set this to FALSE to prohibit all chat" (T-634): private, group and meeting chats, not channels nor one's own notes; an app's
        // answer written under the person who added it is the app's, not their chatting.
        if (!request.ByApp && !(await policies.MessagingAsync(currentUser.UserId, ct)).AllowUserChat
            && await db.Conversations.AnyAsync(c => c.Id == request.ConversationId
                && (c.Type == ConversationType.OneOnOne || c.Type == ConversationType.Group || c.Type == ConversationType.Meeting), ct))
        {
            throw AppException.Forbidden("chat_disabled");
        }

        if (member.Role == ConversationMemberRole.Audience)
        {
            throw AppException.Forbidden("audience_chat_disabled"); // a town hall's or webinar's audience (BUG-079)
        }

        // Guest access "Chat" off (docs/00 D64): a guest still posts in their teams' channels, not in chats.
        if (await policies.GuestAsync(currentUser.UserId, ct) is { AllowChat: false }
            && await db.Conversations.AnyAsync(c => c.Id == request.ConversationId && c.Type != ConversationType.ChannelThread, ct))
        {
            throw AppException.Forbidden("guest_chat_disabled");
        }

        if (request.ReplyToMessageId is { } replyTo && !await db.Messages.AnyAsync(message => message.Id == replyTo
                && message.ConversationId == request.ConversationId && message.Sequence >= member.HistoryFromSequence
                && message.Kind == MessageKind.Text && message.DeletedAt == null, ct))
        {
            throw AppException.BadRequest("reply_target_invalid");
        }

        var forwarded = request.Forward is { Count: > 0 } sources ? await ForwardSnapshotAsync(sources, ct) : null;
        var body = await BodyAsync(request.ConversationId, request.BodyText, request.BodyHtml, request.Scope, ct);
        var attachments = await AttachableAsync(request.ConversationId, request.AttachmentIds ?? [], ct);
        if (body.Text.Length == 0 && forwarded is null && attachments.Count == 0)
        {
            throw AppException.BadRequest("message_invalid");
        }
        if (request.Importance == MessageImportance.Urgent && !(await policies.MessagingAsync(currentUser.UserId, ct)).AllowUrgentMessages)
        {
            throw AppException.Forbidden("policy_denied");
        }

        // Everything the message carries is checked, not only its text (BUG-086): forwarded copies, a poll's answers, a card.
        var checkedText = string.Join('\n', new[] { body.Text }
            .Concat(forwarded?.Select(f => f.Subject is null ? f.BodyText : f.Subject + '\n' + f.BodyText) ?? [])
            .Concat(request.Poll is { } drafted ? drafted.Options.Prepend(drafted.Question) : [])
            .Append(request.Card ?? "")
            .Concat(await AttachedTextAsync(attachments, ct))
            .Where(part => part.Length > 0));
        await RequireCompliantAsync(request.ConversationId, checkedText, ct, request.DlpOverrideReason);

        var sentAt = clock.GetUtcNow();
        ChatMessage message;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            try
            {
                var (sequence, change) = await AllocateSequenceAsync(request.ConversationId, sentAt, ct);
                message = new ChatMessage
                {
                    ConversationId = request.ConversationId,
                    Sequence = sequence,
                    ChangeSequence = change,
                    SenderId = currentUser.UserId,
                    ClientMessageId = request.ClientMessageId,
                    BodyText = body.Text,
                    BodyHtml = body.Html,
                    Mentions = MessageViews.WriteMentions(body.Mentions),
                    Importance = request.Importance,
                    ReplyToMessageId = request.ReplyToMessageId,
                    ForwardedFrom = forwarded is null ? null : JsonSerializer.Serialize(forwarded, MessageViews.EventJson),
                    Card = request.Card,
                    Via = request.Via,
                    ByApp = request.ByApp && request.Via is not null,
                };
                db.Messages.Add(message);
                await LockAttachableAsync(request.ConversationId, attachments, ct);
                for (var index = 0; index < attachments.Count; index++)
                {
                    db.Attachments.Add(new MessageAttachment
                    {
                        MessageId = message.Id, FileId = attachments[index], ConversationId = request.ConversationId, SortOrder = index,
                    });
                }

                if (request.Importance == MessageImportance.Urgent)
                {
                    await ScheduleUrgentRemindersAsync(message, sentAt, ct);
                }

                if (request.Poll is { } poll)
                {
                    // The poll commits with its message: there is never one without the other.
                    db.Polls.Add(new Poll
                    {
                        MessageId = message.Id, ConversationId = message.ConversationId, Question = poll.Question,
                        Options = JsonSerializer.Serialize(poll.Options.Select((text, index) => new PollOption(index + 1, text)), MessageViews.EventJson),
                        MultipleSelections = poll.MultipleSelections, RecordNames = poll.RecordNames, ShareResults = poll.ShareResults,
                        ClosesAt = poll.ClosesAt,
                    });
                }

                await activity.MentionsAsync(message, body.Mentions, null, ct);
                await activity.ReplyAsync(message, ct);
                await activity.NewPostAsync(message, ct);
                await QueuePushesAsync(message, sentAt, ct);

                await SaveMessagesAsync(ct);
                // A hidden chat comes back for everyone "until someone posts a new message to it" (Microsoft support,
                // hide-unhide-mute-add-a-chat-to-favorites-or-mark-a-chat-as-unread-in-microsoft-teams, read 2026-11-29).
                // A meeting chat its sender had muted by their answer is theirs again; one hidden by declining comes back only for its sender
                // and for whoever is @mentioned directly (T-550).
                var direct = (body.Mentions ?? []).Where(m => m.Kind == MessageMention.User && m.UserId is not null).Select(m => m.UserId!.Value).ToList();
                await BlueChat.Infrastructure.Meetings.MeetingChatNotifications.ClearAsync(db, request.ConversationId, [currentUser.UserId, .. direct], sentAt, ct);
                await db.ConversationMembers.Where(member => member.ConversationId == request.ConversationId && member.Hidden
                        && member.RsvpMuted != BlueChat.Infrastructure.Meetings.MeetingChatNotifications.Hidden)
                    .ExecuteUpdateAsync(update => update.SetProperty(member => member.Hidden, false)
                        .SetProperty(member => member.UpdatedAt, sentAt).SetProperty(member => member.UpdatedBy, currentUser.UserId), ct);
                await transaction.CommitAsync(ct);
            }
            catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
            {
                await transaction.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                activity.Discard();
                replay = await FindReplayAsync(request.ClientMessageId, ct);
                if (replay is not null)
                {
                    return EnsureSameConversation(replay, request.ConversationId);
                }

                // Sequences are allocated under the conversation lock, so the only other unique rule here is "a file goes
                // out with one message": another message took the file first.
                throw AppException.Conflict("attachments_invalid");
            }
        }

        // A message just written has no reactions yet; its files and poll are there only if this request brought them (D68).
        var stored = (await MessageViews.LoadAsync(db, [message], ct, Own(member),
            new MessageViews.Fresh(attachments.Count > 0, request.Poll is not null)))[0];
        await PublishAsync(stored, "chat.message.created", ct);
        await activity.PublishAsync(ct);
        return stored;
    }

    /// <summary>The only saves allowed to add or change chat messages (see <see cref="MessageWriteScope"/>).</summary>
    public async Task RefreshAsync(IReadOnlyCollection<Guid> messageIds, CancellationToken ct = default)
    {
        var messages = await db.Messages.Where(message => messageIds.Contains(message.Id)).ToListAsync(ct);
        foreach (var conversation in messages.GroupBy(message => message.ConversationId))
        {
            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                foreach (var message in conversation)
                {
                    message.ChangeSequence = await AllocateChangeAsync(conversation.Key, ct);
                }

                await SaveMessagesAsync(ct);
                await transaction.CommitAsync(ct);
            }

            foreach (var stored in await MessageViews.LoadAsync(db, conversation.ToList(), ct))
            {
                await PublishAsync(stored, "chat.message.updated", ct);
            }
        }
    }

    private async Task SaveMessagesAsync(CancellationToken ct)
    {
        using (MessageWriteScope.Enter())
        {
            await db.SaveChangesAsync(ct);
        }
    }

    private static Dictionary<Guid, MessageViews.ReadWindow> Own(ConversationMember member) =>
        new() { [member.ConversationId] = MessageViews.ReadWindow.Of(member) };

    /// <summary>Files the sender uploaded into this chat, finished and not sent yet; anything else is refused as a whole.</summary>
    private async Task<IReadOnlyList<Guid>> AttachableAsync(Guid conversationId, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        if (ids.Count > MessageLimits.MaxAttachments || ids.Distinct().Count() != ids.Count)
        {
            throw AppException.BadRequest("attachments_invalid");
        }

        var ready = await db.Files.AsNoTracking().CountAsync(file => ids.Contains(file.Id) && file.ConversationId == conversationId
            && file.UploadedBy == currentUser.UserId && file.Status == FileStatus.Ready && file.VersionOf == null
            && !db.Attachments.Any(attachment => attachment.FileId == file.Id), ct);
        return ready == ids.Count ? ids : throw AppException.BadRequest("attachments_invalid");
    }

    /// <summary>Re-checks the files under row locks inside the send transaction. File cleanup claims rows with SKIP LOCKED,
    /// so it cannot delete a file while it is being attached, and a file cleanup already took is seen as deleted here.</summary>
    private async Task LockAttachableAsync(Guid conversationId, IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return;
        }

        var array = ids.ToArray();
        var locked = await db.Files.FromSql($"""
                SELECT * FROM files.files
                WHERE id = ANY({array}) AND tenant_id = {currentUser.TenantId} AND deleted_at IS NULL
                FOR UPDATE
                """).IgnoreQueryFilters().AsNoTracking().ToListAsync(ct);
        if (locked.Count != ids.Count || locked.Any(file => file.ConversationId != conversationId || file.UploadedBy != currentUser.UserId
                || file.Status != FileStatus.Ready || file.VersionOf != null))
        {
            throw AppException.BadRequest("attachments_invalid");
        }
    }

    /// <summary>Plain text is escaped; HTML goes through <see cref="MessageContent"/>, which keeps mentions of current members
    /// only. Either way the text is at most <see cref="MessageContent.MaxTextLength"/> characters.</summary>
    private async Task<MessageBody> BodyAsync(Guid conversationId, string text, string? html, MentionScope? scope, CancellationToken ct)
    {
        MessageBody body;
        if (html is null)
        {
            body = MessageContent.FromPlainText(text);
        }
        else if (scope is not null)
        {
            body = MessageContent.FromHtml(html, scope.People, scope.Groups);
        }
        else
        {
            // Names too, so every mention shows the person it really notifies.
            var members = await (
                from member in db.ConversationMembers.AsNoTracking()
                join user in db.Users.AsNoTracking() on member.UserId equals user.Id into users
                from user in users.DefaultIfEmpty()
                where member.ConversationId == conversationId && member.LeftAt == null
                select new { member.UserId, Name = user == null ? null : user.DisplayName }).ToListAsync(ct);
            body = MessageContent.FromHtml(html, members.ToDictionary(member => member.UserId, member => (string?)member.Name));
        }

        if (body.Stickers.Count > 0)
        {
            // Stickers need the messaging policy's "Stickers in conversations" and a sticker still in the library (docs/00 D82).
            var stickers = body.Stickers;
            if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowStickers
                || await db.Stickers.CountAsync(sticker => stickers.Contains(sticker.Id), ct) != stickers.Count)
            {
                throw AppException.BadRequest("sticker_invalid");
            }
        }

        return body.Text.Length > MessageContent.MaxTextLength ? throw AppException.BadRequest("message_invalid") : body;
    }

    /// <summary>A chat message is pushed to the chat's other members who have not muted it and are not told already
    /// through their activity feed (a mention). Channel posts notify through the feed only.</summary>
    private async Task QueuePushesAsync(ChatMessage message, DateTimeOffset now, CancellationToken ct)
    {
        if (await db.Conversations.AnyAsync(conversation => conversation.Id == message.ConversationId && conversation.Type == ConversationType.ChannelThread, ct))
        {
            return;
        }

        var reached = activity.Reached(message.Id);
        var recipients = await db.ConversationMembers.AsNoTracking().Where(member => member.ConversationId == message.ConversationId
                && member.LeftAt == null && member.UserId != currentUser.UserId && (member.MutedUntil == null || member.MutedUntil <= now)
                // "You'll no longer receive their messages" (T-743): no notice for someone who blocked the sender.
                && member.ExternalState != ExternalChatState.Blocked)
            .Select(member => member.UserId).ToListAsync(ct);
        // A hidden attendee is pushed to other attendees as their stand-in, which names nobody (T-508).
        var seenAs = await SeenAsAsync(message.ConversationId, message.SenderId, ct);
        foreach (var recipient in recipients.Where(user => !reached.Contains(user)))
        {
            push.Enqueue(currentUser.TenantId, recipient, PushKind.Message, seenAs?.Invoke(recipient) ?? currentUser.UserId, null, message.Id);
        }
    }

    /// <summary>One reminder schedule per other active member; the message event itself is the first notification.</summary>
    private async Task ScheduleUrgentRemindersAsync(ChatMessage message, DateTimeOffset sentAt, CancellationToken ct)
    {
        var recipients = await db.ConversationMembers.AsNoTracking().Where(member => member.ConversationId == message.ConversationId
                && member.LeftAt == null && member.UserId != currentUser.UserId && member.ExternalState != ExternalChatState.Blocked)
            .Select(member => member.UserId).ToListAsync(ct);
        foreach (var recipient in recipients)
        {
            db.UrgentNotifications.Add(new UrgentNotification
            {
                MessageId = message.Id,
                ConversationId = message.ConversationId,
                Sequence = message.Sequence,
                RecipientId = recipient,
                NextAt = sentAt + MessageLimits.UrgentReminderInterval,
                Remaining = MessageLimits.UrgentReminderCount,
            });
        }
    }

    /// <summary>Copies the forwarded messages in their original order. Each must be a text message, not deleted, in a
    /// conversation where the sender may read it; anything else is refused without saying which, so forwarding cannot
    /// probe other conversations. A channel's posts and replies (T-980) are read by whoever reads the channel now: a member row in a
    /// post says nothing about that, since it comes and goes with writing there and stays behind when the person leaves (BUG-279).</summary>
    private async Task<IReadOnlyList<ForwardedMessage>> ForwardSnapshotAsync(IReadOnlyList<ForwardSource> sources, CancellationToken ct)
    {
        var conversationIds = sources.Select(source => source.ConversationId).Distinct().ToArray();
        var messageIds = sources.Select(source => source.MessageId).Distinct().ToArray();
        var windows = await db.ConversationMembers.AsNoTracking().Where(member => conversationIds.Contains(member.ConversationId)
                && member.UserId == currentUser.UserId
                && db.Conversations.Any(c => c.Id == member.ConversationId && c.Type != ConversationType.ChannelThread))
            .ToDictionaryAsync(member => member.ConversationId, ct);
        var channels = ChannelReaders.Readable(db, currentUser.UserId);
        var posts = await db.Conversations.AsNoTracking().Where(c => conversationIds.Contains(c.Id) && c.Type == ConversationType.ChannelThread
                && channels.Any(channel => channel.Id == c.ChannelId && channel.TeamId == c.TeamId))
            .Select(c => new { c.Id, c.TeamId, c.Title }).ToDictionaryAsync(c => c.Id, ct);
        var rows = await db.Messages.AsNoTracking().Where(message => messageIds.Contains(message.Id)
                && conversationIds.Contains(message.ConversationId) && message.Kind == MessageKind.Text && message.DeletedAt == null)
            .ToListAsync(ct);
        var readable = rows.Where(message => (posts.ContainsKey(message.ConversationId) || (windows.TryGetValue(message.ConversationId, out var window)
                && message.Sequence >= window.HistoryFromSequence && message.Sequence <= (window.HistoryToSequence ?? long.MaxValue)))
                && sources.Contains(new ForwardSource(message.ConversationId, message.Id)))
            .OrderBy(message => message.CreatedAt).ThenBy(message => message.Sequence).ToList();
        if (readable.Count != messageIds.Length || messageIds.Length != sources.Count)
        {
            throw AppException.BadRequest("forward_source_invalid");
        }

        // "If a team has sensitivity labels that block forwarding, you won't see the option to forward messages from channels in that team."
        // (support.microsoft.com/en-us/teams/chat/forward-messages-in-microsoft-teams, read 2026-12-26). A shared channel follows its own team.
        var teamIds = posts.Values.Select(post => post.TeamId).Distinct().ToArray();
        if (teamIds.Length > 0 && await db.Teams.AnyAsync(team => teamIds.Contains(team.Id)
                && db.TeamLabels.Any(label => label.Id == team.LabelId && !label.AllowForwarding), ct))
        {
            throw AppException.Forbidden("team_label_forwarding_off");
        }

        // A meeting whose organiser turned off forwarding (option "allowForwarding", T-148): its chat stays in the meeting.
        var meetingOptions = await db.Meetings.AsNoTracking().Where(meeting => conversationIds.Contains(meeting.ConversationId))
            .Select(meeting => meeting.Options).ToListAsync(ct);
        if (meetingOptions.Any(ForwardingOff))
        {
            throw AppException.Forbidden("meeting_forwarding_off");
        }

        var senderIds = readable.Select(message => message.SenderId).Distinct().ToArray();
        var names = await db.Users.AsNoTracking().Where(user => senderIds.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, user => user.DisplayName, ct);
        return readable.Select(message => new ForwardedMessage(message.ConversationId, message.Id, message.SenderId,
            message.CreatedAt, message.BodyHtml, message.BodyText,
            message.ByApp && message.Via is not null ? message.Via : names.GetValueOrDefault(message.SenderId),
            message.Sequence == 1 && posts.TryGetValue(message.ConversationId, out var post) ? post.Title : null,
            message.ByApp && message.Via is not null)).ToList();
    }

    /// <summary>Reads only the one option the store needs from a meeting's options (camelCase JSON, see MeetingOptionsDto).</summary>
    private static bool ForwardingOff(string options)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(options) ? "{}" : options);
            // "preventCopying" (T-595) turns forwarding off too.
            return document.RootElement.ValueKind == JsonValueKind.Object
                && ((document.RootElement.TryGetProperty("allowForwarding", out var allow) && allow.ValueKind == JsonValueKind.False)
                    || (document.RootElement.TryGetProperty("preventCopying", out var prevent) && prevent.ValueKind == JsonValueKind.True));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public async Task<StoredMessage> StoreSystemAsync(Guid conversationId, SystemEvent systemEvent, Func<long, Task> apply,
        CancellationToken ct = default)
    {
        var sentAt = clock.GetUtcNow();
        ChatMessage message;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var (sequence, change) = await AllocateSequenceAsync(conversationId, sentAt, ct);
            await apply(sequence);
            message = new ChatMessage
            {
                ConversationId = conversationId,
                Sequence = sequence,
                ChangeSequence = change,
                SenderId = currentUser.UserId,
                ClientMessageId = Guid.CreateVersion7(),
                Kind = MessageKind.System,
                BodyText = string.Empty,
                BodyHtml = string.Empty,
                EventData = JsonSerializer.Serialize(systemEvent, MessageViews.EventJson),
            };
            db.Messages.Add(message);
            await SaveMessagesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        var stored = MessageViews.ToStored(message, []);
        await PublishAsync(stored, "chat.message.created", ct);
        return stored;
    }

    public async Task<StoredMessage> EditAsync(Guid conversationId, Guid messageId, string bodyText, MessageImportance? importance = null,
        string? bodyHtml = null, MentionScope? scope = null, string? dlpOverrideReason = null, CancellationToken ct = default)
    {
        var body = await BodyAsync(conversationId, bodyText, bodyHtml, scope, ct);
        if (body.Text.Length == 0)
        {
            throw AppException.BadRequest("message_invalid");
        }

        if (importance == MessageImportance.Urgent)
        {
            // Urgent reminders start when a message is sent; an edit cannot start them later.
            throw AppException.BadRequest("message_invalid");
        }


        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowEditSentMessages)
        {
            throw AppException.Forbidden("policy_denied");
        }

        return await ChangeAsync(conversationId, messageId, async (message, _) =>
        {
            RequireOwnText(message);
            await RequireCompliantAsync(conversationId, body.Text, ct, dlpOverrideReason); // after the access checks
            if (message.DeletedAt is not null)
            {
                throw AppException.Conflict("message_deleted");
            }

            if (message.Card is not null)
            {
                throw AppException.Conflict("card_not_editable"); // its words come from the card an app sent (docs/00 D48)
            }

            var newImportance = importance ?? message.Importance;
            if (message.BodyHtml == body.Html)
            {
                if (newImportance == message.Importance)
                {
                    return false;
                }

                message.Importance = newImportance;
                return true;
            }

            message.Importance = newImportance;
            // Only people the edit newly mentions hear of it.
            await activity.MentionsAsync(message, body.Mentions, MessageViews.ReadMentions(message.Mentions), ct);

            var versions = await db.MessageVersions.CountAsync(version => version.MessageId == message.Id, ct);
            db.MessageVersions.Add(new MessageVersion
            {
                MessageId = message.Id,
                Version = versions + 1,
                BodyHtml = message.BodyHtml,
                BodyText = message.BodyText,
            });
            message.BodyText = body.Text;
            message.BodyHtml = body.Html;
            message.Mentions = MessageViews.WriteMentions(body.Mentions);
            message.EditedAt = clock.GetUtcNow();
            return true;
        }, ct);
    }

    public async Task<StoredMessage> SetDeletedAsync(Guid conversationId, Guid messageId, bool deleted, bool byTeamOwner = false,
        CancellationToken ct = default)
    {
        var messaging = await policies.MessagingAsync(currentUser.UserId, ct);
        var mayDeleteOwn = messaging.AllowDeleteSentMessages;
        // A supervisor deletes any group or meeting chat message (T-674), as a team owner does in channels: deleting only.
        byTeamOwner |= deleted && await SupervisorDeletesAsync(messaging, conversationId, ct);
        if (!mayDeleteOwn && !byTeamOwner && !messaging.UsersCanDeleteBotMessages)
        {
            throw AppException.Forbidden("policy_denied");
        }

        return await ChangeAsync(conversationId, messageId, async (message, _) =>
        {
            // A bot's message (shown as the app's, or sent by the bot's own user), as the messaging policy allows (T-631); deleting only.
            var botMessage = messaging.UsersCanDeleteBotMessages && deleted && message.Kind == MessageKind.Text
                && (message.ByApp || await db.Bots.AnyAsync(b => b.UserId == message.SenderId, ct));
            // A team owner deletes others' messages (T-630) but never brings back what was deleted: it may have been its author.
            if (!botMessage && byTeamOwner && message.SenderId != currentUser.UserId)
            {
                if (message.Kind != MessageKind.Text || !deleted)
                {
                    throw AppException.Forbidden("message_not_own");
                }
            }
            else if (!botMessage)
            {
                RequireOwnText(message);
                if (!mayDeleteOwn)
                {
                    throw AppException.Forbidden("policy_denied");
                }
            }

            if (message.PurgedAt is not null)
            {
                throw AppException.Conflict("message_purged"); // removed for good by retention (docs/00 D57)
            }

            if ((message.DeletedAt is not null) == deleted)
            {
                return false;
            }

            message.DeletedAt = deleted ? clock.GetUtcNow() : null;
            return true;
        }, ct);
    }

    /// <summary>"Users with the 'Full permissions' role can delete any group or meeting chat message within their tenant" (T-674): a member with
    /// that role, whose policy allows it, while the organisation supervises chats.</summary>
    private async Task<bool> SupervisorDeletesAsync(MessagingPolicySettings messaging, Guid conversationId, CancellationToken ct) =>
        messaging.AllowFullChatPermissionUserToDeleteAnyMessage && messaging.ChatPermissionRole == ChatPermissionRole.Full
        && await policies.GuestAsync(currentUser.UserId, ct) is null
        && await db.Conversations.AnyAsync(c => c.Id == conversationId && (c.Type == ConversationType.Group || c.Type == ConversationType.Meeting), ct)
        && await policies.ChatsSupervisedAsync(ct);

    public async Task<StoredMessage> SetReactionAsync(Guid conversationId, Guid messageId, string emoji, bool present,
        CancellationToken ct = default) => await ChangeAsync(conversationId, messageId, async (message, _) =>
    {
        if (message.DeletedAt is not null || message.Kind != MessageKind.Text)
        {
            throw AppException.BadRequest("reaction_not_allowed");
        }

        var mine = await db.Reactions.Where(reaction => reaction.MessageId == message.Id && reaction.UserId == currentUser.UserId)
            .ToListAsync(ct);
        var existing = mine.FirstOrDefault(reaction => reaction.Emoji == emoji);
        if (present)
        {
            if (existing is not null)
            {
                return false;
            }

            if (mine.Count >= MessageLimits.MaxReactionsPerPersonAndMessage)
            {
                throw AppException.BadRequest("reaction_limit");
            }

            db.Reactions.Add(new Reaction { MessageId = message.Id, ConversationId = conversationId, UserId = currentUser.UserId, Emoji = emoji });
            await activity.ReactionAsync(message, emoji, ct);
            return true;
        }

        if (existing is null)
        {
            return false;
        }

        existing.DeletedAt = clock.GetUtcNow();
        return true;
    }, ct);

    /// <summary>Locks the conversation by allocating a change number, then applies <paramref name="change"/> to a message
    /// the caller may see. When it reports a change, the message takes the new number, the change commits and readers are
    /// notified; otherwise the transaction rolls back and the current state is returned.</summary>
    private async Task<StoredMessage> ChangeAsync(Guid conversationId, Guid messageId,
        Func<ChatMessage, long, Task<bool>> change, CancellationToken ct)
    {
        var member = await RequireActiveMemberAsync(conversationId, ct);
        ChatMessage message;
        bool changed;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var changeSequence = await AllocateChangeAsync(conversationId, ct);
            message = await db.Messages.FirstOrDefaultAsync(item => item.Id == messageId && item.ConversationId == conversationId
                    && item.Sequence >= member.HistoryFromSequence, ct)
                ?? throw AppException.NotFound("message_not_found");
            changed = await change(message, changeSequence);
            if (changed)
            {
                message.ChangeSequence = changeSequence;
                message.UpdatedAt = clock.GetUtcNow();
                await SaveMessagesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            else
            {
                await transaction.RollbackAsync(ct);
                activity.Discard();
            }
        }

        var stored = (await MessageViews.LoadAsync(db, [message], ct, Own(member)))[0];
        if (changed)
        {
            await PublishAsync(stored, "chat.message.updated", ct);
            await activity.PublishAsync(ct);
        }

        return stored;
    }

    private void RequireOwnText(ChatMessage message)
    {
        if (message.SenderId != currentUser.UserId || message.Kind != MessageKind.Text)
        {
            throw AppException.Forbidden("message_not_own");
        }
    }

    private async Task<ConversationMember> RequireActiveMemberAsync(Guid conversationId, CancellationToken ct) =>
        await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(member => member.ConversationId == conversationId
            && member.UserId == currentUser.UserId && member.LeftAt == null, ct)
        ?? throw AppException.NotFound("conversation_not_found");

    private async Task<StoredMessage?> FindReplayAsync(Guid clientMessageId, CancellationToken ct)
    {
        var existing = await db.Messages.AsNoTracking().FirstOrDefaultAsync(message =>
            message.SenderId == currentUser.UserId && message.ClientMessageId == clientMessageId, ct);
        if (existing is null)
        {
            return null;
        }

        var member = await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(item => item.ConversationId == existing.ConversationId
            && item.UserId == currentUser.UserId, ct);
        return (await MessageViews.LoadAsync(db, [existing], ct, member is null ? null : Own(member)))[0];
    }

    private static StoredMessage EnsureSameConversation(StoredMessage existing, Guid conversationId)
    {
        if (existing.ConversationId != conversationId)
        {
            throw AppException.Conflict("client_message_reused");
        }

        return existing;
    }

    /// <summary>Allocates the next message sequence and change number; the UPDATE locks the conversation row until commit.</summary>
    private async Task<(long Sequence, long Change)> AllocateSequenceAsync(Guid conversationId, DateTimeOffset sentAt, CancellationToken ct)
    {
        await using var command = await ConversationCommandAsync(conversationId, """
            UPDATE chat.conversations
            SET next_sequence = next_sequence + 1,
                next_change_sequence = next_change_sequence + 1,
                last_message_at = @now,
                updated_at = @now,
                updated_by = @user_id
            WHERE id = @conversation_id
              AND tenant_id = @tenant_id
              AND deleted_at IS NULL
            RETURNING next_sequence - 1, next_change_sequence - 1;
            """, sentAt, ct);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            throw AppException.NotFound("conversation_not_found");
        }

        return (reader.GetInt64(0), reader.GetInt64(1));
    }

    private async Task<long> AllocateChangeAsync(Guid conversationId, CancellationToken ct)
    {
        await using var command = await ConversationCommandAsync(conversationId, """
            UPDATE chat.conversations
            SET next_change_sequence = next_change_sequence + 1
            WHERE id = @conversation_id
              AND tenant_id = @tenant_id
              AND deleted_at IS NULL
            RETURNING next_change_sequence - 1;
            """, clock.GetUtcNow(), ct);
        var value = await command.ExecuteScalarAsync(ct);
        if (value is null || value is DBNull)
        {
            throw AppException.NotFound("conversation_not_found");
        }

        return Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task<System.Data.Common.DbCommand> ConversationCommandAsync(Guid conversationId, string sql, DateTimeOffset now,
        CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = sql;
        AddParameter(command, "@now", now);
        AddParameter(command, "@user_id", currentUser.UserId);
        AddParameter(command, "@conversation_id", conversationId);
        AddParameter(command, "@tenant_id", currentUser.TenantId);
        return command;
    }

    /// <summary>The chat list's preview of a message (T-359): its first words with line breaks folded, as the list query gives them.</summary>
    public static string ListPreview(string text)
    {
        var start = text.Length > ChatPreviewLength ? text[..ChatPreviewLength] : text;
        return string.Join(' ', start.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Characters of a message the chat list shows (T-359).</summary>
    public const int ChatPreviewLength = 100;

    private async Task PublishAsync(StoredMessage message, string type, CancellationToken ct)
    {
        // Everyone who may read this sequence, including a member removed by this very message.
        var readers = await db.ConversationMembers.AsNoTracking()
            .Where(member => member.ConversationId == message.ConversationId
                && (member.LeftAt == null || member.HistoryToSequence >= message.Sequence)
                && member.HistoryFromSequence <= message.Sequence)
            .Select(member => new { member.UserId, InChannel = db.Conversations.Any(conversation => conversation.Id == member.ConversationId && conversation.Type == ConversationType.ChannelThread) })
            .ToListAsync(ct);
        var recipients = readers.ConvertAll(reader => reader.UserId);
        // A post's thread is no chat: clients show it through the channel and the feed, and do not ask the chat routes for it (BUG-205).
        var inChannel = readers.Exists(reader => reader.InChannel);
        // A small notice, not the message: clients fetch the body through the change feed (with their own history window
        // for quotes). A full body could exceed the Gateway's event size limit (a long Vietnamese HTML message is several
        // hundred kilobytes once JSON-escaped) and be dropped, and would be copied once per recipient in Valkey.
        // camelCase like every API response. A new or edited text message carries the chat list's short preview (T-359) and who
        // sent it, so lists update in place: at most a hundred characters, far below the event limit.
        var listPreview = message.Kind == MessageKind.Text && !message.IsDeleted;
        var senderName = listPreview
            ? await db.Users.AsNoTracking().IgnoreQueryFilters().Where(user => user.Id == message.SenderId).Select(user => user.DisplayName).FirstOrDefaultAsync(ct)
            : null;
        var payload = JsonSerializer.SerializeToElement(new
        {
            conversationId = message.ConversationId,
            inChannel,
            message = new
            {
                message.Id, message.ConversationId, message.Sequence, message.ChangeSequence, message.SenderId, message.Kind,
                message.SentAt, message.IsDeleted, message.Importance,
                preview = listPreview ? ListPreview(message.BodyText) : null,
                card = listPreview && message.Card is not null,
                files = listPreview ? MessageViews.FileNames([.. (message.Attachments ?? []).Select(file => file.Name)]) : null,
                senderName,
            },
        }, JsonSerializerOptions.Web);
        var now = clock.GetUtcNow();
        // Readers the sender's name is hidden from (T-508) get the sender's stand-in id and no name.
        var seenAs = await SeenAsAsync(message.ConversationId, message.SenderId, ct);

        JsonElement PayloadFor(Guid recipientId) => seenAs?.Invoke(recipientId) is { } seen && seen != message.SenderId
            ? JsonSerializer.SerializeToElement(new
            {
                conversationId = message.ConversationId,
                inChannel,
                message = new
                {
                    message.Id, message.ConversationId, message.Sequence, message.ChangeSequence, SenderId = seen, message.Kind,
                    message.SentAt, message.IsDeleted, message.Importance,
                    preview = listPreview ? ListPreview(message.BodyText) : null,
                    card = listPreview && message.Card is not null,
                    files = listPreview ? MessageViews.FileNames([.. (message.Attachments ?? []).Select(file => file.Name)]) : null,
                    senderName = listPreview ? "" : null,
                },
            }, JsonSerializerOptions.Web)
            : payload;
        await events.PublishManyAsync(recipients.Select(recipientId => new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, recipientId, type,
            PayloadFor(recipientId), now)).ToList(), ct);
        foreach (var listener in listeners)
        {
            await listener.ChangedAsync(message, type == "chat.message.created" ? "created" : message.IsDeleted ? "deleted" : "updated", ct);
        }
    }

    private async Task<Func<Guid, Guid>?> SeenAsAsync(Guid conversationId, Guid userId, CancellationToken ct)
    {
        foreach (var mask in senderMasks)
        {
            if (await mask.ForAsync(conversationId, userId, ct) is { } seenAs)
            {
                return seenAs;
            }
        }

        return null;
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

}

/// <summary>Turns message rows into what members may see: deleted bodies blanked, reactions grouped by emoji.</summary>
public static class MessageViews
{
    internal static readonly JsonSerializerOptions EventJson = new(JsonSerializerDefaults.Web);

    public static string? WriteMentions(IReadOnlyList<MessageMention> mentions) =>
        mentions.Count == 0 ? null : JsonSerializer.Serialize(mentions, EventJson);

    public static IReadOnlyList<MessageMention> ReadMentions(string? mentions) =>
        mentions is null ? [] : JsonSerializer.Deserialize<List<MessageMention>>(mentions, EventJson)!;

    public static SystemEvent? ReadEvent(string? eventData) =>
        eventData is null ? null : JsonSerializer.Deserialize<SystemEvent>(eventData, EventJson);

    /// <summary>A reader's history window in one conversation: the sequences they may read.</summary>
    public readonly record struct ReadWindow(long From, long? To)
    {
        public static ReadWindow Of(ConversationMember member) => new(member.HistoryFromSequence, member.HistoryToSequence);

        public bool Contains(long sequence) => sequence >= From && (To is null || sequence <= To);
    }

    /// <summary>Builds what readers see. <paramref name="windows"/> (per conversation) limits quotes to messages the reader
    /// may read; without it no quote text is included, which is what shared payloads such as realtime events need.</summary>
    /// <summary>Messages just written: what they can carry already (no reactions; files and a poll only if sent with them).</summary>
    public sealed record Fresh(bool HasAttachments, bool HasPoll);

    public static async Task<IReadOnlyList<StoredMessage>> LoadAsync(BlueChatDbContext db, IReadOnlyList<ChatMessage> messages,
        CancellationToken ct, IReadOnlyDictionary<Guid, ReadWindow>? windows = null, Fresh? fresh = null)
    {
        var ids = messages.Select(message => message.Id).ToArray();
        var reactions = ids.Length == 0 || fresh is not null ? [] : await db.Reactions.AsNoTracking().Where(reaction => ids.Contains(reaction.MessageId))
            .OrderBy(reaction => reaction.CreatedAt).ThenBy(reaction => reaction.Id).ToListAsync(ct);
        var byMessage = reactions.ToLookup(reaction => reaction.MessageId);
        var replyIds = messages.Where(message => message.ReplyToMessageId is not null).Select(message => message.ReplyToMessageId!.Value)
            .Distinct().ToArray();
        var files = ids.Length == 0 || fresh is { HasAttachments: false } ? [] : await (
                from attachment in db.Attachments.AsNoTracking()
                join file in db.Files.AsNoTracking() on attachment.FileId equals file.Id
                where ids.Contains(attachment.MessageId)
                orderby attachment.SortOrder
                select new { attachment.MessageId, View = new AttachmentView(file.Id, file.Name, file.Size, file.ContentType, file.Inline, file.AltText) })
            .ToListAsync(ct);
        var attachmentsOf = files.ToLookup(item => item.MessageId, item => item.View);
        var polls = ids.Length == 0 || fresh is { HasPoll: false } ? [] : await db.Polls.AsNoTracking().Where(poll => ids.Contains(poll.MessageId)).ToListAsync(ct);
        var pollOf = polls.ToDictionary(poll => poll.MessageId, poll => new PollView(poll.Id, poll.Question,
            JsonSerializer.Deserialize<List<PollOption>>(poll.Options, EventJson) ?? [], poll.MultipleSelections, poll.RecordNames, poll.ShareResults,
            poll.ClosedAt is not null, poll.CreatedBy ?? Guid.Empty, poll.ClosesAt));
        var quoted = replyIds.Length == 0 ? new Dictionary<Guid, ChatMessage>()
            : await db.Messages.AsNoTracking().Where(message => replyIds.Contains(message.Id)).ToDictionaryAsync(message => message.Id, ct);
        var quotedFiles = await FileNamesAsync(db, quoted.Values.Where(message => message.DeletedAt is null && message.BodyText.Length == 0).Select(message => message.Id).ToList(), ct);
        return messages.Select(message => ToStored(message, byMessage[message.Id]
            .GroupBy(reaction => reaction.Emoji)
            .Select(group => new ReactionSummary(group.Key, group.Select(reaction => reaction.UserId).ToList()))
            .ToList(), message.ReplyToMessageId is { } replyTo && quoted.TryGetValue(replyTo, out var original)
                && original.ConversationId == message.ConversationId
                && windows is not null && windows.TryGetValue(message.ConversationId, out var window) && window.Contains(original.Sequence)
                ? Quote(original, quotedFiles.GetValueOrDefault(original.Id)) : null, attachmentsOf[message.Id].ToList(), pollOf.GetValueOrDefault(message.Id))).ToList();
    }

    /// <summary>What stands for a message that is only files, where one line of it is shown (BUG-164): "plan.docx", "plan.docx +2". Null without files.</summary>
    public static string? FileNames(IReadOnlyList<string> names) => names.Count switch { 0 => null, 1 => names[0], _ => $"{names[0]} +{names.Count - 1}" };

    /// <summary>The same for stored messages; the caller has already checked who may read them.</summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> FileNamesAsync(BlueChatDbContext db, IReadOnlyCollection<Guid> messageIds, CancellationToken ct)
    {
        if (messageIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var names = await (from attachment in db.Attachments.IgnoreQueryFilters().AsNoTracking()
                           join file in db.Files.IgnoreQueryFilters().AsNoTracking() on attachment.FileId equals file.Id
                           where messageIds.Contains(attachment.MessageId)
                           orderby attachment.SortOrder
                           select new { attachment.MessageId, file.Name }).ToListAsync(ct);
        return names.GroupBy(item => item.MessageId).ToDictionary(group => group.Key, group => FileNames(group.Select(item => item.Name).ToList())!);
    }

    private static QuotedMessage Quote(ChatMessage original, string? files)
    {
        var deleted = original.DeletedAt is not null;
        var text = deleted ? string.Empty : original.BodyText.Length == 0 && files is not null ? files : original.BodyText;
        if (text.Length > MessageLimits.QuotePreviewLength)
        {
            // Do not cut a surrogate pair in half.
            var length = char.IsHighSurrogate(text[MessageLimits.QuotePreviewLength - 1]) ? MessageLimits.QuotePreviewLength - 1
                : MessageLimits.QuotePreviewLength;
            text = text[..length] + "…";
        }

        return new QuotedMessage(original.Id, original.Sequence, original.SenderId, text, deleted);
    }

    internal static StoredMessage ToStored(ChatMessage message, IReadOnlyList<ReactionSummary> reactions, QuotedMessage? replyTo = null,
        IReadOnlyList<AttachmentView>? attachments = null, PollView? poll = null)
    {
        var deleted = message.DeletedAt is not null;
        var forwarded = deleted || message.ForwardedFrom is null ? null
            : JsonSerializer.Deserialize<List<ForwardedMessage>>(message.ForwardedFrom, EventJson);
        return new StoredMessage(message.Id, message.ConversationId, message.Sequence, message.ChangeSequence, message.SenderId,
            message.ClientMessageId, message.Kind, deleted ? string.Empty : message.BodyHtml, deleted ? string.Empty : message.BodyText,
            message.Importance, ReadEvent(message.EventData), deleted ? [] : reactions, message.CreatedAt, message.EditedAt, deleted,
            deleted ? null : replyTo, forwarded, deleted ? [] : ReadMentions(message.Mentions), deleted ? [] : attachments ?? [], deleted ? null : poll,
            deleted || message.Card is null ? null : JsonDocument.Parse(message.Card).RootElement.Clone(), message.Via, message.PurgedAt is not null, message.ByApp);
    }
}
