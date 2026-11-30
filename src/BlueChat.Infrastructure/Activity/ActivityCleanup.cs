using BlueChat.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlueChat.Infrastructure.Activity;

/// <summary>Removes feed entries past the 30 days they are kept, for every tenant, a batch at a time.</summary>
public sealed class ActivityCleanup(BlueChatDbContext db)
{
    public const int BatchSize = 5_000;

    public async Task<int> RunAsync(DateTimeOffset now, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var before = now - ActivityFeed.Retention;
        var ids = await db.ActivityItems.IgnoreQueryFilters().Where(item => item.CreatedAt <= before)
            .OrderBy(item => item.CreatedAt).Select(item => item.Id).Take(BatchSize).ToListAsync(ct);
        return ids.Count == 0 ? 0 : await db.ActivityItems.IgnoreQueryFilters().Where(item => ids.Contains(item.Id)).ExecuteDeleteAsync(ct);
    }
}

public sealed class ActivityCleanupWorker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<ActivityCleanupWorker> log) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var cleanup = scope.ServiceProvider.GetRequiredService<ActivityCleanup>();
                while (await cleanup.RunAsync(clock.GetUtcNow(), stoppingToken) == ActivityCleanup.BatchSize)
                {
                    // Keep going while full batches come back.
                }
            }
            catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                log.LogError(error, "Activity cleanup pass failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
