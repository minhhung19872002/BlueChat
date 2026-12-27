using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Activity;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>
/// A group chat's notes (T-1023; Microsoft Support "Use collaborative notes in Microsoft Teams chats", read 2026-12-28: "Start a new note in a
/// group chat"; "Your notes will remain there until you edit or delete them."; "External guests can't edit notes."): one page its people write
/// together. As with a meeting's notes (T-173), a save names the version it started from and one from an older version is refused
/// (<c>note_changed</c>); people can be mentioned in it and checklist items ticked (T-982). Everyone in the chat is told to reload ("chat.notes").
/// </summary>
public sealed record ChatNoteDto(string Html, string Text, int Version, Guid? UpdatedBy, DateTimeOffset? UpdatedAt);

/// <summary>Someone the notes may name.</summary>
public sealed record ChatNotePersonDto(Guid UserId, string DisplayName);

public sealed record GetChatNote(Guid ConversationId) : IRequest<ChatNoteDto>;

public sealed record GetChatNotePeople(Guid ConversationId) : IRequest<IReadOnlyList<ChatNotePersonDto>>;

public sealed record SaveChatNote(Guid ConversationId, string Html, int BaseVersion) : IRequest<ChatNoteDto>;

/// <summary>Ticks or clears one checklist item on the notes as they are now.</summary>
public sealed record CheckChatNoteItem(Guid ConversationId, Guid ItemId, bool Checked) : IRequest<ChatNoteDto>;

public sealed class SaveChatNoteValidator : AbstractValidator<SaveChatNote>
{
    public SaveChatNoteValidator()
    {
        RuleFor(r => r.Html).NotNull().MaximumLength(MessageContent.MaxHtmlLength).WithErrorCode("note_invalid");
        RuleFor(r => r.BaseVersion).GreaterThanOrEqualTo(0);
    }
}

/// <summary>Who may open and change a group chat's notes, and telling the others of a change.</summary>
public sealed class ChatNotePage(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock)
{
    /// <summary>The group chat, for one of its people; <paramref name="write"/> also refuses guests.</summary>
    public async Task<Conversation> RequireAsync(Guid conversationId, bool write, CancellationToken ct)
    {
        var found = await (from member in db.ConversationMembers.AsNoTracking()
                           join conversation in db.Conversations.AsNoTracking() on member.ConversationId equals conversation.Id
                           where member.ConversationId == conversationId && member.UserId == currentUser.UserId && member.LeftAt == null
                                 && conversation.Type == ConversationType.Group
                           select new { member.Role, conversation }).FirstOrDefaultAsync(ct) ?? throw AppException.NotFound("conversation_not_found");
        return write && await ChatGuests.IsAsync(db, currentUser.UserId, found.Role, ct) ? throw AppException.Forbidden() : found.conversation;
    }

    /// <summary>Who can be mentioned: the people of the chat, without bots, people of other organisations (who cannot open the notes) and accounts
    /// that are gone.</summary>
    public async Task<IReadOnlyDictionary<Guid, string?>> PeopleAsync(Guid conversationId, CancellationToken ct)
    {
        var members = db.ConversationMembers.Where(m => m.ConversationId == conversationId && m.LeftAt == null).Select(m => m.UserId);
        return await db.Users.AsNoTracking()
            .Where(u => members.Contains(u.Id) && u.Status == UserStatus.Active && u.BotId == null && u.ApplicationClientId == null && u.ExternalTenantId == null)
            .ToDictionaryAsync(u => u.Id, u => (string?)u.DisplayName, ct);
    }

    /// <summary>One chat's note changes run one at a time, so the version check and the increment cannot interleave.</summary>
    public Task LockAsync(Guid conversationId, CancellationToken ct) => UserLock.AcquireAsync(db, currentUser.TenantId, conversationId, "chat-note", ct);

    public async Task ChangedAsync(ChatNote note, CancellationToken ct)
    {
        var people = await db.ConversationMembers.AsNoTracking().Where(m => m.ConversationId == note.ConversationId && m.LeftAt == null)
            .Select(m => m.UserId).ToListAsync(ct);
        var payload = JsonSerializer.SerializeToElement(new { conversationId = note.ConversationId, version = note.Version }, ValkeyUserEventPublisher.Json);
        var now = clock.GetUtcNow();
        await events.PublishManyAsync(people.Where(id => id != currentUser.UserId)
            .Select(userId => new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, userId, "chat.notes", payload, now)).ToList(), ct);
    }

    public static ChatNoteDto View(ChatNote? note) =>
        note is null ? new ChatNoteDto("", "", 0, null, null) : new ChatNoteDto(note.Html, note.Text, note.Version, note.UpdatedBy, note.UpdatedAt);
}

public sealed class GetChatNoteHandler(BlueChatDbContext db, ChatNotePage page) : IRequestHandler<GetChatNote, ChatNoteDto>
{
    public async Task<ChatNoteDto> Handle(GetChatNote request, CancellationToken ct)
    {
        await page.RequireAsync(request.ConversationId, write: false, ct);
        return ChatNotePage.View(await db.ChatNotes.AsNoTracking().FirstOrDefaultAsync(n => n.ConversationId == request.ConversationId, ct));
    }
}

public sealed class GetChatNotePeopleHandler(ChatNotePage page) : IRequestHandler<GetChatNotePeople, IReadOnlyList<ChatNotePersonDto>>
{
    public async Task<IReadOnlyList<ChatNotePersonDto>> Handle(GetChatNotePeople request, CancellationToken ct)
    {
        await page.RequireAsync(request.ConversationId, write: false, ct);
        return [.. (await page.PeopleAsync(request.ConversationId, ct)).Select(person => new ChatNotePersonDto(person.Key, person.Value ?? ""))
            .OrderBy(person => person.DisplayName, StringComparer.CurrentCultureIgnoreCase)];
    }
}

public sealed class SaveChatNoteHandler(BlueChatDbContext db, ChatNotePage page, ActivityFeed activity) : IRequestHandler<SaveChatNote, ChatNoteDto>
{
    public async Task<ChatNoteDto> Handle(SaveChatNote request, CancellationToken ct)
    {
        var chat = await page.RequireAsync(request.ConversationId, write: true, ct);
        var body = MessageContent.FromNoteHtml(request.Html, await page.PeopleAsync(chat.Id, ct));
        // The ids given to checklist items count too: what is stored must be savable again.
        if (body.Text.Length > MessageContent.MaxTextLength || body.Html.Length > MessageContent.MaxHtmlLength)
        {
            throw AppException.BadRequest("note_invalid");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await page.LockAsync(chat.Id, ct);
        var note = await db.ChatNotes.FirstOrDefaultAsync(n => n.ConversationId == chat.Id, ct);
        if ((note?.Version ?? 0) != request.BaseVersion)
        {
            throw AppException.Conflict("note_changed");
        }

        if (note is null)
        {
            note = new ChatNote { ConversationId = chat.Id };
            db.ChatNotes.Add(note);
        }

        await activity.NoteMentionsAsync(null, chat.Id, null, before: note.Html, after: body.Html, ct);
        note.Html = body.Html;
        note.Text = body.Text;
        note.Version++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await page.ChangedAsync(note, ct);
        await activity.PublishAsync(ct);
        return ChatNotePage.View(note);
    }
}

public sealed class CheckChatNoteItemHandler(BlueChatDbContext db, ChatNotePage page) : IRequestHandler<CheckChatNoteItem, ChatNoteDto>
{
    public async Task<ChatNoteDto> Handle(CheckChatNoteItem request, CancellationToken ct)
    {
        var chat = await page.RequireAsync(request.ConversationId, write: true, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await page.LockAsync(chat.Id, ct);
        var note = await db.ChatNotes.FirstOrDefaultAsync(n => n.ConversationId == chat.Id, ct);
        if (note is null || MessageContent.SetChecked(note.Html, request.ItemId, request.Checked) is not { } body)
        {
            throw AppException.NotFound("note_item_not_found");
        }

        var changed = note.Html != body.Html;
        if (changed)
        {
            note.Html = body.Html;
            note.Text = body.Text;
            note.Version++;
            await db.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
        if (changed)
        {
            await page.ChangedAsync(note, ct);
        }

        return ChatNotePage.View(note);
    }
}
