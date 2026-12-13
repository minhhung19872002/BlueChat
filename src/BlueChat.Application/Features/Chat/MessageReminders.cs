using System.Text.Json;
using BlueChat.Application.Features.Me;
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Application.Features.Chat;

/// <summary>
/// Message reminders (T-046). Microsoft Support "Set reminders for messages in Microsoft Teams" (read 2026-12-13): on a chat or channel
/// message, "More options" > "Remind me" with "Now", "Later today", "Tomorrow", "Next week" or "Custom"; reminders are listed in
/// "Chat > Quick views > Reminders", "organized by status": Due, Upcoming, Completed; "When a reminder becomes due, a badge appears next to
/// Reminders"; "Edit reminder", "Remove reminder" ("Removing a reminder doesn't delete the original message"), "Complete"; told through
/// "the Activity feed, a banner, or both", and "Turning off reminder notifications doesn't remove your reminders". Microsoft 365 roadmap
/// 565869 (modified 2026-11-04): "Reminders are private to each user and include message context". A reminder lives only while its
/// person may read the message: one deleted, or out of their reach, is left out.
/// </summary>
public enum ReminderStatus
{
    Due,
    Upcoming,
    Completed,
}

public sealed record MessageReminderDto(Guid Id, Guid MessageId, Guid ConversationId, Guid? TeamId, Guid? ChannelId, DateTimeOffset DueAt,
    DateTimeOffset? CompletedAt, ReminderStatus Status, MessageDto Message);

public sealed record GetMessageReminders(ReminderStatus? Status = null) : IRequest<IReadOnlyList<MessageReminderDto>>;

/// <summary>Sets a reminder on a message, or moves it to another time (completed or told before, it is due again then).</summary>
public sealed record SetMessageReminder(Guid MessageId, DateTimeOffset DueAt) : IRequest<MessageReminderDto>;

public sealed record CompleteMessageReminder(Guid MessageId, bool Completed) : IRequest<MessageReminderDto>;

public sealed record RemoveMessageReminder(Guid MessageId) : IRequest;

public static class MessageReminderRules
{
    /// <summary>Reminders not completed that one person may hold.</summary>
    public const int MaxOpen = 500;

    /// <summary>How far ahead a reminder may be set.</summary>
    public static readonly TimeSpan Furthest = TimeSpan.FromDays(366);

    /// <summary>"Now" is a moment ago by the time it arrives.</summary>
    public static readonly TimeSpan Slack = TimeSpan.FromMinutes(5);

    public static ReminderStatus StatusOf(MessageReminder reminder, DateTimeOffset now) =>
        reminder.CompletedAt is not null ? ReminderStatus.Completed : reminder.DueAt <= now ? ReminderStatus.Due : ReminderStatus.Upcoming;

    internal sealed record Place(ChatMessage Message, long From, long? To, Guid? TeamId, Guid? ChannelId);

    /// <summary>The message, if <paramref name="userId"/> may read it now: a channel post's for the channel's readers, a chat's within the
    /// person's window of it (a chat left still shows what they read in it).</summary>
    internal static async Task<Place?> ReadableAsync(BlueChatDbContext db, Guid userId, Guid messageId, CancellationToken ct)
    {
        var message = await db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == messageId && m.Kind == MessageKind.Text && m.DeletedAt == null
            && m.PurgedAt == null, ct);
        if (message is null)
        {
            return null;
        }

        var place = await db.Conversations.AsNoTracking().Where(c => c.Id == message.ConversationId)
            .Select(c => new { c.Type, c.TeamId, c.ChannelId }).FirstOrDefaultAsync(ct);
        if (place is null)
        {
            return null;
        }

        if (place.Type == ConversationType.ChannelThread)
        {
            return place.ChannelId is { } channel && await ChannelReaders.Readable(db, userId).AnyAsync(c => c.Id == channel, ct)
                ? new Place(message, 0, null, place.TeamId, place.ChannelId)
                : null;
        }

        var member = await db.ConversationMembers.AsNoTracking().FirstOrDefaultAsync(m => m.ConversationId == message.ConversationId && m.UserId == userId, ct);
        return member is not null && message.Sequence >= member.HistoryFromSequence
               && (member.HistoryToSequence == null || message.Sequence <= member.HistoryToSequence)
            ? new Place(message, member.HistoryFromSequence, member.HistoryToSequence, null, null)
            : null;
    }

    internal static async Task<MessageReminderDto> DtoAsync(BlueChatDbContext db, MessageReminder reminder, Place place, DateTimeOffset now, CancellationToken ct)
    {
        var view = (await MessageViews.LoadAsync(db, [place.Message], ct,
            new Dictionary<Guid, MessageViews.ReadWindow> { [place.Message.ConversationId] = new(place.From, place.To) }))[0];
        return new MessageReminderDto(reminder.Id, reminder.MessageId, reminder.ConversationId, place.TeamId, place.ChannelId, reminder.DueAt,
            reminder.CompletedAt, StatusOf(reminder, now), SendMessageHandler.ToDto(view));
    }

    /// <summary>The person's other sessions refresh their list.</summary>
    internal static Task ChangedAsync(IUserEventPublisher events, ICurrentUser currentUser, Guid messageId, DateTimeOffset now, CancellationToken ct) =>
        events.PublishAsync(new UserEvent(Guid.CreateVersion7(), currentUser.TenantId, currentUser.UserId, "reminders.changed",
            JsonSerializer.SerializeToElement(new { messageId }), now), ct);
}

public sealed class SetMessageReminderValidator : AbstractValidator<SetMessageReminder>
{
    public SetMessageReminderValidator() => RuleFor(r => r.MessageId).NotEmpty();
}

public sealed class GetMessageRemindersHandler(BlueChatDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<GetMessageReminders, IReadOnlyList<MessageReminderDto>>
{
    public async Task<IReadOnlyList<MessageReminderDto>> Handle(GetMessageReminders request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var reminders = await db.MessageReminders.AsNoTracking().Where(r => r.UserId == currentUser.UserId)
            .Where(r => request.Status == null
                || (request.Status == ReminderStatus.Completed && r.CompletedAt != null)
                || (request.Status == ReminderStatus.Due && r.CompletedAt == null && r.DueAt <= now)
                || (request.Status == ReminderStatus.Upcoming && r.CompletedAt == null && r.DueAt > now))
            .OrderBy(r => r.DueAt).Take(MessageReminderRules.MaxOpen * 2).ToListAsync(ct);
        var list = new List<MessageReminderDto>();
        foreach (var reminder in reminders)
        {
            if (await MessageReminderRules.ReadableAsync(db, currentUser.UserId, reminder.MessageId, ct) is { } place)
            {
                list.Add(await MessageReminderRules.DtoAsync(db, reminder, place, now, ct));
            }
        }

        // Due first (oldest first), then upcoming (soonest first), then completed (most recent first).
        return list.OrderBy(r => r.Status).ThenBy(r => r.Status == ReminderStatus.Completed ? -r.CompletedAt!.Value.UtcTicks : r.DueAt.UtcTicks).ToList();
    }
}

public sealed class SetMessageReminderHandler(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock)
    : IRequestHandler<SetMessageReminder, MessageReminderDto>
{
    public async Task<MessageReminderDto> Handle(SetMessageReminder request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var due = request.DueAt.ToUniversalTime();
        if (due < now - MessageReminderRules.Slack || due > now + MessageReminderRules.Furthest)
        {
            throw AppException.BadRequest("reminder_time_invalid");
        }

        var place = await MessageReminderRules.ReadableAsync(db, currentUser.UserId, request.MessageId, ct) ?? throw AppException.NotFound("message_not_found");
        var reminder = await db.MessageReminders.FirstOrDefaultAsync(r => r.UserId == currentUser.UserId && r.MessageId == request.MessageId, ct);
        if (reminder is null)
        {
            if (await db.MessageReminders.CountAsync(r => r.UserId == currentUser.UserId && r.CompletedAt == null, ct) >= MessageReminderRules.MaxOpen)
            {
                throw AppException.BadRequest("reminder_limit");
            }

            reminder = new MessageReminder { UserId = currentUser.UserId, ConversationId = place.Message.ConversationId, MessageId = request.MessageId };
            db.MessageReminders.Add(reminder);
        }

        (reminder.DueAt, reminder.NotifiedAt, reminder.CompletedAt) = (due, null, null);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (IdentityResolver.IsUniqueViolation(error))
        {
            // Set at the same moment from two devices: the other one is kept.
            throw new AppException(409, "reminder_conflict");
        }

        await MessageReminderRules.ChangedAsync(events, currentUser, request.MessageId, now, ct);
        return await MessageReminderRules.DtoAsync(db, reminder, place, now, ct);
    }
}

public sealed class CompleteMessageReminderHandler(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock)
    : IRequestHandler<CompleteMessageReminder, MessageReminderDto>
{
    public async Task<MessageReminderDto> Handle(CompleteMessageReminder request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var reminder = await db.MessageReminders.FirstOrDefaultAsync(r => r.UserId == currentUser.UserId && r.MessageId == request.MessageId, ct)
            ?? throw AppException.NotFound("reminder_not_found");
        var place = await MessageReminderRules.ReadableAsync(db, currentUser.UserId, request.MessageId, ct) ?? throw AppException.NotFound("reminder_not_found");
        reminder.CompletedAt = request.Completed ? reminder.CompletedAt ?? now : null;
        await db.SaveChangesAsync(ct);
        await MessageReminderRules.ChangedAsync(events, currentUser, request.MessageId, now, ct);
        return await MessageReminderRules.DtoAsync(db, reminder, place, now, ct);
    }
}

public sealed class RemoveMessageReminderHandler(BlueChatDbContext db, ICurrentUser currentUser, IUserEventPublisher events, TimeProvider clock)
    : IRequestHandler<RemoveMessageReminder>
{
    public async Task Handle(RemoveMessageReminder request, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var reminder = await db.MessageReminders.FirstOrDefaultAsync(r => r.UserId == currentUser.UserId && r.MessageId == request.MessageId, ct);
        if (reminder is null)
        {
            return;
        }

        reminder.DeletedAt = now;
        await db.SaveChangesAsync(ct);
        await MessageReminderRules.ChangedAsync(events, currentUser, request.MessageId, now, ct);
    }
}

/// <summary>
/// Tells reminders that came due, once each (T-046): in the activity feed, as a banner (a push where BlueChat is not open, a pop-up
/// where it is), or both, as the person chose. Each reminder is claimed with <c>FOR UPDATE SKIP LOCKED</c> and handled as its person, so
/// any number of API nodes can run it. One whose message is gone or out of reach is marked told without telling.
/// </summary>
public sealed class MessageReminderSweep(BlueChatDbContext db, IServiceScopeFactory scopes, TimeProvider clock)
{
    public const int BatchSize = 100;

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var due = await db.MessageReminders.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.DeletedAt == null && r.NotifiedAt == null && r.CompletedAt == null && r.DueAt <= now)
            .OrderBy(r => r.DueAt).Take(BatchSize).Select(r => new { r.Id, r.TenantId, r.UserId }).ToListAsync(ct);
        foreach (var row in due)
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<MessageReminderTeller>().TellAsync(row.Id, row.TenantId, row.UserId, ct);
        }

        return due.Count;
    }
}

public sealed class MessageReminderTeller(BlueChatDbContext db, JobIdentity identity, ActivityFeed activity, Infrastructure.Push.PushOutbox pushes,
    IUserEventPublisher events, TimeProvider clock)
{
    public async Task TellAsync(Guid id, Guid tenantId, Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var acting = await identity.ActAsAsync(tenantId, userId, ct);
        UserEvent? banner = null;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var reminder = (await db.MessageReminders.FromSql($"""
                    SELECT * FROM chat.message_reminders
                    WHERE id = {id} AND deleted_at IS NULL AND notified_at IS NULL AND completed_at IS NULL
                    FOR UPDATE SKIP LOCKED
                    """).IgnoreQueryFilters().ToListAsync(ct)).FirstOrDefault();
            if (reminder is null)
            {
                return;
            }

            reminder.NotifiedAt = now;
            if (acting == ResolveFailure.None && await MessageReminderRules.ReadableAsync(db, userId, reminder.MessageId, ct) is { } place)
            {
                var json = await db.UserSettings.AsNoTracking().Where(s => s.UserId == userId).Select(s => s.Settings).FirstOrDefaultAsync(ct);
                var how = (json is null ? null : JsonSerializer.Deserialize<UserSettingsDto>(json, UserSettingsDto.Json))?.ReminderNotifications ?? "both";
                var text = place.Message.BodyText;
                var preview = text.Length > 140 ? text[..139] + "…" : text;
                if (how is "both" or "feed")
                {
                    activity.Reminder(userId, reminder.ConversationId, reminder.MessageId, place.TeamId, place.ChannelId, preview);
                }

                if (how is "both" or "banner")
                {
                    pushes.Enqueue(tenantId, userId, PushKind.Reminder, place.Message.SenderId, null, reminder.MessageId, reminder.ConversationId);
                }

                banner = new UserEvent(Guid.CreateVersion7(), tenantId, userId, "reminder.due", JsonSerializer.SerializeToElement(new
                {
                    messageId = reminder.MessageId, conversationId = reminder.ConversationId, teamId = place.TeamId, channelId = place.ChannelId,
                    senderId = place.Message.SenderId, preview, banner = how is "both" or "banner",
                }, JsonSerializerOptions.Web), now);
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        await activity.PublishAsync(ct);
        if (banner is not null)
        {
            await events.PublishAsync(banner, ct);
        }
    }
}

/// <summary>Runs <see cref="MessageReminderSweep"/> every few seconds in the API process.</summary>
public sealed class MessageReminderWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<MessageReminderWorker> log) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var sweep = scope.ServiceProvider.GetRequiredService<MessageReminderSweep>();
                while (await sweep.RunAsync(stoppingToken) == MessageReminderSweep.BatchSize)
                {
                    // A full batch means more may be due; keep going before sleeping.
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Message reminder pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
