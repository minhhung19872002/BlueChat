using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Realtime;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace BlueChat.IntegrationTests;

/// <summary>Read receipts (T-037): "Seen" once every other member read, "Read by", personal setting, messaging policy,
/// 20-person limit.</summary>
[Collection(StackCollection.Name)]
public sealed class ChatReadReceiptsTests(StackFixture stack)
{
    [Fact]
    public async Task Seen_follows_the_slowest_reader_and_read_by_lists_the_readers()
    {
        var tenant = NewTenant();
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var carol = await PersonAsync(tenant, "Carol");
        var chat = await GroupAsync(alice, bob, carol);
        var first = await SendAsync(alice.Client, chat, "one");
        var second = await SendAsync(alice.Client, chat, "two");

        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var read = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(alice.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId != alice.Id) return; // shard channel: other users' events too (BUG-060)
            if (userEvent.Type == "chat.read") read.TrySetResult(userEvent);
        });

        (await ReceiptsAsync(alice.Client, chat)).GetProperty("seenUpTo").GetInt64().Should().Be(0);
        await ReadAsync(bob.Client, chat, second.Sequence);
        var readEvent = await read.Task.WaitAsync(TimeSpan.FromSeconds(5));
        readEvent.Payload.GetProperty("userId").GetGuid().Should().Be(bob.Id);
        (await ReceiptsAsync(alice.Client, chat)).GetProperty("seenUpTo").GetInt64().Should().Be(0, "Carol has not read yet");

        await ReadAsync(carol.Client, chat, first.Sequence);
        var receipts = await ReceiptsAsync(alice.Client, chat);
        receipts.GetProperty("available").GetBoolean().Should().BeTrue();
        receipts.GetProperty("seenUpTo").GetInt64().Should().Be(first.Sequence);
        (await ReadByAsync(alice.Client, chat, first.Id)).Should().BeEquivalentTo([bob.Id, carol.Id]);
        (await ReadByAsync(alice.Client, chat, second.Id)).Should().Equal(bob.Id);
        (await bob.Client.GetAsync($"/api/v1/chats/{chat}/messages/{first.Id}/read-by")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Turning_receipts_off_hides_them_both_ways_and_stops_read_events()
    {
        var tenant = NewTenant();
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var chat = await DirectAsync(alice.Client, bob.Id);
        var message = await SendAsync(alice.Client, chat, "private?");

        var settings = await DataAsync(await bob.Client.GetAsync("/api/v1/me/settings"));
        var off = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(settings.GetRawText())!;
        off["readReceiptsEnabled"] = JsonSerializer.SerializeToElement(false);
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", off));

        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var read = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(alice.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId != alice.Id) return; // shard channel: other users' events too (BUG-060)
            if (userEvent.Type == "chat.read") read.TrySetResult(userEvent);
        });
        await ReadAsync(bob.Client, chat, message.Sequence);

        (await ReceiptsAsync(alice.Client, chat)).GetProperty("available").GetBoolean().Should().BeFalse();
        (await ReceiptsAsync(bob.Client, chat)).GetProperty("available").GetBoolean().Should().BeFalse();
        (await ReadByAsync(alice.Client, chat, message.Id)).Should().BeEmpty();
        (await Task.WhenAny(read.Task, Task.Delay(TimeSpan.FromSeconds(1)))).Should().NotBeSameAs(read.Task);
    }

    [Fact]
    public async Task The_messaging_policy_can_force_receipts_on_or_off()
    {
        var tenant = NewTenant();
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var chat = await DirectAsync(alice.Client, bob.Id);
        var tenantId = await TenantIdAsync(alice.Id);

        await SetDefaultPolicyAsync(tenantId, """{"readReceipts":"OffForEveryone"}""");
        (await ReceiptsAsync(alice.Client, chat)).GetProperty("available").GetBoolean().Should().BeFalse();

        // Bob turned his own setting off, but the policy turns receipts on for everyone.
        var settings = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await DataAsync(await bob.Client.GetAsync("/api/v1/me/settings"))).GetRawText())!;
        settings["readReceiptsEnabled"] = JsonSerializer.SerializeToElement(false);
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", settings));
        await SetDefaultPolicyAsync(tenantId, """{"readReceipts":"OnForEveryone"}""");
        (await ReceiptsAsync(alice.Client, chat)).GetProperty("available").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Receipts_stop_above_twenty_people()
    {
        var tenant = NewTenant();
        var owner = await PersonAsync(tenant, "Owner");
        var others = new List<(HttpClient Client, Guid Id)>();
        for (var i = 0; i < ReceiptsLimit; i++)
        {
            others.Add(await PersonAsync(tenant, $"Member {i}"));
        }

        var big = await GroupAsync(owner, [.. others]);
        (await ReceiptsAsync(owner.Client, big)).GetProperty("available").GetBoolean().Should().BeFalse();
        var twenty = await GroupAsync(owner, [.. others.Take(ReceiptsLimit - 1)]);
        (await ReceiptsAsync(owner.Client, twenty)).GetProperty("available").GetBoolean().Should().BeTrue();
    }

    private const int ReceiptsLimit = 20;

    private static string NewTenant() => "chat-" + Guid.NewGuid().ToString("N")[..10];

    private async Task<Guid> TenantIdAsync(Guid userId)
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            return await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId).Select(user => user.TenantId).SingleAsync();
        }
    }

    private async Task SetDefaultPolicyAsync(Guid tenantId, string settings)
    {
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var policy = await db.Policies.FirstOrDefaultAsync(item => item.Type == PolicyType.Messaging && item.IsDefault);
            if (policy is null)
            {
                db.Policies.Add(new Policy { Type = PolicyType.Messaging, Name = "Global", IsDefault = true, Settings = settings });
            }
            else
            {
                policy.Settings = settings;
            }

            await db.SaveChangesAsync();
        }
    }

    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        var me = await DataAsync(await client.GetAsync("/api/v1/me"));
        return (client, me.GetProperty("userId").GetGuid());
    }

    private static async Task<Guid> GroupAsync((HttpClient Client, Guid Id) owner, params (HttpClient Client, Guid Id)[] members) =>
        (await DataAsync(await owner.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Group", participantIds = members.Select(member => member.Id).ToArray() }))).GetProperty("id").GetGuid();

    private static async Task<Guid> DirectAsync(HttpClient client, Guid userId) =>
        (await DataAsync(await client.PostAsJsonAsync("/api/v1/chats/direct", new { userId }))).GetProperty("id").GetGuid();

    private static async Task<(Guid Id, long Sequence)> SendAsync(HttpClient client, Guid conversationId, string text)
    {
        var sent = await DataAsync(await client.PostAsJsonAsync($"/api/v1/chats/{conversationId}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text }));
        return (sent.GetProperty("id").GetGuid(), sent.GetProperty("sequence").GetInt64());
    }

    private static async Task ReadAsync(HttpClient client, Guid conversationId, long sequence) =>
        await DataAsync(await client.PutAsJsonAsync($"/api/v1/chats/{conversationId}/read", new { sequence }));

    private static async Task<JsonElement> ReceiptsAsync(HttpClient client, Guid conversationId) =>
        await DataAsync(await client.GetAsync($"/api/v1/chats/{conversationId}/receipts"));

    private static async Task<List<Guid>> ReadByAsync(HttpClient client, Guid conversationId, Guid messageId) =>
        (await DataAsync(await client.GetAsync($"/api/v1/chats/{conversationId}/messages/{messageId}/read-by")))
            .EnumerateArray().Select(item => item.GetGuid()).ToList();

    private static Task<JsonElement> DataAsync(HttpResponseMessage response) => StackFixture.DataAsync(response);
}
