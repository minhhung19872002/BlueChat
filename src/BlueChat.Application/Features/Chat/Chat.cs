using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

public sealed record ConversationDto(
    Guid Id,
    ConversationType Type,
    string? Title,
    Guid? DirectUserOneId,
    Guid? DirectUserTwoId,
    long LastReadSequence,
    long UnreadCount,
    DateTimeOffset? LastMessageAt,
    bool HasLeft,
    int? PinnedOrder = null,
    bool Hidden = false,
    DateTimeOffset? MutedUntil = null,
    bool MarkedUnread = false,
    /// <summary>Changes whenever the group chat image changes; null when the chat has none.</summary>
    string? ImageVersion = null,
    /// <summary>A meeting's chat whose organiser turned off forwarding (T-148): its messages cannot be forwarded out.</summary>
    bool ForwardingOff = false,
    /// <summary>A chat with a person of another organisation (external access, docs/00 D88).</summary>
    bool External = false,
    /// <summary>For an external chat: a message request not yet answered, or the other person blocked (T-239).</summary>
    ExternalChatState ExternalState = ExternalChatState.None,
    /// <summary>An unread message names the reader with @ (T-322): the list marks the chat apart from plain unread ones.</summary>
    bool MentionedUnread = false,
    /// <summary>A message request that may be someone posing as this organisation or its people (T-330): shown as high risk.</summary>
    bool ImpersonationSuspected = false,
    /// <summary>When the chat was made: where one without messages stands in the list (BUG-202).</summary>
    DateTimeOffset? CreatedAt = null,
    /// <summary>The newest text message the person can see in the chat (T-359): who sent it and its first words, for the chat list.</summary>
    Guid? LastSenderId = null,
    string? LastSenderName = null,
    string? LastPreview = null,
    /// <summary>The meeting turned off copying its chat (T-595): no copying, no copy link, no forwarding.</summary>
    bool CopyOff = false,
    /// <summary>The newest message carries an app's card (T-359): the list says so when it has no text.</summary>
    bool LastCard = false,
    /// <summary>A group chat nobody named (T-938): <c>Title</c> then lists its people.</summary>
    bool Unnamed = false);

public sealed record MessageDto(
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
    QuotedMessage? ReplyTo,
    IReadOnlyList<ForwardedMessage>? Forwarded,
    IReadOnlyList<MessageMention> Mentions,
    IReadOnlyList<AttachmentView> Attachments,
    PollView? Poll = null,
    System.Text.Json.JsonElement? Card = null,
    string? Via = null,
    bool Purged = false,
    bool ByApp = false,
    /// <summary>Written by someone without an account in a meeting (T-1001): the name they gave.</summary>
    string? GuestName = null);

/// <summary><c>ChangeCursor</c> is read before the page, so asking for changes after it never misses an edit made while
/// the page was read.</summary>
/// <summary><c>HasMore</c>: more messages exist in the paging direction (newer after <c>AfterSequence</c>, older before
/// <c>BeforeSequence</c>). <c>NewestSequence</c> is the newest sequence the caller may read, so a client that jumped to an
/// old message knows whether newer pages exist.</summary>
public sealed record MessagePageDto(IReadOnlyList<MessageDto> Messages, bool HasMore, long LastSequence, long ChangeCursor, long NewestSequence);

/// <summary>The caller's chats: pinned ones first in their chosen order, then by latest message. Hidden chats are left
/// out unless <c>IncludeHidden</c> is set (used to find and unhide them).</summary>
public sealed record GetMyConversations(bool IncludeHidden = false) : IRequest<IReadOnlyList<ConversationDto>>;

public sealed record GetOrCreateSelfConversation : IRequest<ConversationDto>;

public sealed record GetOrCreateDirectConversation(Guid UserId) : IRequest<ConversationDto>;

public sealed record CreateGroupConversation(string? Title, IReadOnlyList<Guid> ParticipantIds) : IRequest<ConversationDto>;

/// <summary>Pages forward after <c>AfterSequence</c>, or, when <c>BeforeSequence</c> is given, backward from just before it
/// (a very large value gives the newest page).</summary>
public sealed record GetMessages(Guid ConversationId, long AfterSequence = 0, int Limit = 50, long? BeforeSequence = null) : IRequest<MessagePageDto>;

public sealed record SendMessage(
    Guid ConversationId,
    Guid ClientMessageId,
    string Text,
    MessageImportance Importance,
    Guid? ReplyToMessageId = null,
    IReadOnlyList<ForwardSource>? Forward = null,
    string? Html = null,
    IReadOnlyList<Guid>? AttachmentIds = null,
    long DraftRevision = 0,
    string? DraftDevice = null,
    string? Card = null,
    string? Via = null,
    string? DlpOverrideReason = null,
    bool ByApp = false) : IRequest<MessageDto>;

public sealed record MarkConversationRead(Guid ConversationId, long Sequence) : IRequest<long>;

public sealed record NotifyTyping(Guid ConversationId) : IRequest;

public sealed class GetMessagesValidator : AbstractValidator<GetMessages>
{
    public GetMessagesValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.AfterSequence).GreaterThanOrEqualTo(0);
        RuleFor(request => request.Limit).InclusiveBetween(1, 100);
        RuleFor(request => request.BeforeSequence).GreaterThan(0).When(request => request.BeforeSequence is not null);
    }
}

public sealed class GetOrCreateDirectConversationValidator : AbstractValidator<GetOrCreateDirectConversation>
{
    public GetOrCreateDirectConversationValidator() => RuleFor(request => request.UserId).NotEmpty();
}

public sealed class CreateGroupConversationValidator : AbstractValidator<CreateGroupConversation>
{
    public CreateGroupConversationValidator()
    {
        RuleFor(request => request.Title).MaximumLength(200);
        RuleFor(request => request.ParticipantIds).NotNull()
            .Must(ids => ids.Count >= 2 && ids.Count < ChatLimits.MaxGroupChatMembers).WithErrorCode("group_members_invalid");
        RuleFor(request => request.ParticipantIds).Must(ids => ids.All(id => id != Guid.Empty)).WithErrorCode("group_members_invalid");
        RuleFor(request => request.ParticipantIds).Must(ids => ids.Distinct().Count() == ids.Count).WithErrorCode("group_members_invalid");
    }
}

public sealed class SendMessageValidator : AbstractValidator<SendMessage>
{
    public SendMessageValidator()
    {
        RuleFor(request => request.DraftDevice).MaximumLength(Drafts.MaxDeviceLength).WithErrorCode("message_invalid");
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.ClientMessageId).NotEmpty();
        RuleFor(request => request.Text).NotNull().MaximumLength(20_000)
            .Must(text => !text.Contains('\0')).WithErrorCode("message_invalid");
        // A forward may go without a note; any other message needs text.
        RuleFor(request => request.Text).Must(text => !string.IsNullOrWhiteSpace(text))
            .When(request => request.Forward is not { Count: > 0 } && request.Html is null && request.AttachmentIds is not { Count: > 0 })
            .WithErrorCode("message_invalid");
        RuleFor(request => request.Html).MaximumLength(MessageContent.MaxHtmlLength).WithErrorCode("message_invalid");
        RuleFor(request => request.Importance).IsInEnum().WithErrorCode("message_invalid");
        RuleFor(request => request.Forward).Must(sources => sources!.Count <= MessageLimits.MaxForwardedMessages
                && sources.All(source => source.ConversationId != Guid.Empty && source.MessageId != Guid.Empty))
            .When(request => request.Forward is not null).WithErrorCode("forward_source_invalid");
        RuleFor(request => request.ReplyToMessageId).Must(id => id != Guid.Empty).When(request => request.ReplyToMessageId is not null)
            .WithErrorCode("reply_target_invalid");
        RuleFor(request => request.ReplyToMessageId).Null().When(request => request.Forward is { Count: > 0 })
            .WithErrorCode("reply_target_invalid");
    }
}

public sealed class MarkConversationReadValidator : AbstractValidator<MarkConversationRead>
{
    public MarkConversationReadValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.Sequence).GreaterThanOrEqualTo(0);
    }
}

public sealed class NotifyTypingValidator : AbstractValidator<NotifyTyping>
{
    public NotifyTypingValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

public sealed class GetMyConversationsHandler(BlueChatDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetMyConversations, IReadOnlyList<ConversationDto>>
{
    public async Task<IReadOnlyList<ConversationDto>> Handle(GetMyConversations request, CancellationToken ct)
    {
        // Mentions are stored as jsonb [{kind, userId}] (as GlobalSearch's "mentions me" filter reads them).
        // In chats a message names a person or everyone; team, channel and tag mentions exist only in channel posts.
        var mention = $"[{{\"kind\":\"user\",\"userId\":\"{currentUser.UserId}\"}}]";
        const string everyone = "[{\"kind\":\"everyone\"}]";
        var list = await (
            from member in db.ConversationMembers
            join conversation in db.Conversations on member.ConversationId equals conversation.Id
            where member.UserId == currentUser.UserId && (request.IncludeHidden || !member.Hidden)
                // Channel posts live in their channel, not in the chat list (docs/00 D19).
                && conversation.Type != ConversationType.ChannelThread
            // Counted up to a cap, so the list costs the same however many messages wait unread (shown as "99+").
            let unread = db.Messages.Where(message => message.ConversationId == conversation.Id
                && message.Sequence > member.LastReadSequence
                && message.Sequence >= member.HistoryFromSequence
                && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence)
                && message.SenderId != currentUser.UserId).Take(ChatLimits.MaxUnreadCount).Count()
            let mentioned = db.Messages.Any(message => message.ConversationId == conversation.Id
                && message.Sequence > member.LastReadSequence
                && message.Sequence >= member.HistoryFromSequence
                && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence)
                && message.SenderId != currentUser.UserId && message.DeletedAt == null
                && message.Mentions != null && (EF.Functions.JsonContains(message.Mentions, mention) || EF.Functions.JsonContains(message.Mentions, everyone)))
            orderby member.PinnedOrder.HasValue descending, member.PinnedOrder,
                // A new chat nobody wrote in yet stands by when it was made, not under every other (BUG-202).
                (conversation.LastMessageAt ?? conversation.CreatedAt) descending, conversation.Id
            select new ConversationDto(conversation.Id, conversation.Type, conversation.Title, conversation.DirectUserOneId,
                conversation.DirectUserTwoId, member.LastReadSequence, unread, conversation.LastMessageAt, member.LeftAt != null,
                member.PinnedOrder, member.Hidden, member.MutedUntil, member.MarkedUnread, conversation.AvatarKey, false, conversation.FederationId != null,
                member.ExternalState, mentioned, member.ImpersonationSuspected, conversation.CreatedAt))
            .ToListAsync(ct);
        // The newest text message each chat shows the person (T-359), within the part of its history they can read.
        var ids = list.Select(c => c.Id).ToList();
        var newest = await (
            from member in db.ConversationMembers.AsNoTracking()
            where member.UserId == currentUser.UserId && ids.Contains(member.ConversationId)
            let last = db.Messages.Where(message => message.ConversationId == member.ConversationId && message.Kind == MessageKind.Text
                    && message.DeletedAt == null && message.Sequence >= member.HistoryFromSequence
                    && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence))
                .OrderByDescending(message => message.Sequence)
                .Select(message => new { message.SenderId, message.GuestName, Text = message.BodyText.Substring(0, BlueChat.Infrastructure.Chat.MessageStore.ChatPreviewLength),
                    Card = message.Card != null })
                .FirstOrDefault()
            where last != null
            select new { member.ConversationId, last.SenderId, last.GuestName, last.Text, last.Card })
            .ToListAsync(ct);
        var newestOf = newest.ToDictionary(item => item.ConversationId);
        var senders = newest.Select(item => item.SenderId).Distinct().ToList();
        var senderNames = await db.Users.AsNoTracking().IgnoreQueryFilters().Where(user => senders.Contains(user.Id))
            .Select(user => new { user.Id, user.DisplayName }).ToDictionaryAsync(user => user.Id, user => user.DisplayName, ct);
        list = list.Select(c => newestOf.TryGetValue(c.Id, out var item)
            ? c with { LastSenderId = item.SenderId, LastSenderName = item.GuestName ?? senderNames.GetValueOrDefault(item.SenderId), LastPreview = BlueChat.Infrastructure.Chat.MessageStore.ListPreview(item.Text),
                LastCard = item.Card }
            : c).ToList();
        var meetingChats = list.Where(c => c.Type == ConversationType.Meeting).Select(c => c.Id).ToList();
        if (meetingChats.Count > 0)
        {
            var options = (await db.Meetings.AsNoTracking().Where(m => meetingChats.Contains(m.ConversationId)).Select(m => new { m.ConversationId, m.Options })
                    .ToListAsync(ct))
                .ToDictionary(m => m.ConversationId, m => BlueChat.Application.Features.Meetings.MeetingOptionsDto.Read(m.Options));
            list = list.Select(c => options.TryGetValue(c.Id, out var o) && (!o.AllowForwarding || o.PreventCopying)
                ? c with { ForwardingOff = true, CopyOff = o.PreventCopying } : c).ToList();
        }

        return await ConversationNames.FillAsync(db, currentUser.UserId, list, ct);
    }
}

/// <summary>
/// Chats without a title of their own: a one-on-one chat is named after the other person, a group chat nobody named (T-938) after its people.
/// </summary>
public static class ConversationNames
{
    /// <summary>How many people an unnamed group chat is named after; the rest are counted.</summary>
    public const int Shown = 3;

    public static async Task<List<ConversationDto>> FillAsync(BlueChatDbContext db, Guid me, List<ConversationDto> list, CancellationToken ct)
    {
        var names = await OfAsync(db, me, list.Where(c => c.Title is null).Select(c => c.Id).ToList(), ct);
        return names.Count == 0 ? list : list.Select(c => c.Title is null && names.TryGetValue(c.Id, out var name)
            ? c with { Title = name, Unnamed = c.Type == ConversationType.Group } : c).ToList();
    }

    /// <summary>The names, for one person, of those of these chats that have no title.</summary>
    public static async Task<Dictionary<Guid, string>> OfAsync(BlueChatDbContext db, Guid me, IReadOnlyCollection<Guid> chats, CancellationToken ct)
    {
        if (chats.Count == 0)
        {
            return [];
        }

        var people = await (
            from member in db.ConversationMembers.AsNoTracking()
            join conversation in db.Conversations.AsNoTracking() on member.ConversationId equals conversation.Id
            join user in db.Users.AsNoTracking() on member.UserId equals user.Id
            where chats.Contains(conversation.Id) && conversation.Title == null
                && (conversation.Type == ConversationType.OneOnOne || conversation.Type == ConversationType.Group)
                && member.UserId != me && member.LeftAt == null
            orderby member.JoinedAt, user.DisplayName, user.Id
            select new { member.ConversationId, user.DisplayName })
            .ToListAsync(ct);
        return people.GroupBy(p => p.ConversationId).ToDictionary(g => g.Key, g => Of(g.Select(p => p.DisplayName).ToList()));
    }

    /// <summary>"Lan, Quân, Hà +2".</summary>
    public static string Of(IReadOnlyList<string> people) =>
        string.Join(", ", people.Take(Shown)) + (people.Count > Shown ? $" +{people.Count - Shown}" : "");
}

public sealed class GetOrCreateSelfConversationHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<GetOrCreateSelfConversation, ConversationDto>
{
    public async Task<ConversationDto> Handle(GetOrCreateSelfConversation request, CancellationToken ct)
    {
        var existing = await FindAsync(ct);
        if (existing is not null)
        {
            return ToDto(existing.Value.Conversation, existing.Value.Member);
        }

        var now = clock.GetUtcNow();
        var conversation = new Conversation { Type = ConversationType.Self, SelfUserId = currentUser.UserId };
        db.Conversations.Add(conversation);
        db.ConversationMembers.Add(new ConversationMember
        {
            ConversationId = conversation.Id,
            UserId = currentUser.UserId,
            Role = ConversationMemberRole.Owner,
            JoinedAt = now,
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (IdentityResolver.IsUniqueViolation(exception))
        {
            db.ChangeTracker.Clear();
            existing = await FindAsync(ct);
            if (existing is null)
            {
                throw;
            }

            return ToDto(existing.Value.Conversation, existing.Value.Member);
        }

        var member = await db.ConversationMembers.SingleAsync(item => item.ConversationId == conversation.Id
            && item.UserId == currentUser.UserId, ct);
        return ToDto(conversation, member);
    }

    private async Task<(Conversation Conversation, ConversationMember Member)?> FindAsync(CancellationToken ct) =>
        await (
            from conversation in db.Conversations
            join member in db.ConversationMembers on conversation.Id equals member.ConversationId
            where conversation.Type == ConversationType.Self && conversation.SelfUserId == currentUser.UserId
                && member.UserId == currentUser.UserId && member.LeftAt == null
            select new { Conversation = conversation, Member = member })
            .Select(result => ((Conversation, ConversationMember)?)new(result.Conversation, result.Member))
            .FirstOrDefaultAsync(ct);

    internal static ConversationDto ToDto(Conversation conversation, ConversationMember member) => new(
        conversation.Id, conversation.Type, conversation.Title, conversation.DirectUserOneId, conversation.DirectUserTwoId,
        member.LastReadSequence, 0, conversation.LastMessageAt, member.LeftAt != null, member.PinnedOrder, member.Hidden,
        member.MutedUntil, member.MarkedUnread, conversation.AvatarKey, false, conversation.FederationId != null, member.ExternalState,
        ImpersonationSuspected: member.ImpersonationSuspected, CreatedAt: conversation.CreatedAt);
}

public sealed class GetOrCreateDirectConversationHandler(
    BlueChatDbContext db,
    ICurrentUser currentUser,
    IMediator mediator,
    BlueChat.Infrastructure.Compliance.InformationBarriers barriers,
    TimeProvider clock,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies,
    SupervisedChats supervision) : IRequestHandler<GetOrCreateDirectConversation, ConversationDto>
{
    public async Task<ConversationDto> Handle(GetOrCreateDirectConversation request, CancellationToken ct)
    {
        if (request.UserId == currentUser.UserId)
        {
            return await mediator.Send(new GetOrCreateSelfConversation(), ct);
        }

        var targetExists = await db.Users.AnyAsync(user => user.Id == request.UserId && user.Status == UserStatus.Active, ct);
        if (!targetExists)
        {
            throw AppException.NotFound("user_not_found");
        }

        var (firstUserId, secondUserId) = OrderedPair(currentUser.UserId, request.UserId);
        var existing = await FindAsync(firstUserId, secondUserId, ct);
        if (existing is not null)
        {
            // Even between people a barrier separates: the old chat stays readable (sending into it is refused).
            return GetOrCreateSelfConversationHandler.ToDto(existing.Value.Conversation, existing.Value.Member);
        }

        // "When this setting is off, chat is disabled for new one-on-one and group chats" (T-634).
        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowUserChat)
        {
            throw AppException.Forbidden("chat_disabled");
        }

        // Information barriers (T-253): "If the conversation violates an IB policy, the conversation isn't started."
        if (await barriers.AnyBlockedAsync([currentUser.UserId, request.UserId], ct))
        {
            throw AppException.Forbidden("barrier_blocked");
        }

        // Supervised chats (T-673): whom I may start a chat with.
        var supervised = await supervision.OnAsync(ct);
        if (supervised)
        {
            await supervision.RequireMayStartAsync(currentUser.UserId, [request.UserId], ct);
        }

        var now = clock.GetUtcNow();
        var conversation = new Conversation
        {
            Type = ConversationType.OneOnOne,
            DirectUserOneId = firstUserId,
            DirectUserTwoId = secondUserId,
            Supervised = supervised,
        };
        db.Conversations.Add(conversation);
        // "When you receive a message from a new internal contact, you have the option to accept or block messages from that person"
        // (T-743): with priority account chat control, the first one-on-one chat from a colleague is a request.
        var asRequest = request.UserId != currentUser.UserId && await PriorityChatControl.OnForAsync(db, policies, request.UserId, ct);
        db.ConversationMembers.AddRange(
            new ConversationMember { ConversationId = conversation.Id, UserId = currentUser.UserId, Role = ConversationMemberRole.Member, JoinedAt = now },
            new ConversationMember { ConversationId = conversation.Id, UserId = request.UserId, Role = ConversationMemberRole.Member, JoinedAt = now,
                ExternalState = asRequest ? ExternalChatState.Pending : ExternalChatState.None });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (IdentityResolver.IsUniqueViolation(exception))
        {
            db.ChangeTracker.Clear();
            existing = await FindAsync(firstUserId, secondUserId, ct);
            if (existing is null)
            {
                throw;
            }

            return GetOrCreateSelfConversationHandler.ToDto(existing.Value.Conversation, existing.Value.Member);
        }

        var member = await db.ConversationMembers.SingleAsync(item => item.ConversationId == conversation.Id
            && item.UserId == currentUser.UserId, ct);
        return GetOrCreateSelfConversationHandler.ToDto(conversation, member);
    }

    private async Task<(Conversation Conversation, ConversationMember Member)?> FindAsync(Guid firstUserId, Guid secondUserId, CancellationToken ct) =>
        await (
            from conversation in db.Conversations
            join member in db.ConversationMembers on conversation.Id equals member.ConversationId
            where conversation.Type == ConversationType.OneOnOne && conversation.DirectUserOneId == firstUserId
                && conversation.DirectUserTwoId == secondUserId && member.UserId == currentUser.UserId && member.LeftAt == null
            select new { Conversation = conversation, Member = member })
            .Select(result => ((Conversation, ConversationMember)?)new(result.Conversation, result.Member))
            .FirstOrDefaultAsync(ct);

    private static (Guid First, Guid Second) OrderedPair(Guid first, Guid second) =>
        string.CompareOrdinal(first.ToString("N"), second.ToString("N")) < 0 ? (first, second) : (second, first);
}

public sealed class CreateGroupConversationHandler(BlueChatDbContext db, ICurrentUser currentUser,
    BlueChat.Infrastructure.Compliance.InformationBarriers barriers, TimeProvider clock, BlueChat.Infrastructure.Policies.IPolicyResolver policies,
    SupervisedChats supervision)
    : IRequestHandler<CreateGroupConversation, ConversationDto>
{
    public async Task<ConversationDto> Handle(CreateGroupConversation request, CancellationToken ct)
    {
        // No new group chats without chat (T-634).
        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowUserChat)
        {
            throw AppException.Forbidden("chat_disabled");
        }

        var participantIds = request.ParticipantIds.Distinct().ToArray();
        if (participantIds.Contains(currentUser.UserId))
        {
            throw AppException.BadRequest("group_members_invalid");
        }

        var activeParticipantCount = await db.Users.CountAsync(user => participantIds.Contains(user.Id)
            && user.Status == UserStatus.Active, ct);
        if (activeParticipantCount != participantIds.Length)
        {
            throw AppException.NotFound("user_not_found");
        }

        if (await barriers.AnyBlockedAsync([currentUser.UserId, .. participantIds], ct))
        {
            throw AppException.Forbidden("barrier_blocked");
        }

        // Supervised chats (T-673).
        var supervised = await supervision.OnAsync(ct);
        if (supervised)
        {
            await supervision.RequireMayStartAsync(currentUser.UserId, participantIds, ct);
        }

        var now = clock.GetUtcNow();
        var conversation = new Conversation { Type = ConversationType.Group, Title = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim(), Supervised = supervised };
        db.Conversations.Add(conversation);
        db.ConversationMembers.Add(new ConversationMember
        {
            ConversationId = conversation.Id,
            UserId = currentUser.UserId,
            Role = ConversationMemberRole.Owner,
            JoinedAt = now,
        });
        foreach (var participantId in participantIds)
        {
            db.ConversationMembers.Add(new ConversationMember
            {
                ConversationId = conversation.Id,
                UserId = participantId,
                Role = ConversationMemberRole.Member,
                JoinedAt = now,
            });
        }

        await db.SaveChangesAsync(ct);
        var owner = await db.ConversationMembers.SingleAsync(member => member.ConversationId == conversation.Id
            && member.UserId == currentUser.UserId, ct);
        return (await ConversationNames.FillAsync(db, currentUser.UserId, [GetOrCreateSelfConversationHandler.ToDto(conversation, owner)], ct))[0];
    }
}

public sealed class GetMessagesHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetMessages, MessagePageDto>
{
    public async Task<MessagePageDto> Handle(GetMessages request, CancellationToken ct)
    {
        // A member that left keeps read access to what it could see until then (Teams: removed people "can see past
        // messages but can't send new ones or see future content").
        var member = await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(item => item.ConversationId == request.ConversationId
            && item.UserId == currentUser.UserId, ct) ?? throw AppException.NotFound("conversation_not_found");
        var afterSequence = Math.Max(request.AfterSequence, Math.Max(0, member.HistoryFromSequence - 1));
        var lastVisible = member.HistoryToSequence ?? long.MaxValue;
        var newest = await db.Conversations.Where(conversation => conversation.Id == request.ConversationId)
            .Select(conversation => new { Sequence = conversation.NextSequence - 1, Change = conversation.NextChangeSequence - 1 }).SingleAsync(ct);
        var visible = db.Messages.AsNoTracking().Where(message => message.ConversationId == request.ConversationId
            && message.Sequence > afterSequence && message.Sequence <= lastVisible);
        List<ChatMessage> rows;
        if (request.BeforeSequence is { } before)
        {
            rows = await visible.Where(message => message.Sequence < before).OrderByDescending(message => message.Sequence)
                .Take(request.Limit + 1).ToListAsync(ct);
            rows.Reverse();
        }
        else
        {
            rows = await visible.OrderBy(message => message.Sequence).Take(request.Limit + 1).ToListAsync(ct);
        }

        var hasMore = rows.Count > request.Limit;
        var page = request.BeforeSequence is null ? rows.Take(request.Limit) : rows.Skip(rows.Count - Math.Min(rows.Count, request.Limit));
        var messages = (await MessageViews.LoadAsync(db, page.ToList(), ct, MessageAccess.Window(member))).Select(SendMessageHandler.ToDto).ToList();
        return new MessagePageDto(messages, hasMore, messages.LastOrDefault()?.Sequence ?? afterSequence, newest.Change,
            Math.Min(newest.Sequence, lastVisible));
    }

    internal static Task<long> ChangeCursorAsync(BlueChatDbContext db, Guid conversationId, CancellationToken ct) =>
        db.Conversations.Where(conversation => conversation.Id == conversationId)
            .Select(conversation => conversation.NextChangeSequence - 1).SingleAsync(ct);
}

public sealed class SendMessageHandler(IMessageStore store, BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events,
    TimeProvider clock, ExternalChatRelay external)
    : IRequestHandler<SendMessage, MessageDto>
{
    public async Task<MessageDto> Handle(SendMessage request, CancellationToken ct)
    {
        await external.RequireAllowedAsync(request.ConversationId, request.AttachmentIds is { Count: > 0 } || request.Card is not null, ct);
        var stored = await store.StoreAsync(new StoreMessageRequest(request.ConversationId, request.ClientMessageId, request.Text,
            request.Importance, request.ReplyToMessageId, request.Forward, request.Html, request.AttachmentIds, Card: request.Card, Via: request.Via,
            DlpOverrideReason: request.DlpOverrideReason, ByApp: request.ByApp), ct);
        // A forward or a sticker (picked from the library, sent at once) is not what the compose box holds, so the draft stays.
        if (request.Forward is not { Count: > 0 } && !stored.BodyHtml.Contains("data-type=\"sticker\"", StringComparison.Ordinal))
        {
            await Drafts.ClearAsync(db, events, clock, currentUser.TenantId, currentUser.UserId, request.ConversationId, request.DraftDevice,
                request.DraftRevision, ct);
        }

        // External chat (D88): the other organisation's copy gets it too.
        await external.QueueAsync(request.ConversationId, ExternalChatRelay.Send, stored.ClientMessageId, new
        {
            text = stored.BodyText, html = stored.BodyHtml, importance = stored.Importance.ToString(),
            replyTo = request.ReplyToMessageId is { } quoted ? (await external.ClientIdAsync(request.ConversationId, quoted, ct)).ToString() : null,
        }, ct);
        return ToDto(stored);
    }

    internal static MessageDto ToDto(StoredMessage stored) => new(stored.Id, stored.ConversationId, stored.Sequence,
        stored.ChangeSequence, stored.SenderId, stored.ClientMessageId, stored.Kind, stored.BodyHtml, stored.BodyText,
        stored.Importance, stored.Event, stored.Reactions, stored.SentAt, stored.EditedAt, stored.IsDeleted, stored.ReplyTo,
        stored.Forwarded, stored.Mentions ?? [], stored.Attachments ?? [], stored.Poll, stored.Card, stored.Via, stored.Purged, stored.ByApp, stored.GuestName);
}

public sealed class MarkConversationReadHandler(BlueChatDbContext db, ICurrentUser currentUser, ReadReceipts receipts, ChatListEvents listEvents,
    ExternalChatRelay external) : IRequestHandler<MarkConversationRead, long>
{
    public async Task<long> Handle(MarkConversationRead request, CancellationToken ct)
    {
        var member = await db.ConversationMembers.FirstOrDefaultAsync(item => item.ConversationId == request.ConversationId
            && item.UserId == currentUser.UserId, ct) ?? throw AppException.NotFound("conversation_not_found");
        var maxSequence = member.HistoryToSequence ?? await db.Conversations.Where(conversation => conversation.Id == request.ConversationId)
            .Select(conversation => conversation.NextSequence - 1).SingleAsync(ct);
        var safeSequence = Math.Min(request.Sequence, maxSequence);
        var advanced = safeSequence > member.LastReadSequence;
        // Receipts show only what was read while they were on (Microsoft: "everyone must have read receipts turned on").
        var visible = await receipts.EnabledAsync(currentUser.UserId, ct) && safeSequence > member.VisibleReadSequence;
        if (advanced || visible || member.MarkedUnread)
        {
            member.LastReadSequence = Math.Max(member.LastReadSequence, safeSequence);
            if (visible)
            {
                member.VisibleReadSequence = safeSequence;
            }

            var wasUnread = advanced || member.MarkedUnread;
            member.MarkedUnread = false;
            await db.SaveChangesAsync(ct);
            if (wasUnread)
            {
                // The reader's own sessions: the unread badge and their other devices follow (BUG-085).
                await listEvents.PublishAsync(request.ConversationId, ct);
            }
        }

        if (visible && member.LeftAt is null)
        {
            await receipts.PublishReadAsync(request.ConversationId, member.VisibleReadSequence, ct);
            // External chat (D88): the other organisation's copy shows it read up to the same message (messages share their client id).
            if (await db.Conversations.AnyAsync(c => c.Id == request.ConversationId && c.FederationId != null, ct)
                && await db.Messages.AsNoTracking().Where(m => m.ConversationId == request.ConversationId && m.Sequence <= member.VisibleReadSequence
                    && m.Kind == MessageKind.Text).OrderByDescending(m => m.Sequence).Select(m => (Guid?)m.ClientMessageId).FirstOrDefaultAsync(ct) is { } last)
            {
                await external.QueueAsync(request.ConversationId, ExternalChatRelay.Read, last, new { }, ct);
            }
        }

        return member.LastReadSequence;
    }
}

public sealed class NotifyTypingHandler(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock,
    ExternalChatRelay external, ISenderMask senderMask) : IRequestHandler<NotifyTyping>
{
    public async Task Handle(NotifyTyping request, CancellationToken ct)
    {
        var recipients = await db.ConversationMembers.AsNoTracking().Where(member => member.ConversationId == request.ConversationId
                && member.LeftAt == null)
            .Select(member => member.UserId).ToListAsync(ct);
        if (!recipients.Contains(currentUser.UserId))
        {
            throw AppException.NotFound("conversation_not_found");
        }

        // An attendee whose name is hidden (T-508) types as their stand-in to other attendees.
        var seenAs = await senderMask.ForAsync(request.ConversationId, currentUser.UserId, ct);
        var now = clock.GetUtcNow();
        await events.PublishManyAsync(recipients.Where(recipientId => recipientId != currentUser.UserId)
            .Select(recipientId => new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, recipientId, "chat.typing",
                System.Text.Json.JsonSerializer.SerializeToElement(new { conversationId = request.ConversationId, userId = seenAs?.Invoke(recipientId) ?? currentUser.UserId }),
                now)).ToList(), ct);
        await external.TypingAsync(request.ConversationId, ct);
    }
}

/// <summary>
/// Marks every chat of the caller read up to its newest message (T-319; Microsoft Support "What's new in Microsoft Teams", March 2026,
/// read 2026-12-13: a keyboard shortcut marks chat and channel messages as read). Each chat goes through <see cref="MarkConversationRead"/>,
/// so receipts, the person's other sessions and external chats behave as when the chat is opened. Returns how many chats changed.
/// </summary>
public sealed record MarkAllConversationsRead : IRequest<int>;

public sealed class MarkAllConversationsReadHandler(BlueChatDbContext db, ICurrentUser currentUser, IMediator mediator)
    : IRequestHandler<MarkAllConversationsRead, int>
{
    /// <summary>At most this many chats per call; the web asks again while some are left.</summary>
    public const int BatchSize = 200;

    public async Task<int> Handle(MarkAllConversationsRead request, CancellationToken ct)
    {
        var unread = await db.ConversationMembers.AsNoTracking()
            .Where(member => member.UserId == currentUser.UserId && member.LeftAt == null)
            .Join(db.Conversations, member => member.ConversationId, conversation => conversation.Id, (member, conversation) => new { member, conversation })
            .Where(row => row.member.MarkedUnread || row.member.LastReadSequence < (row.member.HistoryToSequence ?? row.conversation.NextSequence - 1))
            .Select(row => row.member.ConversationId).Take(BatchSize).ToListAsync(ct);
        foreach (var conversationId in unread)
        {
            await mediator.Send(new MarkConversationRead(conversationId, long.MaxValue), ct);
        }

        return unread.Count;
    }
}
