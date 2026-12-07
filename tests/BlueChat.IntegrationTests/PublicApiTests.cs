using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Infrastructure.Identity;
using BlueChat.TestSupport;
using Microsoft.AspNetCore.Http;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>The public API (T-215, docs/00 D89): other applications reach only what their delegated scopes open.</summary>
[Collection(StackCollection.Name)]
public sealed class PublicApiTests(StackFixture stack)
{
    private static async Task<string?> CodeAsync(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var c) ? c.GetString() : null;

    [Theory]
    [InlineData("GET", "/api/v1/chats", "chat.read")]
    [InlineData("POST", "/api/v1/chats/00000000-0000-0000-0000-000000000001/messages", "chat.write")]
    [InlineData("GET", "/api/v1/teams", "channel.read")]
    [InlineData("POST", "/api/v1/teams", "team.manage")]
    [InlineData("GET", "/api/v1/teams/t/channels/c/posts", "channel.messages.read")]
    [InlineData("POST", "/api/v1/teams/t/channels/c/posts/p/replies", "channel.messages.send")]
    [InlineData("GET", "/api/v1/meetings/m/recap", "meetings.artifacts.read")]
    [InlineData("POST", "/api/v1/meetings", "meetings.readwrite")]
    [InlineData("GET", "/api/v1/presence", "presence.read")]
    public void Each_scope_opens_its_own_kind_of_data(string method, string path, string scope) =>
        PublicApi.Required(method, new PathString(path)).Should().Contain(scope);

    [Theory]
    [InlineData("GET", "/api/v1/admin/policies")]
    [InlineData("GET", "/api/v1/files/f")]
    [InlineData("POST", "/api/v1/apps/a/token")]
    [InlineData("GET", "/api/v1/me/settings")]
    [InlineData("GET", "/api/v1/teams/t/channels/c/files")]
    [InlineData("POST", "/api/v1/teams/t/outgoing-webhooks")]
    [InlineData("POST", "/api/v1/presence/heartbeat")]
    [InlineData("GET", "/hubs/chat")]
    public void The_rest_is_closed_to_other_applications(string method, string path) =>
        PublicApi.Required(method, new PathString(path)).Should().BeNull();

    [Fact]
    public async Task Another_application_reads_chats_with_chat_read_and_nothing_more()
    {
        var tid = "pa-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann") with { Roles = ["Chat.Admin"] };
        var own = stack.Client(stack.BlueId.Token(annUser), "en");
        await DataAsync(await own.GetAsync("/api/v1/me"));
        var chat = await DataAsync(await own.PostAsync("/api/v1/chats/self", null));

        var reader = stack.Client(stack.BlueId.Token(annUser with { Client = "tasks-app", Scopes = "chat.read" }), "en");
        (await DataAsync(await reader.GetAsync("/api/v1/chats"))).EnumerateArray().Should().Contain(c => c.GetProperty("id").GetGuid() == chat.GetProperty("id").GetGuid());
        var refused = await reader.PostAsJsonAsync($"/api/v1/chats/{chat.GetProperty("id").GetGuid()}/messages", new { clientMessageId = Guid.NewGuid(), text = "hi" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "insufficient_scope"));
        // An admin's token in another application's hands does not open admin pages, teams or presence.
        foreach (var path in new[] { "/api/v1/admin/policies", "/api/v1/teams", "/api/v1/presence" })
        {
            refused = await reader.GetAsync(path);
            (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "insufficient_scope"), path);
        }

        var teams = stack.Client(stack.BlueId.Token(annUser with { Client = "tasks-app", Scopes = "channel.read" }), "en");
        (await teams.GetAsync("/api/v1/teams")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await teams.GetAsync("/api/v1/chats")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // BlueChat's own client keeps the whole API.
        (await own.GetAsync("/api/v1/admin/policies")).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
