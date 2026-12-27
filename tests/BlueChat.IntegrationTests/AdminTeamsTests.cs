using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Admins manage every team of the organisation with an owner's rules (T-230, docs/00 D55).</summary>
[Collection(StackCollection.Name)]
public sealed class AdminTeamsTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null, string? email = null)
    {
        var user = TestUser.New(tenant, name, email);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task An_admin_adds_a_team_for_its_owners_without_joining_it()
    {
        // T-907: name, description, private or public; the owners get it in their list, the admin does not.
        var tenant = "addteam-" + Guid.NewGuid().ToString("N")[..10];
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var bob = await PersonAsync(tenant, "Bob");
        var stranger = await PersonAsync("other-" + Guid.NewGuid().ToString("N")[..10], "Stranger");
        object Body(object owners, int visibility = 1) => new { name = " Warehouse ", description = "Stock", visibility, firstChannelName = "General", ownerIds = owners };

        (await bob.Client.PostAsJsonAsync("/api/v1/admin/teams", Body(new[] { bob.Id }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.Client.PostAsJsonAsync("/api/v1/admin/teams", Body(Array.Empty<Guid>()))).StatusCode.Should().Be(HttpStatusCode.BadRequest, "a team has an owner");
        (await admin.Client.PostAsJsonAsync("/api/v1/admin/teams", Body(new[] { bob.Id }, 2))).StatusCode.Should().Be(HttpStatusCode.BadRequest, "not org-wide");
        (await admin.Client.PostAsJsonAsync("/api/v1/admin/teams", Body(new[] { stranger.Id }))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var made = await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/teams", Body(new[] { bob.Id })));
        (made.GetProperty("name").GetString(), made.GetProperty("visibility").GetInt32()).Should().Be(("Warehouse", 1));
        var id = made.GetProperty("id").GetGuid();
        var his = (await DataAsync(await bob.Client.GetAsync("/api/v1/teams"))).EnumerateArray().Single();
        his.GetProperty("id").GetGuid().Should().Be(id);
        his.GetProperty("channels").EnumerateArray().Single().GetProperty("name").GetString().Should().Be("General");
        (await DataAsync(await admin.Client.GetAsync("/api/v1/teams"))).GetArrayLength().Should().Be(0);
        var row = (await DataAsync(await admin.Client.GetAsync("/api/v1/admin/teams"))).EnumerateArray().Single();
        (row.GetProperty("members").GetInt32(), row.GetProperty("owners").GetInt32()).Should().Be((1, 1));
        (await DataAsync(await bob.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Should().ContainSingle(item => item.GetProperty("kind").GetInt32() == (int)ActivityKind.AddedToTeam);

        // Someone of another organisation, known here only for a chat, does not get into a team: not from the admin, not from the owner.
        var tenantId = (await DataAsync(await admin.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var contact = new UserCache { BlueIdUserId = Guid.NewGuid().ToString(), DisplayName = "Contact", ExternalTenantId = Guid.NewGuid() };
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.Users.Add(contact);
            await db.SaveChangesAsync();
        }

        (await admin.Client.PostAsJsonAsync("/api/v1/admin/teams", Body(new[] { contact.Id }))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await bob.Client.PostAsJsonAsync($"/api/v1/teams/{id}/members", new { userIds = new[] { contact.Id }, role = 1 })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await bob.Client.PostAsJsonAsync("/api/v1/teams", new { name = "T", firstChannelName = "General", memberIds = new[] { contact.Id } })).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Teams_expire_under_the_policy_unless_renewed_by_an_owner_or_a_channel_visit()
    {
        // T-741: lifetime "180, 365 or ... a custom value" of "at least 30 days"; notices 30, 15 and 1 days ahead; a channel visit renews;
        // an expired team is soft deleted and can be restored.
        var tenant = "expiry-" + Guid.NewGuid().ToString("N")[..10];
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var bob = await PersonAsync(tenant, "Bob", email: $"bob@{tenant}.test");
        var cat = await PersonAsync(tenant, "Cat", email: $"cat@{tenant}.test");
        var tenantId = (await DataAsync(await admin.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var created = await DataAsync(await bob.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Short lived", firstChannelName = "General", memberIds = new[] { cat.Id } }));
        var teamId = created.GetProperty("id").GetGuid();
        var channelId = created.GetProperty("channels")[0].GetProperty("id").GetGuid();
        created.GetProperty("expiresAt").ValueKind.Should().Be(JsonValueKind.Null, "expiration is off by default");
        (await DataAsync(await admin.Client.GetAsync("/api/v1/admin/teams/expiration"))).GetProperty("lifetimeDays").ValueKind.Should().Be(JsonValueKind.Null);
        (await admin.Client.PutAsJsonAsync("/api/v1/admin/teams/expiration", new { lifetimeDays = 10 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await bob.Client.PutAsJsonAsync("/api/v1/admin/teams/expiration", new { lifetimeDays = 180 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await DataAsync(await admin.Client.PutAsJsonAsync("/api/v1/admin/teams/expiration", new { lifetimeDays = 180 }))).GetProperty("lifetimeDays").GetInt32().Should().Be(180);
        async Task<DateTimeOffset> ExpiresAsync() => (await DataAsync(await bob.Client.GetAsync($"/api/v1/teams/{teamId}"))).GetProperty("expiresAt").GetDateTimeOffset();
        (await ExpiresAsync()).Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(180), TimeSpan.FromMinutes(5));
        (await cat.Client.PostAsync($"/api/v1/teams/{teamId}/renew", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Ten days left: the owner is told once, not again on the next pass.
        await AgeAsync(tenantId, teamId, TimeSpan.FromDays(170), TimeSpan.FromDays(200));
        await ExpirySweepAsync();
        await ExpirySweepAsync();
        var notices = (await DataAsync(await bob.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Where(item => item.GetProperty("kind").GetInt32() == (int)ActivityKind.TeamExpiring).ToList();
        notices.Should().ContainSingle().Which.GetProperty("detail").GetString().Should().Be("10");
        (await DataAsync(await cat.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Should().NotContain(item => item.GetProperty("kind").GetInt32() == (int)ActivityKind.TeamExpiring, "only owners are told");

        // And mailed once; the other member is not.
        async Task<List<string?>> MailsAsync(string who)
        {
            using var http = new HttpClient { BaseAddress = stack.MailApi };
            return (await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString($"to:{who}@{tenant}.test")}")).GetProperty("messages").EnumerateArray()
                .Select(m => m.GetProperty("Subject").GetString()).Where(subject => subject!.Contains("expire", StringComparison.Ordinal)).ToList();
        }

        for (var i = 0; i < 100 && (await MailsAsync("bob")).Count == 0; i++)
        {
            await Task.Delay(100);
        }

        (await MailsAsync("bob")).Should().Equal("The team Short lived is about to expire");
        (await MailsAsync("cat")).Should().BeEmpty();

        // A member's channel visit renews it.
        await DataAsync(await cat.Client.PostAsync($"/api/v1/activity/channels/{channelId}/read", null));
        (await ExpiresAsync()).Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(180), TimeSpan.FromMinutes(5));

        // Past its lifetime it is soft deleted; an admin restores it with a new lifetime.
        await AgeAsync(tenantId, teamId, TimeSpan.FromDays(181), TimeSpan.FromDays(400), renewed: true);
        await ExpirySweepAsync();
        (await bob.Client.GetAsync($"/api/v1/teams/{teamId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await DataAsync(await admin.Client.GetAsync("/api/v1/admin/teams?deleted=true"))).EnumerateArray().Should().Contain(t => t.GetProperty("id").GetGuid() == teamId);
        await DataAsync(await admin.Client.PostAsync($"/api/v1/admin/teams/{teamId}/restore", null));
        (await ExpiresAsync()).Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(180), TimeSpan.FromMinutes(5));
        (await DataAsync(await bob.Client.PostAsync($"/api/v1/teams/{teamId}/renew", null))).GetProperty("expiresAt").GetDateTimeOffset()
            .Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(180), TimeSpan.FromMinutes(5));

        await DataAsync(await admin.Client.PutAsJsonAsync("/api/v1/admin/teams/expiration", new { lifetimeDays = (int?)null }));
        (await DataAsync(await bob.Client.GetAsync($"/api/v1/teams/{teamId}"))).GetProperty("expiresAt").ValueKind.Should().Be(JsonValueKind.Null);
        (await bob.Client.PostAsync($"/api/v1/teams/{teamId}/renew", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_organisation_decides_who_manages_tags_and_whether_owners_may_choose()
    {
        // T-895, Learn "Manage tags in Microsoft Teams".
        var tenant = "tagorg-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, bob, admin) = (await PersonAsync(tenant, "Ann"), await PersonAsync(tenant, "Bob"), await PersonAsync(tenant, "Admin", ["Chat.Admin"]));
        async Task<Guid> TeamAsync(string name) => (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams",
            new { name, firstChannelName = "General", memberIds = new[] { bob.Id } }))).GetProperty("id").GetGuid();
        var team = await TeamAsync("Before");
        Task<HttpResponseMessage> TagAsync(Person person, Guid where, string name) => person.Client.PostAsJsonAsync($"/api/v1/teams/{where}/tags",
            new { name, userIds = new[] { bob.Id }, description = " Night shift " });
        Task<HttpResponseMessage> RuleAsync(Person person, TagManagers managers, bool ownersCanChange) =>
            person.Client.PutAsJsonAsync("/api/v1/admin/teams/tagging", new { managers = (int)managers, ownersCanChange });

        (await DataAsync(await admin.Client.GetAsync("/api/v1/admin/teams/tagging"))).GetProperty("ownersCanChange").GetBoolean().Should().BeTrue();
        (await DataAsync(await TagAsync(bob, team, "One"))).GetProperty("description").GetString().Should().Be("Night shift");
        (await RuleAsync(bob, TagManagers.Disabled, true)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Owners only, but owners may choose: the team keeps its own choice, a new team starts from the organisation's.
        await DataAsync(await RuleAsync(admin, TagManagers.Owners, true));
        await DataAsync(await TagAsync(bob, team, "Two"));
        var later = await TeamAsync("After");
        (await TagAsync(bob, later, "One")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Fixed: it holds in every team, whatever the team said.
        await DataAsync(await RuleAsync(admin, TagManagers.Owners, false));
        (await TagAsync(bob, team, "Three")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var seen = await DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{team}"));
        (seen.GetProperty("tagsLocked").GetBoolean(), seen.GetProperty("settings").GetProperty("membersCanManageTags").GetBoolean()).Should().Be((true, false));
        await DataAsync(await TagAsync(ann, team, "Three"));

        // Off: no tags for anyone; they come back with the setting.
        await DataAsync(await RuleAsync(admin, TagManagers.Disabled, true));
        (await (await TagAsync(ann, team, "Four")).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("tags_disabled");
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{team}/tags"))).GetArrayLength().Should().Be(0);
        await DataAsync(await RuleAsync(admin, TagManagers.OwnersAndMembers, true));
        (await DataAsync(await bob.Client.GetAsync($"/api/v1/teams/{team}/tags"))).GetArrayLength().Should().Be(3);
    }

    [Fact]
    public async Task Admins_edit_a_teams_details_from_outside_it_and_renew_teams_about_to_expire()
    {
        // T-898, Learn "Manage teams in the Microsoft Teams admin center".
        var tenant = "admedit-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, bob, admin) = (await PersonAsync(tenant, "Ann"), await PersonAsync(tenant, "Bob"), await PersonAsync(tenant, "Admin", ["Chat.Admin"]));
        var team = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Plans", firstChannelName = "General", visibility = (int)TeamVisibility.Private, memberIds = new[] { bob.Id } }))).GetProperty("id").GetGuid();
        var url = $"/api/v1/admin/teams/{team}";

        (await bob.Client.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await DataAsync(await ann.Client.PostAsync($"/api/v1/teams/{team}/code", null))).GetProperty("joinCode").GetString().Should().NotBeNullOrEmpty();
        var before = await DataAsync(await admin.Client.GetAsync(url));
        before.GetProperty("joinCode").ValueKind.Should().Be(JsonValueKind.Null, "the code is its owners' to give out");
        before.GetProperty("settings").GetProperty("membersCanCreatePrivateChannels").GetBoolean().Should().BeTrue();
        await DataAsync(await admin.Client.PutAsJsonAsync(url, new
        {
            name = "Plans 2027", description = "Next year", visibility = (int)TeamVisibility.Public,
            settings = new { membersCanCreateUpdateChannels = true, membersCanDeleteRestoreChannels = false, membersCanCreatePrivateChannels = false },
        }));
        var seen = await DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{team}"));
        (seen.GetProperty("name").GetString(), seen.GetProperty("description").GetString(), (TeamVisibility)seen.GetProperty("visibility").GetInt32())
            .Should().Be(("Plans 2027", "Next year", TeamVisibility.Public));
        seen.GetProperty("settings").GetProperty("membersCanCreatePrivateChannels").GetBoolean().Should().BeFalse();

        // The changed settings are in the General channel under the admin's name (T-919); the name and privacy are not, nor a save that changes none.
        var general = seen.GetProperty("channels").EnumerateArray().Single().GetProperty("id").GetGuid();
        async Task<List<JsonElement>> NoticesAsync() => (await DataAsync(await bob.Client.GetAsync($"/api/v1/teams/{team}/channels/{general}/posts"))).EnumerateArray()
            .Select(post => post.GetProperty("post").GetProperty("event")).ToList();
        var notice = (await NoticesAsync()).Should().ContainSingle().Subject;
        (notice.GetProperty("type").GetString(), notice.GetProperty("actorId").GetGuid(), notice.GetProperty("actorName").GetString()).Should().Be(("team.settingsChanged", admin.Id, "Admin"));
        notice.GetProperty("title").GetString()!.Split(',').Should().BeEquivalentTo("membersCanDeleteRestoreChannels=off", "membersCanCreatePrivateChannels=off");
        await DataAsync(await admin.Client.PutAsJsonAsync(url, new { name = "Plans 2027", description = "Next year",
            settings = new { membersCanCreateUpdateChannels = true, membersCanDeleteRestoreChannels = false } }));
        (await NoticesAsync()).Should().HaveCount(1);

        // Its owner changes the privacy too, a member does not, and nobody makes it org-wide this way.
        Task<HttpResponseMessage> PrivacyAsync(Person person, TeamVisibility visibility) =>
            person.Client.PutAsJsonAsync($"/api/v1/teams/{team}", new { name = "Plans 2027", description = "Next year", visibility = (int)visibility });
        (await DataAsync(await PrivacyAsync(ann, TeamVisibility.Private))).GetProperty("visibility").GetInt32().Should().Be((int)TeamVisibility.Private);
        (await PrivacyAsync(bob, TeamVisibility.Public)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await (await PrivacyAsync(ann, TeamVisibility.OrgWide)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()
            .Should().Be("team_visibility_fixed");

        // Expiring within some days, then renewed.
        async Task<List<Guid>> ExpiringAsync(int days) => (await DataAsync(await admin.Client.GetAsync($"/api/v1/admin/teams?expiresWithinDays={days}")))
            .EnumerateArray().Select(t => t.GetProperty("id").GetGuid()).ToList();
        (await ExpiringAsync(30)).Should().BeEmpty("teams do not expire without the policy");
        await DataAsync(await admin.Client.PutAsJsonAsync("/api/v1/admin/teams/expiration", new { lifetimeDays = 180 }));
        var tenantId = (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        await AgeAsync(tenantId, team, TimeSpan.FromDays(170), TimeSpan.FromDays(170));
        (await ExpiringAsync(7)).Should().BeEmpty();
        (await ExpiringAsync(14)).Should().Equal(team);
        await DataAsync(await admin.Client.PostAsync(url + "/renew", null));
        (await ExpiringAsync(30)).Should().BeEmpty();
    }

    private async Task AgeAsync(Guid tenantId, Guid teamId, TimeSpan teamAge, TimeSpan policyAge, bool renewed = false)
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            var at = DateTimeOffset.UtcNow - teamAge;
            await db.Teams.IgnoreQueryFilters().Where(t => t.Id == teamId)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.CreatedAt, at).SetProperty(t => t.RenewedAt, renewed ? at : null), CancellationToken.None);
            await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == tenantId)
                .ExecuteUpdateAsync(set => set.SetProperty(t => t.TeamLifetimeSince, DateTimeOffset.UtcNow - policyAge), CancellationToken.None);
        }
    }

    private async Task ExpirySweepAsync()
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<BlueChat.Application.Features.Teams.TeamExpirySweep>().RunAsync(CancellationToken.None);
    }

    [Fact]
    public async Task An_admin_outside_the_team_finds_an_ownerless_team_gives_it_an_owner_archives_deletes_and_restores_it()
    {
        var tenant = "admteam-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Lonely", firstChannelName = "General", memberIds = new[] { bob.Id } }));
        var teamId = team.GetProperty("id").GetGuid();
        (await bob.Client.GetAsync("/api/v1/admin/teams")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Ann's account goes away (her row in the team with it): the team has no owner left.
        var tenantId = (await DataAsync(await admin.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            await db.TeamMembers.Where(m => m.TeamId == teamId && m.UserId == ann.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.DeletedAt, DateTimeOffset.UtcNow));
        }

        var ownerless = (await DataAsync(await admin.Client.GetAsync("/api/v1/admin/teams?ownerless=true"))).EnumerateArray().ToList();
        ownerless.Should().ContainSingle(t => t.GetProperty("id").GetGuid() == teamId).Which.GetProperty("members").GetInt32().Should().Be(1);

        // The admin, not in the team, makes Bob its owner; the rules still hold (a guest cannot be made one, the last owner stays).
        var members = (await DataAsync(await admin.Client.PutAsJsonAsync($"/api/v1/admin/teams/{teamId}/members/{bob.Id}", new { role = (int)TeamMemberRole.Owner })))
            .EnumerateArray().ToList();
        ((TeamMemberRole)members.Single().GetProperty("role").GetInt32()).Should().Be(TeamMemberRole.Owner);
        var lastOwner = await admin.Client.PutAsJsonAsync($"/api/v1/admin/teams/{teamId}/members/{bob.Id}", new { role = (int)TeamMemberRole.Member });
        (await lastOwner.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("team_last_owner");
        (await DataAsync(await admin.Client.GetAsync("/api/v1/admin/teams?ownerless=true"))).EnumerateArray()
            .Should().NotContain(t => t.GetProperty("id").GetGuid() == teamId);
        (await DataAsync(await admin.Client.GetAsync($"/api/v1/admin/teams/{teamId}/members"))).GetArrayLength().Should().Be(1, "the admin did not join it");

        // Archive, delete, find it among the deleted, restore: Bob has it again.
        await DataAsync(await admin.Client.PutAsJsonAsync($"/api/v1/admin/teams/{teamId}/archived", new { archived = true }));
        (await DataAsync(await bob.Client.GetAsync($"/api/v1/teams/{teamId}"))).GetProperty("archived").GetBoolean().Should().BeTrue();
        await DataAsync(await admin.Client.DeleteAsync($"/api/v1/admin/teams/{teamId}"));
        (await bob.Client.GetAsync($"/api/v1/teams/{teamId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await DataAsync(await admin.Client.GetAsync("/api/v1/admin/teams?deleted=true"))).EnumerateArray()
            .Should().ContainSingle(t => t.GetProperty("id").GetGuid() == teamId);
        await DataAsync(await admin.Client.PostAsync($"/api/v1/admin/teams/{teamId}/restore", null));
        (await bob.Client.GetAsync($"/api/v1/teams/{teamId}")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Every step is audited; ordinary people still cannot use the owner's routes on teams they are not in.
        var (scope2, db2) = stack.Db(tenantId);
        await using (scope2)
        {
            db2.AuditLogs.Where(a => a.TenantId == tenantId && a.Entity == "team").Select(a => a.Action).ToList().Should()
                .Contain(["team.member.role", "team.archive", "team.delete", "team.restore"]);
        }

        var stranger = await PersonAsync(tenant, "Stranger");
        (await stranger.Client.PutAsJsonAsync($"/api/v1/teams/{teamId}/archived", new { archived = false })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_admin_lists_every_channel_renames_deletes_and_restores_one_and_each_change_is_audited()
    {
        var tenant = "admchan-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "General", memberIds = new[] { bob.Id } }));
        var teamId = team.GetProperty("id").GetGuid();
        var secret = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels",
            new { name = "Secret", type = (int)ChannelType.Private, memberIds = Array.Empty<Guid>() }))).GetProperty("id").GetGuid();
        (await bob.Client.GetAsync($"/api/v1/admin/teams/{teamId}/channels")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var channels = (await DataAsync(await admin.Client.GetAsync($"/api/v1/admin/teams/{teamId}/channels"))).EnumerateArray().ToList();
        channels.Select(c => c.GetProperty("name").GetString()).Should().Equal("General", "Secret");
        var row = channels.Single(c => c.GetProperty("id").GetGuid() == secret);
        (row.GetProperty("members").GetInt32(), row.GetProperty("owners").GetInt32()).Should().Be((1, 1), "the private channel's own people, not the team's");
        var general = channels[0].GetProperty("id").GetGuid();
        (await admin.Client.DeleteAsync($"/api/v1/admin/teams/{teamId}/channels/{general}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await DataAsync(await admin.Client.PutAsJsonAsync($"/api/v1/admin/teams/{teamId}/channels/{secret}", new { name = "Plans", description = "Q1" })))
            .GetProperty("name").GetString().Should().Be("Plans");
        await DataAsync(await admin.Client.DeleteAsync($"/api/v1/admin/teams/{teamId}/channels/{secret}"));
        (await DataAsync(await admin.Client.GetAsync($"/api/v1/admin/teams/{teamId}/channels"))).EnumerateArray()
            .Single(c => c.GetProperty("id").GetGuid() == secret).GetProperty("deletedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        (await DataAsync(await admin.Client.PostAsync($"/api/v1/admin/teams/{teamId}/channels/{secret}/restore", null)))
            .GetProperty("deletedAt").ValueKind.Should().Be(JsonValueKind.Null);

        var audit = await DataAsync(await admin.Client.GetAsync("/api/v1/admin/audit"));
        var actions = (audit.ValueKind == JsonValueKind.Array ? audit : audit.GetProperty("items")).EnumerateArray().Select(a => a.GetProperty("action").GetString()).ToList();
        actions.Should().Contain(["channel.update", "channel.delete", "channel.restore"]);
    }

    [Fact]
    public async Task An_admin_outside_a_private_channel_adds_its_people_changes_their_role_and_removes_them_with_the_owners_rules()
    {
        var tenant = "admchm-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cy = await PersonAsync(tenant, "Cy");
        var outsider = await PersonAsync(tenant, "Outsider");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "General", memberIds = new[] { bob.Id, cy.Id } }));
        var teamId = team.GetProperty("id").GetGuid();
        var secret = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels",
            new { name = "Secret", type = (int)ChannelType.Private, memberIds = new[] { bob.Id } }))).GetProperty("id").GetGuid();
        var route = $"/api/v1/admin/teams/{teamId}/channels/{secret}/members";
        (await bob.Client.GetAsync(route)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "only admins use the admin routes");

        // The admin is in neither the team nor the channel, and sees its people.
        List<(Guid Id, int Role)> People(JsonElement list) => list.EnumerateArray().Select(m => (m.GetProperty("userId").GetGuid(), m.GetProperty("role").GetInt32())).ToList();
        People(await DataAsync(await admin.Client.GetAsync(route))).Should().BeEquivalentTo([(ann.Id, (int)ChannelMemberRole.Owner), (bob.Id, (int)ChannelMemberRole.Member)]);

        // Cy, of the team, is added as an owner; someone outside the team cannot be (a private channel takes its team's people).
        People(await DataAsync(await admin.Client.PutAsJsonAsync($"{route}/{cy.Id}", new { role = (int)ChannelMemberRole.Owner })))
            .Should().Contain((cy.Id, (int)ChannelMemberRole.Owner));
        (await admin.Client.PutAsJsonAsync($"{route}/{outsider.Id}", new { role = (int)ChannelMemberRole.Member })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        // Bob becomes an owner, Ann a member; Ann is taken out.
        await DataAsync(await admin.Client.PutAsJsonAsync($"{route}/{bob.Id}", new { role = (int)ChannelMemberRole.Owner }));
        await DataAsync(await admin.Client.PutAsJsonAsync($"{route}/{ann.Id}", new { role = (int)ChannelMemberRole.Member }));
        await DataAsync(await admin.Client.DeleteAsync($"{route}/{ann.Id}"));
        People(await DataAsync(await bob.Client.GetAsync($"/api/v1/teams/{teamId}/channels/{secret}/members")))
            .Should().BeEquivalentTo([(bob.Id, (int)ChannelMemberRole.Owner), (cy.Id, (int)ChannelMemberRole.Owner)]);
        // The channel list counts its people now, not those who left (BUG-131).
        var row = (await DataAsync(await admin.Client.GetAsync($"/api/v1/admin/teams/{teamId}/channels"))).EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == secret);
        (row.GetProperty("members").GetInt32(), row.GetProperty("owners").GetInt32()).Should().Be((2, 2));
        // The channel keeps an owner: the last one cannot be made a member or removed.
        await DataAsync(await admin.Client.DeleteAsync($"{route}/{cy.Id}"));
        (await admin.Client.PutAsJsonAsync($"{route}/{bob.Id}", new { role = (int)ChannelMemberRole.Member })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await admin.Client.DeleteAsync($"{route}/{bob.Id}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var audit = await DataAsync(await admin.Client.GetAsync("/api/v1/admin/audit"));
        var actions = (audit.ValueKind == JsonValueKind.Array ? audit : audit.GetProperty("items")).EnumerateArray().Select(a => a.GetProperty("action").GetString()).ToList();
        actions.Should().Contain(["channel.member.add", "channel.member.role", "channel.member.remove"]);
    }
}
