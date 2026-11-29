using System.Text.Json;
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

/// <summary>The message pinned for everyone in a chat (T-026) and who pinned it.</summary>
public sealed record PinnedMessageDto(MessageDto Message, Guid PinnedBy, DateTimeOffset PinnedAt);

public sealed record GetPinnedMessage(Guid ConversationId) : IRequest<PinnedMessageDto?>;

/// <summary>Pins <c>MessageId</c> for everyone, replacing any pinned message; null unpins.</summary>
public sealed record SetPinnedMessage(Guid ConversationId, Guid? MessageId) : IRequest<PinnedMessageDto?>;

/// <summary>A message the caller saved (T-027), in its current state.</summary>
public sealed record SavedMessageDto(Guid ConversationId, DateTimeOffset SavedAt, MessageDto Message);

public sealed record GetSavedMessages(DateTimeOffset? Before, int Limit = 50) : IRequest<IReadOnlyList<SavedMessageDto>>;

public sealed record SetMessageSaved(Guid ConversationId, Guid MessageId, bool Saved) : IRequest;

public sealed class GetPinnedMessageValidator : AbstractValidator<GetPinnedMessage>
{
    public GetPinnedMessageValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

public sealed class SetPinnedMessageValidator : AbstractValidator<SetPinnedMessage>
{
    public SetPinnedMessageValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.MessageId).Must(id => id != Guid.Empty).When(request => request.MessageId is not null);
    }
}

public sealed class GetSavedMessagesValidator : AbstractValidator<GetSavedMessages>
{
    public GetSavedMessagesValidator() => RuleFor(request => request.Limit).InclusiveBetween(1, 100);
}

public sealed class SetMessageSavedValidator : AbstractValidator<SetMessageSaved>
{
    public SetMessageSavedValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.MessageId).NotEmpty();
    }
}

public sealed class GetPinnedMessageHandler(BlueChatDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetPinnedMessage, PinnedMessageDto?>
{
    public async Task<PinnedMessageDto?> Handle(GetPinnedMessage request, CancellationToken ct)
    {
        var member = await MessageAccess.RequireReaderAsync(db, currentUser, request.ConversationId, ct);
        return await MessageAccess.PinnedAsync(db, member, request.ConversationId, ct);
    }
}

/// <summary>Microsoft: "Anyone in a chat, except guests, can unpin any pinned message or replace it with a different
/// message"; "Only one message can be pinned at a time"
/// (support.microsoft.com/en-gb/teams/chat/pin-a-chat-message-to-the-top-of-a-chat-in-microsoft-teams, read 2026-11-29).</summary>
public sealed class SetPinnedMessageHandler(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock)
    : IRequestHandler<SetPinnedMessage, PinnedMessageDto?>
{
    public async Task<PinnedMessageDto?> Handle(SetPinnedMessage request, CancellationToken ct)
    {
        var member = await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(item => item.ConversationId == request.ConversationId
            && item.UserId == currentUser.UserId && item.LeftAt == null, ct) ?? throw AppException.NotFound("conversation_not_found");
        if (member.Role == ConversationMemberRole.Guest)
        {
            throw AppException.Forbidden();
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // Serialises pin changes of this chat so the one-pin rule never meets a unique-index race.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id FROM chat.conversations WHERE id = {request.ConversationId} AND tenant_id = {currentUser.TenantId} FOR UPDATE", ct);
            if (request.MessageId is { } messageId && !await db.Messages.AnyAsync(message => message.Id == messageId
                    && message.ConversationId == request.ConversationId && message.Sequence >= member.HistoryFromSequence
                    && message.Kind == MessageKind.Text && message.DeletedAt == null, ct))
            {
                throw AppException.BadRequest("pin_target_invalid");
            }

            var current = await db.Pins.FirstOrDefaultAsync(pin => pin.ConversationId == request.ConversationId, ct);
            if (current?.MessageId == request.MessageId)
            {
                await transaction.RollbackAsync(ct);
                return await MessageAccess.PinnedAsync(db, member, request.ConversationId, ct);
            }

            if (current is not null)
            {
                current.DeletedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
            }

            if (request.MessageId is { } pinned)
            {
                db.Pins.Add(new MessagePin { ConversationId = request.ConversationId, MessageId = pinned });
                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }

        var result = await MessageAccess.PinnedAsync(db, member, request.ConversationId, ct);
        var recipients = await db.ConversationMembers.AsNoTracking().Where(item => item.ConversationId == request.ConversationId
                && item.LeftAt == null)
            .Select(item => item.UserId).ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { conversationId = request.ConversationId, messageId = request.MessageId });
        foreach (var recipient in recipients)
        {
            await events.PublishAsync(new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, recipient, "chat.pin.changed",
                payload, clock.GetUtcNow()), ct);
        }

        return result;
    }
}

public sealed class GetSavedMessagesHandler(BlueChatDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetSavedMessages, IReadOnlyList<SavedMessageDto>>
{
    public async Task<IReadOnlyList<SavedMessageDto>> Handle(GetSavedMessages request, CancellationToken ct)
    {
        var before = request.Before?.ToUniversalTime();
        // Only messages the caller may still read: the membership window applies even after leaving.
        var rows = await (
            from saved in db.SavedMessages
            join message in db.Messages on saved.MessageId equals message.Id
            join member in db.ConversationMembers on message.ConversationId equals member.ConversationId
            where saved.UserId == currentUser.UserId && member.UserId == currentUser.UserId
                && message.Sequence >= member.HistoryFromSequence
                && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence)
                && (before == null || saved.CreatedAt < before)
            orderby saved.CreatedAt descending, saved.Id descending
            select new { saved.CreatedAt, Message = message, From = member.HistoryFromSequence, To = member.HistoryToSequence })
            .Take(request.Limit).ToListAsync(ct);
        var windows = rows.GroupBy(row => row.Message.ConversationId)
            .ToDictionary(group => group.Key, group => new MessageViews.ReadWindow(group.First().From, group.First().To));
        var views = await MessageViews.LoadAsync(db, rows.Select(row => row.Message).ToList(), ct, windows);
        return rows.Select((row, index) => new SavedMessageDto(row.Message.ConversationId, row.CreatedAt,
            SendMessageHandler.ToDto(views[index]))).ToList();
    }
}

public sealed class SetMessageSavedHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<SetMessageSaved>
{
    public async Task Handle(SetMessageSaved request, CancellationToken ct)
    {
        var member = await MessageAccess.RequireReaderAsync(db, currentUser, request.ConversationId, ct);
        var existing = await db.SavedMessages.FirstOrDefaultAsync(saved => saved.UserId == currentUser.UserId
            && saved.MessageId == request.MessageId, ct);
        if (!request.Saved)
        {
            if (existing is not null)
            {
                existing.DeletedAt = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
            }

            return;
        }

        if (existing is not null)
        {
            return;
        }

        var readable = await db.Messages.AnyAsync(message => message.Id == request.MessageId
            && message.ConversationId == request.ConversationId && message.Kind == MessageKind.Text && message.DeletedAt == null
            && message.Sequence >= member.HistoryFromSequence
            && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence), ct);
        if (!readable)
        {
            throw AppException.NotFound("message_not_found");
        }

        db.SavedMessages.Add(new SavedMessage { UserId = currentUser.UserId, ConversationId = request.ConversationId, MessageId = request.MessageId });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            // Saved twice at once from two devices: one row is enough.
        }
    }
}

internal static class MessageAccess
{
    /// <summary>Any membership row, including a chat the caller left; readers see only their window.</summary>
    public static async Task<ConversationMember> RequireReaderAsync(BlueChatDbContext db, ICurrentUser currentUser, Guid conversationId,
        CancellationToken ct) =>
        await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(member => member.ConversationId == conversationId
            && member.UserId == currentUser.UserId, ct) ?? throw AppException.NotFound("conversation_not_found");

    public static Dictionary<Guid, MessageViews.ReadWindow> Window(ConversationMember member) =>
        new() { [member.ConversationId] = MessageViews.ReadWindow.Of(member) };

    public static async Task<PinnedMessageDto?> PinnedAsync(BlueChatDbContext db, ConversationMember member, Guid conversationId,
        CancellationToken ct)
    {
        var pin = await db.Pins.AsNoTracking().FirstOrDefaultAsync(item => item.ConversationId == conversationId, ct);
        if (pin is null)
        {
            return null;
        }

        var message = await db.Messages.AsNoTracking().FirstOrDefaultAsync(item => item.Id == pin.MessageId
            && item.Sequence >= member.HistoryFromSequence
            && (member.HistoryToSequence == null || item.Sequence <= member.HistoryToSequence), ct);
        if (message is null)
        {
            return null;
        }

        var view = (await MessageViews.LoadAsync(db, [message], ct, Window(member)))[0];
        return new PinnedMessageDto(SendMessageHandler.ToDto(view), pin.CreatedBy ?? Guid.Empty, pin.CreatedAt);
    }
}
