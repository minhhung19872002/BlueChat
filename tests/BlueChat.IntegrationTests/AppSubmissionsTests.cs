using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Custom apps sent for the organisation's approval (T-214, docs/00 D87).</summary>
[Collection(StackCollection.Name)]
public sealed class AppSubmissionsTests(StackFixture stack)
{
    private static async Task<string?> CodeAsync(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var c) ? c.GetString() : null;

    [Fact]
    public async Task People_allowed_to_upload_send_an_app_admins_publish_or_reject_it_and_an_update_waits_while_the_old_one_stays()
    {
        var tid = "as-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ann")), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        await DataAsync(await admin.GetAsync("/api/v1/me"));
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var app = new { appId = (Guid?)null, name = "Rota", description = "Shifts", blueIdClientId = "rota-" + Guid.NewGuid().ToString("N")[..8],
            contentUrl = "https://rota.example.com/tab", validDomains = new[] { "*.rota.example.com" } };

        // "Upload custom apps" is off unless the app setup policy turns it on.
        var refused = await ann.PostAsJsonAsync("/api/v1/apps/submissions", app);
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "app_upload_not_allowed"));
        (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("appSetup").GetProperty("uploadCustomApps").GetBoolean().Should().BeFalse();
        var policy = (await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new
        {
            type = (int)PolicyType.AppSetup, name = "Makers", settings = new { uploadCustomApps = true },
        }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{policy}/assignments", new { userIds = new[] { annId, benId } }));
        (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("appSetup").GetProperty("uploadCustomApps").GetBoolean().Should().BeTrue();

        // Sent, it waits: nobody can add it yet; admins see it with who sent it; people may not look at the admins' list.
        var sent = await DataAsync(await ann.PostAsJsonAsync("/api/v1/apps/submissions", app));
        sent.GetProperty("status").GetString().Should().Be("Pending");
        var first = sent.GetProperty("id").GetGuid();
        (await DataAsync(await ann.GetAsync("/api/v1/apps"))).GetArrayLength().Should().Be(0);
        (await ann.GetAsync("/api/v1/admin/apps/submissions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ann.PostAsync($"/api/v1/admin/apps/submissions/{first}/publish", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var waiting = (await DataAsync(await admin.GetAsync("/api/v1/admin/apps/submissions"))).EnumerateArray().Single();
        (waiting.GetProperty("name").GetString(), waiting.GetProperty("submitterName").GetString()).Should().Be(("Rota", "Ann"));

        // Published: an app of the organisation, turned on; deciding twice is refused.
        var published = await DataAsync(await admin.PostAsync($"/api/v1/admin/apps/submissions/{first}/publish", null));
        var appId = published.GetProperty("appId").GetGuid();
        published.GetProperty("status").GetString().Should().Be("Published");
        (await DataAsync(await ben.GetAsync("/api/v1/apps"))).EnumerateArray().Single().GetProperty("id").GetGuid().Should().Be(appId);
        var again = await admin.PostAsync($"/api/v1/admin/apps/submissions/{first}/publish", null);
        (again.StatusCode, await CodeAsync(again)).Should().Be((HttpStatusCode.Conflict, "app_submission_decided"));
        (await DataAsync(await admin.GetAsync("/api/v1/admin/apps/submissions"))).GetArrayLength().Should().Be(0);

        // A new app may not take a published app's name.
        var clash = await ben.PostAsJsonAsync("/api/v1/apps/submissions", app with { blueIdClientId = "other" });
        (clash.StatusCode, await CodeAsync(clash)).Should().Be((HttpStatusCode.Conflict, "app_name_taken"));

        // Ann sends an update; while it waits only she may send it again (it replaces hers), and the published app is unchanged.
        var update = app with { appId = appId, contentUrl = "https://rota.example.com/v2" };
        var pending = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/apps/submissions", update))).GetProperty("id").GetGuid();
        var blocked = await ben.PostAsJsonAsync("/api/v1/apps/submissions", update);
        (blocked.StatusCode, await CodeAsync(blocked)).Should().Be((HttpStatusCode.Conflict, "app_submission_pending"));
        (await DataAsync(await ann.PostAsJsonAsync("/api/v1/apps/submissions", update with { contentUrl = "https://rota.example.com/v3" })))
            .GetProperty("id").GetGuid().Should().Be(pending);
        (await DataAsync(await ben.GetAsync("/api/v1/apps"))).EnumerateArray().Single().GetProperty("contentUrl").GetString().Should().Be("https://rota.example.com/tab");

        // Rejected (with a reason she sees): the earlier version stays published; then anyone allowed may send another update.
        var rejected = await DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/apps/submissions/{pending}/reject", new { reason = "Use the v2 domain" }));
        rejected.GetProperty("status").GetString().Should().Be("Rejected");
        (await DataAsync(await ben.GetAsync("/api/v1/apps"))).EnumerateArray().Single().GetProperty("contentUrl").GetString().Should().Be("https://rota.example.com/tab");
        var mine = (await DataAsync(await ann.GetAsync("/api/v1/apps/submissions"))).EnumerateArray().ToList();
        mine.Select(s => s.GetProperty("status").GetString()).Should().Equal("Rejected", "Published");
        mine[0].GetProperty("reason").GetString().Should().Be("Use the v2 domain");
        mine[0].GetProperty("contentUrl").GetString().Should().Be("https://rota.example.com/v3");
        var benUpdate = (await DataAsync(await ben.PostAsJsonAsync("/api/v1/apps/submissions", update))).GetProperty("id").GetGuid();
        (await DataAsync(await ann.GetAsync("/api/v1/apps/submissions"))).GetArrayLength().Should().Be(2);

        // Published, the update replaces the app's details and its tabs show the new page.
        await DataAsync(await admin.PostAsync($"/api/v1/admin/apps/submissions/{benUpdate}/publish", null));
        var now = (await DataAsync(await admin.GetAsync("/api/v1/admin/apps"))).EnumerateArray().Single();
        (now.GetProperty("id").GetGuid(), now.GetProperty("contentUrl").GetString(), now.GetProperty("enabled").GetBoolean())
            .Should().Be((appId, "https://rota.example.com/v2", true));

        // Deleted by an admin, the app's submissions go with it: nothing is left to send an update of.
        (await admin.DeleteAsync($"/api/v1/admin/apps/{appId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DataAsync(await ann.GetAsync("/api/v1/apps/submissions"))).GetArrayLength().Should().Be(0);
        var orphan = await ann.PostAsJsonAsync("/api/v1/apps/submissions", update);
        (orphan.StatusCode, await CodeAsync(orphan)).Should().Be((HttpStatusCode.NotFound, "app_not_found"));
    }
}
