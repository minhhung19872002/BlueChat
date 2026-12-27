using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.IntegrationTests;

/// <summary>Reply with quote (T-023), forward (T-024), pin a message for everyone (T-026), save a message (T-027).</summary>
[Collection(StackCollection.Name)]
public sealed class ChatReplyForwardPinSaveTests(StackFixture stack)
{
    [Fact]
    public async Task A_reply_quotes_the_original_as_it_is_now()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var original = (await SendAsync(alice.Client, chat, new string('x', 250))).GetProperty("id").GetGuid();
        var reply = await SendAsync(bob.Client, chat, "answer", replyTo: original);
        var quote = reply.GetProperty("replyTo");
        quote.GetProperty("id").GetGuid().Should().Be(original);
        quote.GetProperty("senderId").GetGuid().Should().Be(alice.Id);
        quote.GetProperty("preview").GetString().Should().Be(new string('x', 200) + "…");

        await DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{original}", new { text = "short" }));
        (await LastAsync(bob.Client, chat)).GetProperty("replyTo").GetProperty("preview").GetString().Should().Be("short");
        await DataAsync(await alice.Client.DeleteAsync($"/api/v1/chats/{chat}/messages/{original}"));
        var afterDelete = (await LastAsync(bob.Client, chat)).GetProperty("replyTo");
        afterDelete.GetProperty("isDeleted").GetBoolean().Should().BeTrue();
        afterDelete.GetProperty("preview").GetString().Should().BeEmpty();

        // Replying to a deleted message, or to one from another chat, is refused.
        await ExpectCodeAsync(await PostAsync(bob.Client, chat, "late", replyTo: original), HttpStatusCode.BadRequest, "reply_target_invalid");
        var (_, _, other) = await DirectChatAsync();
        await ExpectCodeAsync(await PostAsync(bob.Client, chat, "wrong chat", replyTo: other), HttpStatusCode.BadRequest, "reply_target_invalid");
    }

    [Fact]
    public async Task Forwarding_copies_up_to_five_readable_messages_in_their_original_order_with_a_note()
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var carol = await PersonAsync(tenant, "Carol");
        var source = await DirectAsync(alice.Client, bob.Id);
        var ids = new List<Guid>();
        foreach (var text in new[] { "one", "two", "three" })
        {
            ids.Add((await SendAsync(alice.Client, source, text)).GetProperty("id").GetGuid());
        }

        var target = await DirectAsync(alice.Client, carol.Id);
        var forwarded = await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{target}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(),
            text = "FYI",
            forward = new[] { ids[2], ids[0] }.Select(id => new { conversationId = source, messageId = id }),
        }));
        forwarded.GetProperty("bodyText").GetString().Should().Be("FYI");
        var copies = forwarded.GetProperty("forwarded").EnumerateArray().ToList();
        copies.Select(copy => copy.GetProperty("bodyText").GetString()).Should().Equal("one", "three");
        copies[0].GetProperty("senderId").GetGuid().Should().Be(alice.Id);
        // The writer's name goes with the copy: the chat it goes to may not know the writer (BUG-102).
        var aliceName = (await DataAsync(await alice.Client.GetAsync("/api/v1/me"))).GetProperty("displayName").GetString();
        copies[0].GetProperty("senderName").GetString().Should().Be(aliceName);

        // Carol cannot read the source chat, yet sees the copies; later edits of the source do not change them.
        await DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{source}/messages/{ids[0]}", new { text = "one (edited)" }));
        var seen = await LastAsync(carol.Client, target);
        seen.GetProperty("forwarded")[0].GetProperty("bodyText").GetString().Should().Be("one");
        (await carol.Client.GetAsync($"/api/v1/chats/{source}/messages")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // "Select the timestamp to open the original": for those who may read it there; Carol learns nothing, not even that it exists (T-980).
        var place = await DataAsync(await bob.Client.GetAsync($"/api/v1/messages/{source}/{ids[2]}/place"));
        (place.GetProperty("sequence").GetInt64(), place.GetProperty("teamId").ValueKind).Should().Be((3L, JsonValueKind.Null));
        await ExpectCodeAsync(await carol.Client.GetAsync($"/api/v1/messages/{source}/{ids[2]}/place"), HttpStatusCode.NotFound, "message_not_found");
        await ExpectCodeAsync(await alice.Client.GetAsync($"/api/v1/messages/{target}/{ids[2]}/place"), HttpStatusCode.NotFound, "message_not_found");

        // Carol cannot forward from a chat she is not in, a note-less forward is fine, more than five is refused.
        await ExpectCodeAsync(await carol.Client.PostAsJsonAsync($"/api/v1/chats/{target}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "",
            forward = new[] { new { conversationId = source, messageId = ids[1] } },
        }), HttpStatusCode.BadRequest, "forward_source_invalid");
        var bare = await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{target}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "",
            forward = new[] { new { conversationId = source, messageId = ids[1] } },
        }));
        bare.GetProperty("forwarded").GetArrayLength().Should().Be(1);
        (await alice.Client.PostAsJsonAsync($"/api/v1/chats/{target}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "too many",
            forward = Enumerable.Repeat(new { conversationId = source, messageId = ids[0] }, 6),
        })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task One_message_is_pinned_for_everyone_and_any_member_can_replace_or_unpin_it()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var first = (await SendAsync(alice.Client, chat, "agenda")).GetProperty("id").GetGuid();
        var second = (await SendAsync(bob.Client, chat, "new agenda")).GetProperty("id").GetGuid();
        (await DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{chat}/pinned-message"))).ValueKind.Should().Be(JsonValueKind.Null);

        var pinned = await DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/pinned-message", new { messageId = first }));
        pinned.GetProperty("pinnedBy").GetGuid().Should().Be(alice.Id);
        (await DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{chat}/pinned-message"))).GetProperty("message").GetProperty("id")
            .GetGuid().Should().Be(first);

        await DataAsync(await bob.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/pinned-message", new { messageId = second }));
        var replaced = await DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/pinned-message"));
        replaced.GetProperty("message").GetProperty("id").GetGuid().Should().Be(second);
        replaced.GetProperty("pinnedBy").GetGuid().Should().Be(bob.Id);

        (await DataAsync(await alice.Client.DeleteAsync($"/api/v1/chats/{chat}/pinned-message"))).ValueKind.Should().Be(JsonValueKind.Null);
        await ExpectCodeAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/pinned-message", new { messageId = Guid.NewGuid() }),
            HttpStatusCode.BadRequest, "pin_target_invalid");
    }

    [Fact]
    public async Task Parallel_pins_leave_exactly_one_pinned_message()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var ids = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            ids.Add((await SendAsync(i % 2 == 0 ? alice.Client : bob.Client, chat, $"m{i}")).GetProperty("id").GetGuid());
        }

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = ids.Select(async (id, index) =>
        {
            await start.Task;
            var client = index % 2 == 0 ? alice.Client : bob.Client;
            return (await client.PutAsJsonAsync($"/api/v1/chats/{chat}/pinned-message", new { messageId = id })).StatusCode;
        }).ToArray();
        start.SetResult();
        (await Task.WhenAll(tasks)).Should().AllBeEquivalentTo(HttpStatusCode.OK);

        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.Pins.IgnoreQueryFilters().CountAsync(pin => pin.ConversationId == chat && pin.DeletedAt == null)).Should().Be(1);
        }
    }

    [Fact]
    public async Task Saved_messages_follow_edits_show_deletion_and_stay_private()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var first = (await SendAsync(alice.Client, chat, "remember this")).GetProperty("id").GetGuid();
        var second = (await SendAsync(alice.Client, chat, "and this")).GetProperty("id").GetGuid();
        (await bob.Client.PutAsync($"/api/v1/chats/{chat}/messages/{first}/saved", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await bob.Client.PutAsync($"/api/v1/chats/{chat}/messages/{first}/saved", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        await DataAsync(await bob.Client.PutAsync($"/api/v1/chats/{chat}/messages/{second}/saved", null));

        await DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{first}", new { text = "remember this (v2)" }));
        await DataAsync(await alice.Client.DeleteAsync($"/api/v1/chats/{chat}/messages/{second}"));
        var saved = (await DataAsync(await bob.Client.GetAsync("/api/v1/chats/saved"))).EnumerateArray().ToList();
        saved.Select(item => item.GetProperty("message").GetProperty("id").GetGuid()).Should().Equal(second, first);
        saved[0].GetProperty("message").GetProperty("isDeleted").GetBoolean().Should().BeTrue();
        saved[1].GetProperty("message").GetProperty("bodyText").GetString().Should().Be("remember this (v2)");

        (await DataAsync(await alice.Client.GetAsync("/api/v1/chats/saved"))).GetArrayLength().Should().Be(0);
        await DataAsync(await bob.Client.DeleteAsync($"/api/v1/chats/{chat}/messages/{first}/saved"));
        (await DataAsync(await bob.Client.GetAsync("/api/v1/chats/saved"))).GetArrayLength().Should().Be(1);

        var (_, _, foreign) = await DirectChatAsync();
        await ExpectCodeAsync(await bob.Client.PutAsync($"/api/v1/chats/{foreign}/messages/{first}/saved", null),
            HttpStatusCode.NotFound, "conversation_not_found");
    }

    private async Task<((HttpClient Client, Guid Id) Alice, (HttpClient Client, Guid Id) Bob, Guid Chat)> DirectChatAsync()
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        return (alice, bob, await DirectAsync(alice.Client, bob.Id));
    }

    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        var me = await DataAsync(await client.GetAsync("/api/v1/me"));
        return (client, me.GetProperty("userId").GetGuid());
    }

    private static async Task<Guid> DirectAsync(HttpClient client, Guid userId) =>
        (await DataAsync(await client.PostAsJsonAsync("/api/v1/chats/direct", new { userId }))).GetProperty("id").GetGuid();

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, Guid conversationId, string text, Guid? replyTo = null) =>
        client.PostAsJsonAsync($"/api/v1/chats/{conversationId}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text, replyToMessageId = replyTo });

    private static async Task<JsonElement> SendAsync(HttpClient client, Guid conversationId, string text, Guid? replyTo = null) =>
        await DataAsync(await PostAsync(client, conversationId, text, replyTo));

    private static async Task<JsonElement> LastAsync(HttpClient client, Guid conversationId) =>
        (await DataAsync(await client.GetAsync($"/api/v1/chats/{conversationId}/messages"))).GetProperty("messages").EnumerateArray().Last();

    private static Task<JsonElement> DataAsync(HttpResponseMessage response) => StackFixture.DataAsync(response);

    private static async Task ExpectCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
