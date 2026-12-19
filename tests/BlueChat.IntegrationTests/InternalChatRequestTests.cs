using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>
/// Priority account chat control (T-743): the first one-on-one chat from a colleague is a request the person accepts or blocks; the
/// sender is not told of a block, and the person who blocked gets no notices of their messages.
/// </summary>
[Collection(StackCollection.Name)]
public sealed class InternalChatRequestTests(StackFixture stack)
{
    private static async Task<string?> CodeAsync(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var c) ? c.GetString() : null;

    private static object Text(string text) => new { clientMessageId = Guid.CreateVersion7(), text };

    [Fact]
    public async Task Under_the_policy_a_colleagues_first_chat_is_a_request_to_accept_or_block()
    {
        var tid = "icr-" + Guid.NewGuid().ToString("N")[..10];
        TestUser[] users = [TestUser.New(tid, "Admin") with { Roles = ["Chat.Admin"] }, TestUser.New(tid, "Ann"), TestUser.New(tid, "Bob"), TestUser.New(tid, "Carol")];
        var clients = users.Select(u => stack.Client(stack.BlueId.Token(u), "en")).ToArray();
        var (admin, ann, bob, carol) = (clients[0], clients[1], clients[2], clients[3]);
        var ids = new List<Guid>();
        foreach (var client in clients)
        {
            ids.Add((await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
        }

        // Off by default: a chat starts as before, and blocking a colleague is refused.
        var before = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ids[3] }))).GetProperty("id").GetGuid();
        (await DataAsync(await carol.GetAsync("/api/v1/me"))).GetProperty("priorityChatControl").GetBoolean().Should().BeFalse();
        (await carol.PutAsJsonAsync($"/api/v1/chats/{before}/external-request", new { blocked = true })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Messaging, name = "Priority", settings = new { allowPriorityAccountChatControl = true } }));
        // The policy alone is not enough: the organisation's messaging setting must be on too.
        (await DataAsync(await bob.GetAsync("/api/v1/me"))).GetProperty("priorityChatControl").GetBoolean().Should().BeFalse();
        (await bob.PutAsJsonAsync("/api/v1/admin/messaging-settings", new { priorityAccountChatControl = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await DataAsync(await admin.PutAsJsonAsync("/api/v1/admin/messaging-settings", new { priorityAccountChatControl = true })))
            .GetProperty("priorityAccountChatControl").GetBoolean().Should().BeTrue();
        (await DataAsync(await bob.GetAsync("/api/v1/me"))).GetProperty("priorityChatControl").GetBoolean().Should().BeTrue();

        // Ann writes to Bob for the first time: Bob sees a request and answers only after accepting.
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ids[2] }))).GetProperty("id").GetGuid();
        (await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", Text("Hi Bob"))).IsSuccessStatusCode.Should().BeTrue();
        var bobs = (await DataAsync(await bob.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == chat);
        bobs.GetProperty("externalState").GetInt32().Should().Be(1);
        bobs.GetProperty("external").GetBoolean().Should().BeFalse();
        var early = await bob.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", Text("hm"));
        (early.StatusCode, await CodeAsync(early)).Should().Be((HttpStatusCode.Conflict, "external_request_pending"));
        // Ann's own side is an ordinary chat.
        (await DataAsync(await ann.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == chat)
            .GetProperty("externalState").GetInt32().Should().Be(0);

        // Bob blocks: Ann is not told (she still sends), Bob cannot write until he unblocks, and his blocked contacts list her.
        await DataAsync(await bob.PutAsJsonAsync($"/api/v1/chats/{chat}/external-request", new { blocked = true }));
        (await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "Still there?", importance = 2 }))
            .IsSuccessStatusCode.Should().BeTrue();
        var refused = await bob.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", Text("no"));
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "external_access_blocked"));
        var blocked = (await DataAsync(await bob.GetAsync("/api/v1/me/blocked-contacts"))).EnumerateArray().ToList();
        blocked.Should().ContainSingle().Which.GetProperty("displayName").GetString().Should().Contain("Ann");
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Persistence.BlueChatDbContext>();
            (await db.UrgentNotifications.IgnoreQueryFilters().CountAsync(n => n.ConversationId == chat && n.RecipientId == ids[2])).Should().Be(0);
        }

        // Unblocking (from the list, as the chat) lets Bob answer.
        await DataAsync(await bob.PutAsJsonAsync($"/api/v1/chats/{chat}/external-request", new { blocked = false }));
        (await bob.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", Text("Hi Ann"))).IsSuccessStatusCode.Should().BeTrue();
        (await DataAsync(await bob.GetAsync("/api/v1/me/blocked-contacts"))).GetArrayLength().Should().Be(0);

        // Group chats are not affected.
        var group = (await DataAsync(await carol.PostAsJsonAsync("/api/v1/chats/group", new { title = "Team", participantIds = new[] { ids[2], ids[1] } })))
            .GetProperty("id").GetGuid();
        (await bob.PostAsJsonAsync($"/api/v1/chats/{group}/messages", Text("hello all"))).IsSuccessStatusCode.Should().BeTrue();
    }
}
