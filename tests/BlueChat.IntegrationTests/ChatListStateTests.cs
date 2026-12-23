using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Infrastructure.Realtime;
using BlueChat.TestSupport;
using StackExchange.Redis;

namespace BlueChat.IntegrationTests;

/// <summary>Per-person chat list state: pin and order (T-009), hide (T-010), mute (T-011), mark as unread (T-012).</summary>
[Collection(StackCollection.Name)]
public sealed class ChatListStateTests(StackFixture stack)
{
    [Fact]
    public async Task Pinned_chats_come_first_in_the_chosen_order_and_only_for_their_owner()
    {
        var (me, others) = await PeopleAsync(3);
        var chats = new List<Guid>();
        foreach (var other in others)
        {
            chats.Add(await DirectAsync(me.Client, other.Id));
            await SendAsync(me.Client, chats[^1], "hello");
        }

        // Without pins, the latest message comes first.
        (await IdsAsync(me.Client)).Should().Equal(chats[2], chats[1], chats[0]);
        await DataAsync(await me.Client.PutAsync($"/api/v1/chats/{chats[0]}/pin", null));
        var pinned = await DataAsync(await me.Client.PutAsync($"/api/v1/chats/{chats[1]}/pin", null));
        pinned.GetProperty("pinnedOrder").GetInt32().Should().Be(1);
        (await IdsAsync(me.Client)).Should().Equal(chats[0], chats[1], chats[2]);

        var reordered = await DataAsync(await me.Client.PutAsJsonAsync("/api/v1/chats/pins", new { conversationIds = new[] { chats[1], chats[0] } }));
        reordered.EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Should().Equal(chats[1], chats[0], chats[2]);
        await ExpectCodeAsync(await me.Client.PutAsJsonAsync("/api/v1/chats/pins", new { conversationIds = new[] { chats[1] } }),
            HttpStatusCode.Conflict, "pins_changed");

        // Pins are personal: the other side of the chat sees no pin.
        var theirs = await DataAsync(await others[0].Client.GetAsync("/api/v1/chats"));
        theirs[0].GetProperty("pinnedOrder").ValueKind.Should().Be(JsonValueKind.Null);

        await DataAsync(await me.Client.DeleteAsync($"/api/v1/chats/{chats[1]}/pin"));
        (await IdsAsync(me.Client)).Should().Equal(chats[0], chats[2], chats[1]);
    }

    [Fact]
    public async Task A_new_chat_without_messages_stands_by_when_it_was_made()
    {
        // BUG-202: it was under every chat with a message, however old.
        var (me, others) = await PeopleAsync(2);
        var older = await DirectAsync(me.Client, others[0].Id);
        await SendAsync(me.Client, older, "hello");
        var made = await DirectAsync(me.Client, others[1].Id);
        (await IdsAsync(me.Client)).Should().Equal(made, older);
        await SendAsync(me.Client, older, "again");
        (await IdsAsync(me.Client)).Should().Equal(older, made);
    }

    [Fact]
    public async Task A_hidden_chat_returns_when_someone_posts_and_can_be_found_to_unhide()
    {
        var (me, others) = await PeopleAsync(1);
        var chat = await DirectAsync(me.Client, others[0].Id);
        await DataAsync(await me.Client.PutAsync($"/api/v1/chats/{chat}/hidden", null));
        (await IdsAsync(me.Client)).Should().BeEmpty();
        var all = await DataAsync(await me.Client.GetAsync("/api/v1/chats?includeHidden=true"));
        all[0].GetProperty("hidden").GetBoolean().Should().BeTrue();

        await SendAsync(others[0].Client, chat, "are you there?");
        (await IdsAsync(me.Client)).Should().Equal(chat);

        await DataAsync(await me.Client.PutAsync($"/api/v1/chats/{chat}/hidden", null));
        await DataAsync(await me.Client.DeleteAsync($"/api/v1/chats/{chat}/hidden"));
        (await IdsAsync(me.Client)).Should().Equal(chat);
    }

    [Fact]
    public async Task Removing_a_one_on_one_chats_history_is_for_me_only_and_a_new_message_brings_back_only_what_follows()
    {
        // T-478: "removes a one-on-one chat from your list and search", "affects only you".
        var (me, others) = await PeopleAsync(2);
        var chat = await DirectAsync(me.Client, others[0].Id);
        await SendAsync(me.Client, chat, "old plan alpha");
        await SendAsync(others[0].Client, chat, "old reply alpha");
        var removed = await DataAsync(await me.Client.DeleteAsync($"/api/v1/chats/{chat}/history"));
        removed.GetProperty("hidden").GetBoolean().Should().BeTrue();
        (await IdsAsync(me.Client)).Should().BeEmpty();
        (await DataAsync(await me.Client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"))).GetProperty("messages").GetArrayLength().Should().Be(0);
        (await DataAsync(await me.Client.GetAsync($"/api/v1/chats/{chat}/search?q=alpha"))).GetRawText().Should().NotContain("old plan");
        // The other person keeps everything.
        (await DataAsync(await others[0].Client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"))).GetProperty("messages").GetArrayLength().Should().Be(2);

        await SendAsync(others[0].Client, chat, "new start");
        (await IdsAsync(me.Client)).Should().Equal(chat);
        var shown = (await DataAsync(await me.Client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"))).GetProperty("messages");
        shown.EnumerateArray().Select(m => m.GetProperty("bodyText").GetString()).Should().Equal("new start");

        // A group chat keeps its history: leaving is the way out of one.
        var group = (await DataAsync(await me.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Desk", participantIds = new[] { others[0].Id, others[1].Id } }))).GetProperty("id").GetGuid();
        await ExpectCodeAsync(await me.Client.DeleteAsync($"/api/v1/chats/{group}/history"), HttpStatusCode.BadRequest, "chat_history_remove_invalid");

        // T-588: leaving with "remove chat history" takes the group out of my list and my search; leaving without it keeps both.
        await SendAsync(others[0].Client, group, "group plan beta");
        await DataAsync(await others[1].Client.PostAsync($"/api/v1/chats/{group}/leave", null));
        (await IdsAsync(others[1].Client)).Should().Contain(group);
        await DataAsync(await me.Client.PostAsync($"/api/v1/chats/{group}/leave?removeHistory=true", null));
        (await IdsAsync(me.Client)).Should().NotContain(group);
        (await DataAsync(await me.Client.GetAsync("/api/v1/search?q=beta&scope=messages"))).GetRawText().Should().NotContain("group plan");
        (await DataAsync(await others[1].Client.GetAsync("/api/v1/search?q=beta&scope=messages"))).GetRawText().Should().Contain("group plan");
    }

    [Fact]
    public async Task Muting_has_an_optional_end_and_does_not_hide_unread_messages()
    {
        var (me, others) = await PeopleAsync(1);
        var chat = await DirectAsync(me.Client, others[0].Id);
        var forever = await DataAsync(await me.Client.PutAsync($"/api/v1/chats/{chat}/mute", null));
        forever.GetProperty("mutedUntil").GetDateTimeOffset().Should().Be(DateTimeOffset.MaxValue);

        var until = DateTimeOffset.UtcNow.AddHours(8);
        var timed = await DataAsync(await me.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/mute", new { until }));
        timed.GetProperty("mutedUntil").GetDateTimeOffset().Should().BeCloseTo(until, TimeSpan.FromMilliseconds(1));
        (await me.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/mute", new { until = DateTimeOffset.UtcNow.AddMinutes(-1) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await SendAsync(others[0].Client, chat, "still counted");
        var list = await DataAsync(await me.Client.GetAsync("/api/v1/chats"));
        list[0].GetProperty("unreadCount").GetInt64().Should().Be(1);

        var unmuted = await DataAsync(await me.Client.DeleteAsync($"/api/v1/chats/{chat}/mute"));
        unmuted.GetProperty("mutedUntil").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Reading_a_chat_tells_the_readers_own_sessions_so_badges_and_other_devices_follow()
    {
        var (me, others) = await PeopleAsync(1);
        var chat = await DirectAsync(me.Client, others[0].Id);
        var sequence = (await SendAsync(others[0].Client, chat, "news")).GetProperty("sequence").GetInt64();
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var received = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(me.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId == me.Id && userEvent.Type == "chat.list.changed") received.TrySetResult(userEvent);
        });

        await DataAsync(await me.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/read", new { sequence }));
        var listChanged = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        listChanged.Payload.GetProperty("conversationId").GetGuid().Should().Be(chat, "BUG-085: the reader's own badge did not follow");
    }

    [Fact]
    public async Task Mark_as_unread_lasts_until_the_chat_is_read_and_reaches_the_other_sessions()
    {
        var (me, others) = await PeopleAsync(1);
        var chat = await DirectAsync(me.Client, others[0].Id);
        var sequence = (await SendAsync(others[0].Client, chat, "news")).GetProperty("sequence").GetInt64();
        await DataAsync(await me.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/read", new { sequence }));

        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var received = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(me.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId != me.Id) return; // shard channel: other users' events too (BUG-060)
            if (userEvent.Type == "chat.list.changed") received.TrySetResult(userEvent);
        });

        var marked = await DataAsync(await me.Client.PostAsync($"/api/v1/chats/{chat}/unread", null));
        marked.GetProperty("markedUnread").GetBoolean().Should().BeTrue();
        (await received.Task.WaitAsync(TimeSpan.FromSeconds(5))).Payload.GetProperty("conversationId").GetGuid().Should().Be(chat);
        (await DataAsync(await me.Client.GetAsync("/api/v1/chats")))[0].GetProperty("markedUnread").GetBoolean().Should().BeTrue();

        // Opening the chat reads it again, even with nothing new.
        await DataAsync(await me.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/read", new { sequence }));
        (await DataAsync(await me.Client.GetAsync("/api/v1/chats")))[0].GetProperty("markedUnread").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task List_state_of_a_chat_the_caller_is_not_in_is_not_found()
    {
        var (me, others) = await PeopleAsync(2);
        var theirs = await DirectAsync(others[0].Client, others[1].Id);
        foreach (var response in new[]
                 {
                     await me.Client.PutAsync($"/api/v1/chats/{theirs}/pin", null),
                     await me.Client.PutAsync($"/api/v1/chats/{theirs}/hidden", null),
                     await me.Client.PutAsync($"/api/v1/chats/{theirs}/mute", null),
                     await me.Client.PostAsync($"/api/v1/chats/{theirs}/unread", null),
                 })
        {
            await ExpectCodeAsync(response, HttpStatusCode.NotFound, "conversation_not_found");
        }
    }

    [Fact]
    public async Task A_messaging_policy_may_keep_people_from_deleting_chats_for_themselves()
    {
        // T-629: AllowUserDeleteChat — "permanently delete their 1:1, group chat, and meeting chat as participants".
        var (me, others) = await PeopleAsync(2);
        var tenantId = (await DataAsync(await me.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var policy = new BlueChat.Domain.Policy { Type = BlueChat.Domain.PolicyType.Messaging, Name = "Keep chats", Settings = """{"allowUserDeleteChat":false}""" };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new BlueChat.Domain.PolicyAssignment { PolicyId = policy.Id, UserId = me.Id, Type = BlueChat.Domain.PolicyType.Messaging });
            await db.SaveChangesAsync();
        }

        (await DataAsync(await me.Client.GetAsync("/api/v1/me"))).GetProperty("deleteChat").GetBoolean().Should().BeFalse();
        var chat = await DirectAsync(me.Client, others[0].Id);
        await SendAsync(others[0].Client, chat, "keep this");
        await ExpectCodeAsync(await me.Client.DeleteAsync($"/api/v1/chats/{chat}/history"), HttpStatusCode.Forbidden, "chat_delete_disabled");
        var group = (await DataAsync(await me.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Desk", participantIds = new[] { others[0].Id, others[1].Id } }))).GetProperty("id").GetGuid();
        await ExpectCodeAsync(await me.Client.PostAsync($"/api/v1/chats/{group}/leave?removeHistory=true", null), HttpStatusCode.Forbidden, "chat_delete_disabled");
        // Leaving without removing the history stays open.
        await DataAsync(await me.Client.PostAsync($"/api/v1/chats/{group}/leave", null));
        (await IdsAsync(me.Client)).Should().Contain(chat);
    }

    [Fact]
    public async Task A_messaging_policy_without_chat_starts_no_chats_and_sends_nothing_in_them()
    {
        // T-634: AllowUserChat — "Set this to FALSE to prohibit all chat"; "chat is disabled for new one-on-one and group chats".
        var (me, others) = await PeopleAsync(2);
        var chat = await DirectAsync(me.Client, others[0].Id);
        await SendAsync(others[0].Client, chat, "said before");
        var tenantId = (await DataAsync(await me.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var policy = new BlueChat.Domain.Policy { Type = BlueChat.Domain.PolicyType.Messaging, Name = "No chat", Settings = """{"allowUserChat":false}""" };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new BlueChat.Domain.PolicyAssignment { PolicyId = policy.Id, UserId = me.Id, Type = BlueChat.Domain.PolicyType.Messaging });
            await db.SaveChangesAsync();
        }

        (await DataAsync(await me.Client.GetAsync("/api/v1/me"))).GetProperty("chat").GetBoolean().Should().BeFalse();
        await ExpectCodeAsync(await me.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hello" }),
            HttpStatusCode.Forbidden, "chat_disabled");
        await ExpectCodeAsync(await me.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = others[1].Id }), HttpStatusCode.Forbidden, "chat_disabled");
        await ExpectCodeAsync(await me.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Desk", participantIds = new[] { others[0].Id, others[1].Id } }), HttpStatusCode.Forbidden, "chat_disabled");
        // What was said stays readable; the other person still writes; one's own notes stay open.
        (await DataAsync(await me.Client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"))).GetProperty("messages").GetArrayLength().Should().Be(1);
        await SendAsync(others[0].Client, chat, "still there?");
        var notes = (await DataAsync(await me.Client.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
        await SendAsync(me.Client, notes, "note to self");
    }

    private async Task<((HttpClient Client, Guid Id) Me, List<(HttpClient Client, Guid Id)> Others)> PeopleAsync(int others)
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var me = await PersonAsync(tenant, "Me");
        var list = new List<(HttpClient, Guid)>();
        for (var i = 0; i < others; i++)
        {
            list.Add(await PersonAsync(tenant, $"Other {i}"));
        }

        return (me, list);
    }

    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        var me = await DataAsync(await client.GetAsync("/api/v1/me"));
        return (client, me.GetProperty("userId").GetGuid());
    }

    private static async Task<Guid> DirectAsync(HttpClient client, Guid userId) =>
        (await DataAsync(await client.PostAsJsonAsync("/api/v1/chats/direct", new { userId }))).GetProperty("id").GetGuid();

    private static async Task<JsonElement> SendAsync(HttpClient client, Guid conversationId, string text) =>
        await DataAsync(await client.PostAsJsonAsync($"/api/v1/chats/{conversationId}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text }));

    private static async Task<List<Guid>> IdsAsync(HttpClient client) =>
        (await DataAsync(await client.GetAsync("/api/v1/chats"))).EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList();

    private static Task<JsonElement> DataAsync(HttpResponseMessage response) => StackFixture.DataAsync(response);

    private static async Task ExpectCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
