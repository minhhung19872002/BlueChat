using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Praise in chats and channels, and the six months of praise sent and received (T-537).</summary>
[Collection(StackCollection.Name)]
public sealed class PraiseTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    [Fact]
    public async Task Praise_goes_to_people_who_read_the_chat_or_channel_once_per_send_and_shows_in_both_histories()
    {
        var tenant = "praise-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var cat = await PersonAsync(tenant, "Cat");
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();

        // A card in the chat: the badge, who it is for and the note; sending the same again changes nothing.
        var client = Guid.NewGuid();
        var body = new { clientMessageId = client, badge = "teamwork", recipientIds = new[] { ben.Id }, note = "Thanks for the release" };
        var sent = await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/praise", body));
        sent.GetProperty("recipients")[0].GetProperty("displayName").GetString().Should().Be("Ben");
        (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/praise", body))).GetProperty("id").GetGuid()
            .Should().Be(sent.GetProperty("id").GetGuid());
        var messages = (await DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"))).GetProperty("messages").EnumerateArray().ToList();
        var card = messages.Single(m => m.GetProperty("card").ValueKind == JsonValueKind.Object);
        card.GetProperty("bodyText").GetString().Should().Contain("Ben").And.Contain("Thanks for the release");
        card.GetProperty("card").GetProperty("body").EnumerateArray().Select(b => b.GetProperty("text").GetString())
            .Should().Contain("Thanks for the release");

        // Not to someone outside the chat, not to oneself, not with an unknown badge or a note over 500 characters.
        (await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/praise", new { clientMessageId = Guid.NewGuid(), badge = "idea", recipientIds = new[] { cat.Id } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/praise", new { clientMessageId = Guid.NewGuid(), badge = "idea", recipientIds = new[] { ann.Id } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/praise", new { clientMessageId = Guid.NewGuid(), badge = "nope", recipientIds = new[] { ben.Id } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/praise",
            new { clientMessageId = Guid.NewGuid(), badge = "idea", recipientIds = new[] { ben.Id }, note = new string('x', 501) })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // In a channel, as a new post, for team members.
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Ship", firstChannelName = "General", memberIds = new[] { cat.Id } }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/praise",
            new { clientMessageId = Guid.NewGuid(), badge = "finisher", recipientIds = new[] { cat.Id } }));
        (await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/praise",
            new { clientMessageId = Guid.NewGuid(), badge = "finisher", recipientIds = new[] { ben.Id } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Histories: Ann sent two, Ben got one, Cat got one.
        (await DataAsync(await ann.Client.GetAsync("/api/v1/me/praise"))).EnumerateArray().Select(p => p.GetProperty("badge").GetString())
            .Should().Equal("finisher", "teamwork");
        var bens = (await DataAsync(await ben.Client.GetAsync("/api/v1/me/praise"))).EnumerateArray().ToList();
        bens.Should().ContainSingle().Which.GetProperty("senderName").GetString().Should().Be("Ann");
        (await DataAsync(await cat.Client.GetAsync("/api/v1/me/praise"))).EnumerateArray().Single().GetProperty("teamId").GetGuid().Should().Be(teamId);
    }

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        var me = await DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(client, me.GetProperty("userId").GetGuid());
    }
}
