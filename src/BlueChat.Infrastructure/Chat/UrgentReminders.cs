using System.Text.Json;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Chat;

/// <summary>Sends the due reminders of urgent messages (T-032). Rows are claimed with <c>FOR UPDATE SKIP LOCKED</c>, so
/// any number of API nodes can run it and each reminder goes out once. A reminder stops when the recipient has read the
/// message, left the chat, the message was deleted, or the ten reminders are used up. Each reminder is also a push for the
/// recipient's devices where BlueChat is not open, queued in the same transaction.</summary>
public sealed class UrgentReminders(BlueChatDbContext db, IUserEventPublisher events, Push.PushOutbox pushes)
{
    public const int BatchSize = 200;

    /// <summary>Processes one batch of reminders due at <paramref name="now"/>; returns how many rows it handled.</summary>
    public async Task<int> ProcessDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        // BUG-059: a context reused for several passes would hand back the rows it tracked before, with the Remaining and
        // NextAt it saw then, and overwrite what another pass (or node) wrote meanwhile: lost updates, so more than ten
        // reminders. Every pass reads the locked rows afresh.
        db.ChangeTracker.Clear();
        var outgoing = new List<UserEvent>();
        int handled;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var due = await db.UrgentNotifications.FromSql($"""
                    SELECT * FROM chat.urgent_notifications
                    WHERE deleted_at IS NULL AND next_at <= {now}
                    ORDER BY next_at
                    LIMIT {BatchSize}
                    FOR UPDATE SKIP LOCKED
                    """)
                .IgnoreQueryFilters().ToListAsync(ct);
            handled = due.Count;
            if (due.Count == 0)
            {
                await transaction.RollbackAsync(ct);
                return 0;
            }

            // Reminders span tenants, so every lookup names the tenant explicitly instead of relying on the filter.
            var messageIds = due.Select(row => row.MessageId).Distinct().ToArray();
            var conversationIds = due.Select(row => row.ConversationId).Distinct().ToArray();
            var live = (await db.Messages.IgnoreQueryFilters().Where(message => messageIds.Contains(message.Id) && message.DeletedAt == null)
                    .Select(message => new { message.TenantId, message.Id, message.SenderId }).ToListAsync(ct))
                .ToDictionary(message => (message.TenantId, message.Id), message => message.SenderId);
            var members = (await db.ConversationMembers.IgnoreQueryFilters().Where(member => conversationIds.Contains(member.ConversationId)
                    && member.DeletedAt == null)
                .Select(member => new { member.TenantId, member.ConversationId, member.UserId, member.LastReadSequence, member.LeftAt })
                .ToListAsync(ct))
                .ToDictionary(member => (member.TenantId, member.ConversationId, member.UserId));

            foreach (var row in due)
            {
                var stillDue = live.TryGetValue((row.TenantId, row.MessageId), out var sender)
                    && members.TryGetValue((row.TenantId, row.ConversationId, row.RecipientId), out var member)
                    && member.LeftAt is null && member.LastReadSequence < row.Sequence && row.Remaining > 0;
                if (!stillDue)
                {
                    row.DeletedAt = now;
                    continue;
                }

                outgoing.Add(new UserEvent(Guid.CreateVersion7(), row.TenantId, row.RecipientId, "chat.urgent.reminder",
                    JsonSerializer.SerializeToElement(new { conversationId = row.ConversationId, messageId = row.MessageId, remaining = row.Remaining - 1 }),
                    now));
                pushes.Enqueue(row.TenantId, row.RecipientId, Domain.PushKind.UrgentReminder, sender, null, row.MessageId, row.ConversationId);
                row.Remaining--;
                row.NextAt = now + MessageLimits.UrgentReminderInterval;
                if (row.Remaining == 0)
                {
                    row.DeletedAt = now;
                }
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        foreach (var userEvent in outgoing)
        {
            await events.PublishAsync(userEvent, ct);
        }

        return handled;
    }
}

/// <summary>Runs <see cref="UrgentReminders"/> every few seconds in the API process.</summary>
public sealed class UrgentReminderWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<UrgentReminderWorker> log) : BackgroundService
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
                var reminders = scope.ServiceProvider.GetRequiredService<UrgentReminders>();
                while (await reminders.ProcessDueAsync(clock.GetUtcNow(), stoppingToken) == UrgentReminders.BatchSize)
                {
                    // A full batch means more may be due; keep going before sleeping.
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Urgent reminder pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
