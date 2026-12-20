using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Identity;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>Org-wide teams (T-053, docs/00 D84).</summary>
[Collection(StackCollection.Name)]
public sealed class OrgWideTeamsTests(StackFixture stack)
{
    [Fact]
    public async Task The_teams_policy_keeps_even_an_admin_from_making_an_org_wide_team()
    {
        // T-812: "AllowOrgWideTeamCreation: Determines whether a user is allowed to create an org-wide team."
        var tid = "owp-" + Guid.NewGuid().ToString("N")[..10];
        var admin = await SignInAsync(TestUser.New(tid, "Admin Ann") with { Roles = ["Chat.Admin"] });
        await StackFixture.DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)BlueChat.Domain.PolicyType.Teams, name = "No org-wide teams", settings = new { allowOrgWideTeamCreation = false } }));
        await ExpectAsync(await admin.Client.PostAsJsonAsync("/api/v1/teams", new CreateBody("Cả công ty", "Chung", (int)TeamVisibility.OrgWide, [])),
            HttpStatusCode.Forbidden, "policy_denied");
        await StackFixture.DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/teams", new CreateBody("Nhóm", "Chung", (int)TeamVisibility.Public, [])));
    }

    [Fact]
    public async Task An_org_wide_team_holds_every_member_account_and_follows_the_organisation()
    {
        var tid = "ow-" + Guid.NewGuid().ToString("N")[..10];
        var admin = await SignInAsync(TestUser.New(tid, "Admin Ann") with { Roles = ["Chat.Admin"] });
        var ben = await SignInAsync(TestUser.New(tid, "Ben"));
        var cat = await SignInAsync(TestUser.New(tid, "Cat"));
        var guest = await SignInAsync(TestUser.New(tid, "Guest Gia") with { Guest = true });

        var create = new CreateBody( "Cả công ty", "Chung", (int)TeamVisibility.OrgWide, []);
        await ExpectAsync(await ben.Client.PostAsJsonAsync("/api/v1/teams", create), HttpStatusCode.Forbidden, "org_wide_admin_only");
        var team = await StackFixture.DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/teams", create));
        var id = team.GetProperty("id").GetGuid();
        var general = team.GetProperty("channels")[0].GetProperty("id").GetGuid();
        (await MembersAsync(admin, id)).Should().BeEquivalentTo(new Dictionary<Guid, int>
        {
            [admin.Id] = (int)TeamMemberRole.Owner, [ben.Id] = (int)TeamMemberRole.Member, [cat.Id] = (int)TeamMemberRole.Member,
        });
        _ = guest;
        // Making the team adds everyone without a notice; only later automatic changes are posted.
        (await NoticesAsync(admin, id, general)).Should().BeEmpty();

        // Someone who signs in for the first time is in it at once; members cannot leave.
        var dan = await SignInAsync(TestUser.New(tid, "Dan"));
        (await MembersAsync(admin, id)).Should().ContainKey(dan.Id);
        // Learn "Create an org-wide team" (updated 2026-10-07): "When Teams automatically adds or removes someone, a notification
        // is sent to the first created channel of the team".
        (await NoticesAsync(admin, id, general)).Should().Equal(("members.autoAdded", dan.Id));
        await ExpectAsync(await ben.Client.PostAsync($"/api/v1/teams/{id}/leave", null), HttpStatusCode.BadRequest, "org_wide_leave_invalid");

        // An owner's removal sticks: the next pass does not add Cat back.
        (await admin.Client.DeleteAsync($"/api/v1/teams/{id}/members/{cat.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<DirectoryListeners>().PeopleChangedAsync(await TenantAsync(admin), CancellationToken.None);
        }

        (await MembersAsync(admin, id)).Should().NotContainKey(cat.Id);

        // A locked account leaves the team.
        (await PushAsync(stack.BlueId.SecurityEvent("user.disabled", tid, "user", dan.Subject, """{"reason":"admin_action"}"""))).StatusCode
            .Should().Be(HttpStatusCode.Accepted);
        (await MembersAsync(admin, id)).Should().NotContainKey(dan.Id);
        (await NoticesAsync(ben, id, general)).Should().Equal(("members.autoAdded", dan.Id), ("members.autoRemoved", dan.Id));

        // At most five per organisation.
        for (var i = 2; i <= 5; i++)
        {
            await StackFixture.DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/teams", create with { Name = $"Toàn công ty {i}" }));
        }

        await ExpectAsync(await admin.Client.PostAsJsonAsync("/api/v1/teams", create with { Name = "Thứ sáu" }), HttpStatusCode.BadRequest, "org_wide_teams_full");
    }

    private sealed record CreateBody(string Name, string FirstChannelName, int Visibility, Guid[] MemberIds);

    private sealed record Person(HttpClient Client, Guid Id, string Subject);

    private async Task<Person> SignInAsync(TestUser user)
    {
        var client = stack.Client(stack.BlueId.Token(user));
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(client, me.GetProperty("userId").GetGuid(), user.Subject);
    }

    private static async Task<Dictionary<Guid, int>> MembersAsync(Person viewer, Guid teamId) =>
        (await StackFixture.DataAsync(await viewer.Client.GetAsync($"/api/v1/teams/{teamId}/members")))
        .EnumerateArray().ToDictionary(m => m.GetProperty("userId").GetGuid(), m => m.GetProperty("role").GetInt32());

    /// <summary>The automatic member notices in the channel, oldest first: event type and the one person each names.</summary>
    private static async Task<List<(string, Guid)>> NoticesAsync(Person viewer, Guid teamId, Guid channelId) =>
        (await StackFixture.DataAsync(await viewer.Client.GetAsync($"/api/v1/teams/{teamId}/channels/{channelId}/posts")))
        .EnumerateArray().Select(post => post.GetProperty("post")).Where(post => post.GetProperty("kind").GetInt32() == (int)MessageKind.System)
        .OrderBy(post => post.GetProperty("sentAt").GetDateTimeOffset())
        .Select(post => post.GetProperty("event")).Select(e => (e.GetProperty("type").GetString()!, e.GetProperty("userIds")[0].GetGuid())).ToList();

    private async Task<Guid> TenantAsync(Person person)
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            return await db.Users.IgnoreQueryFilters().Where(u => u.Id == person.Id).Select(u => u.TenantId).SingleAsync();
        }
    }

    private static async Task ExpectAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    private async Task<HttpResponseMessage> PushAsync(string set)
    {
        using var http = stack.Client();
        using var content = new StringContent(set, Encoding.ASCII);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/secevent+jwt");
        return await http.PostAsync("/blueid/events", content);
    }
}
