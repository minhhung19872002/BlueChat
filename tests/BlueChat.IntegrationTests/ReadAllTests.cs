using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;
using FluentAssertions;

namespace BlueChat.IntegrationTests;

[Collection(StackCollection.Name)]
public sealed class ReadAllTests(StackFixture stack)
{
    [Fact]
    public async Task Marking_all_read_clears_every_unread_chat_and_marked_unread_one()
    {
        var tenant = "readall-" + Guid.NewGuid().ToString("N")[..10];
        var alice = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Alice")));
        var bob = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Bob")));
        var carol = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Carol")));
        async Task<Guid> IdAsync(HttpClient client) => (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var aliceId = await IdAsync(alice);
        await IdAsync(carol);
        async Task<Guid> ChatWithAliceAsync(HttpClient from)
        {
            var chat = (await StackFixture.DataAsync(await from.PostAsJsonAsync("/api/v1/chats/direct", new { userId = aliceId }))).GetProperty("id").GetGuid();
            await StackFixture.DataAsync(await from.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "hello" }));
            return chat;
        }

        var fromBob = await ChatWithAliceAsync(bob);
        var fromCarol = await ChatWithAliceAsync(carol);
        var self = (await StackFixture.DataAsync(await alice.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await alice.PostAsync($"/api/v1/chats/{self}/unread", null));
        async Task<Dictionary<Guid, JsonElement>> ListAsync() => (await StackFixture.DataAsync(await alice.GetAsync("/api/v1/chats")))
            .EnumerateArray().ToDictionary(chat => chat.GetProperty("id").GetGuid());
        (await ListAsync())[fromBob].GetProperty("unreadCount").GetInt32().Should().Be(1);

        (await StackFixture.DataAsync(await alice.PostAsync("/api/v1/chats/read-all", null))).GetProperty("changed").GetInt32().Should().Be(3);
        var after = await ListAsync();
        foreach (var chat in new[] { fromBob, fromCarol, self })
        {
            after[chat].GetProperty("unreadCount").GetInt32().Should().Be(0);
            after[chat].GetProperty("markedUnread").GetBoolean().Should().BeFalse();
        }

        (await StackFixture.DataAsync(await alice.PostAsync("/api/v1/chats/read-all", null))).GetProperty("changed").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task A_chat_with_an_unread_message_naming_me_is_marked_until_read()
    {
        var tenant = "mentionmark-" + Guid.NewGuid().ToString("N")[..10];
        var alice = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Alice")));
        var bob = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Bob")));
        var aliceId = (await StackFixture.DataAsync(await alice.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await StackFixture.DataAsync(await bob.GetAsync("/api/v1/me"));
        var chat = (await StackFixture.DataAsync(await bob.PostAsJsonAsync("/api/v1/chats/direct", new { userId = aliceId }))).GetProperty("id").GetGuid();
        async Task SendAsync(string html) => await StackFixture.DataAsync(await bob.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "x", html }));
        async Task<bool> MarkedAsync() => (await StackFixture.DataAsync(await alice.GetAsync("/api/v1/chats"))).EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == chat).GetProperty("mentionedUnread").GetBoolean();

        await SendAsync("<p>plain</p>");
        (await MarkedAsync()).Should().BeFalse();
        await SendAsync($"""<p><span data-type="mention" data-id="{aliceId}">@Alice</span> look</p>""");
        (await MarkedAsync()).Should().BeTrue();
        await StackFixture.DataAsync(await alice.PostAsync("/api/v1/chats/read-all", null));
        (await MarkedAsync()).Should().BeFalse();

        // @everyone in a group chat counts too.
        var carol = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Carol")));
        var carolId = (await StackFixture.DataAsync(await carol.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var group = (await StackFixture.DataAsync(await bob.PostAsJsonAsync("/api/v1/chats/group", new { title = "Crew", participantIds = new[] { aliceId, carolId } })))
            .GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await bob.PostAsJsonAsync($"/api/v1/chats/{group}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "x",
            html = """<p><span data-type="mention" data-id="everyone">@everyone</span> standup</p>""" }));
        (await StackFixture.DataAsync(await alice.GetAsync("/api/v1/chats"))).EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == group).GetProperty("mentionedUnread").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task The_chat_list_shows_the_newest_message_and_who_sent_it()
    {
        var tenant = "listpreview-" + Guid.NewGuid().ToString("N")[..10];
        var alice = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Alice Tran")));
        var bob = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Bob Le")));
        var aliceId = (await StackFixture.DataAsync(await alice.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var bobId = (await StackFixture.DataAsync(await bob.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var chat = (await StackFixture.DataAsync(await bob.PostAsJsonAsync("/api/v1/chats/direct", new { userId = aliceId }))).GetProperty("id").GetGuid();
        async Task<Guid> SendAsync(HttpClient from, string text) => (await StackFixture.DataAsync(await from.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text }))).GetProperty("id").GetGuid();
        async Task<JsonElement> ItemAsync() => (await StackFixture.DataAsync(await alice.GetAsync("/api/v1/chats"))).EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == chat);

        await SendAsync(bob, "first");
        var last = await SendAsync(bob, "Lunch at noon?\n" + new string('x', 300));
        var item = await ItemAsync();
        item.GetProperty("lastSenderId").GetGuid().Should().Be(bobId);
        item.GetProperty("lastSenderName").GetString().Should().Be("Bob Le");
        var preview = item.GetProperty("lastPreview").GetString()!;
        preview.Should().StartWith("Lunch at noon? xxx", "line breaks fold into spaces");
        preview.Length.Should().BeLessThanOrEqualTo(100);

        // A deleted message gives way to the one before it.
        await StackFixture.DataAsync(await bob.DeleteAsync($"/api/v1/chats/{chat}/messages/{last}"));
        (await ItemAsync()).GetProperty("lastPreview").GetString().Should().Be("first");
        await SendAsync(alice, "sure");
        (await ItemAsync()).GetProperty("lastSenderId").GetGuid().Should().Be(aliceId);
    }
}
