using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Persistence;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>
/// An organisation's application reading chats as the organisation (role Chat.Messages.Read.All; T-215, docs/00 D89), so that the chats its
/// notifications and message lists name can be resolved. Microsoft Graph (read 2026-12-13): "List chats" <c>GET /users/{id}/chats</c>
/// (learn.microsoft.com/graph/api/chat-list, application Chat.ReadBasic.All/Chat.Read.All), "Get chat" <c>GET /chats/{id}</c>
/// (chat-get) and "List members of a chat" <c>GET /chats/{id}/members</c> (chat-list-members, application ChatMember.Read.All). A chat is
/// returned as chat creation returns it: type, topic, creation time and present members.
/// Channel posts are not chats; a person's own "just me" chat is listed like any other.
/// </summary>
public sealed record GetOrganisationUserChats(Guid UserId) : IRequest<IReadOnlyList<OrganisationChatDto>>;

public sealed record GetOrganisationChat(Guid ChatId) : IRequest<OrganisationChatDto>;

public sealed record GetOrganisationChatMembers(Guid ChatId) : IRequest<IReadOnlyList<ConversationMemberDto>>;

internal static class OrganisationChatRules
{
    public static IQueryable<Conversation> Chats(BlueChatDbContext db) =>
        db.Conversations.AsNoTracking().Where(c => c.Type != ConversationType.ChannelThread);

    /// <summary>The chats with their present members, as chat creation returns them.</summary>
    public static async Task<IReadOnlyList<OrganisationChatDto>> WithMembersAsync(BlueChatDbContext db, IReadOnlyList<Conversation> chats,
        CancellationToken ct)
    {
        var ids = chats.Select(c => c.Id).ToList();
        var members = (await (from m in db.ConversationMembers.AsNoTracking()
                              join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                              where ids.Contains(m.ConversationId) && m.LeftAt == null
                              orderby u.DisplayName, u.Id
                              select new { m.ConversationId, Member = new OrganisationChatMemberDto(u.Id, u.DisplayName, m.Role) }).ToListAsync(ct))
            .ToLookup(x => x.ConversationId, x => x.Member);
        return chats.Select(c => new OrganisationChatDto(c.Id, c.Type, c.Title, c.CreatedAt, members[c.Id].ToList())).ToList();
    }
}

public sealed class GetOrganisationUserChatsHandler(BlueChatDbContext db) : IRequestHandler<GetOrganisationUserChats, IReadOnlyList<OrganisationChatDto>>
{
    public async Task<IReadOnlyList<OrganisationChatDto>> Handle(GetOrganisationUserChats request, CancellationToken ct)
    {
        await MessagePaging.RequirePersonAsync(db, request.UserId, ct);
        var chats = await (
            from member in db.ConversationMembers.AsNoTracking()
            join chat in OrganisationChatRules.Chats(db) on member.ConversationId equals chat.Id
            where member.UserId == request.UserId && member.LeftAt == null
            orderby chat.LastMessageAt descending, chat.Id
            select chat).ToListAsync(ct);
        return await OrganisationChatRules.WithMembersAsync(db, chats, ct);
    }
}

public sealed class GetOrganisationChatHandler(BlueChatDbContext db) : IRequestHandler<GetOrganisationChat, OrganisationChatDto>
{
    public async Task<OrganisationChatDto> Handle(GetOrganisationChat request, CancellationToken ct)
    {
        var chat = await OrganisationChatRules.Chats(db).FirstOrDefaultAsync(c => c.Id == request.ChatId, ct)
            ?? throw AppException.NotFound("conversation_not_found");
        return (await OrganisationChatRules.WithMembersAsync(db, [chat], ct))[0];
    }
}

public sealed class GetOrganisationChatMembersHandler(BlueChatDbContext db)
    : IRequestHandler<GetOrganisationChatMembers, IReadOnlyList<ConversationMemberDto>>
{
    public async Task<IReadOnlyList<ConversationMemberDto>> Handle(GetOrganisationChatMembers request, CancellationToken ct)
    {
        if (!await OrganisationChatRules.Chats(db).AnyAsync(c => c.Id == request.ChatId, ct))
        {
            throw AppException.NotFound("conversation_not_found");
        }

        return await (
            from member in db.ConversationMembers.AsNoTracking()
            join user in db.Users.AsNoTracking() on member.UserId equals user.Id
            where member.ConversationId == request.ChatId && member.LeftAt == null
            orderby user.DisplayName, user.Id
            select new ConversationMemberDto(user.Id, user.DisplayName, user.Email, member.Role, user.IsGuest)).ToListAsync(ct);
    }
}
