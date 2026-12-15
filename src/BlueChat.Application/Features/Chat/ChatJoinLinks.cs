using System.Security.Cryptography;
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

/// <summary>
/// Group chat join links (T-642). Set-CsTeamsMessagingPolicy "AllowGroupChatJoinLinks" (updated 2025-11-06, read 2026-12-15): "users in
/// a group chat can create and share join links for other users within the organization to join that chat"; Microsoft Support "Create a
/// new chat in Microsoft Teams for personal use" (read 2026-12-15): "Under More in a group chat, switch Allow join via link on or off",
/// "share the join link". BlueChat's choices where the pages say nothing: any member whose policy allows it switches the link; opening
/// it joins at once, without earlier history; off ends the link, and on again makes a new one.
/// </summary>
public sealed record ChatJoinLinkDto(bool On, string? Token);

public sealed record GetChatJoinLink(Guid ConversationId) : IRequest<ChatJoinLinkDto>;

public sealed record SetChatJoinLink(Guid ConversationId, bool On) : IRequest<ChatJoinLinkDto>;

/// <summary>What the link shows before joining: the chat's name, a few of its people and how many there are.</summary>
public sealed record ChatJoinPreviewDto(Guid ConversationId, string? Title, IReadOnlyList<string> People, int Count, bool Member);

public sealed record PreviewChatJoinLink(string Token) : IRequest<ChatJoinPreviewDto>;

public sealed record JoinChatByLink(string Token) : IRequest<Guid>;

public static class ChatJoinLinkRules
{
    public const int TokenLength = 32;

    public static string NewToken() => RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", TokenLength);

    public static bool IsToken(string? token) => token is { Length: TokenLength } && token.All(char.IsAsciiLetterOrDigit);
}

public sealed class GetChatJoinLinkValidator : AbstractValidator<GetChatJoinLink>
{
    public GetChatJoinLinkValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

public sealed class SetChatJoinLinkValidator : AbstractValidator<SetChatJoinLink>
{
    public SetChatJoinLinkValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

public sealed class PreviewChatJoinLinkValidator : AbstractValidator<PreviewChatJoinLink>
{
    public PreviewChatJoinLinkValidator() => RuleFor(request => request.Token).Must(ChatJoinLinkRules.IsToken).WithErrorCode("join_link_not_found");
}

public sealed class JoinChatByLinkValidator : AbstractValidator<JoinChatByLink>
{
    public JoinChatByLinkValidator() => RuleFor(request => request.Token).Must(ChatJoinLinkRules.IsToken).WithErrorCode("join_link_not_found");
}

public sealed class GetChatJoinLinkHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetChatJoinLink, ChatJoinLinkDto>
{
    public async Task<ChatJoinLinkDto> Handle(GetChatJoinLink request, CancellationToken ct)
    {
        var conversation = await GroupMembership.RequireActiveGroupMemberAsync(db, currentUser, request.ConversationId, ct);
        return new ChatJoinLinkDto(conversation.JoinLinkToken is not null, conversation.JoinLinkToken);
    }
}

public sealed class SetChatJoinLinkHandler(BlueChatDbContext db, ICurrentUser currentUser, IPolicyResolver policies)
    : IRequestHandler<SetChatJoinLink, ChatJoinLinkDto>
{
    public async Task<ChatJoinLinkDto> Handle(SetChatJoinLink request, CancellationToken ct)
    {
        var conversation = await GroupMembership.RequireActiveGroupMemberAsync(db, currentUser, request.ConversationId, ct);
        if (conversation.FederationId is not null || !(await policies.MessagingAsync(currentUser.UserId, ct)).AllowGroupChatJoinLinks
            || await db.Users.AnyAsync(user => user.Id == currentUser.UserId && user.IsGuest, ct))
        {
            throw AppException.Forbidden("chat_join_links_disabled");
        }

        if (request.On != (conversation.JoinLinkToken is not null))
        {
            conversation.JoinLinkToken = request.On ? ChatJoinLinkRules.NewToken() : null;
            await db.SaveChangesAsync(ct);
        }

        return new ChatJoinLinkDto(conversation.JoinLinkToken is not null, conversation.JoinLinkToken);
    }
}

internal static class ChatJoinLinkLookup
{
    /// <summary>The group chat behind a live link, for a person of the organisation (not a guest); otherwise 404.</summary>
    public static async Task<Conversation> RequireAsync(BlueChatDbContext db, ICurrentUser currentUser, string token, bool tracked, CancellationToken ct)
    {
        var conversations = tracked ? db.Conversations : db.Conversations.AsNoTracking();
        var conversation = await conversations.FirstOrDefaultAsync(item => item.JoinLinkToken == token && item.Type == ConversationType.Group, ct);
        var person = await db.Users.AsNoTracking().Where(user => user.Id == currentUser.UserId)
            .Select(user => new { user.IsGuest, user.ExternalTenantId, user.BotId, user.ApplicationClientId }).FirstOrDefaultAsync(ct);
        if (conversation is null || person is null || person.IsGuest || person.ExternalTenantId is not null || person.BotId is not null
            || person.ApplicationClientId is not null)
        {
            throw AppException.NotFound("join_link_not_found");
        }

        return conversation;
    }
}

public sealed class PreviewChatJoinLinkHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<PreviewChatJoinLink, ChatJoinPreviewDto>
{
    public async Task<ChatJoinPreviewDto> Handle(PreviewChatJoinLink request, CancellationToken ct)
    {
        var conversation = await ChatJoinLinkLookup.RequireAsync(db, currentUser, request.Token, tracked: false, ct);
        var people = await db.ConversationMembers.AsNoTracking().Where(member => member.ConversationId == conversation.Id && member.LeftAt == null)
            .Join(db.Users, member => member.UserId, user => user.Id, (member, user) => new { user.Id, user.DisplayName, member.JoinedAt })
            .OrderBy(item => item.JoinedAt).ToListAsync(ct);
        return new ChatJoinPreviewDto(conversation.Id, conversation.Title, people.Take(5).Select(item => item.DisplayName).ToList(), people.Count,
            people.Any(item => item.Id == currentUser.UserId));
    }
}

public sealed class JoinChatByLinkHandler(
    BlueChatDbContext db,
    ICurrentUser currentUser,
    IMessageStore store,
    IPolicyResolver policies,
    BlueChat.Infrastructure.Compliance.InformationBarriers barriers,
    TimeProvider clock,
    ExternalChatRelay relay) : IRequestHandler<JoinChatByLink, Guid>
{
    public async Task<Guid> Handle(JoinChatByLink request, CancellationToken ct)
    {
        var conversation = await ChatJoinLinkLookup.RequireAsync(db, currentUser, request.Token, tracked: false, ct);
        var members = await db.ConversationMembers.Where(m => m.ConversationId == conversation.Id && m.LeftAt == null).Select(m => m.UserId).ToListAsync(ct);
        if (members.Contains(currentUser.UserId))
        {
            return conversation.Id;
        }

        if (!(await policies.MessagingAsync(currentUser.UserId, ct)).AllowUserChat)
        {
            throw AppException.Forbidden("chat_disabled");
        }

        if (await barriers.AnyBlockedAsync([.. members, currentUser.UserId], ct))
        {
            throw AppException.Forbidden("barrier_blocked");
        }

        await store.StoreSystemAsync(conversation.Id, new SystemEvent(SystemEventTypes.MemberJoinedByLink, currentUser.UserId, [currentUser.UserId]),
            async sequence =>
            {
                // After the conversation row is locked: the link may have been turned off meanwhile, or the chat filled up.
                var token = await db.Conversations.Where(item => item.Id == conversation.Id).Select(item => item.JoinLinkToken).FirstAsync(ct);
                if (token != request.Token)
                {
                    throw AppException.NotFound("join_link_not_found");
                }

                var rows = await db.ConversationMembers.Where(member => member.ConversationId == conversation.Id).ToListAsync(ct);
                if (rows.Any(member => member.UserId == currentUser.UserId && member.LeftAt == null))
                {
                    throw AppException.Conflict("already_conversation_member");
                }

                if (rows.Count(member => member.LeftAt == null) + 1 > ChatLimits.MaxGroupChatMembers)
                {
                    throw AppException.BadRequest("group_chat_full");
                }

                var member = rows.FirstOrDefault(row => row.UserId == currentUser.UserId);
                if (member is null)
                {
                    member = new ConversationMember { ConversationId = conversation.Id, UserId = currentUser.UserId };
                    db.ConversationMembers.Add(member);
                }

                member.Role = ConversationMemberRole.Member;
                member.JoinedAt = clock.GetUtcNow();
                member.LeftAt = null;
                member.HistoryToSequence = null;
                member.HistoryFromSequence = sequence; // from the join notice on
                member.LastReadSequence = Math.Max(member.LastReadSequence, sequence);
            }, ct);
        await relay.RosterAsync(conversation.Id, add: [], remove: [], ct);
        return conversation.Id;
    }
}
