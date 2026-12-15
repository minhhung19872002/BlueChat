using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Group chat join links (T-642): "Allow join via link" under the messaging policy's AllowGroupChatJoinLinks.</summary>
[Collection(StackCollection.Name)]
public sealed class ChatJoinLinkTests(StackFixture stack)
{
    private static async Task<string?> CodeAsync(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var c) ? c.GetString() : null;

    [Fact]
    public async Task A_member_turns_on_a_join_link_and_people_of_the_organisation_join_through_it_until_it_is_turned_off()
    {
        var tid = "jl-" + Guid.NewGuid().ToString("N")[..10];
        TestUser[] users = [TestUser.New(tid, "Admin") with { Roles = ["Chat.Admin"] }, TestUser.New(tid, "Ann"), TestUser.New(tid, "Bob"),
            TestUser.New(tid, "Carol"), TestUser.New(tid, "Dan")];
        var clients = users.Select(u => stack.Client(stack.BlueId.Token(u), "en")).ToArray();
        var (admin, ann, bob, carol, dan) = (clients[0], clients[1], clients[2], clients[3], clients[4]);
        var ids = new List<Guid>();
        foreach (var client in clients)
        {
            ids.Add((await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
        }

        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Lunch", participantIds = new[] { ids[0], ids[2] } })))
            .GetProperty("id").GetGuid();
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "Before anyone joined" }));

        // Off by default: the policy must allow it.
        (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("groupChatJoinLinks").GetBoolean().Should().BeFalse();
        var denied = await ann.PutAsJsonAsync($"/api/v1/chats/{chat}/join-link", new { on = true });
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(denied)).Should().Be("chat_join_links_disabled");

        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Messaging, name = "Links", settings = new { allowGroupChatJoinLinks = true } }));
        (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("groupChatJoinLinks").GetBoolean().Should().BeTrue();
        var link = await DataAsync(await ann.PutAsJsonAsync($"/api/v1/chats/{chat}/join-link", new { on = true }));
        link.GetProperty("on").GetBoolean().Should().BeTrue();
        var token = link.GetProperty("token").GetString()!;
        token.Should().HaveLength(32);
        // Other members see the same link; people outside the chat do not.
        (await DataAsync(await bob.GetAsync($"/api/v1/chats/{chat}/join-link"))).GetProperty("token").GetString().Should().Be(token);
        (await carol.GetAsync($"/api/v1/chats/{chat}/join-link")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Carol opens the link: she sees the chat's name and people, then joins at once, without earlier messages.
        var preview = await DataAsync(await carol.GetAsync($"/api/v1/chats/join/{token}"));
        preview.GetProperty("title").GetString().Should().Be("Lunch");
        preview.GetProperty("count").GetInt32().Should().Be(3);
        preview.GetProperty("member").GetBoolean().Should().BeFalse();
        (await DataAsync(await carol.PostAsync($"/api/v1/chats/join/{token}", null))).GetProperty("conversationId").GetGuid().Should().Be(chat);
        var members = await DataAsync(await ann.GetAsync($"/api/v1/chats/{chat}/members"));
        members.EnumerateArray().Select(m => m.GetProperty("userId").GetGuid()).Should().Contain(ids[3]);
        var seen = (await DataAsync(await carol.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"))).GetProperty("messages").EnumerateArray().ToList();
        seen.Should().ContainSingle();
        seen[0].GetProperty("event").GetProperty("type").GetString().Should().Be("member.joinedByLink");
        // Opening it again goes straight to the chat.
        (await DataAsync(await carol.PostAsync($"/api/v1/chats/join/{token}", null))).GetProperty("conversationId").GetGuid().Should().Be(chat);

        // Turned off, the link ends; turned on again, it is a new one.
        (await DataAsync(await bob.PutAsJsonAsync($"/api/v1/chats/{chat}/join-link", new { on = false }))).GetProperty("on").GetBoolean().Should().BeFalse();
        var gone = await dan.PostAsync($"/api/v1/chats/join/{token}", null);
        gone.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CodeAsync(gone)).Should().Be("join_link_not_found");
        (await dan.GetAsync($"/api/v1/chats/join/{token}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var again = (await DataAsync(await bob.PutAsJsonAsync($"/api/v1/chats/{chat}/join-link", new { on = true }))).GetProperty("token").GetString();
        again.Should().NotBe(token);

        // Only group chats have links.
        var direct = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ids[4] }))).GetProperty("id").GetGuid();
        (await ann.PutAsJsonAsync($"/api/v1/chats/{direct}/join-link", new { on = true })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
