using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.TestSupport;
using Microsoft.IdentityModel.JsonWebTokens;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>The organisation's tab apps with SSO (T-213, T-086, docs/00 D87; BlueID contract 9.1).</summary>
[Collection(StackCollection.Name)]
public sealed class AppTabsTests(StackFixture stack)
{
    private static async Task<string?> CodeAsync(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var c) ? c.GetString() : null;

    /// <summary>The field a request was refused for (validation_failed, errors by field).</summary>
    private static async Task<string?> FieldAsync(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").EnumerateObject().Single().Name;

    [Fact]
    public async Task Admins_add_an_app_people_put_it_in_a_tab_and_its_page_gets_the_persons_token()
    {
        var tid = "ap-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await DataAsync(await admin.GetAsync("/api/v1/me"));
        var clientId = "tasks-" + Guid.NewGuid().ToString("N")[..8];

        // Only admins add apps; addresses must be https and domains plain hosts or *. before one.
        var app = new { name = "Tasks", description = "Team tasks", blueIdClientId = clientId, contentUrl = "https://tasks.example.com/tab",
            validDomains = new[] { "*.tasks-cdn.example.com", "login.example.net" } };
        (await ann.PostAsJsonAsync("/api/v1/admin/apps", app)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var bad = await admin.PostAsJsonAsync("/api/v1/admin/apps", app with { contentUrl = "http://tasks.example.com/tab" });
        (bad.StatusCode, await FieldAsync(bad)).Should().Be((HttpStatusCode.BadRequest, "contentUrl"));
        bad = await admin.PostAsJsonAsync("/api/v1/admin/apps", app with { validDomains = new[] { "https://tasks.example.com" } });
        (bad.StatusCode, await FieldAsync(bad)).Should().Be((HttpStatusCode.BadRequest, "validDomains"));
        var created = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/apps", app));
        var appId = created.GetProperty("id").GetGuid();
        var twice = await admin.PostAsJsonAsync("/api/v1/admin/apps", app);
        (twice.StatusCode, await CodeAsync(twice)).Should().Be((HttpStatusCode.Conflict, "app_name_taken"));

        // Ann puts it in a channel as a tab; Ben sees the app's page and domains with it.
        (await DataAsync(await ann.GetAsync("/api/v1/apps"))).EnumerateArray().Select(a => a.GetProperty("name").GetString()).Should().Equal("Tasks");
        var team = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Apps", firstChannelName = "General", memberIds = new[] { benId } }));
        var tabs = $"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}/tabs";
        var tab = await DataAsync(await ann.PostAsJsonAsync(tabs, new { name = "Our tasks", appId }));
        tab.GetProperty("url").GetString().Should().Be("https://tasks.example.com/tab");
        var seen = (await DataAsync(await ben.GetAsync(tabs))).EnumerateArray().Single();
        seen.GetProperty("app").GetProperty("validDomains").EnumerateArray().Select(d => d.GetString()).Should().Equal("*.tasks-cdn.example.com", "login.example.net");

        // The app's BlueID registration does not pre-authorize BlueChat yet: no token.
        var token = $"/api/v1/apps/{appId}/token";
        var refused = await ben.PostAsync(token, null);
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "app_sso_not_configured"));

        // Pre-authorized: Ben gets a token for api://{clientId} as himself, made by BlueChat; asked again, the same one (kept).
        stack.BlueId.PreAuthorizeTabApp(tid, clientId);
        var answer = await ben.PostAsync(token, null);
        answer.Headers.CacheControl!.NoStore.Should().BeTrue();
        var issued = (await DataAsync(answer)).GetProperty("accessToken").GetString()!;
        var jwt = new JsonWebToken(issued);
        jwt.Audiences.Should().Equal("api://" + clientId);
        jwt.GetPayloadValue<string>("scp").Should().Be("access_as_user");
        jwt.GetPayloadValue<string>("client_id").Should().Be(TestBlueId.ClientId);
        var exchanges = stack.BlueId.TabExchangeCount;
        (await DataAsync(await ben.PostAsync(token, null))).GetProperty("accessToken").GetString().Should().Be(issued);
        stack.BlueId.TabExchangeCount.Should().Be(exchanges);

        // BlueID says the app's pre-authorization changed (BlueChat taken off): kept tokens go and the next exchange is refused.
        stack.BlueId.RevokeTabApp(tid, clientId);
        (await PushAsync(stack.BlueId.SecurityEvent("app.preauthorization_changed", tid, "tenant", tid,
            $$"""{"applicationId":"a1","clientId":"{{clientId}}","api":"api://{{clientId}}","enabled":true,"preAuthorizedResources":[]}"""))).StatusCode
            .Should().Be(HttpStatusCode.Accepted);
        refused = await ben.PostAsync(token, null);
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "app_sso_not_configured"));

        // Turned off by admins: its tabs are hidden, it cannot be added and gets no token. Deleted: its tabs go.
        stack.BlueId.PreAuthorizeTabApp(tid, clientId);
        var off = await admin.PutAsJsonAsync($"/api/v1/admin/apps/{appId}", new { app.name, app.description, app.blueIdClientId, app.contentUrl, app.validDomains, enabled = false });
        (await DataAsync(off)).GetProperty("tabs").GetInt32().Should().Be(1);
        (await DataAsync(await ben.GetAsync(tabs))).GetArrayLength().Should().Be(0);
        refused = await ben.PostAsync(token, null);
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "app_blocked"));
        refused = await ann.PostAsJsonAsync(tabs, new { name = "Again", appId });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "app_blocked"));
        (await DataAsync(await ann.GetAsync("/api/v1/apps"))).GetArrayLength().Should().Be(0);
        (await admin.DeleteAsync($"/api/v1/admin/apps/{appId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DataAsync(await admin.GetAsync("/api/v1/admin/apps"))).GetArrayLength().Should().Be(0);
        (await admin.PutAsJsonAsync($"/api/v1/admin/apps/{appId}", app)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_apps_tab_goes_in_a_chat_too_and_follows_the_app_when_it_is_turned_off_or_deleted()
    {
        var tid = "ac-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ann")), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await DataAsync(await admin.GetAsync("/api/v1/me"));
        var app = new { name = "Board", description = (string?)null, blueIdClientId = "board-" + Guid.NewGuid().ToString("N")[..8],
            contentUrl = "https://board.example.com/tab", validDomains = Array.Empty<string>() };
        var appId = (await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/apps", app))).GetProperty("id").GetGuid();

        // Ann adds the app as a tab of her chat with Ben: its page is the address, and Ben sees the app with it.
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid();
        var tabs = $"/api/v1/chats/{chat}/tabs";
        var tab = await DataAsync(await ann.PostAsJsonAsync(tabs, new { name = "Our board", appId }));
        tab.GetProperty("url").GetString().Should().Be("https://board.example.com/tab");
        var seen = (await DataAsync(await ben.GetAsync(tabs))).EnumerateArray().Single();
        seen.GetProperty("app").GetProperty("id").GetGuid().Should().Be(appId);
        (await DataAsync(await ben.PutAsJsonAsync($"{tabs}/{seen.GetProperty("id").GetGuid()}", new { name = "Board" })))
            .GetProperty("app").GetProperty("name").GetString().Should().Be("Board");

        // A moved page moves the tab; the app counts its chat tab too.
        var moved = await DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/apps/{appId}", app with { contentUrl = "https://board.example.com/v2" }));
        moved.GetProperty("tabs").GetInt32().Should().Be(1);
        (await DataAsync(await ben.GetAsync(tabs))).EnumerateArray().Single().GetProperty("url").GetString().Should().Be("https://board.example.com/v2");

        // Turned off: hidden and cannot be added; on again: back. Deleted: the tab goes.
        await DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/apps/{appId}", new { app.name, app.description, app.blueIdClientId,
            contentUrl = "https://board.example.com/v2", app.validDomains, enabled = false }));
        (await DataAsync(await ben.GetAsync(tabs))).GetArrayLength().Should().Be(0);
        var refused = await ann.PostAsJsonAsync(tabs, new { name = "Again", appId });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "app_blocked"));
        await DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/apps/{appId}", app with { contentUrl = "https://board.example.com/v2" }));
        (await DataAsync(await ben.GetAsync(tabs))).GetArrayLength().Should().Be(1);
        (await admin.DeleteAsync($"/api/v1/admin/apps/{appId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DataAsync(await ben.GetAsync(tabs))).GetArrayLength().Should().Be(0);
        var unknown = await ann.PostAsJsonAsync(tabs, new { name = "Gone", appId });
        (unknown.StatusCode, await CodeAsync(unknown)).Should().Be((HttpStatusCode.NotFound, "app_not_found"));
    }

    [Fact]
    public async Task An_app_permission_policy_blocks_one_of_the_organisations_apps_for_some_people()
    {
        var tid = "ab-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ann")), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await DataAsync(await admin.GetAsync("/api/v1/me"));
        var clientId = "plan-" + Guid.NewGuid().ToString("N")[..8];
        var appId = (await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/apps", new { name = "Plan", description = (string?)null,
            blueIdClientId = clientId, contentUrl = "https://plan.example.com/tab", validDomains = Array.Empty<string>() }))).GetProperty("id").GetGuid();
        var team = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Plans", firstChannelName = "General", memberIds = new[] { benId } }));
        var channelTabs = $"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}/tabs";
        await DataAsync(await ann.PostAsJsonAsync(channelTabs, new { name = "Plan", appId }));
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid();
        var chatTabs = $"/api/v1/chats/{chat}/tabs";
        await DataAsync(await ann.PostAsJsonAsync(chatTabs, new { name = "Plan", appId }));

        // An id that is not in the form app:<id> is refused; the organisation's default stays open, Ben's policy blocks the app.
        var bad = await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 4, name = "Bad", settings = new { blockedApps = new[] { "app:plan" } } });
        bad.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 4, name = "Global", settings = new { } }));
        var policy = (await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = 4, name = "No plan", settings = new { blockedApps = new[] { $"app:{appId}" } } }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{policy}/assignments", new { userIds = new[] { benId } }));

        // Ben no longer sees its tabs, cannot add it, and gets no token; Ann keeps everything.
        (await DataAsync(await ben.GetAsync("/api/v1/apps"))).GetArrayLength().Should().Be(0);
        (await DataAsync(await ben.GetAsync(channelTabs))).GetArrayLength().Should().Be(0);
        (await DataAsync(await ben.GetAsync(chatTabs))).GetArrayLength().Should().Be(0);
        var refused = await ben.PostAsJsonAsync(chatTabs, new { name = "Mine", appId });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "app_blocked"));
        refused = await ben.PostAsync($"/api/v1/apps/{appId}/token", null);
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "app_blocked"));
        (await DataAsync(await ann.GetAsync("/api/v1/apps"))).GetArrayLength().Should().Be(1);
        (await DataAsync(await ann.GetAsync(channelTabs))).GetArrayLength().Should().Be(1);
        (await DataAsync(await ann.GetAsync(chatTabs))).GetArrayLength().Should().Be(1);
        var notReady = await ann.PostAsync($"/api/v1/apps/{appId}/token", null);
        (notReady.StatusCode, await CodeAsync(notReady)).Should().Be((HttpStatusCode.Forbidden, "app_sso_not_configured"));
    }

    private async Task<HttpResponseMessage> PushAsync(string set)
    {
        using var http = stack.Client();
        using var content = new StringContent(set, Encoding.ASCII);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/secevent+jwt");
        return await http.PostAsync("/blueid/events", content);
    }
}
