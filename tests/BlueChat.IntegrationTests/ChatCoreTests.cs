using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Infrastructure.Persistence;
using BlueChat.Infrastructure.Realtime;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;

namespace BlueChat.IntegrationTests;

[Collection(StackCollection.Name)]
public sealed class ChatCoreTests(StackFixture stack)
{
    private static string NewTenant() => "chat-" + Guid.NewGuid().ToString("N")[..10];

    [Fact]
    public async Task Self_chat_is_created_once_and_is_listed_for_its_owner()
    {
        var owner = TestUser.New(NewTenant(), "Personal notes");
        await ProvisionAsync(owner);
        using var client = stack.Client(stack.BlueId.Token(owner));

        var first = await StackFixture.DataAsync(await client.PostAsync("/api/v1/chats/self", null));
        var second = await StackFixture.DataAsync(await client.PostAsync("/api/v1/chats/self", null));
        first.GetProperty("id").GetGuid().Should().Be(second.GetProperty("id").GetGuid());

        var conversations = await StackFixture.DataAsync(await client.GetAsync("/api/v1/chats"));
        conversations.GetArrayLength().Should().Be(1);
        conversations[0].GetProperty("id").GetGuid().Should().Be(first.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Direct_chat_is_unique_and_messages_are_server_ordered_and_safe()
    {
        var tenant = NewTenant();
        var alice = TestUser.New(tenant, "Alice");
        var bob = TestUser.New(tenant, "Bob");
        var aliceId = await ProvisionAsync(alice);
        var bobId = await ProvisionAsync(bob);

        Guid conversationId;
        using (var client = stack.Client(stack.BlueId.Token(alice)))
        {
            var first = await StackFixture.DataAsync(await client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bobId }));
            var second = await StackFixture.DataAsync(await client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bobId }));
            conversationId = first.GetProperty("id").GetGuid();
            second.GetProperty("id").GetGuid().Should().Be(conversationId);

            var messageId = Guid.CreateVersion7();
            var sent = await StackFixture.DataAsync(await client.PostAsJsonAsync($"/api/v1/chats/{conversationId}/messages",
                new { clientMessageId = messageId, text = "<script>alert(1)</script>" }));
            sent.GetProperty("sequence").GetInt64().Should().Be(1);
            sent.GetProperty("bodyHtml").GetString().Should().Be("&lt;script&gt;alert(1)&lt;/script&gt;");

            var replay = await StackFixture.DataAsync(await client.PostAsJsonAsync($"/api/v1/chats/{conversationId}/messages",
                new { clientMessageId = messageId, text = "a changed resend must not overwrite" }));
            replay.GetProperty("id").GetGuid().Should().Be(sent.GetProperty("id").GetGuid());
            replay.GetProperty("sequence").GetInt64().Should().Be(1);
        }

        using (var client = stack.Client(stack.BlueId.Token(bob)))
        {
            var conversations = await StackFixture.DataAsync(await client.GetAsync("/api/v1/chats"));
            conversations.GetArrayLength().Should().Be(1);
            conversations[0].GetProperty("unreadCount").GetInt64().Should().Be(1);

            var messages = await StackFixture.DataAsync(await client.GetAsync($"/api/v1/chats/{conversationId}/messages"));
            messages.GetProperty("messages").GetArrayLength().Should().Be(1);
            messages.GetProperty("messages")[0].GetProperty("bodyText").GetString().Should().Be("<script>alert(1)</script>");

            var read = await StackFixture.DataAsync(await client.PutAsJsonAsync($"/api/v1/chats/{conversationId}/read", new { sequence = 999L }));
            read.GetProperty("lastReadSequence").GetInt64().Should().Be(1);
        }

        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.Conversations.IgnoreQueryFilters().CountAsync(conversation => conversation.Id == conversationId)).Should().Be(1);
            (await db.Messages.IgnoreQueryFilters().CountAsync(message => message.ConversationId == conversationId)).Should().Be(1);
            (await db.ConversationMembers.IgnoreQueryFilters().CountAsync(member => member.ConversationId == conversationId)).Should().Be(2);
            aliceId.Should().NotBe(bobId);
        }
    }

    [Fact]
    public async Task A_one_on_one_chat_is_named_after_the_other_person()
    {
        var tenant = NewTenant();
        var me = TestUser.New(tenant, "Minh");
        var ana = TestUser.New(tenant, "Ana");
        await ProvisionAsync(me);
        var anaId = await ProvisionAsync(ana);
        using var client = stack.Client(stack.BlueId.Token(me));
        var direct = (await StackFixture.DataAsync(await client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = anaId }))).GetProperty("id").GetGuid();

        var list = (await StackFixture.DataAsync(await client.GetAsync("/api/v1/chats"))).EnumerateArray()
            .ToDictionary(c => c.GetProperty("id").GetGuid(), c => c.GetProperty("title").GetString());
        list[direct].Should().Be("Ana", "a one-on-one chat shows the other person");

        using var anaClient = stack.Client(stack.BlueId.Token(ana));
        (await StackFixture.DataAsync(await anaClient.GetAsync("/api/v1/chats"))).EnumerateArray()
            .Single(c => c.GetProperty("id").GetGuid() == direct).GetProperty("title").GetString().Should().Be("Minh");
    }

    [Fact]
    public async Task A_named_group_chat_contains_only_the_requested_active_tenant_members()
    {
        var tenant = NewTenant();
        var owner = TestUser.New(tenant, "Group owner");
        var firstMember = TestUser.New(tenant, "First member");
        var secondMember = TestUser.New(tenant, "Second member");
        var ownerId = await ProvisionAsync(owner);
        var firstMemberId = await ProvisionAsync(firstMember);
        var secondMemberId = await ProvisionAsync(secondMember);
        Guid conversationId;
        using (var client = stack.Client(stack.BlueId.Token(owner)))
        {
            var group = await StackFixture.DataAsync(await client.PostAsJsonAsync("/api/v1/chats/group", new
            {
                title = "Launch planning",
                participantIds = new[] { firstMemberId, secondMemberId },
            }));
            conversationId = group.GetProperty("id").GetGuid();
            group.GetProperty("title").GetString().Should().Be("Launch planning");
            (await client.PostAsJsonAsync("/api/v1/chats/group", new
            {
                title = "Invalid",
                participantIds = new[] { ownerId, firstMemberId },
            })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        using (var client = stack.Client(stack.BlueId.Token(firstMember)))
        {
            var conversations = await StackFixture.DataAsync(await client.GetAsync("/api/v1/chats"));
            conversations.EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Should().Contain(conversationId);
        }

        var (scope, db) = stack.Db();
        await using (scope)
        {
            var members = await db.ConversationMembers.IgnoreQueryFilters().Where(member => member.ConversationId == conversationId)
                .OrderBy(member => member.UserId).Select(member => member.UserId).ToListAsync();
            members.Should().BeEquivalentTo(new[] { ownerId, firstMemberId, secondMemberId });
        }
    }

    [Fact]
    public async Task Three_truly_parallel_resends_create_one_message_with_one_sequence()
    {
        var tenant = NewTenant();
        var sender = TestUser.New(tenant, "Parallel sender");
        var recipient = TestUser.New(tenant, "Parallel recipient");
        await ProvisionAsync(sender);
        var recipientId = await ProvisionAsync(recipient);
        var token = stack.BlueId.Token(sender);
        Guid conversationId;
        using (var client = stack.Client(token))
        {
            var conversation = await StackFixture.DataAsync(await client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = recipientId }));
            conversationId = conversation.GetProperty("id").GetGuid();
        }

        var clientMessageId = Guid.CreateVersion7();
        using var gate = new SemaphoreSlim(0);
        var sends = Enumerable.Range(0, 3).Select(async _ =>
        {
            using var client = stack.Client(token);
            await gate.WaitAsync();
            return await client.PostAsJsonAsync($"/api/v1/chats/{conversationId}/messages",
                new { clientMessageId, text = "Only once" });
        }).ToList();
        gate.Release(3);
        var responses = await Task.WhenAll(sends);
        responses.Should().OnlyContain(response => response.StatusCode == HttpStatusCode.OK);
        var ids = new HashSet<Guid>();
        var sequences = new HashSet<long>();
        foreach (var response in responses)
        {
            var message = await StackFixture.DataAsync(response);
            ids.Add(message.GetProperty("id").GetGuid());
            sequences.Add(message.GetProperty("sequence").GetInt64());
        }

        ids.Should().ContainSingle();
        sequences.Should().Equal(1);
        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.Messages.IgnoreQueryFilters().CountAsync(message => message.ClientMessageId == clientMessageId)).Should().Be(1);
        }
    }

    [Fact]
    public async Task A_user_from_another_tenant_cannot_read_or_send_to_a_conversation()
    {
        var tenant = NewTenant();
        var alice = TestUser.New(tenant, "Tenant Alice");
        var bob = TestUser.New(tenant, "Tenant Bob");
        await ProvisionAsync(alice);
        var bobId = await ProvisionAsync(bob);
        Guid conversationId;
        using (var client = stack.Client(stack.BlueId.Token(alice)))
        {
            var conversation = await StackFixture.DataAsync(await client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bobId }));
            conversationId = conversation.GetProperty("id").GetGuid();
        }

        var outsider = TestUser.New(NewTenant(), "Outsider");
        await ProvisionAsync(outsider);
        using var outsideClient = stack.Client(stack.BlueId.Token(outsider));
        (await outsideClient.GetAsync($"/api/v1/chats/{conversationId}/messages")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await outsideClient.PostAsJsonAsync($"/api/v1/chats/{conversationId}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "not allowed" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Message_event_is_published_after_the_message_commits()
    {
        var tenant = NewTenant();
        var sender = TestUser.New(tenant, "Event sender");
        var recipient = TestUser.New(tenant, "Event recipient");
        await ProvisionAsync(sender);
        var recipientId = await ProvisionAsync(recipient);
        var senderToken = stack.BlueId.Token(sender);
        Guid conversationId;
        using (var client = stack.Client(senderToken))
        {
            var conversation = await StackFixture.DataAsync(await client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = recipientId }));
            conversationId = conversation.GetProperty("id").GetGuid();
        }

        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var received = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var edited = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(recipientId), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId != recipientId) return; // shard channel: other users' events too (BUG-060)
            if (userEvent.Type == "chat.message.created") received.TrySetResult(userEvent);
            if (userEvent.Type == "chat.message.updated") edited.TrySetResult(userEvent);
        });
        Guid messageId;
        using (var client = stack.Client(senderToken))
        {
            var message = await StackFixture.DataAsync(await client.PostAsJsonAsync($"/api/v1/chats/{conversationId}/messages",
                new { clientMessageId = Guid.CreateVersion7(), text = "Committed before emitted" }));
            messageId = message.GetProperty("id").GetGuid();
        }

        var userEvent = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        userEvent.Payload.GetProperty("conversationId").GetGuid().Should().Be(conversationId);
        // The chat list's preview travels with the notice (T-359), not the whole body.
        userEvent.Payload.GetProperty("message").GetProperty("preview").GetString().Should().Be("Committed before emitted");
        userEvent.Payload.GetProperty("message").GetProperty("senderName").GetString().Should().NotBeNullOrEmpty();
        using (var client = stack.Client(senderToken))
        {
            await StackFixture.DataAsync(await client.PutAsJsonAsync($"/api/v1/chats/{conversationId}/messages/{messageId}", new { text = "Committed,\nthen edited" }));
        }

        (await edited.Task.WaitAsync(TimeSpan.FromSeconds(5))).Payload.GetProperty("message").GetProperty("preview").GetString().Should().Be("Committed, then edited");
        var (scope, db) = stack.Db(userEvent.TenantId);
        await using (scope)
        {
            (await db.Messages.SingleAsync(message => message.Id == messageId)).BodyText.Should().Be("Committed,\nthen edited");
        }
    }

    [Fact]
    public async Task Messages_table_is_hash_partitioned_by_tenant()
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            await db.Database.OpenConnectionAsync();
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = """
                SELECT (SELECT partstrat = 'h' FROM pg_partitioned_table WHERE partrelid = 'chat.messages'::regclass),
                       (SELECT count(*) FROM pg_inherits WHERE inhparent = 'chat.messages'::regclass);
                """;
            await using var reader = await command.ExecuteReaderAsync();
            (await reader.ReadAsync()).Should().BeTrue();
            reader.GetBoolean(0).Should().BeTrue();
            reader.GetInt64(1).Should().Be(32);
        }
    }

    private async Task<Guid> ProvisionAsync(TestUser user)
    {
        using var client = stack.Client(stack.BlueId.Token(user));
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return me.GetProperty("userId").GetGuid();
    }
}
