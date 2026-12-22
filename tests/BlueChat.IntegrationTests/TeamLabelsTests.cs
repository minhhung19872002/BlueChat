using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Sensitivity labels for teams (T-918): privacy, guests, discovery and shared channels follow the label.</summary>
[Collection(StackCollection.Name)]
public sealed class TeamLabelsTests(StackFixture stack)
{
    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return (client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task Refused(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    private static async Task<Guid> LabelAsync(HttpClient admin, string name, TeamVisibility? privacy = null, bool guests = true, bool discoverable = true,
        TeamLabelSharing sharing = TeamLabelSharing.Any) =>
        (await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/team-labels", new { name, privacy, allowGuests = guests, discoverable, sharing }))).GetProperty("id").GetGuid();

    private static async Task<Guid> TeamAsync(HttpClient owner, string name, TeamVisibility visibility = TeamVisibility.Private, Guid? labelId = null) =>
        (await DataAsync(await owner.PostAsJsonAsync("/api/v1/teams", new { name, visibility, firstChannelName = "General", labelId }))).GetProperty("id").GetGuid();

    [Fact]
    public async Task A_label_sets_and_locks_the_privacy_and_keeps_guests_out()
    {
        var tenant = "tlabel-" + Guid.NewGuid().ToString("N")[..10];
        var (admin, _) = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var (ann, annId) = await PersonAsync(tenant, "Ann");
        (await ann.PostAsJsonAsync("/api/v1/admin/team-labels", new { name = "Secret" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var secret = await LabelAsync(admin, "Secret", TeamVisibility.Private, guests: false);
        await Refused(await admin.PostAsJsonAsync("/api/v1/admin/team-labels", new { name = "Secret" }), HttpStatusCode.Conflict, "team_label_name_taken");
        (await DataAsync(await ann.GetAsync("/api/v1/team-labels"))).GetArrayLength().Should().Be(1);

        // Made with the label: private, whatever was asked.
        var made = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Plans", visibility = 0, firstChannelName = "General", labelId = secret }));
        (made.GetProperty("visibility").GetInt32(), made.GetProperty("label").GetProperty("name").GetString()).Should().Be((1, "Secret"));
        var team = made.GetProperty("id").GetGuid();
        await Refused(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "X", firstChannelName = "General", labelId = Guid.NewGuid() }), HttpStatusCode.NotFound, "team_label_not_found");
        await Refused(await ann.PutAsJsonAsync($"/api/v1/teams/{team}", new { name = "Plans", visibility = 0 }), HttpStatusCode.BadRequest, "team_label_privacy_locked");
        await Refused(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/guests", new { email = "lan@doitac.vn" }), HttpStatusCode.BadRequest, "team_label_no_guests");

        // An older client that sends no label leaves it on; a copy carries it.
        (await DataAsync(await ann.PutAsJsonAsync($"/api/v1/teams/{team}", new { name = "Plans 2" }))).GetProperty("label").GetProperty("id").GetGuid().Should().Be(secret);
        (await DataAsync(await ann.GetAsync("/api/v1/teams"))).EnumerateArray().Single().GetProperty("label").GetProperty("name").GetString().Should().Be("Secret");
        var copy = await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/copy", new { name = "Copy", visibility = 0 }));
        (copy.GetProperty("visibility").GetInt32(), copy.GetProperty("label").GetProperty("id").GetGuid()).Should().Be((1, secret));

        // Taken off, the privacy stays and may be changed again; guests may come.
        var off = await DataAsync(await ann.PutAsJsonAsync($"/api/v1/teams/{team}", new { name = "Plans", labelId = Guid.Empty }));
        (off.GetProperty("visibility").GetInt32(), off.GetProperty("label").ValueKind).Should().Be((1, JsonValueKind.Null));
        (await DataAsync(await ann.PutAsJsonAsync($"/api/v1/teams/{team}", new { name = "Plans", visibility = 0 }))).GetProperty("visibility").GetInt32().Should().Be(0);
        var people = await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/guests", new { email = "lan@doitac.vn" }));
        var guest = people.EnumerateArray().Single(p => p.GetProperty("role").GetInt32() == (int)TeamMemberRole.Guest).GetProperty("userId").GetGuid();

        // An admin puts it on: private again, the guest who was in stays, and no guest gets into another team with it.
        var labelled = await DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/teams/{team}", new { name = "Plans", visibility = 0, labelId = secret }));
        labelled.GetProperty("visibility").GetInt32().Should().Be(1);
        (await DataAsync(await ann.GetAsync($"/api/v1/teams/{team}/members"))).GetArrayLength().Should().Be(2);
        await Refused(await ann.PostAsJsonAsync($"/api/v1/teams/{copy.GetProperty("id").GetGuid()}/members", new { userIds = new[] { guest } }), HttpStatusCode.BadRequest, "team_label_no_guests");
        await Refused(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Y", firstChannelName = "General", labelId = secret, memberIds = new[] { guest } }),
            HttpStatusCode.BadRequest, "team_label_no_guests");
        var byAdmin = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/teams", new { name = "Adm", visibility = 0, firstChannelName = "General", ownerIds = new[] { annId }, labelId = secret }));
        byAdmin.GetProperty("visibility").GetInt32().Should().Be(1);
        (await DataAsync(await admin.GetAsync("/api/v1/admin/teams?q=adm"))).EnumerateArray().Single().GetProperty("label").GetString().Should().Be("Secret");

        // Deleted, it no longer holds anything.
        await DataAsync(await admin.DeleteAsync($"/api/v1/admin/team-labels/{secret}"));
        (await DataAsync(await ann.PutAsJsonAsync($"/api/v1/teams/{team}", new { name = "Plans", visibility = 0 }))).GetProperty("visibility").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task A_label_hides_private_teams_and_limits_shared_channels()
    {
        var tenant = "tlabel-" + Guid.NewGuid().ToString("N")[..10];
        var (admin, _) = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var (bob, _) = await PersonAsync(tenant, "Bob");
        var hidden = await LabelAsync(admin, "Hidden", discoverable: false);
        var same = await LabelAsync(admin, "Same", sharing: TeamLabelSharing.SameLabelOnly);
        var priv = await LabelAsync(admin, "Private teams", sharing: TeamLabelSharing.PrivateTeamOnly);
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Teams, name = "Global", settings = new { enablePrivateTeamDiscovery = true } }));
        await TeamAsync(ann, "Findable");
        await TeamAsync(ann, "Unlisted", labelId: hidden);
        await TeamAsync(ann, "Open", TeamVisibility.Public, hidden);
        (await DataAsync(await bob.GetAsync("/api/v1/teams/public"))).EnumerateArray().Select(t => t.GetProperty("name").GetString()).Should().BeEquivalentTo("Findable", "Open");

        var host = await TeamAsync(ann, "Host", labelId: same);
        var twin = await TeamAsync(ann, "Twin", labelId: same);
        var open = await TeamAsync(ann, "Open two", TeamVisibility.Public);
        var channel = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{host}/channels", new { name = "Together", type = (int)ChannelType.Shared }))).GetProperty("id").GetGuid();
        string Share(Guid target) => $"/api/v1/teams/{host}/channels/{channel}/shares/{target}";
        await Refused(await ann.PostAsync(Share(open), null), HttpStatusCode.BadRequest, "team_label_sharing");
        await DataAsync(await ann.PostAsync(Share(twin), null));

        // Without the label the public team gets in; "private teams only" sends it out again and leaves the private one.
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/teams/{host}", new { name = "Host", labelId = Guid.Empty }));
        (await DataAsync(await ann.PostAsync(Share(open), null))).GetArrayLength().Should().Be(2);
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/teams/{host}", new { name = "Host", labelId = priv }));
        (await DataAsync(await ann.GetAsync($"/api/v1/teams/{host}/channels/{channel}/shares"))).EnumerateArray().Single().GetProperty("teamId").GetGuid().Should().Be(twin);
        await Refused(await ann.PostAsync(Share(open), null), HttpStatusCode.BadRequest, "team_label_sharing");
    }
}
