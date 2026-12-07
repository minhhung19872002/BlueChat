using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.IntegrationTests;

/// <summary>Edit, delete with undo, reactions (T-021, T-022, T-025) and catching up on missed changes.</summary>
[Collection(StackCollection.Name)]
public sealed class ChatMessageChangeTests(StackFixture stack)
{
    [Fact]
    public async Task Only_the_sender_edits_and_every_earlier_body_is_kept_as_a_version()
    {
        var chat = await DirectChatAsync();
        var sent = await SendAsync(chat.Alice, chat.Id, "first draft");
        var id = sent.GetProperty("id").GetGuid();

        var edited = await DataAsync(await chat.Alice.PutAsJsonAsync($"/api/v1/chats/{chat.Id}/messages/{id}", new { text = "second <b>draft</b>" }));
        edited.GetProperty("bodyText").GetString().Should().Be("second <b>draft</b>");
        edited.GetProperty("bodyHtml").GetString().Should().Be("second &lt;b&gt;draft&lt;/b&gt;");
        edited.GetProperty("editedAt").ValueKind.Should().Be(JsonValueKind.String);
        edited.GetProperty("changeSequence").GetInt64().Should().BeGreaterThan(sent.GetProperty("changeSequence").GetInt64());
        await DataAsync(await chat.Alice.PutAsJsonAsync($"/api/v1/chats/{chat.Id}/messages/{id}", new { text = "final" }));
        // Saving the same text again changes nothing.
        var same = await DataAsync(await chat.Alice.PutAsJsonAsync($"/api/v1/chats/{chat.Id}/messages/{id}", new { text = "final" }));

        await ExpectCodeAsync(await chat.Bob.PutAsJsonAsync($"/api/v1/chats/{chat.Id}/messages/{id}", new { text = "hijack" }),
            HttpStatusCode.Forbidden, "message_not_own");
        var seenByBob = await MessagesAsync(chat.Bob, chat.Id);
        seenByBob.Single().GetProperty("bodyText").GetString().Should().Be("final");
        seenByBob.Single().GetProperty("changeSequence").GetInt64().Should().Be(same.GetProperty("changeSequence").GetInt64());

        var (scope, db) = stack.Db();
        await using (scope)
        {
            var versions = await db.MessageVersions.IgnoreQueryFilters().Where(version => version.MessageId == id)
                .OrderBy(version => version.Version).Select(version => version.BodyText).ToListAsync();
            versions.Should().Equal("first draft", "second <b>draft</b>");
        }
    }

    [Fact]
    public async Task A_deleted_message_keeps_its_place_without_content_and_its_sender_can_undo()
    {
        var chat = await DirectChatAsync();
        var id = (await SendAsync(chat.Alice, chat.Id, "oops")).GetProperty("id").GetGuid();
        await DataAsync(await chat.Bob.PostAsJsonAsync($"/api/v1/chats/{chat.Id}/messages/{id}/reactions", new { emoji = "👍" }));

        await ExpectCodeAsync(await chat.Bob.DeleteAsync($"/api/v1/chats/{chat.Id}/messages/{id}"), HttpStatusCode.Forbidden, "message_not_own");
        var deleted = await DataAsync(await chat.Alice.DeleteAsync($"/api/v1/chats/{chat.Id}/messages/{id}"));
        deleted.GetProperty("isDeleted").GetBoolean().Should().BeTrue();

        var placeholder = (await MessagesAsync(chat.Bob, chat.Id)).Single();
        placeholder.GetProperty("isDeleted").GetBoolean().Should().BeTrue();
        placeholder.GetProperty("bodyText").GetString().Should().BeEmpty();
        placeholder.GetProperty("reactions").GetArrayLength().Should().Be(0);
        await ExpectCodeAsync(await chat.Alice.PutAsJsonAsync($"/api/v1/chats/{chat.Id}/messages/{id}", new { text = "edit" }),
            HttpStatusCode.Conflict, "message_deleted");
        await ExpectCodeAsync(await chat.Bob.PostAsJsonAsync($"/api/v1/chats/{chat.Id}/messages/{id}/reactions", new { emoji = "😀" }),
            HttpStatusCode.BadRequest, "reaction_not_allowed");

        var restored = await DataAsync(await chat.Alice.PostAsync($"/api/v1/chats/{chat.Id}/messages/{id}/restore", null));
        restored.GetProperty("isDeleted").GetBoolean().Should().BeFalse();
        var back = (await MessagesAsync(chat.Bob, chat.Id)).Single();
        back.GetProperty("bodyText").GetString().Should().Be("oops");
        back.GetProperty("reactions")[0].GetProperty("emoji").GetString().Should().Be("👍");
    }

    [Fact]
    public async Task A_messaging_policy_can_turn_off_editing_and_deleting()
    {
        var chat = await DirectChatAsync();
        var id = (await SendAsync(chat.Alice, chat.Id, "kept")).GetProperty("id").GetGuid();
        var (scope, db) = stack.Db(chat.TenantId);
        await using (scope)
        {
            var policy = new Policy { Type = PolicyType.Messaging, Name = "Locked", Settings = """{"allowEditSentMessages":false,"allowDeleteSentMessages":false}""" };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = chat.AliceId, Type = PolicyType.Messaging });
            await db.SaveChangesAsync();
        }

        await ExpectCodeAsync(await chat.Alice.PutAsJsonAsync($"/api/v1/chats/{chat.Id}/messages/{id}", new { text = "x" }),
            HttpStatusCode.Forbidden, "policy_denied");
        await ExpectCodeAsync(await chat.Alice.DeleteAsync($"/api/v1/chats/{chat.Id}/messages/{id}"), HttpStatusCode.Forbidden, "policy_denied");
        // The policy is assigned to Alice only.
        var bobs = (await SendAsync(chat.Bob, chat.Id, "mine")).GetProperty("id").GetGuid();
        (await chat.Bob.DeleteAsync($"/api/v1/chats/{chat.Id}/messages/{bobs}")).StatusCode.Should().Be(HttpStatusCode.OK);

        // The apps are told, so they do not offer what would be refused (BUG-133).
        var alice = await DataAsync(await chat.Alice.GetAsync("/api/v1/me"));
        (alice.GetProperty("editSentMessages").GetBoolean(), alice.GetProperty("deleteSentMessages").GetBoolean(), alice.GetProperty("urgentMessages").GetBoolean())
            .Should().Be((false, false, true));
        var bob = await DataAsync(await chat.Bob.GetAsync("/api/v1/me"));
        (bob.GetProperty("editSentMessages").GetBoolean(), bob.GetProperty("deleteSentMessages").GetBoolean()).Should().Be((true, true));
    }

    [Fact]
    public async Task Reactions_are_one_per_emoji_and_person_with_a_limit_of_twenty()
    {
        var chat = await DirectChatAsync();
        var id = (await SendAsync(chat.Alice, chat.Id, "react to me")).GetProperty("id").GetGuid();
        var path = $"/api/v1/chats/{chat.Id}/messages/{id}/reactions";

        await DataAsync(await chat.Alice.PostAsJsonAsync(path, new { emoji = "👍🏽" }));
        await DataAsync(await chat.Alice.PostAsJsonAsync(path, new { emoji = "👍🏽" }));
        var both = await DataAsync(await chat.Bob.PostAsJsonAsync(path, new { emoji = "👍🏽" }));
        both.GetProperty("reactions").GetArrayLength().Should().Be(1);
        both.GetProperty("reactions")[0].GetProperty("userIds").EnumerateArray().Select(user => user.GetGuid())
            .Should().Equal(chat.AliceId, chat.BobId);

        var removed = await DataAsync(await chat.Alice.PostAsJsonAsync($"{path}/remove", new { emoji = "👍🏽" }));
        removed.GetProperty("reactions")[0].GetProperty("userIds").GetArrayLength().Should().Be(1);
        await DataAsync(await chat.Alice.PostAsJsonAsync(path, new { emoji = "👍🏽" }));

        foreach (var invalid in new[] { "a", "👍👍", "", "\u0001", "<script>" })
        {
            (await chat.Alice.PostAsJsonAsync(path, new { emoji = invalid })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        var emoji = Enumerable.Range(0x1F600, 19).Select(char.ConvertFromUtf32).ToArray();
        foreach (var item in emoji)
        {
            await DataAsync(await chat.Alice.PostAsJsonAsync(path, new { emoji = item }));
        }

        await ExpectCodeAsync(await chat.Alice.PostAsJsonAsync(path, new { emoji = "🎉" }), HttpStatusCode.BadRequest, "reaction_limit");
    }

    [Fact]
    public async Task A_client_that_missed_events_catches_up_from_its_change_cursor()
    {
        var chat = await DirectChatAsync();
        var first = (await SendAsync(chat.Alice, chat.Id, "one")).GetProperty("id").GetGuid();
        var page = await DataAsync(await chat.Bob.GetAsync($"/api/v1/chats/{chat.Id}/messages"));
        var cursor = page.GetProperty("changeCursor").GetInt64();

        // Bob is offline while these happen.
        await DataAsync(await chat.Alice.PutAsJsonAsync($"/api/v1/chats/{chat.Id}/messages/{first}", new { text = "one (edited)" }));
        var second = (await SendAsync(chat.Alice, chat.Id, "two")).GetProperty("id").GetGuid();
        await DataAsync(await chat.Alice.PostAsJsonAsync($"/api/v1/chats/{chat.Id}/messages/{first}/reactions", new { emoji = "❤️" }));

        var changes = await DataAsync(await chat.Bob.GetAsync($"/api/v1/chats/{chat.Id}/changes?after={cursor}"));
        var changed = changes.GetProperty("messages").EnumerateArray().ToList();
        changed.Select(message => message.GetProperty("id").GetGuid()).Should().Equal(second, first);
        changed[1].GetProperty("bodyText").GetString().Should().Be("one (edited)");
        changed[1].GetProperty("reactions")[0].GetProperty("emoji").GetString().Should().Be("❤️");
        var next = changes.GetProperty("changeCursor").GetInt64();
        next.Should().Be(changed.Max(message => message.GetProperty("changeSequence").GetInt64()));

        var none = await DataAsync(await chat.Bob.GetAsync($"/api/v1/chats/{chat.Id}/changes?after={next}"));
        none.GetProperty("messages").GetArrayLength().Should().Be(0);
        none.GetProperty("changeCursor").GetInt64().Should().Be(next);

        var paged = await DataAsync(await chat.Bob.GetAsync($"/api/v1/chats/{chat.Id}/changes?after={cursor}&limit=1"));
        paged.GetProperty("hasMore").GetBoolean().Should().BeTrue();
        paged.GetProperty("changeCursor").GetInt64().Should().Be(paged.GetProperty("messages")[0].GetProperty("changeSequence").GetInt64());
    }

    [Fact]
    public async Task Parallel_reactions_from_many_people_each_get_their_own_change_number()
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var owner = await PersonAsync(tenant, "Owner");
        var others = new List<(HttpClient Client, Guid Id)>();
        for (var i = 0; i < 8; i++)
        {
            others.Add(await PersonAsync(tenant, $"Reactor {i}"));
        }

        var group = await DataAsync(await owner.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Busy", participantIds = others.Select(other => other.Id).ToArray() }));
        var groupId = group.GetProperty("id").GetGuid();
        var id = (await SendAsync(owner.Client, groupId, "vote")).GetProperty("id").GetGuid();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = others.Select(async other =>
        {
            await start.Task;
            return await DataAsync(await other.Client.PostAsJsonAsync($"/api/v1/chats/{groupId}/messages/{id}/reactions", new { emoji = "✅" }));
        }).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(tasks);

        results.Select(result => result.GetProperty("changeSequence").GetInt64()).Distinct().Count().Should().Be(others.Count);
        var final = (await MessagesAsync(owner.Client, groupId)).Last();
        final.GetProperty("reactions")[0].GetProperty("userIds").GetArrayLength().Should().Be(others.Count);
    }

    [Theory]
    [InlineData("👍", true)]
    [InlineData("👍🏽", true)]
    [InlineData("👨‍👩‍👧", true)]
    [InlineData("🇻🇳", true)]
    [InlineData("1️⃣", true)]
    [InlineData("❤️", true)]
    [InlineData("a", false)]
    [InlineData("1", false)]
    [InlineData("👍👍", false)]
    [InlineData("🇻", false)]
    [InlineData("", false)]
    public void Emoji_validation_accepts_exactly_one_emoji(string value, bool valid) => Emoji.IsSingle(value).Should().Be(valid);

    private sealed record Chat(Guid Id, Guid TenantId, HttpClient Alice, Guid AliceId, HttpClient Bob, Guid BobId);

    private async Task<Chat> DirectChatAsync()
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var chat = await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }));
        var (scope, db) = stack.Db();
        await using (scope)
        {
            var tenantId = await db.Users.IgnoreQueryFilters().Where(user => user.Id == alice.Id).Select(user => user.TenantId).SingleAsync();
            return new Chat(chat.GetProperty("id").GetGuid(), tenantId, alice.Client, alice.Id, bob.Client, bob.Id);
        }
    }

    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        var me = await DataAsync(await client.GetAsync("/api/v1/me"));
        return (client, me.GetProperty("userId").GetGuid());
    }

    private static async Task<JsonElement> SendAsync(HttpClient client, Guid conversationId, string text) =>
        await DataAsync(await client.PostAsJsonAsync($"/api/v1/chats/{conversationId}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text }));

    private static async Task<List<JsonElement>> MessagesAsync(HttpClient client, Guid conversationId) =>
        (await DataAsync(await client.GetAsync($"/api/v1/chats/{conversationId}/messages"))).GetProperty("messages")
            .EnumerateArray().ToList();

    private static Task<JsonElement> DataAsync(HttpResponseMessage response) => StackFixture.DataAsync(response);

    private static async Task ExpectCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
