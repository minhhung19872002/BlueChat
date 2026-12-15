using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>Per-person chat list state (T-009 to T-012): pin and order, hide, mute, mark as unread. It changes only the
/// caller's own membership row and is announced to the caller's other sessions as <c>chat.list.changed</c>.</summary>
public sealed record SetConversationPinned(Guid ConversationId, bool Pinned) : IRequest<ConversationDto>;

/// <summary>Replaces the order of the caller's pinned chats; the list must name exactly the pinned chats.</summary>
public sealed record ReorderPinnedConversations(IReadOnlyList<Guid> ConversationIds) : IRequest<IReadOnlyList<ConversationDto>>;

public sealed record SetConversationHidden(Guid ConversationId, bool Hidden) : IRequest<ConversationDto>;

/// <summary>Mutes notifications until <c>Until</c>, or with no end when it is null; <c>Muted</c> false unmutes.</summary>
public sealed record SetConversationMuted(Guid ConversationId, bool Muted, DateTimeOffset? Until) : IRequest<ConversationDto>;

public sealed record MarkConversationUnread(Guid ConversationId) : IRequest<ConversationDto>;

/// <summary>Removes a one-on-one chat's history for the caller only (T-478): "removes a one-on-one chat from your list and search",
/// and the other person still sees it (support.microsoft.com/en-us/teams/chat/hide-a-chat-remove-chat-history-or-leave-a-chat-thread-in-microsoft-teams,
/// read 2026-12-14). The caller's window then starts after the last message: a new message brings the chat back with only what
/// comes from then on.</summary>
public sealed record RemoveConversationHistory(Guid ConversationId) : IRequest<ConversationDto>;

public static class ChatListLimits
{
    /// <summary>BlueChat's own bound on pinned chats per person; Microsoft documents no number.</summary>
    public const int MaxPinned = 100;
}

public sealed class SetConversationPinnedValidator : AbstractValidator<SetConversationPinned>
{
    public SetConversationPinnedValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

public sealed class ReorderPinnedConversationsValidator : AbstractValidator<ReorderPinnedConversations>
{
    public ReorderPinnedConversationsValidator() =>
        RuleFor(request => request.ConversationIds).NotNull()
            .Must(ids => ids.Count <= ChatListLimits.MaxPinned && ids.Distinct().Count() == ids.Count && ids.All(id => id != Guid.Empty))
            .WithErrorCode("pins_invalid");
}

public sealed class SetConversationHiddenValidator : AbstractValidator<SetConversationHidden>
{
    public SetConversationHiddenValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

public sealed class SetConversationMutedValidator : AbstractValidator<SetConversationMuted>
{
    public SetConversationMutedValidator(TimeProvider clock)
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.Until).Must(until => until > clock.GetUtcNow()).When(request => request.Muted && request.Until is not null)
            .WithErrorCode("mute_until_invalid");
        RuleFor(request => request.Until).Null().When(request => !request.Muted).WithErrorCode("mute_until_invalid");
    }
}

public sealed class MarkConversationUnreadValidator : AbstractValidator<MarkConversationUnread>
{
    public MarkConversationUnreadValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

public sealed class SetConversationPinnedHandler(BlueChatDbContext db, ICurrentUser currentUser, ChatListEvents events)
    : IRequestHandler<SetConversationPinned, ConversationDto>
{
    public async Task<ConversationDto> Handle(SetConversationPinned request, CancellationToken ct)
    {
        // Pins of one person are numbered and limited one change at a time.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "pins", ct);
        var (conversation, member) = await ChatListEvents.RequireMembershipAsync(db, currentUser, request.ConversationId, ct);
        if (request.Pinned == member.PinnedOrder.HasValue)
        {
            return GetOrCreateSelfConversationHandler.ToDto(conversation, member);
        }

        if (request.Pinned)
        {
            var pinned = await db.ConversationMembers.Where(item => item.UserId == currentUser.UserId && item.PinnedOrder != null)
                .Select(item => item.PinnedOrder!.Value).ToListAsync(ct);
            if (pinned.Count >= ChatListLimits.MaxPinned)
            {
                throw AppException.BadRequest("pins_full");
            }

            member.PinnedOrder = pinned.Count == 0 ? 0 : pinned.Max() + 1;
        }
        else
        {
            member.PinnedOrder = null;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await events.PublishAsync(request.ConversationId, ct);
        return GetOrCreateSelfConversationHandler.ToDto(conversation, member);
    }
}

public sealed class ReorderPinnedConversationsHandler(BlueChatDbContext db, ICurrentUser currentUser, IMediator mediator,
    ChatListEvents events) : IRequestHandler<ReorderPinnedConversations, IReadOnlyList<ConversationDto>>
{
    public async Task<IReadOnlyList<ConversationDto>> Handle(ReorderPinnedConversations request, CancellationToken ct)
    {
        // Same lock as pinning, so a pin made meanwhile cannot get an order number this reorder also hands out.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await UserLock.AcquireAsync(db, currentUser.TenantId, currentUser.UserId, "pins", ct);
        var pinned = await db.ConversationMembers.Where(item => item.UserId == currentUser.UserId && item.PinnedOrder != null)
            .OrderBy(item => item.PinnedOrder).ToListAsync(ct);
        // The list shows only pins that are not hidden, so the client may send just those; hidden pins keep their relative
        // order after them.
        var visible = pinned.Where(item => !item.Hidden).Select(item => item.ConversationId).ToHashSet();
        var all = pinned.Select(item => item.ConversationId).ToHashSet();
        var requested = request.ConversationIds.ToHashSet();
        if (requested.Count != request.ConversationIds.Count || !(requested.SetEquals(all) || requested.SetEquals(visible)))
        {
            throw AppException.Conflict("pins_changed");
        }

        var order = request.ConversationIds.Concat(pinned.Select(item => item.ConversationId).Where(id => !requested.Contains(id))).ToList();
        for (var index = 0; index < order.Count; index++)
        {
            pinned.Single(item => item.ConversationId == order[index]).PinnedOrder = index;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await events.PublishAsync(null, ct);
        return await mediator.Send(new GetMyConversations(), ct);
    }
}

public sealed class SetConversationHiddenHandler(BlueChatDbContext db, ICurrentUser currentUser, ChatListEvents events)
    : IRequestHandler<SetConversationHidden, ConversationDto>
{
    public async Task<ConversationDto> Handle(SetConversationHidden request, CancellationToken ct)
    {
        var (conversation, member) = await ChatListEvents.RequireMembershipAsync(db, currentUser, request.ConversationId, ct);
        if (member.Hidden != request.Hidden)
        {
            member.Hidden = request.Hidden;
            await db.SaveChangesAsync(ct);
            await events.PublishAsync(request.ConversationId, ct);
        }

        return GetOrCreateSelfConversationHandler.ToDto(conversation, member);
    }
}

public sealed class SetConversationMutedHandler(BlueChatDbContext db, ICurrentUser currentUser, ChatListEvents events)
    : IRequestHandler<SetConversationMuted, ConversationDto>
{
    public async Task<ConversationDto> Handle(SetConversationMuted request, CancellationToken ct)
    {
        var (conversation, member) = await ChatListEvents.RequireMembershipAsync(db, currentUser, request.ConversationId, ct);
        member.MutedUntil = request.Muted ? request.Until?.ToUniversalTime() ?? DateTimeOffset.MaxValue : null;
        await db.SaveChangesAsync(ct);
        await events.PublishAsync(request.ConversationId, ct);
        return GetOrCreateSelfConversationHandler.ToDto(conversation, member);
    }
}

public sealed class RemoveConversationHistoryHandler(BlueChatDbContext db, ICurrentUser currentUser, ChatListEvents events,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies)
    : IRequestHandler<RemoveConversationHistory, ConversationDto>
{
    public async Task<ConversationDto> Handle(RemoveConversationHistory request, CancellationToken ct)
    {
        var (conversation, member) = await ChatListEvents.RequireMembershipAsync(db, currentUser, request.ConversationId, ct);
        if (conversation.Type != ConversationType.OneOnOne || member.LeftAt is not null)
        {
            throw AppException.BadRequest("chat_history_remove_invalid");
        }

        // The messaging policy may keep people from deleting chats for themselves (T-629).
        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowUserDeleteChat)
        {
            throw AppException.Forbidden("chat_delete_disabled");
        }

        // Everything sent so far leaves my window; read up to it, so nothing counts as unread.
        var last = conversation.NextSequence - 1;
        member.HistoryFromSequence = Math.Max(member.HistoryFromSequence, last + 1);
        member.LastReadSequence = Math.Max(member.LastReadSequence, last);
        member.MarkedUnread = false;
        member.Hidden = true;
        member.PinnedOrder = null;
        await db.SaveChangesAsync(ct);
        await events.PublishAsync(request.ConversationId, ct);
        return GetOrCreateSelfConversationHandler.ToDto(conversation, member);
    }
}

public sealed class MarkConversationUnreadHandler(BlueChatDbContext db, ICurrentUser currentUser, ChatListEvents events)
    : IRequestHandler<MarkConversationUnread, ConversationDto>
{
    public async Task<ConversationDto> Handle(MarkConversationUnread request, CancellationToken ct)
    {
        var (conversation, member) = await ChatListEvents.RequireMembershipAsync(db, currentUser, request.ConversationId, ct);
        if (!member.MarkedUnread)
        {
            member.MarkedUnread = true;
            await db.SaveChangesAsync(ct);
            await events.PublishAsync(request.ConversationId, ct);
        }

        return GetOrCreateSelfConversationHandler.ToDto(conversation, member);
    }
}

/// <summary>Tells the caller's other sessions that their chat list changed, so every device shows the same state.</summary>
public sealed class ChatListEvents(ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock)
{
    public Task PublishAsync(Guid? conversationId, CancellationToken ct) =>
        events.PublishAsync(new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, currentUser.UserId, "chat.list.changed",
            JsonSerializer.SerializeToElement(new { conversationId }), clock.GetUtcNow()), ct);

    /// <summary>List state belongs to any membership row, including chats the caller has left.</summary>
    internal static async Task<(Conversation Conversation, ConversationMember Member)> RequireMembershipAsync(BlueChatDbContext db,
        ICurrentUser currentUser, Guid conversationId, CancellationToken ct)
    {
        var member = await db.ConversationMembers.FirstOrDefaultAsync(item => item.ConversationId == conversationId
            && item.UserId == currentUser.UserId, ct) ?? throw AppException.NotFound("conversation_not_found");
        var conversation = await db.Conversations.AsNoTracking().SingleAsync(item => item.Id == conversationId, ct);
        return (conversation, member);
    }
}
