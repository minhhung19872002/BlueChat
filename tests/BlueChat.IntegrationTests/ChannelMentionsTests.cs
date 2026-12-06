using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Mentions in channel posts (T-035, T-036, T-061): people who read the channel, @team, @channel and tags.</summary>
[Collection(StackCollection.Name)]
public sealed class ChannelMentionsTests(StackFixture stack)
{
    [Fact]
    public async Task Posts_mention_readers_and_the_groups_the_author_may_use()
    {
        var (owner, ann, ben, team, channel) = await SetupAsync();
        var tag = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/tags", new { name = "Trực ca", userIds = new[] { ben.Id } })))
            .GetProperty("id").GetGuid();
        var html = $"""<p><span data-type="mention" data-id="{ben.Id}">@x</span> <span data-type="mention" data-id="team">@x</span> <span data-type="mention" data-id="channel">@x</span> <span data-type="mention" data-id="tag:{tag}">@x</span> <span data-type="mention" data-id="everyone">@everyone</span></p>""";

        // Ann is a member: Ben (not yet in this post's thread) and the tag count; @team and @channel wait for the owners.
        var byAnn = await PostAsync(ann, team, channel, html);
        Kinds(byAnn).Should().Equal("user", "tag");
        byAnn.GetProperty("bodyText").GetString().Should().Be("@Ben @x @x @Trực ca @everyone");

        // Owners always may; the group shows its current name.
        var byOwner = await PostAsync(owner, team, channel, html);
        Kinds(byOwner).Should().Equal("user", "team", "channel", "tag");
        byOwner.GetProperty("bodyText").GetString().Should().Be("@Ben @Nhóm nhắc @Chung @Trực ca @everyone");
        byOwner.GetProperty("mentions")[1].GetProperty("targetId").GetGuid().Should().Be(team);

        // Members once the owners allow it; the composer is told what it may offer.
        await StackFixture.DataAsync(await owner.Client.PutAsJsonAsync($"/api/v1/teams/{team}/settings", new
        {
            membersCanCreateUpdateChannels = true, membersCanDeleteRestoreChannels = true, membersCanMentionTeam = true, membersCanMentionChannel = true,
        }));
        Kinds(await PostAsync(ann, team, channel, html)).Should().Equal("user", "team", "channel", "tag");
        var offer = await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{team}/channels/{channel}/mentions"));
        offer.GetProperty("people").EnumerateArray().Select(person => person.GetProperty("displayName").GetString()).Should().Equal("Ann", "Ben", "Owner");
        offer.GetProperty("groups").EnumerateArray().Select(group => group.GetProperty("key").GetString()).Should().Equal("channel", "team", $"tag:{tag}");

        // In a private channel there is no @team, and only its own people can be mentioned.
        var secret = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Kín", type = (int)ChannelType.Private, memberIds = new[] { ann.Id } }))).GetProperty("id").GetGuid();
        Kinds(await PostAsync(owner, team, secret, html)).Should().Equal("channel", "tag");
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{team}/channels/{secret}/mentions"))).GetProperty("people")
            .EnumerateArray().Select(person => person.GetProperty("displayName").GetString()).Should().Equal("Ann", "Owner");

        // Replies and edits use the same rules.
        var postId = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{channel}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "gốc" }))).GetProperty("postId").GetGuid();
        var reply = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{channel}/posts/{postId}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "x", html }));
        Kinds(reply).Should().Equal("user", "team", "channel", "tag");
    }

    [Fact]
    public async Task A_cross_post_keeps_its_mentions_in_every_channel_where_they_still_hold()
    {
        var (owner, ann, ben, team, channel) = await SetupAsync();
        var second = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Tin" })))
            .GetProperty("id").GetGuid();
        // A private channel without Ben: his mention cannot hold there, @channel names that channel.
        var secret = (await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Kín", type = (int)ChannelType.Private, memberIds = new[] { ann.Id } }))).GetProperty("id").GetGuid();
        var html = $"""<p><span data-type="mention" data-id="{ben.Id}">@x</span> <span data-type="mention" data-id="channel">@x</span> xem nhé</p>""";
        var posted = await StackFixture.DataAsync(await owner.Client.PostAsJsonAsync("/api/v1/teams/cross-post", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "x", html,
            channels = new[] { new { teamId = team, channelId = channel }, new { teamId = team, channelId = second }, new { teamId = team, channelId = secret } },
        }));
        // In the order the channels were chosen.
        var copies = posted.EnumerateArray().Select(post => post.GetProperty("post")).ToList();
        Kinds(copies[0]).Should().Equal("user", "channel");
        Kinds(copies[1]).Should().Equal("user", "channel");
        copies[1].GetProperty("bodyText").GetString().Should().Be("@Ben @Tin xem nhé");
        Kinds(copies[2]).Should().Equal("channel");
        copies[2].GetProperty("bodyText").GetString().Should().Be("@x @Kín xem nhé");

        // Ben hears of it once for each channel he reads.
        var feed = await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/activity"));
        feed.EnumerateArray().Count(item => item.GetProperty("kind").GetInt32() == (int)ActivityKind.Mention).Should().Be(2);
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private static List<string?> Kinds(JsonElement message) =>
        message.GetProperty("mentions").EnumerateArray().Select(mention => mention.GetProperty("kind").GetString()).ToList();

    private static async Task<JsonElement> PostAsync(Person author, Guid team, Guid channel, string html) =>
        (await StackFixture.DataAsync(await author.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{channel}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "x", html }))).GetProperty("post");

    private async Task<(Person Owner, Person Ann, Person Ben, Guid Team, Guid Channel)> SetupAsync()
    {
        var tenant = "cm-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Owner", "Ann", "Ben" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        var team = await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Nhóm nhắc", firstChannelName = "Chung", memberIds = new[] { people[1].Id, people[2].Id } }));
        return (people[0], people[1], people[2], team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
    }
}
