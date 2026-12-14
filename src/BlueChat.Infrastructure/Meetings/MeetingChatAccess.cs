using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Meetings;

/// <summary>
/// Chat after a meeting (T-553; Microsoft Support "Chat in Microsoft Teams meetings", read 2026-12-14): "Attendees who were forwarded the
/// meeting occurrence or series" are among those who "can't access chat after a meeting". Their membership ends when the meeting does:
/// like anyone who left, they keep what was said up to then. Rows are claimed with SKIP LOCKED, so several API nodes can run it.
/// </summary>
public sealed class MeetingChatAccess(BlueChatDbContext db)
{
    public const int BatchSize = 200;

    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var rows = await db.ConversationMembers.FromSql($"""
                SELECT m.* FROM chat.conversation_members m
                WHERE m.deleted_at IS NULL AND m.left_at IS NULL AND m.access_ends_at IS NOT NULL AND m.access_ends_at <= {now}
                ORDER BY m.access_ends_at
                LIMIT {BatchSize}
                FOR UPDATE OF m SKIP LOCKED
                """).IgnoreQueryFilters().ToListAsync(ct);
        var ids = rows.Select(r => r.ConversationId).Distinct().ToList();
        var next = await db.Conversations.IgnoreQueryFilters().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.NextSequence, ct);
        foreach (var member in rows)
        {
            member.LeftAt = now;
            member.HistoryToSequence = next.GetValueOrDefault(member.ConversationId, 1) - 1;
            member.AccessEndsAt = null;
            member.UpdatedAt = now;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return rows.Count;
    }
}

/// <summary>Runs <see cref="MeetingChatAccess"/> every minute in the API process.</summary>
public sealed class MeetingChatAccessWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<MeetingChatAccessWorker> log) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var access = scope.ServiceProvider.GetRequiredService<MeetingChatAccess>();
                while (await access.RunAsync(clock.GetUtcNow(), stoppingToken) == MeetingChatAccess.BatchSize)
                {
                    // A full batch means more may be due; keep going before sleeping.
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Meeting chat access pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
