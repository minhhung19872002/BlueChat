using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Common;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Chat;

/// <summary>Body of a scheduled message as stored in <c>chat.scheduled_messages.draft</c>.</summary>
public sealed record ScheduledDraft(string Text, MessageImportance Importance, Guid? ReplyToMessageId, string? Html = null)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}

/// <summary>Sends scheduled messages that are due (T-030). Due rows are claimed with <c>FOR UPDATE SKIP LOCKED</c> and
/// stay locked while they are sent, so several API nodes never send one twice, and an edit or cancel by the sender waits
/// for the send and then sees it was sent. Each send runs in a scope acting as the sender through
/// <see cref="IMessageStore"/>, with the client message id fixed at scheduling time, so a retry after a crash replays
/// instead of duplicating.</summary>
public sealed class ScheduledSender(BlueChatDbContext db, IServiceScopeFactory scopes, IUserEventPublisher events)
{
    public const int BatchSize = 50;

    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    /// <summary>Marker for "not sent yet, retry later" (not a failure the sender is told about).</summary>
    private const string RetryLater = "\u0000retry";

    public async Task<int> ProcessDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        // BUG-059: read the locked rows afresh on every pass; a reused context would hand back a tracked row with the text
        // and send time it saw before, overwriting a change the sender made meanwhile.
        db.ChangeTracker.Clear();
        var notices = new List<UserEvent>();
        int handled;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var due = await db.ScheduledMessages.FromSql($"""
                    SELECT * FROM chat.scheduled_messages
                    WHERE deleted_at IS NULL AND status = 'Pending' AND send_at <= {now}
                    ORDER BY send_at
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

            foreach (var row in due)
            {
                var failure = await SendAsync(row, ct);
                if (failure == RetryLater)
                {
                    continue;
                }

                if (failure is not null)
                {
                    row.Status = ScheduledMessageStatus.Failed;
                    row.FailureCode = failure;
                }

                notices.Add(new UserEvent(Guid.CreateVersion7(), row.TenantId, row.SenderId,
                    failure is null ? "chat.scheduled.sent" : "chat.scheduled.failed",
                    JsonSerializer.SerializeToElement(new { id = row.Id, conversationId = row.ConversationId, code = failure, text = failure is null ? null : Preview(row) }), now));
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        foreach (var notice in notices)
        {
            await events.PublishAsync(notice, ct);
        }

        return handled;
    }

    /// <summary>How the message begins, for the notice to its own sender: the chat may no longer be open to them.</summary>
    private static string Preview(ScheduledMessage row)
    {
        var text = JsonSerializer.Deserialize<ScheduledDraft>(row.Draft, ScheduledDraft.Json)!.Text;
        return text.Length <= 140 ? text : text[..(char.IsHighSurrogate(text[139]) ? 139 : 140)] + "…";
    }

    /// <summary>Returns null when sent, otherwise the error code that stopped it.</summary>
    private async Task<string?> SendAsync(ScheduledMessage row, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var failure = await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(row.TenantId, row.SenderId, ct);
        if (failure != ResolveFailure.None)
        {
            return failure == ResolveFailure.TenantSuspended ? "tenant_suspended" : "user_locked";
        }

        var draft = JsonSerializer.Deserialize<ScheduledDraft>(row.Draft, ScheduledDraft.Json)!;
        try
        {
            var stored = await scope.ServiceProvider.GetRequiredService<IMessageStore>().StoreAsync(new StoreMessageRequest(
                row.ConversationId, row.ClientMessageId, draft.Text, draft.Importance, draft.ReplyToMessageId, BodyHtml: draft.Html), ct);
            row.Status = ScheduledMessageStatus.Sent;
            row.SentMessageId = stored.Id;
            return null;
        }
        catch (AppException error)
        {
            return error.Code;
        }
        catch (Exception error) when (error is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Unexpected (database, network): try again later instead of holding up every row behind this one. A retry
            // replays with the same client message id, so it cannot send twice.
            row.SendAt = DateTimeOffset.UtcNow + RetryDelay;
            return RetryLater;
        }
    }
}

/// <summary>Runs <see cref="ScheduledSender"/> every few seconds in the API process.</summary>
public sealed class ScheduledSendWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ScheduledSendWorker> log) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var sender = scope.ServiceProvider.GetRequiredService<ScheduledSender>();
                while (await sender.ProcessDueAsync(clock.GetUtcNow(), stoppingToken) == ScheduledSender.BatchSize)
                {
                    // A full batch means more may be due; keep going before sleeping.
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Scheduled send pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
