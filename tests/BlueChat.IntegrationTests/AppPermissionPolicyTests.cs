using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>The app permission policy blocks BlueChat's apps per person (T-237, docs/00 D73).</summary>
[Collection(StackCollection.Name)]
public sealed class AppPermissionPolicyTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task A_blocked_app_is_refused_and_named_to_the_person_while_others_keep_it()
    {
        var tenant = "apppol-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        Task<HttpResponseMessage> PollAsync(Person p) => p.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/polls",
            new { clientMessageId = Guid.CreateVersion7(), question = "Lunch?", options = new[] { "Yes", "No" }, recordNames = true, shareResults = true });

        // An unknown app name is refused when the policy is saved.
        (await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.AppPermission, name = "Bad", settings = new { blockedApps = new[] { "teamsbot" } } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // The first policy of a type is the organisation's default: an open one, then a stricter one for Ann.
        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.AppPermission, name = "Global", settings = new { } }));
        var id = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.AppPermission, name = "No polls", settings = new { blockedApps = new[] { "polls" } } }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{id}/assignments", new { userIds = new[] { ann.Id } }));

        var refused = await PollAsync(ann);
        (refused.StatusCode, (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString())
            .Should().Be((HttpStatusCode.Forbidden, "app_blocked"));
        (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("blockedApps").EnumerateArray().Select(a => a.GetString())
            .Should().Equal("polls");
        await DataAsync(await PollAsync(bob));
        (await DataAsync(await bob.Client.GetAsync("/api/v1/me"))).GetProperty("blockedApps").GetArrayLength().Should().Be(0);
    }
}
