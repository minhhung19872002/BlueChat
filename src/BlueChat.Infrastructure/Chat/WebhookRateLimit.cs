using StackExchange.Redis;

namespace BlueChat.Infrastructure.Chat;

/// <summary>
/// How often one incoming webhook may post (docs/00 D48), from Microsoft Learn "Create and send messages"
/// (learn.microsoft.com/microsoftteams/platform/webhooks-and-connectors/how-to/connectors-using, read 2026-12-06): 4 in a
/// second, 60 in 30 seconds, 100 in an hour. Counted in Valkey so every API node shares the count.
/// </summary>
public sealed class WebhookRateLimit(IConnectionMultiplexer valkey, TimeProvider clock)
{
    public static readonly (TimeSpan Window, int Limit)[] Windows =
        [(TimeSpan.FromSeconds(1), 4), (TimeSpan.FromSeconds(30), 60), (TimeSpan.FromHours(1), 100)];

    /// <summary>Counts this request; false when any window is already full.</summary>
    public async Task<bool> TryTakeAsync(Guid webhookId)
    {
        var db = valkey.GetDatabase();
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var allowed = true;
        foreach (var (window, limit) in Windows)
        {
            var bucket = now / (long)window.TotalMilliseconds;
            var key = $"bc:hook:{webhookId:N}:{(long)window.TotalSeconds}:{bucket}";
            var count = await db.StringIncrementAsync(key);
            if (count == 1)
            {
                await db.KeyExpireAsync(key, window + TimeSpan.FromSeconds(1));
            }

            allowed &= count <= limit;
        }

        return allowed;
    }
}
