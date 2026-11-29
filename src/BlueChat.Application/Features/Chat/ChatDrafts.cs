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
/// <summary>Saves the draft; blank text removes it. <c>Revision</c> grows with every keystroke batch of one client
/// (milliseconds of its clock): a save older than what the server holds, such as one still in flight when the message
/// was sent, is ignored.</summary>
public sealed record SaveDraft(Guid ConversationId, string Text, Guid? ReplyToMessageId, MessageImportance Importance, string? Html = null,
    long Revision = 0) : IRequest<DraftDto?>;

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
        return rows.Select(Drafts.ToDto).Where(draft => !string.IsNullOrWhiteSpace(draft.Text)).ToList();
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
        var current = draft is null ? null : JsonSerializer.Deserialize<Drafts.Body>(draft.Body, Drafts.Json);
        if (current is not null && request.Revision > 0 && request.Revision <= current.Revision)
        {
            // Stale: a newer save, or the send of this text, already happened.
            return string.IsNullOrWhiteSpace(current.Text) ? null : Drafts.ToDto(draft!);
        }

        var blank = string.IsNullOrWhiteSpace(request.Text);
        if (draft is null)
        {
            if (blank)
            {
                return null;
            }

            draft = new Draft { UserId = currentUser.UserId, ConversationId = request.ConversationId };
            db.Drafts.Add(draft);
        }

        // A cleared draft stays as an empty row that remembers its revision, so late saves of older text are refused.
        draft.Body = JsonSerializer.Serialize(new Drafts.Body(blank ? "" : request.Text, request.ReplyToMessageId, request.Importance,
            blank ? null : request.Html, request.Revision), Drafts.Json);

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

    public sealed record Body(string Text, Guid? ReplyToMessageId, MessageImportance Importance, string? Html = null, long Revision = 0);

    public static DraftDto ToDto(Draft draft)
    {
        var body = JsonSerializer.Deserialize<Body>(draft.Body, Json) ?? new Body("", null, MessageImportance.Normal);
        return new DraftDto(draft.ConversationId, body.Text, body.ReplyToMessageId, body.Importance, draft.UpdatedAt, body.Html);
    }

    /// <summary>Sending a message ends the sender's draft in that chat. With the revision of the sent text, the emptied
    /// draft remembers it, so a save of that text still in flight cannot bring the draft back.</summary>
    public static async Task ClearAsync(BlueChatDbContext db, Guid userId, Guid conversationId, long revision, CancellationToken ct)
    {
        var draft = await db.Drafts.FirstOrDefaultAsync(item => item.UserId == userId && item.ConversationId == conversationId, ct);
        if (draft is null && revision == 0)
        {
            return;
        }

        if (draft is null)
        {
            draft = new Draft { UserId = userId, ConversationId = conversationId };
            db.Drafts.Add(draft);
        }

        var current = JsonSerializer.Deserialize<Body>(draft.Body, Json);
        draft.Body = JsonSerializer.Serialize(new Body("", null, MessageImportance.Normal, null, Math.Max(revision, current?.Revision ?? 0)), Json);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            // A save from another device created the row at the same moment; the message is sent either way.
            db.ChangeTracker.Clear();
        }
    }
}
