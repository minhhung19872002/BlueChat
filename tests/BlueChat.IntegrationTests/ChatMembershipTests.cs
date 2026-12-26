using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.IntegrationTests;

/// <summary>Group chat membership (T-002, T-003, T-005, T-006, T-007). Expected behaviour follows the Microsoft support
/// pages cited in docs/doi-chieu-teams.md.</summary>
[Collection(StackCollection.Name)]
public sealed class ChatMembershipTests(StackFixture stack)
{
    private const int HistoryNone = 0;
    private const int HistoryDays = 1;
    private const int HistoryAll = 2;

    [Fact]
    public async Task A_group_chat_without_a_name_is_named_after_its_people_until_someone_names_it()
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Ann", "Ben", "Cy", "Dan", "Eve" })
        {
            people.Add(await AddUserAsync(tenant, name));
        }

        var created = await StackFixture.DataAsync(await PostAsync(people[0], "/api/v1/chats/group",
            new { title = "  ", participantIds = people.Skip(1).Select(p => p.Id).ToArray() }));
        (created.GetProperty("title").GetString(), created.GetProperty("unnamed").GetBoolean()).Should().Be(("Ben, Cy, Dan +1", true));
        var id = created.GetProperty("id").GetGuid();
        await SendAsync(people[0], id, "khoai lang");

        async Task<(string?, bool)> NameAsync(Person person)
        {
            using var client = stack.Client(stack.BlueId.Token(person.User));
            var chat = (await StackFixture.DataAsync(await client.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == id);
            return (chat.GetProperty("title").GetString(), chat.GetProperty("unnamed").GetBoolean());
        }

        // Each reads the others' names; a named chat has one name for everyone.
        (await NameAsync(people[1])).Should().Be(("Ann, Cy, Dan +1", true));
        // Search results and the activity feed name the place the same way.
        await StackFixture.DataAsync(await PostAsync(people[0], $"/api/v1/chats/{id}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(),
            text = "@Ben",
            html = $"<p><span data-type=\"mention\" data-id=\"{people[1].Id}\">@Ben</span></p>",
        }));
        using (var ben = stack.Client(stack.BlueId.Token(people[1].User)))
        {
            (await StackFixture.DataAsync(await ben.GetAsync("/api/v1/search?q=khoai"))).GetProperty("messages").EnumerateArray().Single()
                .GetProperty("place").GetString().Should().Be("Ann, Cy, Dan +1");
            (await StackFixture.DataAsync(await ben.GetAsync("/api/v1/activity"))).EnumerateArray().Single(a => a.GetProperty("kind").GetInt32() == 0)
                .GetProperty("place").GetString().Should().Be("Ann, Cy, Dan +1");
        }

        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.Conversations.IgnoreQueryFilters().SingleAsync(c => c.Id == id)).Title.Should().BeNull();
        }

        using (var ann = stack.Client(stack.BlueId.Token(people[0].User)))
        {
            (await ann.PutAsJsonAsync($"/api/v1/chats/{id}/title", new { title = "Kho" })).EnsureSuccessStatusCode();
        }

        (await NameAsync(people[1])).Should().Be(("Kho", false));
    }

    [Fact]
    public async Task Any_member_adds_people_and_each_sees_only_the_shared_history()
    {
        var group = await GroupAsync(3);
        await SendAsync(group.Members[0], group.Id, "first");
        await SendAsync(group.Members[1], group.Id, "second");

        var none = await AddUserAsync(group.Tenant, "No history");
        var days = await AddUserAsync(group.Tenant, "Recent history");
        var all = await AddUserAsync(group.Tenant, "All history");
        // A plain member (not the creator) may add people.
        var notice = await AddAsync(group.Members[1], group.Id, [none.Id], HistoryNone, null);
        notice.GetProperty("kind").GetInt32().Should().Be((int)MessageKind.System);
        notice.GetProperty("event").GetProperty("type").GetString().Should().Be("members.added");
        await AddAsync(group.Members[2], group.Id, [days.Id], HistoryDays, 1);
        await AddAsync(group.Members[0], group.Id, [all.Id], HistoryAll, null);

        (await TextsAsync(none, group.Id)).Should().Equal("members.added", "members.added", "members.added");
        (await TextsAsync(days, group.Id)).Should().Equal("first", "second", "members.added", "members.added", "members.added");
        (await TextsAsync(all, group.Id)).Should().Equal("first", "second", "members.added", "members.added", "members.added");

        // The added person's only unread message is the notice of their own addition (later notices count too).
        var list = await StackFixture.DataAsync(await stack.Client(stack.BlueId.Token(all.User)).GetAsync("/api/v1/chats"));
        list[0].GetProperty("unreadCount").GetInt64().Should().Be(1);

        var again = await PostAsync(group.Members[0], $"/api/v1/chats/{group.Id}/members",
            new { userIds = new[] { none.Id }, history = HistoryAll });
        await ExpectCodeAsync(again, HttpStatusCode.Conflict, "already_conversation_member");
    }

    [Fact]
    public async Task Members_are_listed_with_their_names_for_members_only()
    {
        var group = await GroupAsync(3);
        var list = await StackFixture.DataAsync(await stack.Client(stack.BlueId.Token(group.Members[1].User)).GetAsync($"/api/v1/chats/{group.Id}/members"));
        list.EnumerateArray().Select(item => item.GetProperty("displayName").GetString()).Should().Equal("Member 1", "Member 2", "Member 3");
        list.EnumerateArray().Select(item => item.GetProperty("userId").GetGuid()).Should().BeEquivalentTo(group.Members.Select(member => member.Id));

        var outsider = await AddUserAsync(group.Tenant, "Outsider");
        (await stack.Client(stack.BlueId.Token(outsider.User)).GetAsync($"/api/v1/chats/{group.Id}/members"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Adding_is_refused_for_one_to_one_chats_bad_history_and_outsiders()
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await AddUserAsync(tenant, "Alice");
        var bob = await AddUserAsync(tenant, "Bob");
        var carol = await AddUserAsync(tenant, "Carol");
        var direct = await StackFixture.DataAsync(await stack.Client(stack.BlueId.Token(alice.User))
            .PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }));
        var directId = direct.GetProperty("id").GetGuid();
        await ExpectCodeAsync(await PostAsync(alice, $"/api/v1/chats/{directId}/members",
            new { userIds = new[] { carol.Id }, history = HistoryAll }), HttpStatusCode.BadRequest, "group_members_invalid");

        var group = await GroupAsync(3);
        (await PostAsync(group.Members[0], $"/api/v1/chats/{group.Id}/members",
            new { userIds = new[] { Guid.NewGuid() }, history = HistoryDays })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        // A person outside the chat (here: another tenant) learns nothing about it.
        await ExpectCodeAsync(await PostAsync(alice, $"/api/v1/chats/{group.Id}/members",
            new { userIds = new[] { bob.Id }, history = HistoryAll }), HttpStatusCode.NotFound, "conversation_not_found");
    }

    [Fact]
    public async Task Removal_needs_the_messaging_policy_and_the_removed_person_keeps_only_past_messages()
    {
        var group = await GroupAsync(4);
        var (owner, target) = (group.Members[0], group.Members[3]);
        await SendAsync(owner, group.Id, "before removal");

        await ExpectCodeAsync(await DeleteAsync(owner, $"/api/v1/chats/{group.Id}/members/{target.Id}"),
            HttpStatusCode.Forbidden, "policy_denied");
        // BUG-097: the web offers the remove action only when /me says the policy allows it.
        async Task<bool> MayRemoveAsync() => (await StackFixture.DataAsync(await stack.Client(stack.BlueId.Token(owner.User)).GetAsync("/api/v1/me")))
            .GetProperty("removeGroupChatMembers").GetBoolean();
        (await MayRemoveAsync()).Should().BeFalse();

        await AllowRemovalAsync(owner);
        (await MayRemoveAsync()).Should().BeTrue();
        var notice = await StackFixture.DataAsync(await DeleteAsync(owner, $"/api/v1/chats/{group.Id}/members/{target.Id}"));
        notice.GetProperty("event").GetProperty("type").GetString().Should().Be("member.removed");
        await SendAsync(owner, group.Id, "after removal");

        (await TextsAsync(target, group.Id)).Should().Equal("before removal", "member.removed");
        var list = await StackFixture.DataAsync(await stack.Client(stack.BlueId.Token(target.User)).GetAsync("/api/v1/chats"));
        list[0].GetProperty("hasLeft").GetBoolean().Should().BeTrue();
        (await PostAsync(target, $"/api/v1/chats/{group.Id}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "x" }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Down to three: one more removal is allowed, then the chat is too small.
        await StackFixture.DataAsync(await DeleteAsync(owner, $"/api/v1/chats/{group.Id}/members/{group.Members[2].Id}"));
        await ExpectCodeAsync(await DeleteAsync(owner, $"/api/v1/chats/{group.Id}/members/{group.Members[1].Id}"),
            HttpStatusCode.BadRequest, "group_too_small_to_remove");
    }

    [Fact]
    public async Task Leaving_works_for_group_chats_only_and_rejoining_needs_an_invitation()
    {
        var group = await GroupAsync(3);
        var leaver = group.Members[2];
        var left = await StackFixture.DataAsync(await PostAsync(leaver, $"/api/v1/chats/{group.Id}/leave", null));
        left.GetProperty("event").GetProperty("type").GetString().Should().Be("member.left");
        // BUG-096: the others still name who left (their messages and the "left" notice), not only the current members.
        var former = await StackFixture.DataAsync(await stack.Client(stack.BlueId.Token(group.Members[0].User)).GetAsync($"/api/v1/chats/{group.Id}/former-members"));
        former.EnumerateArray().Select(m => m.GetProperty("userId").GetGuid()).Should().Equal(leaver.Id);
        former[0].GetProperty("displayName").GetString().Should().NotBeNullOrEmpty();
        (await PostAsync(leaver, $"/api/v1/chats/{group.Id}/leave", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var self = await StackFixture.DataAsync(await PostAsync(leaver, "/api/v1/chats/self", null));
        await ExpectCodeAsync(await PostAsync(leaver, $"/api/v1/chats/{self.GetProperty("id").GetGuid()}/leave", null),
            HttpStatusCode.BadRequest, "leave_not_allowed");

        await SendAsync(group.Members[0], group.Id, "while away");
        await AddAsync(group.Members[1], group.Id, [leaver.Id], HistoryNone, null);
        await SendAsync(leaver, group.Id, "back again");
        // "No history" on re-adding hides everything before it, including the time away.
        (await TextsAsync(leaver, group.Id)).Should().Equal("members.added", "back again");
        (await StackFixture.DataAsync(await stack.Client(stack.BlueId.Token(group.Members[0].User)).GetAsync($"/api/v1/chats/{group.Id}/former-members")))
            .GetArrayLength().Should().Be(0, "back in the chat, they are a member again");
    }

    [Fact]
    public async Task Renaming_updates_the_title_with_a_notice_for_every_member()
    {
        var group = await GroupAsync(3);
        var notice = await StackFixture.DataAsync(await stack.Client(stack.BlueId.Token(group.Members[1].User))
            .PutAsJsonAsync($"/api/v1/chats/{group.Id}/title", new { title = "  Release crew  " }));
        notice.GetProperty("event").GetProperty("title").GetString().Should().Be("Release crew");
        var list = await StackFixture.DataAsync(await stack.Client(stack.BlueId.Token(group.Members[2].User)).GetAsync("/api/v1/chats"));
        list[0].GetProperty("title").GetString().Should().Be("Release crew");
        list[0].GetProperty("unnamed").GetBoolean().Should().BeFalse();

        // Without a name it is called after its people again (T-973).
        var cleared = await StackFixture.DataAsync(await stack.Client(stack.BlueId.Token(group.Members[1].User))
            .PutAsJsonAsync($"/api/v1/chats/{group.Id}/title", new { title = "   " }));
        cleared.GetProperty("event").GetProperty("title").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        list = await StackFixture.DataAsync(await stack.Client(stack.BlueId.Token(group.Members[2].User)).GetAsync("/api/v1/chats"));
        list[0].GetProperty("unnamed").GetBoolean().Should().BeTrue();
        list[0].GetProperty("title").GetString().Should().NotBeNullOrEmpty().And.NotBe("Release crew");
        (await stack.Client(stack.BlueId.Token(group.Members[1].User))
            .PutAsJsonAsync($"/api/v1/chats/{group.Id}/title", new { title = new string('x', 201) })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Parallel_additions_of_the_same_person_add_them_once()
    {
        var group = await GroupAsync(3);
        var newcomer = await AddUserAsync(group.Tenant, "Newcomer");
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = group.Members.Select(async member =>
        {
            using var client = stack.Client(stack.BlueId.Token(member.User));
            await start.Task;
            return await client.PostAsJsonAsync($"/api/v1/chats/{group.Id}/members",
                new { userIds = new[] { newcomer.Id }, history = HistoryAll });
        }).ToArray();
        start.SetResult();
        var responses = await Task.WhenAll(attempts);

        responses.Count(response => response.IsSuccessStatusCode).Should().Be(1);
        responses.Count(response => response.StatusCode == HttpStatusCode.Conflict).Should().Be(2);
        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.ConversationMembers.IgnoreQueryFilters().CountAsync(member => member.ConversationId == group.Id
                && member.UserId == newcomer.Id)).Should().Be(1);
            (await db.Messages.IgnoreQueryFilters().CountAsync(message => message.ConversationId == group.Id
                && message.Kind == MessageKind.System)).Should().Be(1);
        }
    }

    private sealed record Person(TestUser User, Guid Id);

    private sealed record Group(string Tenant, Guid Id, IReadOnlyList<Person> Members);

    private async Task<Group> GroupAsync(int size)
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var members = new List<Person>();
        for (var i = 0; i < size; i++)
        {
            members.Add(await AddUserAsync(tenant, $"Member {i + 1}"));
        }

        var group = await StackFixture.DataAsync(await PostAsync(members[0], "/api/v1/chats/group",
            new { title = "Group", participantIds = members.Skip(1).Select(member => member.Id).ToArray() }));
        return new Group(tenant, group.GetProperty("id").GetGuid(), members);
    }

    private async Task<Person> AddUserAsync(string tenant, string name)
    {
        var user = TestUser.New(tenant, name);
        using var client = stack.Client(stack.BlueId.Token(user));
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(user, me.GetProperty("userId").GetGuid());
    }

    private async Task AllowRemovalAsync(Person admin)
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            var tenantId = await db.Users.IgnoreQueryFilters().Where(user => user.Id == admin.Id).Select(user => user.TenantId).SingleAsync();
            var (tenantScope, tenantDb) = stack.Db(tenantId);
            await using (tenantScope)
            {
                tenantDb.Policies.Add(new Policy
                {
                    Type = PolicyType.Messaging,
                    Name = "Global",
                    IsDefault = true,
                    Settings = """{"allowRemoveGroupChatMembers":true}""",
                });
                await tenantDb.SaveChangesAsync();
            }
        }
    }

    private async Task<JsonElement> AddAsync(Person actor, Guid conversationId, Guid[] userIds, int history, int? days) =>
        await StackFixture.DataAsync(await PostAsync(actor, $"/api/v1/chats/{conversationId}/members",
            new { userIds, history, historyDays = days }));

    private async Task SendAsync(Person sender, Guid conversationId, string text) =>
        await StackFixture.DataAsync(await PostAsync(sender, $"/api/v1/chats/{conversationId}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text }));

    /// <summary>Visible messages as text; system messages appear as their event type.</summary>
    private async Task<string[]> TextsAsync(Person reader, Guid conversationId)
    {
        using var client = stack.Client(stack.BlueId.Token(reader.User));
        var page = await StackFixture.DataAsync(await client.GetAsync($"/api/v1/chats/{conversationId}/messages"));
        return page.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("kind").GetInt32() == (int)MessageKind.System
            ? message.GetProperty("event").GetProperty("type").GetString()!
            : message.GetProperty("bodyText").GetString()!).ToArray();
    }

    private async Task<HttpResponseMessage> PostAsync(Person actor, string path, object? body)
    {
        using var client = stack.Client(stack.BlueId.Token(actor.User));
        return body is null ? await client.PostAsync(path, null) : await client.PostAsJsonAsync(path, body);
    }

    private async Task<HttpResponseMessage> DeleteAsync(Person actor, string path)
    {
        using var client = stack.Client(stack.BlueId.Token(actor.User));
        return await client.DeleteAsync(path);
    }

    private static async Task ExpectCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
