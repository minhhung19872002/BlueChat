using System.Text.Json;
using BlueChat.Application.Features.Me;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>Read receipts of a chat for the caller (T-037). <c>SeenUpTo</c>: every other member has read the caller's
/// messages up to this sequence. Null with <c>Available</c> false when receipts do not apply: the caller or another
/// member has them off, the chat has more than 20 people, or it is a self chat.</summary>
public sealed record ReadReceiptsDto(bool Available, long? SeenUpTo);

public sealed record GetReadReceipts(Guid ConversationId) : IRequest<ReadReceiptsDto>;

/// <summary>Who has read one of the caller's own messages ("Read by").</summary>
public sealed record GetReadBy(Guid ConversationId, Guid MessageId) : IRequest<IReadOnlyList<Guid>>;

public sealed class GetReadReceiptsValidator : AbstractValidator<GetReadReceipts>
{
    public GetReadReceiptsValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

public sealed class GetReadByValidator : AbstractValidator<GetReadBy>
{
    public GetReadByValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.MessageId).NotEmpty();
    }
}

public sealed class GetReadReceiptsHandler(ReadReceipts receipts, ICurrentUser currentUser) : IRequestHandler<GetReadReceipts, ReadReceiptsDto>
{
    public async Task<ReadReceiptsDto> Handle(GetReadReceipts request, CancellationToken ct)
    {
        var others = await receipts.OthersIfAvailableAsync(request.ConversationId, currentUser.UserId, ct);
        return others is null ? new ReadReceiptsDto(false, null) : new ReadReceiptsDto(true, others.Min(member => member.VisibleReadSequence));
    }
}

public sealed class GetReadByHandler(ReadReceipts receipts, BlueChatDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetReadBy, IReadOnlyList<Guid>>
{
    public async Task<IReadOnlyList<Guid>> Handle(GetReadBy request, CancellationToken ct)
    {
        var message = await db.Messages.AsNoTracking().FirstOrDefaultAsync(item => item.Id == request.MessageId
            && item.ConversationId == request.ConversationId, ct);
        if (message is null || message.SenderId != currentUser.UserId)
        {
            throw AppException.NotFound("message_not_found");
        }

        var others = await receipts.OthersIfAvailableAsync(request.ConversationId, currentUser.UserId, ct);
        return others is null ? [] : others.Where(member => member.VisibleReadSequence >= message.Sequence)
            .OrderBy(member => member.UserId).Select(member => member.UserId).ToList();
    }
}

/// <summary>Microsoft: "everyone must have read receipts turned on"; "Read by" in group chats of "20 people or fewer"
/// (support.microsoft.com/en-us/teams/chat/use-read-receipts-for-messages-in-microsoft-teams, read 2026-11-29).</summary>
public sealed class ReadReceipts(BlueChatDbContext db, IPolicyResolver policies, ICurrentUser currentUser, IUserEventPublisher events,
    TimeProvider clock, BlueChat.Infrastructure.Chat.ISenderMask senderMask)
{
    public const int MaxMembers = 20;

    /// <summary>The other active members, when receipts apply to this chat for <paramref name="userId"/>; otherwise null.
    /// Callers that are not members get 404.</summary>
    public async Task<IReadOnlyList<ConversationMember>?> OthersIfAvailableAsync(Guid conversationId, Guid userId, CancellationToken ct)
    {
        var conversation = await db.Conversations.AsNoTracking().FirstOrDefaultAsync(item => item.Id == conversationId, ct);
        var members = conversation is null ? [] : await db.ConversationMembers.AsNoTracking()
            .Where(member => member.ConversationId == conversationId && member.LeftAt == null).ToListAsync(ct);
        if (members.All(member => member.UserId != userId))
        {
            throw AppException.NotFound("conversation_not_found");
        }

        var others = members.Where(member => member.UserId != userId).ToList();
        if (conversation!.Type == ConversationType.Self || others.Count == 0 || members.Count > MaxMembers)
        {
            return null;
        }

        foreach (var member in members)
        {
            if (!await EnabledAsync(member.UserId, ct))
            {
                return null;
            }
        }

        return others;
    }

    /// <summary>The policy decides, or leaves it to the person's own setting (on by default).</summary>
    public async Task<bool> EnabledAsync(Guid userId, CancellationToken ct)
    {
        switch ((await policies.MessagingAsync(userId, ct)).ReadReceipts)
        {
            case ReadReceiptsMode.OnForEveryone:
                return true;
            case ReadReceiptsMode.OffForEveryone:
                return false;
            default:
                var json = await db.UserSettings.AsNoTracking().Where(settings => settings.UserId == userId)
                    .Select(settings => settings.Settings).FirstOrDefaultAsync(ct);
                return json is null || JsonSerializer.Deserialize<UserSettingsDto>(json, UserSettingsDto.Json)!.ReadReceiptsEnabled;
        }
    }

    /// <summary>After the caller's read position moved: tells the other members, only when receipts apply, so that a
    /// person with receipts off never reveals what they read.</summary>
    public async Task PublishReadAsync(Guid conversationId, long sequence, CancellationToken ct)
    {
        var others = await OthersIfAvailableAsync(conversationId, currentUser.UserId, ct);
        if (others is null)
        {
            return;
        }

        // An attendee whose name is hidden (T-508) reads as their stand-in to other attendees.
        var seenAs = await senderMask.ForAsync(conversationId, currentUser.UserId, ct);
        var now = clock.GetUtcNow();
        await events.PublishManyAsync(others.Select(member => new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, member.UserId, "chat.read",
            JsonSerializer.SerializeToElement(new { conversationId, userId = seenAs?.Invoke(member.UserId) ?? currentUser.UserId, sequence }), now)).ToList(), ct);
    }
}
