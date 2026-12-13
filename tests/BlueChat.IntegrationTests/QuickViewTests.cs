using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Quick views of the chat list (T-047): followed threads, and each view's display choice kept in the person's settings.</summary>
[Collection(StackCollection.Name)]
public sealed class QuickViewTests(StackFixture stack)
{
    [Fact]
    public async Task Followed_threads_list_the_posts_a_person_follows_with_their_unread_replies()
    {
        var tenant = "qv-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, annId) = await PersonAsync(tenant, "Ann");
        var (ben, benId) = await PersonAsync(tenant, "Ben");
        var team = await StackFixture.DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = new[] { benId } }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        async Task<Guid> PostAsync(string text) => (await StackFixture.DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text }))).GetProperty("postId").GetGuid();
        var first = await PostAsync("first post");
        var second = await PostAsync("second post");

        // The author follows both; Ben follows none until he replies to one.
        (await FollowedAsync(ann)).Select(p => p.GetProperty("postId").GetGuid()).Should().Equal(second, first);
        (await FollowedAsync(ben)).Should().BeEmpty();
        await StackFixture.DataAsync(await ben.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts/{first}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "done" }));
        var benFollows = (await FollowedAsync(ben)).Should().ContainSingle().Subject;
        benFollows.GetProperty("postId").GetGuid().Should().Be(first);
        benFollows.GetProperty("teamName").GetString().Should().Be("Kho");
        benFollows.GetProperty("channelName").GetString().Should().Be("Chung");
        benFollows.GetProperty("text").GetString().Should().Be("first post");
        benFollows.GetProperty("unread").GetInt32().Should().Be(0);

        // Ben's reply moved the first post up for Ann, with one unread reply.
        var annFollows = await FollowedAsync(ann);
        annFollows.Select(p => p.GetProperty("postId").GetGuid()).Should().Equal(first, second);
        annFollows[0].GetProperty("unread").GetInt32().Should().Be(1);

        // Leaving the team takes its posts out of the view.
        await StackFixture.DataAsync(await ben.PostAsync($"/api/v1/teams/{teamId}/leave", null));
        (await FollowedAsync(ben)).Should().BeEmpty();
    }

    [Fact]
    public async Task Each_quick_view_keeps_its_display_choice_and_order_and_unknown_ones_are_refused()
    {
        var (person, _) = await PersonAsync("qv-" + Guid.NewGuid().ToString("N")[..10], "Ann");
        var settings = await StackFixture.DataAsync(await person.GetAsync("/api/v1/me/settings"));
        settings.GetProperty("quickViewsCollapsed").GetBoolean().Should().BeFalse();
        var changed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(settings.GetRawText())!;
        changed["quickViews"] = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["saved"] = "hide", ["mentions"] = "unread" });
        changed["quickViewOrder"] = JsonSerializer.SerializeToElement(new[] { "reminders", "mentions" });
        changed["quickViewsCollapsed"] = JsonSerializer.SerializeToElement(true);
        var saved = await StackFixture.DataAsync(await person.PutAsJsonAsync("/api/v1/me/settings", changed));
        saved.GetProperty("quickViews").GetProperty("saved").GetString().Should().Be("hide");
        saved.GetProperty("quickViews").GetProperty("mentions").GetString().Should().Be("unread");
        saved.GetProperty("quickViewOrder").EnumerateArray().Select(v => v.GetString()).Should().Equal("reminders", "mentions");
        saved.GetProperty("quickViewsCollapsed").GetBoolean().Should().BeTrue();

        changed["quickViews"] = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["saved"] = "sometimes" });
        (await person.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        changed["quickViews"] = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["inbox"] = "hide" });
        (await person.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        changed["quickViews"] = JsonSerializer.SerializeToElement(new Dictionary<string, string>());
        changed["quickViewOrder"] = JsonSerializer.SerializeToElement(new[] { "saved", "saved" });
        (await person.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        return (client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<List<JsonElement>> FollowedAsync(HttpClient client) =>
        (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me/followed-posts"))).EnumerateArray().ToList();
}
