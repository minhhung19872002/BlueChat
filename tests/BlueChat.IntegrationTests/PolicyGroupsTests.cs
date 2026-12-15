using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Policies assigned to directory groups with ranks (T-238, docs/00 D86), following Microsoft's "Assign policies to users
/// and groups": a direct assignment wins, then the highest-ranked group, then the organisation's default; nested groups do not count.</summary>
[Collection(StackCollection.Name)]
public sealed class PolicyGroupsTests(StackFixture stack)
{
    private static async Task<string?> CodeAsync(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var c) ? c.GetString() : null;

    [Fact]
    public async Task Group_assignments_rank_follow_membership_and_yield_to_a_direct_assignment()
    {
        var tid = "pg-" + Guid.NewGuid().ToString("N")[..10];
        TestUser[] users = [TestUser.New(tid, "Admin") with { Roles = ["Chat.Admin"] }, TestUser.New(tid, "Ann"), TestUser.New(tid, "Bob"), TestUser.New(tid, "Carol")];
        var clients = users.Select(u => stack.Client(stack.BlueId.Token(u), "en")).ToArray();
        var (admin, ann, bob, carol) = (clients[0], clients[1], clients[2], clients[3]);
        var ids = new List<Guid>();
        foreach (var client in clients)
        {
            ids.Add((await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
        }

        var (annId, bobId, carolId) = (ids[1], ids[2], ids[3]);
        stack.BlueId.ServeTenant(tid, "Groups Co");
        foreach (var user in users)
        {
            stack.BlueId.PutDirectoryUser(tid, new JsonObject { ["id"] = user.Subject, ["displayName"] = user.Name, ["accountType"] = "MEMBER", ["status"] = "ACTIVE" });
        }

        var (sales, leads, nested) = (Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        stack.BlueId.PutDirectoryGroup(tid, nested, "Nested", users[3].Subject);
        stack.BlueId.PutDirectoryGroup(tid, sales, "Sales", users[1].Subject, users[2].Subject, "group:" + nested);
        stack.BlueId.PutDirectoryGroup(tid, leads, "Sales leads", users[1].Subject);
        await SyncAsync(tid);

        // The picker finds groups by name, with their direct members only.
        var found = (await DataAsync(await admin.GetAsync("/api/v1/admin/policies/directory-groups?q=sales"))).EnumerateArray()
            .ToDictionary(g => g.GetProperty("displayName").GetString()!, g => (Id: g.GetProperty("id").GetGuid(), Members: g.GetProperty("members").GetInt32()));
        found.Keys.Should().BeEquivalentTo("Sales", "Sales leads");
        found["Sales"].Members.Should().Be(2, "the nested group is not followed");
        (await ann.GetAsync("/api/v1/admin/policies/directory-groups?q=sales")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Messaging, name = "Global", settings = new { } }));
        var noEdit = (await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Messaging, name = "No editing", settings = new { allowEditSentMessages = false } }))).GetProperty("id").GetGuid();
        var edit = (await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Messaging, name = "Editing", settings = new { allowEditSentMessages = true } }))).GetProperty("id").GetGuid();

        // No rank: the lowest. Rank 1 pushes the others down. One assignment per group and type.
        var salesRow = await DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{noEdit}/groups", new { groupId = found["Sales"].Id }));
        salesRow.GetProperty("rank").GetInt32().Should().Be(1);
        var leadsRow = await DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{edit}/groups", new { groupId = found["Sales leads"].Id, rank = 1 }));
        leadsRow.GetProperty("rank").GetInt32().Should().Be(1);
        var twice = await admin.PostAsJsonAsync($"/api/v1/admin/policies/{edit}/groups", new { groupId = found["Sales"].Id });
        (twice.StatusCode, await CodeAsync(twice)).Should().Be((HttpStatusCode.Conflict, "policy_group_assigned"));
        (await RanksAsync(admin)).Should().Equal(("Sales leads", 1), ("Sales", 2));

        // Ann is in both: the higher rank (Sales leads) wins; Bob only in Sales; Carol, only through the nested group, has the default.
        (await SourceAsync(admin, annId)).Should().Be(("Editing", "group", "Sales leads"));
        (await SourceAsync(admin, bobId)).Should().Be(("No editing", "group", "Sales"));
        (await SourceAsync(admin, carolId)).Should().Be(("Global", "default", null));
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bobId }))).GetProperty("id").GetGuid();
        var bobMessage = await SendAsync(bob, chat);
        var refused = await bob.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{bobMessage}", new { text = "edited" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "policy_denied"));
        var annMessage = await SendAsync(ann, chat);
        (await ann.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{annMessage}", new { text = "edited" })).StatusCode.Should().Be(HttpStatusCode.OK);

        // A direct assignment wins over every group.
        await DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{edit}/assignments", new { userIds = new[] { bobId } }));
        (await SourceAsync(admin, bobId)).Should().Be(("Editing", "direct", null));
        (await bob.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{bobMessage}", new { text = "edited" })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.DeleteAsync($"/api/v1/admin/policies/assignments/Messaging/{bobId}")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Removing the top assignment moves Sales up; Ann now gets Sales' policy.
        (await admin.DeleteAsync($"/api/v1/admin/policies/groups/{leadsRow.GetProperty("id").GetGuid()}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await RanksAsync(admin)).Should().Equal(("Sales", 1));
        (await SourceAsync(admin, annId)).Should().Be(("No editing", "group", "Sales"));

        // Membership follows the directory: Ann leaves Sales; then Sales is deleted and its assignment goes.
        stack.BlueId.PutDirectoryGroup(tid, sales, "Sales", users[2].Subject, "group:" + nested);
        await SyncAsync(tid);
        (await SourceAsync(admin, annId)).Should().Be(("Global", "default", null));
        stack.BlueId.RemoveDirectoryGroup(tid, sales);
        await SyncAsync(tid);
        (await RanksAsync(admin)).Should().BeEmpty();
        (await SourceAsync(admin, bobId)).Should().Be(("Global", "default", null));

        // The app permission policy cannot go to a group (Microsoft lists it as unsupported).
        var apps = (await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.AppPermission, name = "Apps", settings = new { } })))
            .GetProperty("id").GetGuid();
        var unsupported = await admin.PostAsJsonAsync($"/api/v1/admin/policies/{apps}/groups", new { groupId = found["Sales leads"].Id });
        (unsupported.StatusCode, await CodeAsync(unsupported)).Should().Be((HttpStatusCode.BadRequest, "policy_group_type_unsupported"));
    }

    [Fact]
    public async Task Chat_with_groups_finds_a_directory_group_with_its_people_as_the_messaging_policy_allows()
    {
        // T-635: "users can search, select the group, and start chatting with the members of the group" once "Chat with groups" is on.
        var tid = "cg-" + Guid.NewGuid().ToString("N")[..10];
        TestUser[] users = [TestUser.New(tid, "Admin") with { Roles = ["Chat.Admin"] }, TestUser.New(tid, "Ann"), TestUser.New(tid, "Bob"), TestUser.New(tid, "Carol")];
        var clients = users.Select(u => stack.Client(stack.BlueId.Token(u), "en")).ToArray();
        var (admin, ann) = (clients[0], clients[1]);
        var ids = new List<Guid>();
        foreach (var client in clients)
        {
            ids.Add((await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
        }

        stack.BlueId.ServeTenant(tid, "Groups Co");
        foreach (var user in users)
        {
            stack.BlueId.PutDirectoryUser(tid, new JsonObject { ["id"] = user.Subject, ["displayName"] = user.Name, ["accountType"] = "MEMBER", ["status"] = "ACTIVE" });
        }

        stack.BlueId.PutDirectoryGroup(tid, Guid.NewGuid().ToString("N"), "Support desk", users[1].Subject, users[2].Subject, users[3].Subject);
        await SyncAsync(tid);

        // Off until an admin turns it on.
        (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("chatWithGroups").GetBoolean().Should().BeFalse();
        (await ann.GetAsync("/api/v1/people/groups?q=support")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Messaging, name = "Groups", settings = new { allowChatWithGroup = true } }));

        var found = (await DataAsync(await ann.GetAsync("/api/v1/people/groups?q=support"))).EnumerateArray().Single();
        found.GetProperty("displayName").GetString().Should().Be("Support desk");
        // Its people, without the caller.
        found.GetProperty("people").EnumerateArray().Select(p => p.GetProperty("userId").GetGuid()).Should().BeEquivalentTo([ids[2], ids[3]]);
        var chat = await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Support desk", participantIds = found.GetProperty("people").EnumerateArray().Select(p => p.GetProperty("userId").GetGuid()).ToArray() }));
        chat.GetProperty("type").GetInt32().Should().Be((int)ConversationType.Group);
    }

    private async Task SyncAsync(string tid)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DirectorySync>().SyncTenantAsync(tid, CancellationToken.None);
    }

    private static async Task<List<(string, int)>> RanksAsync(HttpClient admin) =>
        (await DataAsync(await admin.GetAsync("/api/v1/admin/policies/groups?type=Messaging"))).EnumerateArray()
        .Select(r => (r.GetProperty("groupName").GetString()!, r.GetProperty("rank").GetInt32())).ToList();

    private static async Task<(string?, string?, string?)> SourceAsync(HttpClient admin, Guid userId)
    {
        var messaging = (await DataAsync(await admin.GetAsync($"/api/v1/admin/policies/users/{userId}"))).EnumerateArray()
            .Single(e => e.GetProperty("type").GetInt32() == (int)PolicyType.Messaging);
        return (messaging.GetProperty("policyName").GetString(), messaging.GetProperty("source").GetString(),
            messaging.GetProperty("groupName").ValueKind == JsonValueKind.Null ? null : messaging.GetProperty("groupName").GetString());
    }

    private static async Task<Guid> SendAsync(HttpClient client, Guid chat) =>
        (await DataAsync(await client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hi", importance = 0 })))
        .GetProperty("id").GetGuid();
}
