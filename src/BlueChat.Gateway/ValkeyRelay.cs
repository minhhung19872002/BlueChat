using System.Text.Json;
using BlueChat.Infrastructure.Realtime;
using Microsoft.AspNetCore.SignalR;
using StackExchange.Redis;

namespace BlueChat.Gateway;

/// <summary>
/// Valkey → local connections. Each Gateway node subscribes to all user-event shards and to the control channel, and
/// acts only on its own connections (<see cref="ConnectionRegistry"/>). Events of one user share one shard channel and
/// StackExchange.Redis delivers a subscription queue in order, so per-connection order is the publish order.
/// </summary>
public sealed class ValkeyRelay(
    IConnectionMultiplexer valkey, ConnectionRegistry registry, IHubContext<EventsHub> hub, UserConnectionLimiter limiter,
    TimeProvider clock, ILogger<ValkeyRelay> log) : BackgroundService
{
    public const string ControlChannelName = ConnectionKicks.ChannelName;

    public static RedisChannel ControlChannel => ConnectionKicks.Channel;

    private const int MaxEventBytes = 256 * 1024;

    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once both Valkey subscriptions are active (readiness probe, tests).</summary>
    public Task Ready => _ready.Task;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var sub = valkey.GetSubscriber();
        var events = await sub.SubscribeAsync(ValkeyUserEventPublisher.AllShards);
        events.OnMessage(async m => await DeliverAsync(m.Message, stoppingToken));
        var control = await sub.SubscribeAsync(ControlChannel);
        control.OnMessage(async m => await KickAsync(m.Message));
        _ready.TrySetResult();

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await limiter.RefreshAsync(registry.All().Select(c => (c.UserId, c.ConnectionId)));
                }
                catch (Exception error) when (error is RedisException or TimeoutException)
                {
                    // Letting it out would stop the whole node and drop everyone on it (BUG-198); a slot outlasts two missed rounds.
                    log.LogWarning(error, "Could not refresh the connection slots; trying again in the next round");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            try
            {
                await events.UnsubscribeAsync();
                await control.UnsubscribeAsync();
            }
            catch (Exception error) when (error is ObjectDisposedException or RedisException or TimeoutException)
            {
                // Shutting down: the connection went first (BUG-073); there is nothing left to unsubscribe from.
            }
        }
    }

    internal async Task DeliverAsync(RedisValue message, CancellationToken ct)
    {
        UserEvent? e;
        try
        {
            var bytes = (byte[]?)message;
            if (bytes is null)
            {
                return;
            }

            if (bytes.Length > MaxEventBytes)
            {
                // Should never happen (events are small notices); say so, as a dropped event is a message nobody sees.
                log.LogWarning("Dropped a user event of {Bytes} bytes, above the {Limit}-byte limit", bytes.Length, MaxEventBytes);
                return;
            }

            e = JsonSerializer.Deserialize<UserEvent>(bytes, ValkeyUserEventPublisher.Json);
        }
        catch (JsonException ex)
        {
            log.LogWarning(ex, "Dropped a malformed user event");
            return;
        }

        if (e is null)
        {
            return;
        }

        // Tenant must match the connection's tenant: an event can never cross tenants (spec §7.2).
        foreach (var c in registry.Of(e.TenantId, e.UserId))
        {
            try
            {
                await hub.Clients.Client(c.ConnectionId).SendAsync(EventsHub.EventMethod, e, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Could not deliver event {EventId} to {ConnectionId}", e.Id, c.ConnectionId);
            }
        }
    }

    internal Task KickAsync(RedisValue message)
    {
        UserControl? c;
        try
        {
            c = JsonSerializer.Deserialize<UserControl>((byte[])message!, ValkeyUserEventPublisher.Json);
        }
        catch (JsonException)
        {
            return Task.CompletedTask;
        }

        if (c is null)
        {
            return Task.CompletedTask;
        }

        if (c.TenantId == Guid.Empty && c.Session is null)
        {
            return Task.CompletedTask; // never "everyone everywhere"
        }

        var targets = c.TenantId == Guid.Empty ? registry.All()
            : c.UserId == Guid.Empty ? registry.All().Where(conn => conn.TenantId == c.TenantId)
            : registry.Of(c.TenantId, c.UserId);
        foreach (var conn in targets.Where(conn => c.Session is null || conn.Session == c.Session))
        {
            log.LogInformation("Closing {ConnectionId} of user {UserId}: {Reason}", conn.ConnectionId, c.UserId, c.Reason);
            conn.Context.Abort();
        }

        return Task.CompletedTask;
    }

    /// <summary>Publishes a kick to every Gateway node (the API does this when BlueID ends access).</summary>
    public static Task PublishKickAsync(IConnectionMultiplexer valkey, UserControl c) => ConnectionKicks.PublishAsync(valkey, c);
}

/// <summary>Readiness includes the Valkey subscriptions: a node that cannot receive events must not take traffic.</summary>
internal sealed class RelayHealthCheck(ValkeyRelay relay) : Microsoft.Extensions.Diagnostics.HealthChecks.IHealthCheck
{
    public Task<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult> CheckHealthAsync(
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext context, CancellationToken ct = default) =>
        Task.FromResult(relay.Ready.IsCompletedSuccessfully
            ? Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy()
            : Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy("valkey subscriptions not active"));
}
