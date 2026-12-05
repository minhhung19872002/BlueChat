using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// Closes breakout rooms whose timer ran out (T-169), as the meeting's organiser in its tenant. Several API nodes may run
/// it at once: closing is idempotent (an already closed room is skipped).
/// </summary>
public sealed class BreakoutTimers(BlueChatDbContext db, IServiceScopeFactory scopes)
{
    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        var due = await db.BreakoutRooms.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.DeletedAt == null && r.Open && r.ClosesAt != null && r.ClosesAt <= now)
            .Select(r => new { r.MeetingId, r.TenantId }).Distinct().Take(100).ToListAsync(ct);
        foreach (var item in due)
        {
            await using var scope = scopes.CreateAsyncScope();
            var organizer = await db.Meetings.IgnoreQueryFilters().AsNoTracking().Where(m => m.Id == item.MeetingId).Select(m => m.OrganizerId).FirstAsync(ct);
            if (await scope.ServiceProvider.GetRequiredService<JobIdentity>().ActAsAsync(item.TenantId, organizer, ct) != ResolveFailure.None)
            {
                continue;
            }

            var meeting = await scope.ServiceProvider.GetRequiredService<BlueChatDbContext>().Meetings.FirstAsync(m => m.Id == item.MeetingId, ct);
            await scope.ServiceProvider.GetRequiredService<Breakouts>().CloseAllAsync(meeting, ct);
        }

        return due.Count;
    }
}

public sealed class BreakoutTimerWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<BreakoutTimerWorker> log) : BackgroundService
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
                await scope.ServiceProvider.GetRequiredService<BreakoutTimers>().RunAsync(clock.GetUtcNow(), stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Breakout timer sweep failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
