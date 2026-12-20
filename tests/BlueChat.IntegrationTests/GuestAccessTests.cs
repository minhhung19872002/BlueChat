using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Guest access settings of the organisation (T-236, docs/00 D64): the default Guest policy applies to guest accounts only.</summary>
[Collection(StackCollection.Name)]
public sealed class GuestAccessTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(TestUser user)
    {
        var client = stack.Client(stack.BlueId.Token(user), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<(HttpStatusCode, string?)> RefusedAsync(HttpResponseMessage r) =>
        (r.StatusCode, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

    private static object Text(string text) => new { clientMessageId = Guid.NewGuid(), text, importance = 0 };

    [Fact]
    public async Task Guests_follow_the_organisations_guest_access_and_members_do_not()
    {
        var tenant = "ga-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var ann = await PersonAsync(TestUser.New(tenant, "Ann"));
        var gail = await PersonAsync(TestUser.New(tenant, "Gail") with { Guest = true });
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = gail.Id }))).GetProperty("id").GetGuid();
        var sent = (await DataAsync(await gail.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", Text("hello")))).GetProperty("id").GetGuid();

        // The organisation's default Guest policy: no chat, no editing, no calls.
        var policy = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new
        {
            type = (int)PolicyType.Guest, name = "Guests", settings = new { allowChat = false, allowEditSentMessages = false, allowPrivateCalling = false, allowMeetNow = false },
        }));
        await DataAsync(await admin.PutAsync($"/api/v1/admin/policies/{policy.GetProperty("id").GetGuid()}/default", null));

        (await RefusedAsync(await gail.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", Text("again")))).Should().Be((HttpStatusCode.Forbidden, "guest_chat_disabled"));
        (await RefusedAsync(await gail.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{sent}", new { text = "edited" }))).Item1.Should().Be(HttpStatusCode.Forbidden);
        (await RefusedAsync(await gail.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).Should().Be((HttpStatusCode.Forbidden, "calling_disabled"));
        // The apps are told, so they offer none of it to the guest (BUG-148: "Meet now" was still offered).
        var gailMe = await DataAsync(await gail.Client.GetAsync("/api/v1/me"));
        new[] { "editSentMessages", "privateCalling", "meetNow" }.Select(f => gailMe.GetProperty(f).GetBoolean()).Should().Equal(false, false, false);
        // Members are not guests: the Guest policy does nothing to them.
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", Text("still here")));
        (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("meetNow").GetBoolean().Should().BeTrue();

        // Guest access off: the guest is refused everywhere (kept, and back when it is on again).
        var off = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Guest, name = "Closed", settings = new { allowGuestAccess = false } }));
        await DataAsync(await admin.PutAsync($"/api/v1/admin/policies/{off.GetProperty("id").GetGuid()}/default", null));
        // (Gail's own answer is cached up to 30 s; another guest signing in now is refused at once.)
        var gus = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Gus") with { Guest = true }), "en");
        (await RefusedAsync(await gus.GetAsync("/api/v1/me"))).Should().Be((HttpStatusCode.Forbidden, "guest_access_disabled"));
        await DataAsync(await ann.Client.GetAsync("/api/v1/me"));
    }
    [Fact]
    public async Task Guest_messaging_settings_cover_stickers_deleting_chats_and_bot_messages()
    {
        // T-817 (Set-CsTeamsGuestMessagingConfiguration): AllowStickers, AllowUserDeleteChat, UsersCanDeleteBotMessages.
        var tenant = "gm-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var ann = await PersonAsync(TestUser.New(tenant, "Ann"));
        var gail = await PersonAsync(TestUser.New(tenant, "Gail") with { Guest = true });
        // The messaging policy lets everyone delete bots' messages; the guest settings still decide for guests.
        var messaging = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Messaging, name = "Bots", settings = new { usersCanDeleteBotMessages = true } }));
        await DataAsync(await admin.PutAsync($"/api/v1/admin/policies/{messaging.GetProperty("id").GetGuid()}/default", null));
        var me = await DataAsync(await gail.Client.GetAsync("/api/v1/me"));
        (me.GetProperty("deleteChat").GetBoolean(), me.GetProperty("deleteBotMessages").GetBoolean()).Should().Be((true, false), "deleting bots' messages is off for guests by default");
        (await DataAsync(await gail.Client.GetAsync("/api/v1/stickers"))).GetProperty("enabled").GetBoolean().Should().BeTrue();

        var guests = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new
        {
            type = (int)PolicyType.Guest, name = "Guests", settings = new { allowStickers = false, allowUserDeleteChat = false, usersCanDeleteBotMessages = true },
        }));
        await DataAsync(await admin.PutAsync($"/api/v1/admin/policies/{guests.GetProperty("id").GetGuid()}/default", null));
        me = await DataAsync(await gail.Client.GetAsync("/api/v1/me"));
        (me.GetProperty("deleteChat").GetBoolean(), me.GetProperty("deleteBotMessages").GetBoolean()).Should().Be((false, true));
        (await DataAsync(await gail.Client.GetAsync("/api/v1/stickers"))).GetProperty("enabled").GetBoolean().Should().BeFalse();
        // Members keep their stickers and deleting chats.
        (await DataAsync(await ann.Client.GetAsync("/api/v1/stickers"))).GetProperty("enabled").GetBoolean().Should().BeTrue();
        (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("deleteChat").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Guests_do_not_create_teams_or_meetings_discover_public_teams_or_add_apps()
    {
        var tenant = "gx-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(TestUser.New(tenant, "Ann"));
        var gail = await PersonAsync(TestUser.New(tenant, "Gail") with { Guest = true });
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Open", firstChannelName = "General", memberIds = new[] { gail.Id }, visibility = 1 }));
        var other = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Public one", firstChannelName = "General", memberIds = Array.Empty<Guid>(), visibility = 1 }));

        (await RefusedAsync(await gail.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Mine", firstChannelName = "General", memberIds = Array.Empty<Guid>() })))
            .Should().Be((HttpStatusCode.Forbidden, "guest_not_allowed"));
        (await DataAsync(await gail.Client.GetAsync("/api/v1/teams/public"))).GetArrayLength().Should().Be(0);
        (await RefusedAsync(await gail.Client.PostAsync($"/api/v1/teams/{other.GetProperty("id").GetGuid()}/join", null))).Should().Be((HttpStatusCode.Forbidden, "guest_not_allowed"));
        (await RefusedAsync(await gail.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Sync", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }))).Should().Be((HttpStatusCode.Forbidden, "guest_not_allowed"));
        var channel = $"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}";
        (await RefusedAsync(await gail.Client.PostAsJsonAsync($"{channel}/tabs", new { name = "Docs", url = "https://example.com" }))).Should().Be((HttpStatusCode.Forbidden, "guest_not_allowed"));

        // In their team's channel a guest still posts.
        await DataAsync(await gail.Client.PostAsJsonAsync($"{channel}/posts", new { clientMessageId = Guid.NewGuid(), text = "hi team" }));
    }
    [Fact]
    public async Task Owners_let_guests_create_and_delete_channels_separately_from_members()
    {
        var tenant = "gp-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(TestUser.New(tenant, "Ann"));
        var gail = await PersonAsync(TestUser.New(tenant, "Gail") with { Guest = true });
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Project", firstChannelName = "General", memberIds = new[] { gail.Id } }));
        var id = team.GetProperty("id").GetGuid();
        object Channel(string name) => new { name, description = (string?)null, type = 0, memberIds = Array.Empty<Guid>() };

        // Members may create channels, guests not until an owner says so.
        (await RefusedAsync(await gail.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", Channel("Guest room")))).Should().Be((HttpStatusCode.Forbidden, "team_permission_denied"));
        await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/settings", new { membersCanCreateUpdateChannels = true, membersCanDeleteRestoreChannels = true, guestsCanCreateUpdateChannels = true }));
        var created = await DataAsync(await gail.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", Channel("Guest room")));
        (await RefusedAsync(await gail.Client.DeleteAsync($"/api/v1/teams/{id}/channels/{created.GetProperty("id").GetGuid()}"))).Should().Be((HttpStatusCode.Forbidden, "team_permission_denied"));
        await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{id}/settings", new { membersCanCreateUpdateChannels = true, membersCanDeleteRestoreChannels = true, guestsCanDeleteChannels = true }));
        (await gail.Client.DeleteAsync($"/api/v1/teams/{id}/channels/{created.GetProperty("id").GetGuid()}")).IsSuccessStatusCode.Should().BeTrue();
        // A private channel stays out of a guest's reach.
        (await RefusedAsync(await gail.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels", new { name = "Secret", type = 1, memberIds = Array.Empty<Guid>() })))
            .Should().Be((HttpStatusCode.Forbidden, "team_permission_denied"));
    }
}
