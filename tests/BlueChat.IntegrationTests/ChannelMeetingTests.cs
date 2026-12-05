using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Media;
using BlueChat.TestSupport;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Meet now in a channel (spec §9.2, T-146, T-142): a post announces it, its readers join from the post.</summary>
[Collection(StackCollection.Name)]
public sealed class ChannelMeetingTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    [Fact]
    public async Task A_meeting_started_in_a_channel_is_announced_by_a_post_and_its_readers_join_the_room_from_it()
    {
        var tenant = "chmeet-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var outsider = await PersonAsync(tenant, "Out");
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo("node-channel", "wss://node-channel.media.test/media/ws", 0, 300,
                DateTimeOffset.UtcNow), new Dictionary<Guid, int>());
        }

        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Team", firstChannelName = "General", memberIds = new[] { ben.Id } }));
        var (teamId, channelId) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var channel = $"/api/v1/teams/{teamId}/channels/{channelId}";

        var started = await DataAsync(await ann.Client.PostAsJsonAsync($"{channel}/meet-now", new { title = "Daily sync", video = true }));
        var postId = started.GetProperty("postId").GetGuid();
        ((CallState)started.GetProperty("call").GetProperty("state").GetInt32()).Should().Be(CallState.Active, "the room opens at once");

        // The post shows the meeting and that its room is open.
        var post = (await DataAsync(await ben.Client.GetAsync($"{channel}/posts"))).EnumerateArray().Single(p => p.GetProperty("postId").GetGuid() == postId);
        post.GetProperty("meetingId").GetGuid().Should().Be(started.GetProperty("meetingId").GetGuid());
        post.GetProperty("meetingLive").GetBoolean().Should().BeTrue();
        post.GetProperty("post").GetProperty("bodyText").GetString().Should().Be("Daily sync");

        // Ben reads the channel: joining from the post lets him into the thread and the room (people in the organisation
        // go straight in by default).
        var callId = started.GetProperty("call").GetProperty("id").GetGuid();
        (await ben.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null)).StatusCode.Should().Be(HttpStatusCode.NotFound, "not before joining from the post");
        var joined = await DataAsync(await ben.Client.PostAsync($"{channel}/posts/{postId}/join-meeting", null));
        joined.GetProperty("title").GetString().Should().Be("Daily sync");
        var ticket = await DataAsync(await ben.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        ((CallRole)ticket.GetProperty("role").GetInt32()).Should().Be(CallRole.Presenter);

        // Someone outside the team learns nothing; a plain post's thread never gets a call through the chat route.
        (await outsider.Client.PostAsync($"{channel}/posts/{postId}/join-meeting", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var plain = await DataAsync(await ben.Client.PostAsJsonAsync($"{channel}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "just a post" }));
        await RefusedAsync(await ben.Client.PostAsJsonAsync($"/api/v1/chats/{plain.GetProperty("postId").GetGuid()}/calls", new { video = false }),
            HttpStatusCode.NotFound, "conversation_not_found");
        await RefusedAsync(await ben.Client.PostAsync($"{channel}/posts/{plain.GetProperty("postId").GetGuid()}/join-meeting", null),
            HttpStatusCode.NotFound, "meeting_not_found");

        // The organiser ends it: the post says the room is closed, joining is refused.
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/end", null));
        (await DataAsync(await ben.Client.GetAsync($"{channel}/posts"))).EnumerateArray().Single(p => p.GetProperty("postId").GetGuid() == postId)
            .GetProperty("meetingLive").GetBoolean().Should().BeFalse();
        await RefusedAsync(await ben.Client.PostAsync($"{channel}/posts/{postId}/join-meeting", null), HttpStatusCode.Conflict, "call_ended");
    }
}
