using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Admins manage every team of the organisation with an owner's rules (T-230, docs/00 D55).</summary>
[Collection(StackCollection.Name)]
public sealed class AdminTeamsTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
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
}
