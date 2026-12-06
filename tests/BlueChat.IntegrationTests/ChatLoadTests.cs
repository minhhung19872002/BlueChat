using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Infrastructure.Realtime;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using Xunit.Abstractions;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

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
/// Chat load (Phase 12, docs/00 Z7, D68): many people send at once through the API (real PostgreSQL and Valkey, the API
/// in-process) and every recipient's event is heard on Valkey, as a gateway hears it. Reports messages per second and the
/// send and delivery latencies. LOAD_PEOPLE (200), LOAD_MESSAGES per person (50), LOAD_PARALLEL senders at once (64).
/// </summary>
[Collection(StackCollection.Name)]
public sealed class ChatLoadTests(StackFixture stack, ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static int Env(string name, int fallback) => int.TryParse(Environment.GetEnvironmentVariable(name), out var v) ? v : fallback;

    private static double Percentile(List<double> sorted, double p) => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(p * sorted.Count))];

    [LoadFact]
    public async Task Many_people_send_at_once_and_every_recipient_hears_each_message()
    {
        var people = Env("LOAD_PEOPLE", 200) / 2 * 2;
        var perPerson = Env("LOAD_MESSAGES", 50);
        var parallel = Env("LOAD_PARALLEL", 64);
        var tenant = "load-" + Guid.NewGuid().ToString("N")[..10];
        var clients = new List<(HttpClient Client, Guid Id)>();
        for (var i = 0; i < people; i++)
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, $"Person {i:D4}")), "en");
            clients.Add((client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        // Pairs chat one to one; each person sends to their partner.
        var chats = new Guid[people];
        for (var i = 0; i < people; i += 2)
        {
            var chat = (await DataAsync(await clients[i].Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = clients[i + 1].Id }))).GetProperty("id").GetGuid();
            chats[i] = chats[i + 1] = chat;
        }

        // Every recipient's "chat.message.created", heard like a gateway hears it.
        var ids = clients.Select(c => c.Id).ToHashSet();
        var heard = new ConcurrentDictionary<Guid, long>();
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.AllShards, (_, value) =>
        {
            var e = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (e.Type == "chat.message.created" && ids.Contains(e.UserId) && e.Payload.GetProperty("message").GetProperty("senderId").GetGuid() != e.UserId)
            {
                heard.TryAdd(e.Payload.GetProperty("message").GetProperty("id").GetGuid(), Stopwatch.GetTimestamp());
            }
        });

        // Transactions (each statement outside one counts as one) the database committed per message.
        async Task<long> CommitsAsync()
        {
            await Task.Delay(1500); // statistics are flushed about once a second
            var (scope, db) = stack.Db();
            await using (scope)
            {
                return await db.Database.SqlQueryRaw<long>("SELECT xact_commit AS \"Value\" FROM pg_stat_database WHERE datname = current_database()").SingleAsync();
            }
        }

        // One database round trip from here (the API's own path to PostgreSQL), median of 50.
        double roundTripMs;
        {
            var (scope, db) = stack.Db();
            await using (scope)
            {
                await db.Database.OpenConnectionAsync();
                var trips = new List<double>();
                for (var i = 0; i < 50; i++)
                {
                    var t = Stopwatch.GetTimestamp();
                    await db.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\"").SingleAsync();
                    trips.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                }

                roundTripMs = Math.Round(Percentile(trips.Order().ToList(), 0.5), 2);
            }
        }

        var commitsBefore = await CommitsAsync();
        var sentAt = new ConcurrentDictionary<Guid, long>();
        var sendLatency = new ConcurrentBag<double>();
        var failures = 0;
        var work = Enumerable.Range(0, people).SelectMany(p => Enumerable.Range(0, perPerson).Select(m => (p, m))).OrderBy(x => x.m).ToList();
        var clock = Stopwatch.StartNew();
        await Parallel.ForEachAsync(work, new ParallelOptions { MaxDegreeOfParallelism = parallel }, async (item, ct) =>
        {
            var start = Stopwatch.GetTimestamp();
            var response = await clients[item.p].Client.PostAsJsonAsync($"/api/v1/chats/{chats[item.p]}/messages",
                new { clientMessageId = Guid.NewGuid(), text = $"load {item.p}/{item.m}", importance = 0 }, ct);
            if (!response.IsSuccessStatusCode)
            {
                Interlocked.Increment(ref failures);
                return;
            }

            var id = (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("data").GetProperty("id").GetGuid();
            sentAt[id] = start;
            sendLatency.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        });
        var elapsed = clock.Elapsed;

        // Everything sent is heard (give the last events a moment).
        for (var i = 0; i < 100 && heard.Count < sentAt.Count; i++)
        {
            await Task.Delay(100);
        }

        var commitsPerMessage = Math.Round((double)(await CommitsAsync() - commitsBefore) / Math.Max(1, sentAt.Count), 1);
        var sends = sendLatency.OrderBy(x => x).ToList();
        var deliveries = sentAt.Where(kv => heard.ContainsKey(kv.Key)).Select(kv => Stopwatch.GetElapsedTime(kv.Value, heard[kv.Key]).TotalMilliseconds).OrderBy(x => x).ToList();
        var report = new
        {
            people, perPerson, parallel, messages = sentAt.Count, failures, seconds = Math.Round(elapsed.TotalSeconds, 2),
            perSecond = Math.Round(sentAt.Count / elapsed.TotalSeconds, 1),
            sendMs = new { p50 = Math.Round(Percentile(sends, 0.5), 1), p95 = Math.Round(Percentile(sends, 0.95), 1), p99 = Math.Round(Percentile(sends, 0.99), 1) },
            commitsPerMessage, roundTripMs, heard = deliveries.Count,
            deliveryMs = new { p50 = Math.Round(Percentile(deliveries, 0.5), 1), p95 = Math.Round(Percentile(deliveries, 0.95), 1), p99 = Math.Round(Percentile(deliveries, 0.99), 1) },
        };
        output.WriteLine(JsonSerializer.Serialize(report));
        Directory.CreateDirectory("out");
        await File.WriteAllTextAsync(Path.Combine("out", "load-chat.json"), JsonSerializer.Serialize(report, Indented));

        failures.Should().Be(0);
        deliveries.Count.Should().Be(sentAt.Count, "every recipient hears every message");
    }
}
