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

/// <summary>Saves the draft; blank text removes it. <c>Device</c> names one client (a browser tab) and <c>Revision</c> is its
/// own counter, growing with every save and send: a save from the same device that is not newer than what the server
/// holds (one still in flight when the message was sent) is ignored. Saves from other devices win by arriving last; no
/// clocks are compared.</summary>
public sealed record SaveDraft(Guid ConversationId, string Text, Guid? ReplyToMessageId, MessageImportance Importance, string? Html = null,
    long Revision = 0, string? Device = null) : IRequest<DraftDto?>;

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
        RuleFor(request => request.Device).MaximumLength(Drafts.MaxDeviceLength).WithErrorCode("message_invalid");
        RuleFor(request => request.Revision).GreaterThanOrEqualTo(0).WithErrorCode("message_invalid");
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

        // Saves and the clear after sending run one at a time per chat, so "check the revision, then write" holds and two
        // first saves never both insert.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await Drafts.LockAsync(db, currentUser.TenantId, currentUser.UserId, request.ConversationId, ct);
        var draft = await db.Drafts.FirstOrDefaultAsync(item => item.UserId == currentUser.UserId && item.ConversationId == request.ConversationId, ct);
        var current = draft is null ? null : JsonSerializer.Deserialize<Drafts.Body>(draft.Body, Drafts.Json);
        if (current is not null && Drafts.IsStale(current, request.Device, request.Revision))
        {
            // Stale: a newer save of this device, or the send of this text, already happened.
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

        // A cleared draft stays as an empty row that remembers the revisions, so late saves of older text are refused.
        draft.Body = JsonSerializer.Serialize(new Drafts.Body(blank ? "" : request.Text, request.ReplyToMessageId, request.Importance,
            blank ? null : request.Html, Seen: Drafts.Remember(current?.Seen, request.Device, request.Revision)), Drafts.Json);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await events.PublishAsync(new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, currentUser.UserId, "chat.draft.changed",
            JsonSerializer.SerializeToElement(new { conversationId = request.ConversationId }), clock.GetUtcNow()), ct);
        return blank ? null : Drafts.ToDto(draft);
    }
}

internal static class Drafts
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public const int MaxDeviceLength = 64;

    /// <summary>Devices whose last revision is remembered; the oldest entries are dropped beyond this.</summary>
    public const int MaxDevices = 20;

    /// <summary><c>Seen</c>: the highest revision each recent device has saved or sent, in the order they were last used.
    /// Remembering every device (not only the last writer) keeps a late save from tab A stale even after tab B wrote.</summary>
    public sealed record Body(string Text, Guid? ReplyToMessageId, MessageImportance Importance, string? Html = null,
        IReadOnlyList<DeviceRevision>? Seen = null, string? Subject = null, IReadOnlyList<Guid>? Files = null, string? Color = null, Guid? Banner = null,
        IReadOnlyList<Guid>? AlsoIn = null, bool RepliesLimited = false);

    public static bool IsBlank(Body body) => string.IsNullOrWhiteSpace(body.Text) && string.IsNullOrWhiteSpace(body.Subject)
        && body.Files is not { Count: > 0 };

    public sealed record DeviceRevision(string Device, long Revision);

    /// <summary>Only the same device's own counter is compared; a request without a device (older clients) is never stale.</summary>
    public static bool IsStale(Body current, string? device, long revision) =>
        device is not null && revision > 0 && current.Seen?.FirstOrDefault(item => item.Device == device) is { } seen && revision <= seen.Revision;

    public static IReadOnlyList<DeviceRevision>? Remember(IReadOnlyList<DeviceRevision>? seen, string? device, long revision)
    {
        if (device is null)
        {
            return seen;
        }

        var list = (seen ?? []).Where(item => item.Device != device).ToList();
        var previous = seen?.FirstOrDefault(item => item.Device == device)?.Revision ?? 0;
        list.Add(new DeviceRevision(device, Math.Max(previous, revision)));
        return list.Skip(Math.Max(0, list.Count - MaxDevices)).ToList();
    }

    public static Task LockAsync(BlueChatDbContext db, Guid tenantId, Guid userId, Guid conversationId, CancellationToken ct) =>
        UserLock.AcquireAsync(db, tenantId, userId, $"draft:{conversationId:N}", ct);

    public static DraftDto ToDto(Draft draft)
    {
        var body = JsonSerializer.Deserialize<Body>(draft.Body, Json) ?? new Body("", null, MessageImportance.Normal);
        return new DraftDto(draft.ConversationId, body.Text, body.ReplyToMessageId, body.Importance, draft.UpdatedAt, body.Html);
    }

    /// <summary>Sending a message ends the sender's draft in that chat. With the sending device and its revision, the
    /// emptied draft remembers them, so a save of the sent text still in flight cannot bring the draft back.</summary>
    public static async Task ClearAsync(BlueChatDbContext db, IUserEventPublisher events, TimeProvider clock, Guid tenantId, Guid userId,
        Guid conversationId, string? device, long revision, CancellationToken ct)
    {
        // Nothing to clear and no device to remember: no lock, no transaction (most sends, docs/00 D68).
        if (device is null && !await db.Drafts.AnyAsync(item => item.UserId == userId && item.ConversationId == conversationId, ct))
        {
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, tenantId, userId, conversationId, ct);
        var draft = await db.Drafts.FirstOrDefaultAsync(item => item.UserId == userId && item.ConversationId == conversationId, ct);
        if (draft is null && device is null)
        {
            return;
        }

        if (draft is null)
        {
            draft = new Draft { UserId = userId, ConversationId = conversationId };
            db.Drafts.Add(draft);
        }

        var current = JsonSerializer.Deserialize<Body>(draft.Body, Json);
        var hadText = !string.IsNullOrWhiteSpace(current?.Text);
        draft.Body = JsonSerializer.Serialize(new Body("", null, MessageImportance.Normal, null, Remember(current?.Seen, device, revision)), Json);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        if (hadText)
        {
            // The person's other tabs and devices drop the draft that was just sent.
            await events.PublishAsync(new UserEvent(Guid.CreateVersion7(), tenantId, userId, "chat.draft.changed",
                JsonSerializer.SerializeToElement(new { conversationId }), clock.GetUtcNow()), ct);
        }
    }
}
