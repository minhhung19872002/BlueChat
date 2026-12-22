using System.Globalization;
using System.Text;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Policies;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>Messages created or changed after <c>AfterChange</c>, in change order. A client that missed realtime events
/// asks with the last cursor it holds and replaces its copies by id.</summary>
public sealed record GetMessageChanges(Guid ConversationId, long AfterChange, int Limit = 100) : IRequest<MessageChangesDto>;

public sealed record MessageChangesDto(IReadOnlyList<MessageDto> Messages, bool HasMore, long ChangeCursor);

public sealed record EditMessage(Guid ConversationId, Guid MessageId, string Text, BlueChat.Domain.MessageImportance? Importance = null,
    string? Html = null, string? DlpOverrideReason = null) : IRequest<MessageDto>;

/// <summary>Deletes (<c>Deleted</c> true) or restores ("Undo") the caller's own message.</summary>
public sealed record SetMessageDeleted(Guid ConversationId, Guid MessageId, bool Deleted) : IRequest<MessageDto>;

public sealed record SetMessageReaction(Guid ConversationId, Guid MessageId, string Emoji, bool Present) : IRequest<MessageDto>;

public sealed class GetMessageChangesValidator : AbstractValidator<GetMessageChanges>
{
    public GetMessageChangesValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.AfterChange).GreaterThanOrEqualTo(0);
        RuleFor(request => request.Limit).InclusiveBetween(1, 200);
    }
}

public sealed class EditMessageValidator : AbstractValidator<EditMessage>
{
    public EditMessageValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.MessageId).NotEmpty();
        RuleFor(request => request.Text).NotNull().MaximumLength(20_000).Must(text => !text.Contains('\0')).WithErrorCode("message_invalid");
        RuleFor(request => request.Text).Must(text => !string.IsNullOrWhiteSpace(text)).When(request => request.Html is null)
            .WithErrorCode("message_invalid");
        RuleFor(request => request.Html).MaximumLength(MessageContent.MaxHtmlLength).WithErrorCode("message_invalid");
        RuleFor(request => request.Importance).IsInEnum().When(request => request.Importance is not null).WithErrorCode("message_invalid");
    }
}

public sealed class SetMessageDeletedValidator : AbstractValidator<SetMessageDeleted>
{
    public SetMessageDeletedValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.MessageId).NotEmpty();
    }
}

public sealed class SetMessageReactionValidator : AbstractValidator<SetMessageReaction>
{
    public SetMessageReactionValidator()
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        RuleFor(request => request.MessageId).NotEmpty();
        RuleFor(request => request.Emoji).NotNull().Must(Reactions.IsValid).WithErrorCode("emoji_invalid");
    }
}

/// <summary>Accepts exactly one emoji: one grapheme cluster that starts with a pictographic code point, a regional
/// indicator pair (flag) or a keycap sequence. Skin tones, ZWJ sequences and variation selectors stay in the cluster.</summary>
public static class Emoji
{
    public static bool IsSingle(string? value)
    {
        // Unpaired surrogates are not text (and make normalisation throw).
        if (string.IsNullOrEmpty(value) || value.Length > 64 || !IsWellFormed(value) || !value.IsNormalized(NormalizationForm.FormC))
        {
            return false;
        }

        if (StringInfo.GetNextTextElementLength(value) != value.Length)
        {
            return false;
        }

        var runes = value.EnumerateRunes().Select(rune => rune.Value).ToArray();
        var first = runes[0];
        if (runes.Length >= 2 && runes[^1] == 0x20E3)
        {
            return first is '#' or '*' or (>= '0' and <= '9');
        }

        if (runes.Any(rune => Rune.IsControl(new Rune(rune))))
        {
            return false;
        }

        return IsRegionalIndicator(first) ? runes.Length == 2 && IsRegionalIndicator(runes[1]) : IsPictographic(first);
    }

    private static bool IsWellFormed(string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            if (char.IsHighSurrogate(value[index]) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
            {
                index++;
            }
            else if (char.IsSurrogate(value[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsRegionalIndicator(int codePoint) => codePoint is >= 0x1F1E6 and <= 0x1F1FF;

    private static bool IsPictographic(int codePoint) => codePoint is
        0x00A9 or 0x00AE or 0x203C or 0x2049 or 0x2122 or 0x2139 or 0x24C2 or 0x3030 or 0x303D or 0x3297 or 0x3299
        or (>= 0x2194 and <= 0x21AA) or (>= 0x231A and <= 0x23FF) or (>= 0x25AA and <= 0x25FE) or (>= 0x2600 and <= 0x27BF)
        or (>= 0x2934 and <= 0x2935) or (>= 0x2B05 and <= 0x2B55) or (>= 0x1F000 and <= 0x1FAFF);
}

public sealed class GetMessageChangesHandler(BlueChatDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetMessageChanges, MessageChangesDto>
{
    public async Task<MessageChangesDto> Handle(GetMessageChanges request, CancellationToken ct)
    {
        var member = await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(item => item.ConversationId == request.ConversationId
            && item.UserId == currentUser.UserId, ct) ?? throw AppException.NotFound("conversation_not_found");
        var lastVisible = member.HistoryToSequence ?? long.MaxValue;
        // Read before the rows. Change numbers are allocated under the conversation row lock and committed in order, so
        // every change up to this cursor is committed and visible to the query below.
        var committedCursor = await GetMessagesHandler.ChangeCursorAsync(db, request.ConversationId, ct);
        var rows = await db.Messages.AsNoTracking().Where(message => message.ConversationId == request.ConversationId
                && message.ChangeSequence > request.AfterChange
                && message.Sequence >= member.HistoryFromSequence && message.Sequence <= lastVisible)
            .OrderBy(message => message.ChangeSequence).Take(request.Limit + 1).ToListAsync(ct);
        var hasMore = rows.Count > request.Limit;
        var page = rows.Take(request.Limit).ToList();
        // With no further rows the cursor moves to the committed cursor, skipping changes the reader may not see.
        var cursor = hasMore ? page[^1].ChangeSequence
            : Math.Max(Math.Max(request.AfterChange, committedCursor), page.Count > 0 ? page[^1].ChangeSequence : 0);

        var messages = (await MessageViews.LoadAsync(db, page, ct, MessageAccess.Window(member))).Select(SendMessageHandler.ToDto).ToList();
        return new MessageChangesDto(messages, hasMore, cursor);
    }
}

public sealed class EditMessageHandler(IMessageStore store, ExternalChatRelay external, BlueChatDbContext db, BotCaller bot) : IRequestHandler<EditMessage, MessageDto>
{
    public async Task<MessageDto> Handle(EditMessage request, CancellationToken ct)
    {
        await external.RequireAllowedAsync(request.ConversationId, false, ct);
        await Apps.AppMessages.RequireMayChangeAsync(db, bot, request.ConversationId, request.MessageId, ct);
        var stored = await store.EditAsync(request.ConversationId, request.MessageId, request.Text, request.Importance, request.Html, ct: ct,
            dlpOverrideReason: request.DlpOverrideReason);
        await external.QueueAsync(request.ConversationId, ExternalChatRelay.Edit, stored.ClientMessageId,
            new { text = stored.BodyText, html = stored.BodyHtml, importance = stored.Importance.ToString() }, ct);
        return SendMessageHandler.ToDto(stored);
    }
}

public sealed class SetMessageDeletedHandler(IMessageStore store, ExternalChatRelay external, BlueChatDbContext db, BotCaller bot,
    BlueChat.Infrastructure.Policies.IPolicyResolver policies, ICurrentUser currentUser)
    : IRequestHandler<SetMessageDeleted, MessageDto>
{
    public async Task<MessageDto> Handle(SetMessageDeleted request, CancellationToken ct)
    {
        await Apps.AppMessages.RequireMayChangeAsync(db, bot, request.ConversationId, request.MessageId, ct,
            mayDeleteAppMessage: !bot.IsSet && request.Deleted && (await policies.MessagingAsync(currentUser.UserId, ct)).UsersCanDeleteBotMessages);
        // Deleting one's own message is never refused for the other organisation's sake; it follows to their copy while allowed.
        var stored = await store.SetDeletedAsync(request.ConversationId, request.MessageId, request.Deleted, ct: ct);
        // Only one's own messages follow to the other organisation; a bot's message deleted here (T-631) is not one's own.
        if (stored.SenderId == currentUser.UserId && !stored.ByApp)
        {
            await external.QueueAsync(request.ConversationId, ExternalChatRelay.Delete, stored.ClientMessageId, new { deleted = request.Deleted }, ct);
        }

        return SendMessageHandler.ToDto(stored);
    }
}

public sealed class SetMessageReactionHandler(IMessageStore store, BlueChatDbContext db, IPolicyResolver policies, ICurrentUser currentUser,
    ExternalChatRelay external, Apps.WorkflowReactions workflows)
    : IRequestHandler<SetMessageReaction, MessageDto>
{
    public async Task<MessageDto> Handle(SetMessageReaction request, CancellationToken ct)
    {
        await Reactions.RequireUsableAsync(db, policies, currentUser, request.Emoji, request.Present, ct);
        await external.RequireAllowedAsync(request.ConversationId, false, ct);
        var stored = await store.SetReactionAsync(request.ConversationId, request.MessageId, request.Emoji, request.Present, ct);
        await external.QueueAsync(request.ConversationId, ExternalChatRelay.React, stored.ClientMessageId,
            new { emoji = request.Emoji, present = request.Present }, ct);
        if (request.Present)
        {
            await workflows.ReactedAsync(request.ConversationId, null, request.MessageId, request.Emoji, ct);
        }

        return SendMessageHandler.ToDto(stored);
    }
}
