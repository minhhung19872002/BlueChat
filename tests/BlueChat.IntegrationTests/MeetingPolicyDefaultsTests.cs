using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>The meeting policy's scheduling rights and the options new meetings start with (T-232, docs/00 D81); channel creation (T-235, D75).</summary>
[Collection(StackCollection.Name)]
public sealed class MeetingPolicyDefaultsTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static Task<HttpResponseMessage> ScheduleAsync(Person p) => p.Client.PostAsJsonAsync("/api/v1/meetings", new
    {
        title = "Weekly", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC",
        invitees = Array.Empty<object>(),
    });

    [Fact]
    public async Task New_meetings_take_the_organisers_policy_and_scheduling_can_be_turned_off()
    {
        var tenant = "meetpol-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Global", settings = new { } }));
        var strict = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new
        {
            type = (int)PolicyType.Meeting, name = "Strict",
            settings = new { autoAdmittedUsers = "InvitedUsers", designatedPresenterRoleMode = "OrganizerOnlyUserOverride" },
        }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{strict}/assignments", new { userIds = new[] { ann.Id } }));

        async Task<JsonElement> OptionsAsync(Person p)
        {
            var id = (await DataAsync(await ScheduleAsync(p))).GetProperty("meeting").GetProperty("id").GetGuid();
            return await DataAsync(await p.Client.GetAsync($"/api/v1/meetings/{id}/options"));
        }

        var annOptions = await OptionsAsync(ann);
        (annOptions.GetProperty("lobbyBypass").GetString(), annOptions.GetProperty("presenters").GetString()).Should().Be(("Invited", "Organizers"));
        var bobOptions = await OptionsAsync(bob);
        (bobOptions.GetProperty("lobbyBypass").GetString(), bobOptions.GetProperty("presenters").GetString()).Should().Be(("Organization", "Everyone"));

        var none = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new
        {
            type = (int)PolicyType.Meeting, name = "No scheduling", settings = new { allowPrivateMeetingScheduling = false, allowMeetNow = false },
        }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{none}/assignments", new { userIds = new[] { bob.Id } }));
        var refused = await ScheduleAsync(bob);
        (refused.StatusCode, (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString())
            .Should().Be((HttpStatusCode.Forbidden, "meeting_scheduling_disabled"));

        var created = await DataAsync(await bob.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "General", memberIds = Array.Empty<Guid>() }));
        var (team, channel) = (created.GetProperty("id").GetGuid(), created.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var meetNow = await bob.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{channel}/meet-now", new { video = false });
        (meetNow.StatusCode, (await meetNow.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString())
            .Should().Be((HttpStatusCode.Forbidden, "meet_now_disabled"));
    }

    [Fact]
    public async Task The_teams_policy_turns_off_private_and_shared_channels()
    {
        var tenant = "chanpol-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var created = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "General", memberIds = Array.Empty<Guid>() }));
        var team = created.GetProperty("id").GetGuid();
        Task<HttpResponseMessage> ChannelAsync(string name, ChannelType type) =>
            ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name, type = (int)type, memberIds = Array.Empty<Guid>() });
        await DataAsync(await ChannelAsync("Before", ChannelType.Private));

        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Teams, name = "Global", settings = new { allowPrivateChannelCreation = false, allowSharedChannelCreation = false } }));
        foreach (var (type, code) in new[] { (ChannelType.Private, "private_channel_creation_disabled"), (ChannelType.Shared, "shared_channel_creation_disabled") })
        {
            var refused = await ChannelAsync("After " + type, type);
            (refused.StatusCode, (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()).Should().Be((HttpStatusCode.Forbidden, code));
        }

        await DataAsync(await ChannelAsync("Open", ChannelType.Standard));
        // The apps are told, so they offer neither (BUG-146); creating teams stays allowed.
        var me = await DataAsync(await ann.Client.GetAsync("/api/v1/me"));
        new[] { "createTeams", "privateChannels", "sharedChannels" }.Select(f => me.GetProperty(f).GetBoolean()).Should().Equal(true, false, false);
    }
}
