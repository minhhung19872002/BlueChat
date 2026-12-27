using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>The chat space of BlueID's collaboration groups (P-CHAT-24, docs/00 D156).</summary>
[Collection(StackCollection.Name)]
public sealed class GroupTeamsTests(StackFixture stack)
{
    [Fact]
    public async Task A_collaboration_group_has_one_team_that_follows_its_people_owners_name_and_privacy()
    {
        var org = await OrgAsync("Follow Co");
        stack.BlueId.PutCollaborationGroup(org.Tid, org.Group, "Dự án Alpha", [org.Ben.Subject, org.Gia.Subject], [org.Ann.Subject]);
        stack.BlueId.PutDirectoryGroup(org.Tid, Guid.NewGuid().ToString("N"), "Security only", org.Ann.Subject);
        await SyncAsync(org.Tid);

        // One team only: a security group has none. Ann owns the group without being listed among its members.
        var team = (await TeamsAsync(org.Ann)).Should().ContainSingle().Subject;
        var id = team.GetProperty("id").GetGuid();
        team.GetProperty("name").GetString().Should().Be("Dự án Alpha");
        team.GetProperty("visibility").GetInt32().Should().Be((int)TeamVisibility.Private);
        team.GetProperty("managedByGroup").GetBoolean().Should().BeTrue();
        team.GetProperty("channels").GetArrayLength().Should().Be(1);
        (await MembersAsync(org.Ann, id)).Should().BeEquivalentTo(new Dictionary<Guid, int>
        {
            [org.Ann.Id] = (int)TeamMemberRole.Owner, [org.Ben.Id] = (int)TeamMemberRole.Member, [org.Gia.Id] = (int)TeamMemberRole.Guest,
        });

        // The same directory again makes no second team.
        await SyncAsync(org.Tid);
        (await TeamsAsync(org.Ann)).Should().ContainSingle();

        // Another name, privacy, people and owner; a guest who owns the group is still a guest here.
        stack.BlueId.PutCollaborationGroup(org.Tid, org.Group, "Dự án Beta", [org.Cat.Subject, org.Gia.Subject], [org.Ben.Subject, org.Gia.Subject], "PUBLIC");
        await SyncAsync(org.Tid);
        (await TeamsAsync(org.Ann)).Should().BeEmpty();
        team = (await TeamsAsync(org.Ben)).Should().ContainSingle().Subject;
        team.GetProperty("id").GetGuid().Should().Be(id);
        team.GetProperty("name").GetString().Should().Be("Dự án Beta");
        team.GetProperty("visibility").GetInt32().Should().Be((int)TeamVisibility.Public);
        (await MembersAsync(org.Ben, id)).Should().BeEquivalentTo(new Dictionary<Guid, int>
        {
            [org.Ben.Id] = (int)TeamMemberRole.Owner, [org.Cat.Id] = (int)TeamMemberRole.Member, [org.Gia.Id] = (int)TeamMemberRole.Guest,
        });
    }

    [Fact]
    public async Task Guests_are_out_of_the_groups_teams_while_the_organisation_does_not_let_them_in()
    {
        var org = await OrgAsync("Guest Co");
        stack.BlueId.PutCollaborationGroup(org.Tid, org.Group, "Đối tác", [org.Ben.Subject, org.Gia.Subject], [org.Ann.Subject]);
        await SyncAsync(org.Tid);
        var team = (await TeamsAsync(org.Gia)).Should().ContainSingle().Subject;
        var id = team.GetProperty("id").GetGuid();
        var posts = $"/api/v1/teams/{id}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}/posts";
        (await org.Gia.Client.GetAsync(posts)).StatusCode.Should().Be(HttpStatusCode.OK);

        var secret = (await StackFixture.DataAsync(await org.Ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels",
            new { name = "Kín", type = (int)ChannelType.Private, memberIds = new[] { org.Gia.Id } }))).GetProperty("id").GetGuid();
        async Task<bool> SeesSecretAsync(Person who) => (await TeamsAsync(who)).SelectMany(t => t.GetProperty("channels").EnumerateArray())
            .Any(c => c.GetProperty("id").GetGuid() == secret);
        (await SeesSecretAsync(org.Gia)).Should().BeTrue();

        // Only the event says it: no group changed. Gia is still in the group at BlueID.
        stack.BlueId.SetGuestsMayAccessGroups(org.Tid, false);
        await PushAsync(org.Tid, false);
        (await TeamsAsync(org.Gia)).Should().BeEmpty();
        (await org.Gia.Client.GetAsync(posts)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await MembersAsync(org.Ann, id)).Keys.Should().BeEquivalentTo([org.Ann.Id, org.Ben.Id]);

        // Missed events are caught up with by the next round.
        stack.BlueId.SetGuestsMayAccessGroups(org.Tid, true);
        await SyncAsync(org.Tid);
        (await TeamsAsync(org.Gia)).Should().ContainSingle().Which.GetProperty("id").GetGuid().Should().Be(id);
        (await org.Gia.Client.GetAsync(posts)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SeesSecretAsync(org.Gia)).Should().BeTrue("they were in the group all along");

        // Out of the group while guests are not let in, then in it again: that is someone added, who is added to private channels anew.
        stack.BlueId.SetGuestsMayAccessGroups(org.Tid, false);
        await SyncAsync(org.Tid);
        stack.BlueId.PutCollaborationGroup(org.Tid, org.Group, "Đối tác", [org.Ben.Subject], [org.Ann.Subject]);
        await SyncAsync(org.Tid);
        stack.BlueId.SetGuestsMayAccessGroups(org.Tid, true);
        stack.BlueId.PutCollaborationGroup(org.Tid, org.Group, "Đối tác", [org.Ben.Subject, org.Gia.Subject], [org.Ann.Subject]);
        await SyncAsync(org.Tid);
        (await TeamsAsync(org.Gia)).Should().ContainSingle();
        (await SeesSecretAsync(org.Gia)).Should().BeFalse();
    }

    [Fact]
    public async Task The_last_owner_of_a_private_channel_leaves_with_the_group_and_the_channel_passes_to_a_member()
    {
        // BUG-365: they could not be taken out, and stayed in the team with all they could read.
        var org = await OrgAsync("Hand Co");
        stack.BlueId.PutCollaborationGroup(org.Tid, org.Group, "Kín đáo", [org.Ben.Subject, org.Cat.Subject, org.Gia.Subject], [org.Ann.Subject]);
        await SyncAsync(org.Tid);
        var id = (await TeamsAsync(org.Ann))[0].GetProperty("id").GetGuid();
        var secret = (await StackFixture.DataAsync(await org.Ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels",
            new { name = "Kín", type = (int)ChannelType.Private, memberIds = new[] { org.Gia.Id } }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await org.Ann.Client.PostAsJsonAsync($"/api/v1/teams/{id}/channels/{secret}/members", new { userIds = new[] { org.Ben.Id } }));

        stack.BlueId.PutCollaborationGroup(org.Tid, org.Group, "Kín đáo", [org.Ben.Subject, org.Gia.Subject], [org.Cat.Subject]);
        await SyncAsync(org.Tid);
        (await TeamsAsync(org.Ann)).Should().BeEmpty();
        (await StackFixture.DataAsync(await org.Ben.Client.GetAsync($"/api/v1/teams/{id}/channels/{secret}/members"))).EnumerateArray()
            .ToDictionary(m => m.GetProperty("userId").GetGuid(), m => m.GetProperty("role").GetInt32())
            .Should().BeEquivalentTo(new Dictionary<Guid, int> { [org.Ben.Id] = (int)ChannelMemberRole.Owner, [org.Gia.Id] = (int)ChannelMemberRole.Member });
    }

    private async Task PushAsync(string tid, bool allowed)
    {
        using var client = stack.Client();
        using var content = new StringContent(stack.BlueId.SecurityEvent("tenant.collaboration_groups_changed", tid, "tenant", tid,
            "{\"guestsMayAccess\":" + (allowed ? "true" : "false") + "}"), Encoding.ASCII);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/secevent+jwt");
        (await client.PostAsync("/blueid/events", content)).StatusCode.Should().Be(HttpStatusCode.Accepted);
    }

    [Fact]
    public async Task A_deleted_group_takes_its_team_away_and_a_restored_one_brings_the_same_team_back()
    {
        var org = await OrgAsync("Restore Co");
        stack.BlueId.PutCollaborationGroup(org.Tid, org.Group, "Kế toán", [org.Ben.Subject], [org.Ann.Subject]);
        await SyncAsync(org.Tid);
        var team = (await TeamsAsync(org.Ann))[0];
        var id = team.GetProperty("id").GetGuid();
        var channel = team.GetProperty("channels")[0].GetProperty("id").GetGuid();

        stack.BlueId.RemoveDirectoryGroup(org.Tid, org.Group);
        await SyncAsync(org.Tid);
        (await TeamsAsync(org.Ann)).Should().BeEmpty();
        // Only the group brings it back, not an admin of the chat.
        await ExpectManagedAsync(await org.Ann.Client.PostAsync($"/api/v1/admin/teams/{id}/restore", null));

        stack.BlueId.PutCollaborationGroup(org.Tid, org.Group, "Kế toán", [org.Ben.Subject], [org.Ann.Subject]);
        await SyncAsync(org.Tid);
        team = (await TeamsAsync(org.Ben)).Should().ContainSingle().Subject;
        team.GetProperty("id").GetGuid().Should().Be(id);
        team.GetProperty("channels")[0].GetProperty("id").GetGuid().Should().Be(channel);
    }

    [Fact]
    public async Task What_the_group_decides_is_refused_in_the_team_and_the_rest_stays_with_its_owners()
    {
        var org = await OrgAsync("Guard Co");
        stack.BlueId.PutCollaborationGroup(org.Tid, org.Group, "Mở", [org.Ben.Subject], [org.Ann.Subject], "PUBLIC");
        await SyncAsync(org.Tid);
        var id = (await TeamsAsync(org.Ann))[0].GetProperty("id").GetGuid();
        var (ann, ben, cat) = (org.Ann.Client, org.Ben.Client, org.Cat.Client);
        var url = $"/api/v1/teams/{id}";

        await ExpectManagedAsync(await ann.PostAsJsonAsync($"{url}/members", new { userIds = new[] { org.Cat.Id }, role = (int)TeamMemberRole.Member }));
        await ExpectManagedAsync(await ann.DeleteAsync($"{url}/members/{org.Ben.Id}"));
        await ExpectManagedAsync(await ben.PostAsync($"{url}/leave", null));
        await ExpectManagedAsync(await ann.PostAsync($"{url}/code", null));
        await ExpectManagedAsync(await ann.DeleteAsync(url));
        await ExpectManagedAsync(await cat.PostAsync($"{url}/join", null));
        (await StackFixture.DataAsync(await cat.GetAsync("/api/v1/teams/public"))).GetArrayLength().Should().Be(0);

        // A description is the team's own; a new name is the group's.
        await StackFixture.DataAsync(await UpdateAsync(ann, url, "Mở", "Trao đổi chung"));
        await ExpectManagedAsync(await UpdateAsync(ann, url, "Tên khác", "Trao đổi chung"));
        await StackFixture.DataAsync(await ben.PostAsJsonAsync($"{url}/channels", new { name = "Kênh riêng của nhóm" }));
        (await MembersAsync(org.Ann, id)).Should().HaveCount(2);
    }

    [Fact]
    public async Task BlueAdmin_sees_the_groups_part_and_how_active_it_is()
    {
        var org = await OrgAsync("Report Co");
        var quiet = Guid.NewGuid().ToString("N");
        stack.BlueId.PutCollaborationGroup(org.Tid, org.Group, "Alpha", [org.Ben.Subject], [org.Ann.Subject]);
        stack.BlueId.PutCollaborationGroup(org.Tid, quiet, "Zeta", [], [org.Ann.Subject]);
        await SyncAsync(org.Tid);
        var team = (await TeamsAsync(org.Ben))[0];
        var id = team.GetProperty("id").GetGuid();
        var posts = $"/api/v1/teams/{id}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}/posts";
        foreach (var (person, text) in new[] { (org.Ann, "một"), (org.Ben, "hai"), (org.Ben, "ba") })
        {
            await StackFixture.DataAsync(await person.Client.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text }));
        }

        // Yesterday is the last full day a report covers.
        var yesterday = DateTimeOffset.UtcNow.AddDays(-1);
        var (scope, db) = stack.Db();
        await using (scope)
        {
            await db.Messages.IgnoreQueryFilters().Where(m => db.Conversations.IgnoreQueryFilters().Any(c => c.Id == m.ConversationId && c.TeamId == id))
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, yesterday));
        }

        using var admin = stack.Client(stack.BlueId.Token(TestUser.New(org.Tid, "Admin") with { Roles = ["Chat.Admin"], Scopes = "chat.admin" }), "en");
        var rows = (await StackFixture.DataAsync(await admin.GetAsync("/blueadmin/v1/reports/groupActivity?period=D7"))).GetProperty("rows").EnumerateArray()
            .Select(r => (r.GetProperty("group").GetProperty("id").GetString(), r.GetProperty("group").GetProperty("displayName").GetString(),
                r.GetProperty("lastActivityDate").GetString(), r.GetProperty("channelMessages").GetInt32(), r.GetProperty("activeUsers").GetInt32()));
        rows.Should().Equal((org.Group, "Alpha", yesterday.UtcDateTime.ToString("yyyy-MM-dd"), 3, 2), (quiet, "Zeta", null, 0, 0));

        var part = await StackFixture.DataAsync(await admin.GetAsync($"/blueadmin/v1/groups/{org.Group}"));
        (part.GetProperty("id").GetString(), part.GetProperty("collaboration").GetBoolean(), part.GetProperty("state").GetString()).Should().Be((org.Group, true, "PROVISIONED"));
        part.GetProperty("url").GetString().Should().EndWith($"/teams?team={id}");
        (await admin.GetAsync($"/blueadmin/v1/groups/{Guid.NewGuid():N}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        stack.BlueId.RemoveDirectoryGroup(org.Tid, org.Group);
        await SyncAsync(org.Tid);
        part = await StackFixture.DataAsync(await admin.GetAsync($"/blueadmin/v1/groups/{org.Group}"));
        (part.GetProperty("state").GetString(), part.GetProperty("url").ValueKind).Should().Be(("CLOSED", JsonValueKind.Null));
        (await StackFixture.DataAsync(await admin.GetAsync("/blueadmin/v1/reports/groupActivity?period=D7"))).GetProperty("rows").GetArrayLength().Should().Be(1);
    }

    private sealed record Person(HttpClient Client, Guid Id, string Subject);

    private sealed record Org(string Tid, string Group, Person Ann, Person Ben, Person Cat, Person Gia);

    private static Task<HttpResponseMessage> UpdateAsync(HttpClient client, string url, string name, string description) =>
        client.PutAsJsonAsync(url, new { name, description });

    private async Task<Org> OrgAsync(string name)
    {
        var tid = "gt-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.ServeTenant(tid, name);
        var org = new Org(tid, Guid.NewGuid().ToString("N"), await SignInAsync(TestUser.New(tid, "Ann") with { Roles = ["Chat.Admin"] }),
            await SignInAsync(TestUser.New(tid, "Ben")), await SignInAsync(TestUser.New(tid, "Cat")), await SignInAsync(TestUser.New(tid, "Gia") with { Guest = true }));
        foreach (var (person, display, type) in new[] { (org.Ann, "Ann", "MEMBER"), (org.Ben, "Ben", "MEMBER"), (org.Cat, "Cat", "MEMBER"), (org.Gia, "Gia", "GUEST") })
        {
            stack.BlueId.PutDirectoryUser(tid, new JsonObject
            {
                ["id"] = person.Subject, ["displayName"] = display, ["mail"] = $"{display}@{tid}.test", ["accountType"] = type, ["status"] = "ACTIVE", ["accountEnabled"] = true,
            });
        }

        return org;
    }

    private async Task<Person> SignInAsync(TestUser user)
    {
        var client = stack.Client(stack.BlueId.Token(user));
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(client, me.GetProperty("userId").GetGuid(), user.Subject);
    }

    private async Task SyncAsync(string tid)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<DirectorySync>().SyncTenantAsync(tid, CancellationToken.None);
    }

    private static async Task<List<JsonElement>> TeamsAsync(Person person) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync("/api/v1/teams"))).EnumerateArray().ToList();

    private static async Task<Dictionary<Guid, int>> MembersAsync(Person viewer, Guid teamId) =>
        (await StackFixture.DataAsync(await viewer.Client.GetAsync($"/api/v1/teams/{teamId}/members")))
        .EnumerateArray().ToDictionary(m => m.GetProperty("userId").GetGuid(), m => m.GetProperty("role").GetInt32());

    private static async Task ExpectManagedAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("team_managed_by_group");
    }
}
