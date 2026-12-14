using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Team analytics (T-593; Microsoft Support "View analytics for your teams in Microsoft Teams", read 2026-12-15).</summary>
[Collection(StackCollection.Name)]
public sealed class TeamAnalyticsTests(StackFixture stack)
{
    [Fact]
    public async Task Members_see_what_was_sent_in_the_channels_they_read_over_the_chosen_period()
    {
        var tenant = "stats-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Ann", "Ben", "Out" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        var (ann, ben, outsider) = (people[0], people[1], people[2]);
        var created = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Kho", firstChannelName = "Chung", memberIds = new[] { ben.Id } }));
        var team = created.GetProperty("id").GetGuid();
        var general = created.GetProperty("channels")[0].GetProperty("id").GetGuid();
        var hidden = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Riêng", type = 1, memberIds = Array.Empty<Guid>() }))).GetProperty("id").GetGuid();

        var post = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{general}/posts", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "x", html = $"""<p><span data-type="mention" data-id="{ben.Id}">@Ben</span> kiểm kê</p>""",
        }))).GetProperty("postId").GetGuid();
        var reply = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{general}/posts/{post}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "xong" }));
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(
            $"/api/v1/teams/{team}/channels/{general}/posts/{post}/messages/{reply.GetProperty("id").GetGuid()}/reactions", new { emoji = "👍", present = true }));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{hidden}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "chỉ mình tôi" }));

        // Ben does not read the private channel: it is not listed and adds nothing.
        var seen = await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/teams/{team}/analytics?days=7"));
        seen.GetProperty("users").GetInt32().Should().Be(2);
        seen.GetProperty("activeUsers").GetInt32().Should().Be(2);
        seen.GetProperty("posts").GetInt32().Should().Be(1);
        seen.GetProperty("replies").GetInt32().Should().Be(1);
        seen.GetProperty("mentions").GetInt32().Should().Be(1);
        seen.GetProperty("reactions").GetInt32().Should().Be(1);
        seen.GetProperty("meetings").GetInt32().Should().Be(0);
        seen.GetProperty("channels").EnumerateArray().Select(c => c.GetProperty("channelId").GetGuid()).Should().Equal(general);

        var mine = await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{team}/analytics?days=30"));
        mine.GetProperty("posts").GetInt32().Should().Be(2);
        var own = mine.GetProperty("channels").EnumerateArray().Single(c => c.GetProperty("channelId").GetGuid() == hidden);
        own.GetProperty("users").GetInt32().Should().Be(1);
        own.GetProperty("posts").GetInt32().Should().Be(1);

        // Across teams: one row per team I am in.
        var across = (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/teams/analytics?days=90"))).EnumerateArray().Single();
        across.GetProperty("teamId").GetGuid().Should().Be(team);
        across.GetProperty("private").GetBoolean().Should().BeTrue();
        across.GetProperty("people").GetInt32().Should().Be(2);
        across.GetProperty("activeUsers").GetInt32().Should().Be(2);
        across.GetProperty("activeGuests").GetInt32().Should().Be(0);
        across.GetProperty("posts").GetInt32().Should().Be(1);
        across.GetProperty("replies").GetInt32().Should().Be(1);
        (await StackFixture.DataAsync(await outsider.Client.GetAsync("/api/v1/teams/analytics"))).GetArrayLength().Should().Be(0);

        await Expect(await outsider.Client.GetAsync($"/api/v1/teams/{team}/analytics"), HttpStatusCode.NotFound, "team_not_found");
        var refused = await ben.Client.GetAsync($"/api/v1/teams/{team}/analytics?days=14");
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").EnumerateObject().Single().Name.Should().Be("days");
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
