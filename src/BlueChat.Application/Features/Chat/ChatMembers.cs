using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>Group chat limits from docs/doi-chieu-teams.md (Z6).</summary>
public static class ChatLimits
{
    /// <summary>People in one group chat, including its creator.</summary>
    public const int MaxGroupChatMembers = 250;

    /// <summary>Unread counts in the chat list stop here, so the list costs the same however much waits; clients show "99+".</summary>
    public const int MaxUnreadCount = 100;

    /// <summary>People added to a group chat in one step.</summary>
    public const int MaxMembersAddedAtOnce = 200;

    /// <summary>Teams removal requires "a group chat of three or more people".</summary>
    public const int MinMembersForRemoval = 3;
}

/// <summary>How much existing history people added to a group chat may read.</summary>
public enum HistoryVisibility
{
    None,
    Days,
    All,
}

public sealed record AddConversationMembers(Guid ConversationId, IReadOnlyList<Guid> UserIds, HistoryVisibility History,
    int? HistoryDays) : IRequest<MessageDto>;

public sealed record RemoveConversationMember(Guid ConversationId, Guid UserId) : IRequest<MessageDto>;

/// <summary><c>RemoveHistory</c> (T-588; Microsoft Support "Hide a chat, remove chat history or leave a chat thread in Microsoft Teams",
/// read 2026-12-15: "Select the check box to confirm that you want to remove chat history from your chat and search lists when you
/// leave"): without it the chat stays in my list to read, as "When you leave a conversation, the chat history stays".</summary>
public sealed record LeaveConversation(Guid ConversationId, bool RemoveHistory = false) : IRequest<MessageDto>;

public sealed record RenameConversation(Guid ConversationId, string Title) : IRequest<MessageDto>;

public sealed class AddConversationMembersValidator : AbstractValidator<AddConversationMembers>
{
    public AddConversationMembersValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.UserIds).NotNull()
            .Must(ids => ids.Count is >= 1 and <= ChatLimits.MaxMembersAddedAtOnce).WithErrorCode("group_members_invalid")
            .Must(ids => ids.All(id => id != Guid.Empty) && ids.Distinct().Count() == ids.Count).WithErrorCode("group_members_invalid");
        RuleFor(request => request.History).IsInEnum().WithErrorCode("history_invalid");
        RuleFor(request => request.HistoryDays).NotNull().InclusiveBetween(1, 365)
            .When(request => request.History == HistoryVisibility.Days).WithErrorCode("history_invalid");
        RuleFor(request => request.HistoryDays).Null()
            .When(request => request.History != HistoryVisibility.Days).WithErrorCode("history_invalid");
    }
}

public sealed class RemoveConversationMemberValidator : AbstractValidator<RemoveConversationMember>
{
    public RemoveConversationMemberValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.UserId).NotEmpty();
    }
}

public sealed class LeaveConversationValidator : AbstractValidator<LeaveConversation>
{
    public LeaveConversationValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

public sealed class RenameConversationValidator : AbstractValidator<RenameConversation>
{
    public RenameConversationValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.Title).NotNull().Must(title => title.Trim().Length <= 200)
            .WithErrorCode("title_invalid");
    }
}

/// <summary>Any active member may add people (Microsoft: "View and add participants" is offered to the chat's members).
/// Added people read history according to <see cref="HistoryVisibility"/>, always including the "added" notice.</summary>
public sealed class AddConversationMembersHandler(
    BlueChatDbContext db,
    ICurrentUser currentUser,
    IMessageStore store,
    BlueChat.Infrastructure.Compliance.InformationBarriers barriers,
    TimeProvider clock,
    ExternalChatRelay relay,
    SupervisedChats supervision,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies) : IRequestHandler<AddConversationMembers, MessageDto>
{
    public async Task<MessageDto> Handle(AddConversationMembers request, CancellationToken ct)
    {
        var conversation = await GroupMembership.RequireActiveGroupMemberAsync(db, currentUser, request.ConversationId, ct);
        var userIds = request.UserIds.ToArray();
        if (userIds.Contains(currentUser.UserId))
        {
            throw AppException.Conflict("already_conversation_member");
        }

        var activeUsers = await db.Users.CountAsync(user => userIds.Contains(user.Id) && user.Status == UserStatus.Active, ct);
        if (activeUsers != userIds.Length)
        {
            throw AppException.NotFound("user_not_found");
        }

        // People of another organisation join only by address, into a chat already linked with theirs (T-239), one organisation per chat.
        var standIns = await db.Users.Where(user => userIds.Contains(user.Id) && user.ExternalTenantId != null).Select(user => user.ExternalTenantId!.Value)
            .Distinct().ToListAsync(ct);
        if (standIns.Count > 0)
        {
            var linked = conversation.FederationId is null ? []
                : await db.ConversationMembers.Where(m => m.ConversationId == conversation.Id)
                    .Join(db.Users, m => m.UserId, u => u.Id, (m, u) => u.ExternalTenantId).Where(t => t != null).Select(t => t!.Value).Distinct().ToListAsync(ct);
            if (conversation.FederationId is null || standIns.Count > 1 || linked.Any(t => t != standIns[0]))
            {
                throw AppException.BadRequest("external_group_one_organisation");
            }

            // Someone met before is added by id: the same rules as by address (T-899, T-900).
            var me = await db.Users.AsNoTracking().Where(u => u.Id == currentUser.UserId).Select(u => new { u.Email }).SingleAsync(ct);
            var mine = await policies.ExternalAccessAsync(currentUser.UserId, ct);
            foreach (var address in await db.Users.Where(u => userIds.Contains(u.Id) && u.ExternalTenantId != null).Select(u => u.Email).ToListAsync(ct))
            {
                if (!mine.Allows(address) || await ExternalBlocklist.BetweenAsync(db, currentUser.TenantId, me.Email, standIns[0], address, ct))
                {
                    throw AppException.Forbidden("external_access_blocked");
                }
            }
        }

        // T-831 (Message Center MC1423114, updated 2026-08-04: with EnableExternalAccessRestrictionsForChatParticipants on, "Users whose External
        // Access Policy has EnableFederationAccess set to False cannot be added to federated group chats with external users").
        if (conversation.FederationId is not null
            && await db.Tenants.AsNoTracking().Select(t => t.ExternalChatParticipantRestrictions).FirstOrDefaultAsync(ct)
            && (standIns.Count > 0 || await db.ConversationMembers.AnyAsync(m => m.ConversationId == conversation.Id && m.LeftAt == null
                && db.Users.Any(u => u.Id == m.UserId && u.ExternalTenantId != null), ct)))
        {
            var ours = await db.Users.Where(u => userIds.Contains(u.Id) && u.ExternalTenantId == null).Select(u => u.Id).ToListAsync(ct);
            var outside = await db.Users.Where(u => u.ExternalTenantId != null && (userIds.Contains(u.Id)
                || db.ConversationMembers.Any(m => m.ConversationId == conversation.Id && m.UserId == u.Id && m.LeftAt == null))).Select(u => u.Email).ToListAsync(ct);
            foreach (var userId in ours)
            {
                var policy = await policies.ExternalAccessAsync(userId, ct);
                if (!outside.All(policy.Allows))
                {
                    throw AppException.Forbidden("external_chat_participant_restricted");
                }
            }
        }

        var members = await db.ConversationMembers.Where(m => m.ConversationId == conversation.Id && m.LeftAt == null).Select(m => m.UserId).ToListAsync(ct);
        if (await barriers.AnyBlockedAsync([.. members, .. userIds], ct))
        {
            throw AppException.Forbidden("barrier_blocked");
        }

        await supervision.RequireMayAddAsync(conversation, currentUser.UserId, members, userIds, ct);

        var cutoff = request.History == HistoryVisibility.Days ? clock.GetUtcNow().AddDays(-request.HistoryDays!.Value) : (DateTimeOffset?)null;
        var stored = await store.StoreSystemAsync(conversation.Id,
            new SystemEvent(SystemEventTypes.MembersAdded, currentUser.UserId, userIds),
            async sequence =>
            {
                // Runs after the conversation row is locked by the sequence allocation, so concurrent membership
                // changes of this conversation are checked one after another.
                var rows = await db.ConversationMembers.Where(member => member.ConversationId == conversation.Id).ToListAsync(ct);
                if (!rows.Any(member => member.UserId == currentUser.UserId && member.LeftAt == null))
                {
                    // Removed while this request waited for the lock.
                    throw AppException.NotFound("conversation_not_found");
                }

                if (rows.Any(member => member.LeftAt == null && userIds.Contains(member.UserId)))
                {
                    throw AppException.Conflict("already_conversation_member");
                }

                if (rows.Count(member => member.LeftAt == null) + userIds.Length > ChatLimits.MaxGroupChatMembers)
                {
                    throw AppException.BadRequest("group_chat_full");
                }

                var historyFrom = await HistoryFromAsync(conversation.Id, request.History, cutoff, sequence, ct);
                var now = clock.GetUtcNow();
                foreach (var userId in userIds)
                {
                    var member = rows.FirstOrDefault(row => row.UserId == userId);
                    if (member is null)
                    {
                        member = new ConversationMember { ConversationId = conversation.Id, UserId = userId };
                        db.ConversationMembers.Add(member);
                    }

                    member.Role = ConversationMemberRole.Member;
                    member.JoinedAt = now;
                    member.LeftAt = null;
                    member.HistoryToSequence = null;
                    member.HistoryFromSequence = historyFrom;
                    // Shared history is not news to the person added; the "added" notice is their only unread message.
                    member.LastReadSequence = Math.Max(member.LastReadSequence, sequence - 1);
                }
            }, ct);
        await relay.RosterAsync(conversation.Id, add: [], remove: [], ct);
        return SendMessageHandler.ToDto(stored);
    }

    private async Task<long> HistoryFromAsync(Guid conversationId, HistoryVisibility history, DateTimeOffset? cutoff,
        long noticeSequence, CancellationToken ct) => history switch
    {
        HistoryVisibility.All => 0,
        HistoryVisibility.None => noticeSequence,
        HistoryVisibility.Days => await db.Messages.Where(message => message.ConversationId == conversationId
                && message.CreatedAt >= cutoff!.Value)
            .OrderBy(message => message.Sequence).Select(message => (long?)message.Sequence).FirstOrDefaultAsync(ct) ?? noticeSequence,
        _ => throw AppException.BadRequest("history_invalid"),
    };
}

/// <summary>Removing someone needs a group chat of at least three people and a messaging policy that allows it. The
/// removed person keeps read access up to and including the removal notice.</summary>
public sealed class RemoveConversationMemberHandler(
    BlueChatDbContext db,
    ICurrentUser currentUser,
    IMessageStore store,
    IPolicyResolver policies,
    TimeProvider clock,
    ExternalChatRelay relay,
    SupervisedChats supervision) : IRequestHandler<RemoveConversationMember, MessageDto>
{
    public async Task<MessageDto> Handle(RemoveConversationMember request, CancellationToken ct)
    {
        if (request.UserId == currentUser.UserId)
        {
            throw AppException.BadRequest("remove_self_invalid");
        }

        var conversation = await GroupMembership.RequireActiveGroupMemberAsync(db, currentUser, request.ConversationId, ct);
        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowRemoveGroupChatMembers)
        {
            throw AppException.Forbidden("policy_denied");
        }

        // Supervisors are not removed from a supervised chat (T-673).
        await supervision.RequireMayGoAsync(conversation, request.UserId,
            await db.ConversationMembers.Where(m => m.ConversationId == conversation.Id && m.LeftAt == null).Select(m => m.UserId).ToListAsync(ct), ct);
        var stored = await store.StoreSystemAsync(conversation.Id,
            new SystemEvent(SystemEventTypes.MemberRemoved, currentUser.UserId, [request.UserId]),
            async sequence =>
            {
                var active = await GroupMembership.ActiveMembersAsync(db, conversation.Id, ct);
                if (active.All(member => member.UserId != currentUser.UserId))
                {
                    throw AppException.NotFound("conversation_not_found");
                }

                var target = active.FirstOrDefault(member => member.UserId == request.UserId)
                    ?? throw AppException.NotFound("conversation_member_not_found");
                if (active.Count < ChatLimits.MinMembersForRemoval)
                {
                    throw AppException.BadRequest("group_too_small_to_remove");
                }

                GroupMembership.End(target, sequence, clock);
            }, ct);
        // Someone of the other organisation removed here: their copy lets them go too (T-239).
        var removed = await db.Users.AsNoTracking().Where(u => u.Id == request.UserId && u.ExternalTenantId != null).Select(u => u.BlueIdUserId).ToListAsync(ct);
        await relay.RosterAsync(conversation.Id, add: [], remove: removed, ct);
        return SendMessageHandler.ToDto(stored);
    }
}

/// <summary>Leaving is for group chats only; one-to-one and self chats cannot be left. Messages stay in the history.</summary>
public sealed class LeaveConversationHandler(BlueChatDbContext db, ICurrentUser currentUser, IMessageStore store, TimeProvider clock, ExternalChatRelay relay,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies, SupervisedChats supervision)
    : IRequestHandler<LeaveConversation, MessageDto>
{
    public async Task<MessageDto> Handle(LeaveConversation request, CancellationToken ct)
    {
        // Removing the history on leaving is deleting the chat for me: the messaging policy may forbid it (T-629).
        if (request.RemoveHistory && !(await policies.MessagingAsync(currentUser.UserId, ct)).AllowUserDeleteChat)
        {
            throw AppException.Forbidden("chat_delete_disabled");
        }

        var conversation = await GroupMembership.RequireActiveGroupMemberAsync(db, currentUser, request.ConversationId, ct,
            notGroupCode: "leave_not_allowed", allowMeeting: true);
        // A meeting's chat can be left by those invited, not by its organiser (T-589; Microsoft Support "Hide a chat, remove chat history or
        // leave a chat thread in Microsoft Teams", read 2026-12-15: "If you're a meeting owner, you can't delete or leave the meeting chat.
        // However, if you're a participant in the meeting chat, you can delete or leave it.").
        if (conversation.Type == ConversationType.Meeting
            && await db.Meetings.AnyAsync(m => m.ConversationId == conversation.Id && m.OrganizerId == currentUser.UserId, ct))
        {
            throw AppException.BadRequest("meeting_chat_organizer_leave");
        }

        // Supervisors stay in a supervised chat (T-673).
        await supervision.RequireMayGoAsync(conversation, currentUser.UserId,
            await db.ConversationMembers.Where(m => m.ConversationId == conversation.Id && m.LeftAt == null).Select(m => m.UserId).ToListAsync(ct), ct);
        var stored = await store.StoreSystemAsync(conversation.Id,
            new SystemEvent(SystemEventTypes.MemberLeft, currentUser.UserId, [currentUser.UserId]),
            async sequence =>
            {
                var member = (await GroupMembership.ActiveMembersAsync(db, conversation.Id, ct))
                    .FirstOrDefault(item => item.UserId == currentUser.UserId) ?? throw AppException.NotFound("conversation_not_found");
                GroupMembership.End(member, sequence, clock);
                if (request.RemoveHistory)
                {
                    // Nothing of it is mine to read or find any more, and it leaves my list.
                    member.HistoryFromSequence = sequence + 1;
                    member.Hidden = true;
                    member.PinnedOrder = null;
                    member.MarkedUnread = false;
                }
            }, ct);
        await relay.RosterAsync(conversation.Id, add: [], remove: [], ct);
        return SendMessageHandler.ToDto(stored);
    }
}

public sealed class RenameConversationHandler(BlueChatDbContext db, ICurrentUser currentUser, IMessageStore store, ExternalChatRelay relay)
    : IRequestHandler<RenameConversation, MessageDto>
{
    public async Task<MessageDto> Handle(RenameConversation request, CancellationToken ct)
    {
        var conversation = await GroupMembership.RequireActiveGroupMemberAsync(db, currentUser, request.ConversationId, ct);
        // Without a name the chat is called after its people again (T-938, T-973).
        var title = request.Title.Trim() is { Length: > 0 } named ? named : null;
        var stored = await store.StoreSystemAsync(conversation.Id,
            new SystemEvent(SystemEventTypes.Renamed, currentUser.UserId, [], title),
            async _ =>
            {
                if ((await GroupMembership.ActiveMembersAsync(db, conversation.Id, ct)).All(member => member.UserId != currentUser.UserId))
                {
                    throw AppException.NotFound("conversation_not_found");
                }

                conversation.Title = title;
            }, ct);
        await relay.RosterAsync(conversation.Id, add: [], remove: [], ct);
        return SendMessageHandler.ToDto(stored);
    }
}

internal static class GroupMembership
{
    /// <summary>Returns the tracked group conversation if the caller is an active member. Non-members get 404 so that
    /// membership is not disclosed.</summary>
    public static async Task<Conversation> RequireActiveGroupMemberAsync(BlueChatDbContext db, ICurrentUser currentUser,
        Guid conversationId, CancellationToken ct, string notGroupCode = "group_members_invalid", bool allowMeeting = false)
    {
        var isMember = await db.ConversationMembers.AnyAsync(member => member.ConversationId == conversationId
            && member.UserId == currentUser.UserId && member.LeftAt == null, ct);
        var conversation = isMember ? await db.Conversations.FirstOrDefaultAsync(item => item.Id == conversationId, ct) : null;
        if (conversation is null)
        {
            throw AppException.NotFound("conversation_not_found");
        }

        if (conversation.Type != ConversationType.Group && !(allowMeeting && conversation.Type == ConversationType.Meeting))
        {
            throw AppException.BadRequest(notGroupCode);
        }

        return conversation;
    }

    /// <summary>Reads the current active members; called inside the locked transaction, so the result is current.</summary>
    public static Task<List<ConversationMember>> ActiveMembersAsync(BlueChatDbContext db, Guid conversationId, CancellationToken ct) =>
        db.ConversationMembers.Where(member => member.ConversationId == conversationId && member.LeftAt == null).ToListAsync(ct);

    public static void End(ConversationMember member, long noticeSequence, TimeProvider clock)
    {
        member.LeftAt = clock.GetUtcNow();
        member.HistoryToSequence = noticeSequence;
    }
}

/// <summary>A person in a chat as other members see them (names come from the BlueID user cache).</summary>
/// <summary><c>External</c>: someone from another organisation through external access (T-239), shown with a trust badge (T-329).</summary>
public sealed record ConversationMemberDto(Guid UserId, string DisplayName, string? Email, ConversationMemberRole Role, bool IsGuest, bool External = false);

/// <summary>The current members of a chat, for names, mention suggestions and the participant list. People who left
/// see the members as they are now, like the rest of the chat they can still read.</summary>
public sealed record GetConversationMembers(Guid ConversationId) : IRequest<IReadOnlyList<ConversationMemberDto>>;

public sealed class GetConversationMembersValidator : AbstractValidator<GetConversationMembers>
{
    public GetConversationMembersValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

/// <summary>The names of people who were in the chat and left or were removed (BUG-096): their messages and the chat's system
/// messages name them, not their ids.</summary>
public sealed record GetFormerConversationMembers(Guid ConversationId) : IRequest<IReadOnlyList<FormerMemberDto>>;

public sealed record FormerMemberDto(Guid UserId, string DisplayName);

public sealed class GetFormerConversationMembersHandler(BlueChatDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetFormerConversationMembers, IReadOnlyList<FormerMemberDto>>
{
    public async Task<IReadOnlyList<FormerMemberDto>> Handle(GetFormerConversationMembers request, CancellationToken ct)
    {
        var me = await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(member => member.ConversationId == request.ConversationId
            && member.UserId == currentUser.UserId, ct) ?? throw AppException.NotFound("conversation_not_found");
        // The same rule as the current members: an audience member learns nothing of the rest of the audience (BUG-079).
        var audience = me.Role == ConversationMemberRole.Audience;
        return await (
            from member in db.ConversationMembers
            join user in db.Users on member.UserId equals user.Id
            where member.ConversationId == request.ConversationId && member.LeftAt != null
                && !db.ConversationMembers.Any(other => other.ConversationId == member.ConversationId && other.UserId == member.UserId && other.LeftAt == null)
                && (!audience || member.Role != ConversationMemberRole.Audience)
            select new FormerMemberDto(user.Id, user.DisplayName)).Distinct().ToListAsync(ct);
    }
}

public sealed class GetConversationMembersHandler(BlueChatDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetConversationMembers, IReadOnlyList<ConversationMemberDto>>
{
    public async Task<IReadOnlyList<ConversationMemberDto>> Handle(GetConversationMembers request, CancellationToken ct)
    {
        var me = await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(member => member.ConversationId == request.ConversationId
            && member.UserId == currentUser.UserId, ct) ?? throw AppException.NotFound("conversation_not_found");
        // An audience member sees the organisers and presenters, and themselves, not the rest of the audience (BUG-079).
        var audience = me.Role == ConversationMemberRole.Audience;
        return await (
            from member in db.ConversationMembers
            join user in db.Users on member.UserId equals user.Id
            where member.ConversationId == request.ConversationId && member.LeftAt == null
                && (!audience || member.Role != ConversationMemberRole.Audience || member.UserId == currentUser.UserId)
            orderby user.DisplayName, user.Id
            select new ConversationMemberDto(user.Id, user.DisplayName, user.Email, member.Role, user.IsGuest, user.ExternalTenantId != null)).ToListAsync(ct);
    }
}
