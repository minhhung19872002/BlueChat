using System.Globalization;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Localization;
using BlueChat.Infrastructure.Persistence;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.Application.Features.Chat;

/// <summary>A message scheduled by the caller (T-030), visible only to them until it is sent.</summary>
public sealed record ScheduledMessageDto(
    Guid Id,
    Guid ConversationId,
    string Text,
    MessageImportance Importance,
    Guid? ReplyToMessageId,
    DateTimeOffset SendAt,
    ScheduledMessageStatus Status,
    Guid? SentMessageId,
    string? FailureCode,
    string? Html = null,
    // Why it was not sent, in the caller's language.
    string? FailureReason = null);

public sealed record ScheduleMessage(Guid ConversationId, string Text, DateTimeOffset SendAt, MessageImportance Importance,
    Guid? ReplyToMessageId, string? Html = null) : IRequest<ScheduledMessageDto>;

/// <summary>The caller's scheduled messages in one chat that are pending or failed, by send time.</summary>
public sealed record GetScheduledMessages(Guid ConversationId) : IRequest<IReadOnlyList<ScheduledMessageDto>>;

/// <summary>Changes the text and/or time of a scheduled message ("Edit" / "Reschedule"); one that could not be sent waits again (BUG-241).</summary>
public sealed record UpdateScheduledMessage(Guid Id, string Text, DateTimeOffset SendAt, string? Html = null) : IRequest<ScheduledMessageDto>;

public sealed record CancelScheduledMessage(Guid Id) : IRequest;

public sealed class ScheduleMessageValidator : AbstractValidator<ScheduleMessage>
{
    public ScheduleMessageValidator(TimeProvider clock)
    {
        RuleFor(request => request.ConversationId).NotEmpty();
        ScheduledRules.Text(this, request => request.Text);
        ScheduledRules.Html(this, request => request.Html);
        RuleFor(request => request.SendAt).Must(at => at > clock.GetUtcNow()).WithErrorCode("send_at_invalid");
        RuleFor(request => request.Importance).IsInEnum().WithErrorCode("message_invalid");
    }
}

public sealed class UpdateScheduledMessageValidator : AbstractValidator<UpdateScheduledMessage>
{
    public UpdateScheduledMessageValidator(TimeProvider clock)
    {
        RuleFor(request => request.Id).NotEmpty();
        ScheduledRules.Text(this, request => request.Text);
        ScheduledRules.Html(this, request => request.Html);
        RuleFor(request => request.SendAt).Must(at => at > clock.GetUtcNow()).WithErrorCode("send_at_invalid");
    }
}

public sealed class GetScheduledMessagesValidator : AbstractValidator<GetScheduledMessages>
{
    public GetScheduledMessagesValidator() => RuleFor(request => request.ConversationId).NotEmpty();
}

public sealed class CancelScheduledMessageValidator : AbstractValidator<CancelScheduledMessage>
{
    public CancelScheduledMessageValidator() => RuleFor(request => request.Id).NotEmpty();
}

/// <summary>Microsoft: "You must be in a conversation with the person … before you can schedule a message"
/// (support.microsoft.com/en-us/teams/chat/schedule-chat-messages-in-microsoft-teams, read 2026-11-29).</summary>
public sealed class ScheduleMessageHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<ScheduleMessage, ScheduledMessageDto>
{
    public async Task<ScheduledMessageDto> Handle(ScheduleMessage request, CancellationToken ct)
    {
        var isMember = await db.ConversationMembers.AnyAsync(member => member.ConversationId == request.ConversationId
            && member.UserId == currentUser.UserId && member.LeftAt == null, ct);
        if (!isMember)
        {
            throw AppException.NotFound("conversation_not_found");
        }

        var row = new ScheduledMessage
        {
            ConversationId = request.ConversationId,
            SenderId = currentUser.UserId,
            SendAt = request.SendAt.ToUniversalTime(),
            Draft = JsonSerializer.Serialize(new ScheduledDraft(request.Text, request.Importance, request.ReplyToMessageId, request.Html), ScheduledDraft.Json),
        };
        db.ScheduledMessages.Add(row);
        await db.SaveChangesAsync(ct);
        return ScheduledRules.ToDto(row);
    }
}

public sealed class GetScheduledMessagesHandler(BlueChatDbContext db, ICurrentUser currentUser)
    : IRequestHandler<GetScheduledMessages, IReadOnlyList<ScheduledMessageDto>>
{
    public async Task<IReadOnlyList<ScheduledMessageDto>> Handle(GetScheduledMessages request, CancellationToken ct)
    {
        // Only for people who can read the chat (also after leaving, to see what was not sent); others get 404 like every
        // other endpoint of a chat they are not in.
        await MessageAccess.RequireReaderAsync(db, currentUser, request.ConversationId, ct);
        var rows = await db.ScheduledMessages.AsNoTracking().Where(row => row.ConversationId == request.ConversationId
                && row.SenderId == currentUser.UserId
                && (row.Status == ScheduledMessageStatus.Pending || row.Status == ScheduledMessageStatus.Failed))
            .OrderBy(row => row.SendAt).ToListAsync(ct);
        return rows.Select(ScheduledRules.ToDto).ToList();
    }
}

public sealed class UpdateScheduledMessageHandler(BlueChatDbContext db, ICurrentUser currentUser)
    : IRequestHandler<UpdateScheduledMessage, ScheduledMessageDto>
{
    public async Task<ScheduledMessageDto> Handle(UpdateScheduledMessage request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var row = await ScheduledRules.LockUnsentAsync(db, currentUser, request.Id, ct);
        var draft = JsonSerializer.Deserialize<ScheduledDraft>(row.Draft, ScheduledDraft.Json)!;
        // The edit replaces the whole body: without HTML it is plain text, so an old rich body cannot outlive the edit.
        row.Draft = JsonSerializer.Serialize(draft with { Text = request.Text, Html = request.Html }, ScheduledDraft.Json);
        row.SendAt = request.SendAt.ToUniversalTime();
        row.Status = ScheduledMessageStatus.Pending;
        row.FailureCode = null;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return ScheduledRules.ToDto(row);
    }
}

public sealed class CancelScheduledMessageHandler(BlueChatDbContext db, ICurrentUser currentUser) : IRequestHandler<CancelScheduledMessage>
{
    public async Task Handle(CancelScheduledMessage request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var row = await ScheduledRules.LockUnsentAsync(db, currentUser, request.Id, ct);
        row.Status = ScheduledMessageStatus.Cancelled;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }
}

internal static class ScheduledRules
{
    public static void Text<T>(AbstractValidator<T> validator, System.Linq.Expressions.Expression<Func<T, string>> text) =>
        validator.RuleFor(text).NotNull().MaximumLength(20_000)
            .Must(value => !value.Contains('\0') && !string.IsNullOrWhiteSpace(value)).WithErrorCode("message_invalid");

    /// <summary>Raw HTML kept until sending: bounded, and without NUL, which PostgreSQL jsonb cannot store.</summary>
    public static void Html<T>(AbstractValidator<T> validator, System.Linq.Expressions.Expression<Func<T, string?>> html) =>
        validator.RuleFor(html).MaximumLength(MessageContent.MaxHtmlLength).Must(value => value is null || !value.Contains('\0'))
            .WithErrorCode("message_invalid");

    /// <summary>Locks the caller's row that waits or could not be sent. While the send worker holds the lock this waits, then reports that the
    /// message was already sent instead of changing it.</summary>
    public static async Task<ScheduledMessage> LockUnsentAsync(BlueChatDbContext db, ICurrentUser currentUser, Guid id, CancellationToken ct, bool inChannel = false)
    {
        // Not composed further: EF would wrap a composed query, and FOR UPDATE must stay at the top level.
        var rows = await db.ScheduledMessages.FromSql($"""
                SELECT * FROM chat.scheduled_messages
                WHERE id = {id} AND tenant_id = {currentUser.TenantId} AND sender_id = {currentUser.UserId} AND deleted_at IS NULL
                FOR UPDATE
                """)
            .IgnoreQueryFilters().ToListAsync(ct);
        // A chat's routes do not reach what is scheduled in a channel (T-986), nor the other way round.
        var row = rows.SingleOrDefault(item => item.ChannelId is not null == inChannel) ?? throw AppException.NotFound("scheduled_message_not_found");
        return row.Status is ScheduledMessageStatus.Pending or ScheduledMessageStatus.Failed ? row : throw AppException.Conflict("scheduled_message_not_pending");
    }

    public static ScheduledMessageDto ToDto(ScheduledMessage row)
    {
        var draft = JsonSerializer.Deserialize<ScheduledDraft>(row.Draft, ScheduledDraft.Json)!;
        return new ScheduledMessageDto(row.Id, row.ConversationId, draft.Text, draft.Importance, draft.ReplyToMessageId, row.SendAt,
            row.Status, row.SentMessageId, row.FailureCode, draft.Html,
            row.FailureCode is { } code ? JsonStringLocalizerFactory.Get("error." + code, CultureInfo.CurrentUICulture) : null);
    }
}
