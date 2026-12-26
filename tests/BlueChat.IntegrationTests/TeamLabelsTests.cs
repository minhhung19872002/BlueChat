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

        // While a team has shared channels its label stays (T-923).
        await Refused(await ann.PutAsJsonAsync($"/api/v1/teams/{host}", new { name = "Host", labelId = Guid.Empty }), HttpStatusCode.BadRequest, "team_label_shared_channels");
        await Refused(await admin.PutAsJsonAsync($"/api/v1/admin/teams/{host}", new { name = "Host", labelId = priv }), HttpStatusCode.BadRequest, "team_label_shared_channels");

        // A team without a label gets its first: "private teams only" sends the public team out again and leaves the private one.
        var plain = await TeamAsync(ann, "Plain host");
        var both = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{plain}/channels", new { name = "Both", type = (int)ChannelType.Shared }))).GetProperty("id").GetGuid();
        string ShareBoth(Guid target) => $"/api/v1/teams/{plain}/channels/{both}/shares/{target}";
        await DataAsync(await ann.PostAsync(ShareBoth(twin), null));
        (await DataAsync(await ann.PostAsync(ShareBoth(open), null))).GetArrayLength().Should().Be(2);
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/teams/{plain}", new { name = "Plain host", labelId = priv }));
        (await DataAsync(await ann.GetAsync($"/api/v1/teams/{plain}/channels/{both}/shares"))).EnumerateArray().Single().GetProperty("teamId").GetGuid().Should().Be(twin);
        await Refused(await ann.PostAsync(ShareBoth(open), null), HttpStatusCode.BadRequest, "team_label_sharing");
    }

    [Fact]
    public async Task A_changed_label_changes_the_teams_that_carry_it()
    {
        var tenant = "tlabel-" + Guid.NewGuid().ToString("N")[..10];
        var (admin, _) = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var label = await LabelAsync(admin, "Work");
        await LabelAsync(admin, "Other");
        var host = await TeamAsync(ann, "Host", TeamVisibility.Public, label);
        var gone = await TeamAsync(ann, "Gone", TeamVisibility.Public, label);
        var plain = await TeamAsync(ann, "Plain", TeamVisibility.Public);
        var channel = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{host}/channels", new { name = "Together", type = (int)ChannelType.Shared }))).GetProperty("id").GetGuid();
        await DataAsync(await ann.PostAsync($"/api/v1/teams/{host}/channels/{channel}/shares/{plain}", null));
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{host}/guests", new { email = "lan@doitac.vn" }));
        (await ann.DeleteAsync($"/api/v1/teams/{gone}")).EnsureSuccessStatusCode();

        string Path(Guid id) => $"/api/v1/admin/team-labels/{id}";
        (await ann.PutAsJsonAsync(Path(label), new { name = "Mine" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await Refused(await admin.PutAsJsonAsync(Path(Guid.NewGuid()), new { name = "X" }), HttpStatusCode.NotFound, "team_label_not_found");
        await Refused(await admin.PutAsJsonAsync(Path(label), new { name = "Other" }), HttpStatusCode.Conflict, "team_label_name_taken");
        var changed = await DataAsync(await admin.PutAsJsonAsync(Path(label), new { name = "Work only", privacy = (int)TeamVisibility.Private, allowGuests = false, sharing = (int)TeamLabelSharing.PrivateTeamOnly }));
        changed.GetProperty("name").GetString().Should().Be("Work only");

        // The team is private now, its guest stays, no other comes, and the public team is out of the shared channel; other teams are untouched.
        var teams = (await DataAsync(await ann.GetAsync("/api/v1/teams"))).EnumerateArray().ToDictionary(t => t.GetProperty("id").GetGuid());
        (teams[host].GetProperty("visibility").GetInt32(), teams[host].GetProperty("label").GetProperty("name").GetString(), teams[plain].GetProperty("visibility").GetInt32())
            .Should().Be((1, "Work only", 0));
        (await DataAsync(await ann.GetAsync($"/api/v1/teams/{host}/members"))).GetArrayLength().Should().Be(2);
        await Refused(await ann.PostAsJsonAsync($"/api/v1/teams/{host}/guests", new { email = "mai@doitac.vn" }), HttpStatusCode.BadRequest, "team_label_no_guests");
        (await DataAsync(await ann.GetAsync($"/api/v1/teams/{host}/channels/{channel}/shares"))).GetArrayLength().Should().Be(0);

        // A deleted team that comes back has the label's privacy too.
        (await admin.PostAsync($"/api/v1/admin/teams/{gone}/restore", null)).EnsureSuccessStatusCode();
        (await DataAsync(await ann.GetAsync("/api/v1/teams"))).EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == gone).GetProperty("visibility").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task New_teams_get_the_default_label_and_must_have_one_where_the_policy_says_so()
    {
        var tenant = "tlabel-" + Guid.NewGuid().ToString("N")[..10];
        var (admin, _) = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var (ann, annId) = await PersonAsync(tenant, "Ann");
        var bare = await TeamAsync(ann, "Before");
        async Task<JsonElement> New(string name, Guid? labelId = null) =>
            await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name, visibility = 0, firstChannelName = "General", labelId }));
        static string? LabelOf(JsonElement team) => team.GetProperty("label") is { ValueKind: JsonValueKind.Object } label ? label.GetProperty("name").GetString() : null;

        // Required, but the organisation has no label yet: nothing to choose, nothing asked.
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Teams, name = "Global", settings = new { requireTeamLabel = true } }));
        LabelOf(await New("No labels yet")).Should().BeNull();
        var first = await LabelAsync(admin, "First");
        (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("requireTeamLabel").GetBoolean().Should().BeTrue();
        await Refused(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "X", firstChannelName = "General" }), HttpStatusCode.BadRequest, "team_label_required");
        await Refused(await ann.PostAsJsonAsync($"/api/v1/teams/{bare}/copy", new { name = "Copy" }), HttpStatusCode.BadRequest, "team_label_required");
        LabelOf(await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{bare}/copy", new { name = "Copy", labelId = first }))).Should().Be("First");
        var made = await New("Labelled", first);
        await Refused(await ann.PutAsJsonAsync($"/api/v1/teams/{made.GetProperty("id").GetGuid()}", new { name = "Labelled", labelId = Guid.Empty }), HttpStatusCode.BadRequest, "team_label_required");

        // The default: one at a time, on every new team, also one an admin makes; "none" is still refused.
        await DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/team-labels/{first}", new { name = "First", @default = true }));
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/team-labels", new { name = "Second", privacy = (int)TeamVisibility.Private, @default = true }));
        (await DataAsync(await ann.GetAsync("/api/v1/team-labels"))).EnumerateArray().Where(l => l.GetProperty("default").GetBoolean()).Select(l => l.GetProperty("name").GetString())
            .Should().BeEquivalentTo("Second");
        var byDefault = await New("By default");
        (LabelOf(byDefault), byDefault.GetProperty("visibility").GetInt32()).Should().Be(("Second", 1));
        LabelOf(await New("Chosen", first)).Should().Be("First");
        await Refused(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "X", firstChannelName = "General", labelId = Guid.Empty }), HttpStatusCode.BadRequest, "team_label_required");
        LabelOf(await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/teams", new { name = "Adm", visibility = 0, firstChannelName = "General", ownerIds = new[] { annId } }))).Should().Be("Second");

        // Teams made before keep going without one.
        LabelOf(await DataAsync(await ann.PutAsJsonAsync($"/api/v1/teams/{bare}", new { name = "Before 2" }))).Should().BeNull();
    }

    [Fact]
    public async Task A_label_keeps_the_messages_of_its_teams_channels_from_being_forwarded()
    {
        // T-980: "If a team has sensitivity labels that block forwarding, you won't see the option to forward messages from channels in that team."
        var tenant = "tlabel-" + Guid.NewGuid().ToString("N")[..10];
        var (admin, _) = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var (ben, benId) = await PersonAsync(tenant, "Ben");
        var label = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/team-labels", new { name = "Closed", allowForwarding = false }));
        label.GetProperty("allowForwarding").GetBoolean().Should().BeFalse();
        var labelId = label.GetProperty("id").GetGuid();
        var team = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Plans", firstChannelName = "General", labelId }));
        var posts = $"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}/posts";
        // A shared channel follows the label of the team it belongs to, also for people outside the team.
        var shared = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels",
            new { name = "Shared", type = (int)ChannelType.Shared, memberIds = new[] { benId } }))).GetProperty("id").GetGuid();
        var sharedPosts = $"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{shared}/posts";
        var self = (await DataAsync(await ann.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
        var benSelf = (await DataAsync(await ben.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
        static async Task<HttpResponseMessage> ForwardAsync(HttpClient who, string to, JsonElement post) => await who.PostAsJsonAsync(to, new
        {
            clientMessageId = Guid.NewGuid(), text = "",
            forward = new[] { new { conversationId = post.GetProperty("postId").GetGuid(), messageId = post.GetProperty("post").GetProperty("id").GetGuid() } },
        });

        var post = await DataAsync(await ann.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text = "inside" }));
        var both = await DataAsync(await ann.PostAsJsonAsync(sharedPosts, new { clientMessageId = Guid.NewGuid(), text = "for both" }));
        (await DataAsync(await ann.GetAsync(posts)))[0].GetProperty("forwardingOff").GetBoolean().Should().BeTrue();
        (await DataAsync(await ben.GetAsync(sharedPosts)))[0].GetProperty("forwardingOff").GetBoolean().Should().BeTrue();
        await Refused(await ForwardAsync(ann, $"/api/v1/chats/{self}/messages", post), HttpStatusCode.Forbidden, "team_label_forwarding_off");
        await Refused(await ForwardAsync(ann, sharedPosts, post), HttpStatusCode.Forbidden, "team_label_forwarding_off");
        await Refused(await ForwardAsync(ben, $"/api/v1/chats/{benSelf}/messages", both), HttpStatusCode.Forbidden, "team_label_forwarding_off");
        // Someone who does not read the channel is not even told that a label is why.
        await Refused(await ForwardAsync(ben, $"/api/v1/chats/{benSelf}/messages", post), HttpStatusCode.BadRequest, "forward_source_invalid");

        await DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/team-labels/{labelId}", new { name = "Closed", allowForwarding = true }));
        (await DataAsync(await ann.GetAsync(posts)))[0].GetProperty("forwardingOff").GetBoolean().Should().BeFalse();
        await DataAsync(await ForwardAsync(ann, $"/api/v1/chats/{self}/messages", post));
    }
}
