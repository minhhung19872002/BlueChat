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

/// <summary>The unsent message of the caller in one chat (T-029).</summary>
public sealed record DraftDto(Guid ConversationId, string Text, Guid? ReplyToMessageId, MessageImportance Importance, DateTimeOffset UpdatedAt,
    string? Html);

public sealed record GetMyDrafts : IRequest<IReadOnlyList<DraftDto>>;

/// <summary>Saves the draft; blank text removes it.</summary>
public sealed record SaveDraft(Guid ConversationId, string Text, Guid? ReplyToMessageId, MessageImportance Importance, string? Html = null)
    : IRequest<DraftDto?>;

public sealed class SaveDraftValidator : AbstractValidator<SaveDraft>
{
    public SaveDraftValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.Text).NotNull().MaximumLength(20_000).Must(text => !text.Contains('\0')).WithErrorCode("message_invalid");
        RuleFor(request => request.Importance).IsInEnum().WithErrorCode("message_invalid");
        // Kept as typed for the editor to reopen; it is sanitised only when it becomes a message.
        RuleFor(request => request.Html).MaximumLength(BlueChat.Infrastructure.Chat.MessageContent.MaxHtmlLength)
            .Must(html => html is null || !html.Contains('\0')).WithErrorCode("message_invalid");
    }
}

public sealed class GetMyDraftsHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<GetMyDrafts, IReadOnlyList<DraftDto>>
{
    public async Task<IReadOnlyList<DraftDto>> Handle(GetMyDrafts request, CancellationToken ct)
    {
        var rows = await (
            from draft in db.Drafts
            join member in db.ConversationMembers on draft.ConversationId equals member.ConversationId
            where draft.UserId == currentUser.UserId && member.UserId == currentUser.UserId && member.LeftAt == null
            orderby draft.UpdatedAt descending
            select draft).ToListAsync(ct);
        return rows.Select(Drafts.ToDto).ToList();
    }
}

/// <summary>Saves per chat so the draft follows the person to every device; announced as <c>chat.draft.changed</c> to
/// the caller's other sessions.</summary>
public sealed class SaveDraftHandler(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock)
    : IRequestHandler<SaveDraft, DraftDto?>
{
    public async Task<DraftDto?> Handle(SaveDraft request, CancellationToken ct)
    {
        var isMember = await db.ConversationMembers.AnyAsync(member => member.ConversationId == request.ConversationId
            && member.UserId == currentUser.UserId && member.LeftAt == null, ct);
        if (!isMember)
        {
            throw AppException.NotFound("conversation_not_found");
        }

        var draft = await db.Drafts.FirstOrDefaultAsync(item => item.UserId == currentUser.UserId && item.ConversationId == request.ConversationId, ct);
        var blank = string.IsNullOrWhiteSpace(request.Text);
        if (blank)
        {
            if (draft is null)
            {
                return null;
            }

            draft.DeletedAt = clock.GetUtcNow();
        }
        else
        {
            if (draft is null)
            {
                draft = new Draft { UserId = currentUser.UserId, ConversationId = request.ConversationId };
                db.Drafts.Add(draft);
            }

            draft.Body = JsonSerializer.Serialize(new Drafts.Body(request.Text, request.ReplyToMessageId, request.Importance, request.Html), Drafts.Json);
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            // Another device created the draft at the same moment: write over it, the latest keystrokes win.
            db.ChangeTracker.Clear();
            return await Handle(request, ct);
        }

        await events.PublishAsync(new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, currentUser.UserId, "chat.draft.changed",
            JsonSerializer.SerializeToElement(new { conversationId = request.ConversationId }), clock.GetUtcNow()), ct);
        return blank ? null : Drafts.ToDto(draft);
    }
}

internal static class Drafts
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed record Body(string Text, Guid? ReplyToMessageId, MessageImportance Importance, string? Html = null);

    public static DraftDto ToDto(Draft draft)
    {
        var body = JsonSerializer.Deserialize<Body>(draft.Body, Json)!;
        return new DraftDto(draft.ConversationId, body.Text, body.ReplyToMessageId, body.Importance, draft.UpdatedAt, body.Html);
    }

    /// <summary>Sending a message ends the sender's draft in that chat.</summary>
    public static Task ClearAsync(BlueChatDbContext db, Guid userId, Guid conversationId, DateTimeOffset now, CancellationToken ct) =>
        db.Drafts.Where(draft => draft.UserId == userId && draft.ConversationId == conversationId)
            .ExecuteUpdateAsync(update => update.SetProperty(draft => draft.DeletedAt, now).SetProperty(draft => draft.UpdatedAt, now), ct);
}
