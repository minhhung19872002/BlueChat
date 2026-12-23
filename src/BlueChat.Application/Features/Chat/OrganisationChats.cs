using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>A chat as an organisation's application sees it: no member's own state (read position, pins, muting).</summary>
public sealed record OrganisationChatDto(Guid Id, ConversationType ChatType, string? Topic, DateTimeOffset CreatedAt, IReadOnlyList<OrganisationChatMemberDto> Members);

public sealed record OrganisationChatMemberDto(Guid UserId, string DisplayName, ConversationMemberRole Role);

/// <summary>
/// Graph's <c>POST /chats</c> with the application permission Chat.Create (learn.microsoft.com/graph/api/chat-post, updated 2025-12-03, read
/// 2026-12-13), BlueChat role <c>Chat.Create.All</c> (T-215, docs/00 D89): "Every user who will participate in the chat … must be specified";
/// "Only one one-on-one chat can exist between two members. If a one-on-one chat already exists, this operation returns the existing chat";
/// a title only for a group chat. The application is not a member. Members are people of the organisation (guests join as guests).
/// </summary>
public sealed record CreateOrganisationChat(ConversationType ChatType, string? Topic, IReadOnlyList<Guid> Members) : IRequest<OrganisationChatDto>;

public sealed class CreateOrganisationChatValidator : AbstractValidator<CreateOrganisationChat>
{
    public CreateOrganisationChatValidator()
    {
        RuleFor(r => r.ChatType).Must(t => t is ConversationType.OneOnOne or ConversationType.Group);
        RuleFor(r => r.Members).NotNull();
        RuleFor(r => r.Topic).MaximumLength(200);
    }
}

public sealed class CreateOrganisationChatHandler(BlueChatDbContext db,
    BlueChat.Infrastructure.Compliance.InformationBarriers barriers, TimeProvider clock)
    : IRequestHandler<CreateOrganisationChat, OrganisationChatDto>
{
    public async Task<OrganisationChatDto> Handle(CreateOrganisationChat request, CancellationToken ct)
    {
        var ids = request.Members.Distinct().ToArray();
        var oneOnOne = request.ChatType == ConversationType.OneOnOne;
        if (ids.Length != request.Members.Count || ids.Contains(Guid.Empty)
            || (oneOnOne ? ids.Length != 2 : ids.Length < 3 || ids.Length > ChatLimits.MaxGroupChatMembers))
        {
            throw AppException.BadRequest("group_members_invalid");
        }

        // Graph: "The chat title can be provided only if the chat is of group type"; without one a group chat is named after its people (T-938).
        var topic = request.Topic?.Trim();
        if (oneOnOne && !string.IsNullOrEmpty(topic))
        {
            throw AppException.BadRequest("chat_topic_invalid");
        }

        var people = await db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id) && u.Status == UserStatus.Active && u.ExternalTenantId == null && u.BotId == null && u.ApplicationClientId == null)
            .Select(u => new { u.Id, u.IsGuest }).ToListAsync(ct);
        if (people.Count != ids.Length)
        {
            throw AppException.NotFound("user_not_found");
        }

        Conversation conversation;
        if (oneOnOne)
        {
            var (first, second) = string.CompareOrdinal(ids[0].ToString("N"), ids[1].ToString("N")) < 0 ? (ids[0], ids[1]) : (ids[1], ids[0]);
            if (await FindDirectAsync(first, second, ct) is { } existing)
            {
                return await ToDtoAsync(existing, ct);
            }

            if (await barriers.AnyBlockedAsync(ids, ct))
            {
                throw AppException.Forbidden("barrier_blocked");
            }

            conversation = new Conversation { Type = ConversationType.OneOnOne, DirectUserOneId = first, DirectUserTwoId = second };
        }
        else
        {
            if (await barriers.AnyBlockedAsync(ids, ct))
            {
                throw AppException.Forbidden("barrier_blocked");
            }

            conversation = new Conversation { Type = ConversationType.Group, Title = string.IsNullOrEmpty(topic) ? null : topic };
        }

        var now = clock.GetUtcNow();
        db.Conversations.Add(conversation);
        foreach (var person in people)
        {
            // Graph's members of a created chat are owners, or guests for guest users.
            db.ConversationMembers.Add(new ConversationMember
            {
                ConversationId = conversation.Id,
                UserId = person.Id,
                Role = person.IsGuest ? ConversationMemberRole.Guest : oneOnOne ? ConversationMemberRole.Member : ConversationMemberRole.Owner,
                JoinedAt = now,
            });
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException exception) when (oneOnOne && IdentityResolver.IsUniqueViolation(exception))
        {
            db.ChangeTracker.Clear();
            var raced = await FindDirectAsync(conversation.DirectUserOneId!.Value, conversation.DirectUserTwoId!.Value, ct);
            if (raced is null)
            {
                throw;
            }

            conversation = raced;
        }

        return await ToDtoAsync(conversation, ct);
    }

    private Task<Conversation?> FindDirectAsync(Guid first, Guid second, CancellationToken ct) =>
        db.Conversations.AsNoTracking().FirstOrDefaultAsync(c => c.Type == ConversationType.OneOnOne && c.DirectUserOneId == first
            && c.DirectUserTwoId == second, ct);

    private async Task<OrganisationChatDto> ToDtoAsync(Conversation conversation, CancellationToken ct)
    {
        var members = await (from m in db.ConversationMembers.AsNoTracking()
                             join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                             where m.ConversationId == conversation.Id && m.LeftAt == null
                             orderby m.JoinedAt, u.DisplayName
                             select new OrganisationChatMemberDto(u.Id, u.DisplayName, m.Role)).ToListAsync(ct);
        return new OrganisationChatDto(conversation.Id, conversation.Type, conversation.Title, conversation.CreatedAt, members);
    }
}
