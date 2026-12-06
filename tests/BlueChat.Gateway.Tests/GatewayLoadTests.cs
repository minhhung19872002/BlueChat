using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using BlueChat.Gateway;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using BlueChat.TestSupport;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace BlueChat.Gateway.Tests;

/// <summary>Runs only with BC_LOAD=1 (a load measurement, not a check for every build).</summary>
public sealed class LoadFactAttribute : FactAttribute
{
    public LoadFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("BC_LOAD") != "1")
        {
            Skip = "Load measurement: set BC_LOAD=1 (docs/00 D68).";
        }
    }
}

/// <summary>
/// Gateway load (Phase 12, docs/00 Z7, D68): GW_CONNECTIONS people (2 000) each hold one WebSocket, spread over the two
/// gateway nodes; then GW_ROUNDS rounds (5) of one event per person through Valkey. Reports connections per second, the
/// gateway's memory per connection and the delivery latency.
/// </summary>
[Collection(GatewayCollection.Name)]
public sealed class GatewayLoadTests(GatewayFixture f, ITestOutputHelper output)
{
    private static int Env(string name, int fallback) => int.TryParse(Environment.GetEnvironmentVariable(name), out var v) ? v : fallback;

    private static double Percentile(List<double> sorted, double p) => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(p * sorted.Count))];

    [LoadFact]
    public async Task Thousands_of_connections_each_get_their_events()
    {
        var count = Env("GW_CONNECTIONS", 2000);
        var rounds = Env("GW_ROUNDS", 5);
        var tenant = "gwload-" + Guid.NewGuid().ToString("N")[..8];
        var users = Enumerable.Range(0, count).Select(i => TestUser.New(tenant, $"Load {i:D5}")).ToList();
        var received = new ConcurrentDictionary<(int User, int Round), long>();

        GC.Collect();
        var memoryBefore = GC.GetTotalMemory(forceFullCollection: true);
        var connections = new HubConnection[count];
        var clock = Stopwatch.StartNew();
        await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions { MaxDegreeOfParallelism = 32 }, async (i, ct) =>
        {
            var connection = new HubConnectionBuilder()
                .WithUrl((i % 2 == 0 ? f.Url1 : f.Url2) + EventsHub.Path, o =>
                {
                    var token = f.BlueId.Token(users[i]);
                    o.AccessTokenProvider = () => Task.FromResult<string?>(token);
                    o.Transports = HttpTransportType.WebSockets;
                    o.SkipNegotiation = true;
                })
                .Build();
            connection.On<JsonElement>(EventsHub.EventMethod, e =>
            {
                var payload = e.GetProperty("payload");
                received.TryAdd((payload.GetProperty("user").GetInt32(), payload.GetProperty("round").GetInt32()), Stopwatch.GetTimestamp());
            });
            await connection.StartAsync(ct);
            connections[i] = connection;
        });
        var connectSeconds = clock.Elapsed.TotalSeconds;
        GC.Collect();
        // Clients and both gateway nodes share this process: the difference covers both ends of each connection.
        var bytesPerConnection = (GC.GetTotalMemory(forceFullCollection: true) - memoryBefore) / count;

        Dictionary<string, Guid> ids;
        using (var scope = f.Node1.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BlueChatDbContext>();
            var subjects = users.Select(u => u.Subject).ToList();
            ids = await db.Users.IgnoreQueryFilters().Where(u => subjects.Contains(u.BlueIdUserId)).ToDictionaryAsync(u => u.BlueIdUserId, u => u.Id);
        }

        var tenantId = await ScopedTenantAsync(ids.Values.First());
        var publisher = new ValkeyUserEventPublisher(f.Valkey);
        var sent = new Dictionary<int, long>();
        for (var round = 0; round < rounds; round++)
        {
            var batch = users.Select((u, i) => new UserEvent(Guid.NewGuid(), tenantId, ids[u.Subject], "load.tick",
                JsonSerializer.SerializeToElement(new { user = i, round }), DateTimeOffset.UtcNow)).ToList();
            sent[round] = Stopwatch.GetTimestamp();
            await publisher.PublishManyAsync(batch);
            await Task.Delay(500);
        }

        for (var i = 0; i < 100 && received.Count < count * rounds; i++)
        {
            await Task.Delay(100);
        }

        var latencies = received.Select(kv => Stopwatch.GetElapsedTime(sent[kv.Key.Round], kv.Value).TotalMilliseconds).Order().ToList();
        var report = new
        {
            connections = count, connectSeconds = Math.Round(connectSeconds, 1), connectsPerSecond = Math.Round(count / connectSeconds),
            kilobytesPerConnection = Math.Round(bytesPerConnection / 1024.0, 1), events = count * rounds, delivered = received.Count,
            deliveryMs = new { p50 = Math.Round(Percentile(latencies, 0.5), 1), p95 = Math.Round(Percentile(latencies, 0.95), 1), p99 = Math.Round(Percentile(latencies, 0.99), 1) },
        };
        output.WriteLine(JsonSerializer.Serialize(report));
        await Task.WhenAll(connections.Where(c => c is not null).Select(c => c.DisposeAsync().AsTask()));
        received.Count.Should().Be(count * rounds, "every connection gets each of its events");
    }

    private async Task<Guid> ScopedTenantAsync(Guid userId)
    {
        using var scope = f.Node1.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<BlueChatDbContext>().Users.IgnoreQueryFilters().Where(u => u.Id == userId)
            .Select(u => u.TenantId).SingleAsync();
    }
}
