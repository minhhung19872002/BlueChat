using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>The app setup policy pins apps on the app bar, in the admin's order, and lets people pin their own or not (T-237).</summary>
[Collection(StackCollection.Name)]
public sealed class AppSetupPolicyTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    /// <summary>The app bar as one comparable string: "pinned,apps|userPinning".</summary>
    private static async Task<string> AppBarAsync(Person who)
    {
        var setup = (await DataAsync(await who.Client.GetAsync("/api/v1/me"))).GetProperty("appSetup");
        return string.Join(',', setup.GetProperty("pinnedApps").EnumerateArray().Select(a => a.GetString())) + "|" + setup.GetProperty("userPinning").GetBoolean();
    }

    [Fact]
    public async Task The_admin_pins_apps_in_order_per_person_and_people_keep_their_own_pins_in_settings()
    {
        var tenant = "appset-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);

        // With no policy every app is pinned in BlueChat's order and people may pin.
        // Events (T-834) waits under "More apps" until someone pins it.
        (await AppBarAsync(ann)).Should().Be("activity,chat,teams,calendar,calls,files,apps|True");

        // Unknown or repeated apps are refused.
        foreach (var bad in new[] { new[] { "chat", "bot" }, new[] { "chat", "chat" } })
        {
            (await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.AppSetup, name = "Bad", settings = new { pinnedApps = bad } }))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.AppSetup, name = "Global", settings = new { } }));
        var id = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new
        {
            type = (int)PolicyType.AppSetup, name = "Front desk", settings = new { pinnedApps = new[] { "calls", "chat", "calendar" }, userPinning = false },
        }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{id}/assignments", new { userIds = new[] { ann.Id } }));

        (await AppBarAsync(ann)).Should().Be("calls,chat,calendar|False");
        (await AppBarAsync(bob)).Should().EndWith("|True");

        // A person's own pins live in their settings; unknown apps are refused there too.
        var settings = await DataAsync(await bob.Client.GetAsync("/api/v1/me/settings"));
        var mine = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(settings.GetRawText())!;
        mine["pinnedApps"] = JsonSerializer.SerializeToElement(new[] { "files", "events" });
        mine["unpinnedApps"] = JsonSerializer.SerializeToElement(new[] { "teams" });
        var saved = await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));
        saved.GetProperty("pinnedApps").EnumerateArray().Select(a => a.GetString()).Should().Equal("files", "events");
        saved.GetProperty("unpinnedApps").EnumerateArray().Select(a => a.GetString()).Should().Equal("teams");
        mine["pinnedApps"] = JsonSerializer.SerializeToElement(new[] { "bot" });
        (await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
