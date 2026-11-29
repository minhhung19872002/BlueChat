using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Shared channels inside the organisation (T-072, docs/00 D20).</summary>
[Collection(StackCollection.Name)]
public sealed class SharedChannelsTests(StackFixture stack)
{
    [Fact]
    public async Task People_from_outside_the_team_join_a_shared_channel_and_see_only_it()
    {
        var (owner, member, guest, other, team, otherTeam) = await SetupAsync();
        await Expect(await member.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Chung tay", type = (int)ChannelType.Shared }),
            HttpStatusCode.Forbidden, "team_permission_denied");
        var channel = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Chung tay", type = (int)ChannelType.Shared, memberIds = new[] { guest.Id } }))).GetProperty("id").GetGuid();

        // Guest is not in the team: they see the parent team with only this channel and post in it.
        var listed = (await StackFixture.DataAsync(await guest.Client.GetAsync("/api/v1/teams"))).EnumerateArray().Single();
        listed.GetProperty("sharedOnly").GetBoolean().Should().BeTrue();
        listed.GetProperty("channels").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).Should().Equal(channel);
        await StackFixture.DataAsync(await guest.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{channel}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "chào" }));
        await Expect(await guest.Client.GetAsync($"/api/v1/teams/{team}"), HttpStatusCode.NotFound, "team_not_found");

        // A team member who is not in the channel does not see it; team owners see its name under Manage team.
        ChannelIds(await StackFixture.DataAsync(await member.Client.GetAsync($"/api/v1/teams/{team}"))).Should().NotContain(channel);
        await Expect(await member.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts"), HttpStatusCode.NotFound, "channel_not_found");
        (await StackFixture.DataAsync(await owner.Client.GetAsync($"/api/v1/teams/{team}/private-channels"))).EnumerateArray()
            .Select(item => item.GetProperty("id").GetGuid()).Should().Contain(channel);

        // Sharing with a team the channel owner also owns opens it to that team's members at once.
        await StackFixture.DataAsync(await owner.Client.PostAsync($"/api/v1/teams/{team}/channels/{channel}/shares/{otherTeam}", null));
        var viaShare = await other.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts");
        viaShare.StatusCode.Should().Be(HttpStatusCode.OK, await viaShare.Content.ReadAsStringAsync());
        (await StackFixture.DataAsync(viaShare)).GetArrayLength().Should().Be(1);
        // Only the channel's owners or the receiving team's owners stop the sharing.
        await Expect(await other.Client.DeleteAsync($"/api/v1/teams/{team}/channels/{channel}/shares/{otherTeam}"), HttpStatusCode.NotFound, "channel_not_found");
        await StackFixture.DataAsync(await owner.Client.DeleteAsync($"/api/v1/teams/{team}/channels/{channel}/shares/{otherTeam}"));
        await Expect(await other.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts"), HttpStatusCode.NotFound, "team_not_found");

        // Leaving the channel ends access; the team stays out of reach.
        await StackFixture.DataAsync(await guest.Client.DeleteAsync($"/api/v1/teams/{team}/channels/{channel}/members/{guest.Id}"));
        (await StackFixture.DataAsync(await guest.Client.GetAsync("/api/v1/teams"))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task No_channel_route_lets_someone_outside_a_shared_channel_in()
    {
        var (owner, member, guest, _, team, _) = await SetupAsync();
        var channel = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Kín đáo", type = (int)ChannelType.Shared }))).GetProperty("id").GetGuid();
        var post = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{channel}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "bí mật" }))).GetProperty("postId").GetGuid();
        var routes = typeof(BlueChat.Api.Controllers.TeamsController).GetMethods()
            .SelectMany(method => method.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute), false)
                .Cast<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>())
            .SelectMany(attribute => attribute.HttpMethods.Select(verb => (verb, template: attribute.Template ?? "")))
            .Where(route => route.template.Contains("{channelId", StringComparison.Ordinal)).ToList();
        routes.Should().HaveCountGreaterThan(15);
        var opened = new List<string>();
        foreach (var person in new[] { member, guest })
        {
            foreach (var (verb, template) in routes)
            {
                var path = "/api/v1/teams/" + System.Text.RegularExpressions.Regex.Replace(template, @"\{(\w+)(:[^}]*)?\}", match => match.Groups[1].Value switch
                {
                    "teamId" => team.ToString(),
                    "channelId" => channel.ToString(),
                    "postId" => post.ToString(),
                    "userId" => person.Id.ToString(),
                    _ => Guid.NewGuid().ToString(),
                });
                using var request = new HttpRequestMessage(new HttpMethod(verb), path);
                if (verb is "POST" or "PUT")
                {
                    request.Content = JsonContent.Create(new { clientMessageId = Guid.CreateVersion7(), text = "x", name = "x", html = "<p>x</p>", baseVersion = 0, emoji = "👍", present = true });
                }

                var response = await person.Client.SendAsync(request);
                if (response.IsSuccessStatusCode)
                {
                    opened.Add($"{(person == member ? "member" : "outsider")} {verb} {template}");
                }
            }
        }

        opened.Should().BeEmpty();
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private static IEnumerable<Guid> ChannelIds(JsonElement team) =>
        team.GetProperty("channels").EnumerateArray().Select(channel => channel.GetProperty("id").GetGuid()).ToList();

    /// <summary>Owner owns the team and another team; Member is in the team; Guest is in the organisation only; Other is in the other team.</summary>
    private async Task<(Person Owner, Person Member, Person Guest, Person Other, Guid Team, Guid OtherTeam)> SetupAsync()
    {
        var tenant = "sc-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Owner", "Member", "Guest", "Other" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        var team = (await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Mẹ", firstChannelName = "Chung", memberIds = new[] { people[1].Id } }))).GetProperty("id").GetGuid();
        var otherTeam = (await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Khác", firstChannelName = "Chung", memberIds = new[] { people[3].Id } }))).GetProperty("id").GetGuid();
        return (people[0], people[1], people[2], people[3], team, otherTeam);
    }

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string? code)
    {
        response.StatusCode.Should().Be(status);
        if (code is not null)
        {
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
        }
    }
}
