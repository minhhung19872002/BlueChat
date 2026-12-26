using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>A post whose writer lets only themself and the channel's moderators reply (T-987), by every way a person's reply arrives. Bots:
/// <see cref="BotsTests"/>; outgoing webhooks: <see cref="OutgoingWebhookTests"/>.</summary>
[Collection(StackCollection.Name)]
public sealed class LimitedRepliesTests(StackFixture stack)
{
    [Fact]
    public async Task Only_the_writer_and_moderators_reply_and_everyone_is_told_so()
    {
        var (ann, ben, cy, dan, team, general) = await TeamAsync();
        var channel = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Tin" }))).GetProperty("id").GetGuid();
        // Cy moderates the channel, whose moderation is on; members reply there as they like.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{Base(team, channel)}/moderation",
            new { enabled = true, everyoneExceptGuestsCanPost = true, membersCanReply = true, moderators = new[] { cy.Id } }));
        var limited = await PostAsync(ben, team, channel, true);
        var open = await PostAsync(ben, team, channel, false);

        foreach (var (person, may) in new[] { (ann, true), (ben, true), (cy, true), (dan, false) })
        {
            var seen = (await StackFixture.DataAsync(await person.Client.GetAsync($"{Base(team, channel)}/posts"))).EnumerateArray()
                .ToDictionary(post => post.GetProperty("postId").GetGuid(), post => (post.GetProperty("repliesLimited").GetBoolean(), post.GetProperty("youMayReply").GetBoolean()));
            seen[limited].Should().Be((true, may));
            seen[open].Should().Be((false, true));
            (await StackFixture.DataAsync(await person.Client.GetAsync($"{Base(team, channel)}/posts/{limited}"))).GetProperty("youMayReply").GetBoolean().Should().Be(may);
            var answer = await ReplyAsync(person, team, channel, limited);
            if (may)
            {
                answer.StatusCode.Should().Be(HttpStatusCode.OK, await answer.Content.ReadAsStringAsync());
            }
            else
            {
                await Expect(answer, HttpStatusCode.Forbidden, "post_replies_limited");
            }

            (await ReplyAsync(person, team, channel, open)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        // Reading and reacting stay as they were; the chat's routes do not reach the post.
        var root = await StackFixture.DataAsync(await dan.Client.GetAsync($"{Base(team, channel)}/posts/{limited}"));
        root.GetProperty("replyCount").GetInt32().Should().Be(3);
        (await dan.Client.PutAsJsonAsync($"{Base(team, channel)}/posts/{limited}/messages/{root.GetProperty("post").GetProperty("id").GetGuid()}/reactions",
            new { emoji = "👍", present = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await dan.Client.PostAsJsonAsync($"/api/v1/chats/{limited}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "x" })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Another organisation learns nothing of it; the limit gives no one a right the channel's moderation takes away.
        var (stranger, _, _, _, _, _) = await TeamAsync();
        await Expect(await ReplyAsync(stranger, team, channel, limited), HttpStatusCode.NotFound, "team_not_found");
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"{Base(team, channel)}/moderation",
            new { enabled = true, everyoneExceptGuestsCanPost = true, membersCanReply = false, moderators = Array.Empty<Guid>() }));
        await Expect(await ReplyAsync(ben, team, channel, limited), HttpStatusCode.Forbidden, "channel_replies_moderated");
        await Expect(await ReplyAsync(cy, team, channel, limited), HttpStatusCode.Forbidden, "channel_replies_moderated");
        general.Should().NotBe(channel);
    }

    [Fact]
    public async Task In_a_private_channel_its_owners_moderate()
    {
        var (ann, ben, cy, dan, team, _) = await TeamAsync();
        var channel = (await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name = "Kín", type = (int)ChannelType.Private, memberIds = new[] { cy.Id, dan.Id } }))).GetProperty("id").GetGuid();
        var post = await PostAsync(cy, team, channel, true);
        (await ReplyAsync(ben, team, channel, post)).StatusCode.Should().Be(HttpStatusCode.OK, "Ben owns the channel");
        await Expect(await ReplyAsync(dan, team, channel, post), HttpStatusCode.Forbidden, "post_replies_limited");
        await Expect(await ReplyAsync(ann, team, channel, post), HttpStatusCode.NotFound, "channel_not_found");
    }

    [Fact]
    public async Task A_scheduled_reply_is_refused_at_once_and_judged_again_when_it_is_sent()
    {
        var (ann, ben, cy, dan, team, _) = await TeamAsync();
        var channel = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Tin" }))).GetProperty("id").GetGuid();
        Task<HttpResponseMessage> Moderators(params Guid[] ids) => ann.Client.PutAsJsonAsync($"{Base(team, channel)}/moderation",
            new { enabled = true, everyoneExceptGuestsCanPost = true, membersCanReply = true, moderators = ids });
        await StackFixture.DataAsync(await Moderators(cy.Id));
        var at = DateTimeOffset.UtcNow.AddHours(1);

        // The post itself scheduled with the limit keeps it.
        var waiting = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"{Base(team, channel)}/scheduled", new { sendAt = at, text = "Tin mới", repliesLimited = true }));
        waiting.GetProperty("repliesLimited").GetBoolean().Should().BeTrue();
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/teams/scheduled/{waiting.GetProperty("id").GetGuid()}", new { sendAt = at, text = "Tin mới hơn" }));
        await SendDueAsync(at);
        var post = (await StackFixture.DataAsync(await dan.Client.GetAsync($"{Base(team, channel)}/posts"))).EnumerateArray().Single();
        (post.GetProperty("repliesLimited").GetBoolean(), post.GetProperty("youMayReply").GetBoolean()).Should().Be((true, false));
        var postId = post.GetProperty("postId").GetGuid();

        Task<HttpResponseMessage> Later(Person person, bool limited = false) => person.Client.PostAsJsonAsync($"{Base(team, channel)}/scheduled",
            new { sendAt = at, text = "trả lời", postId, repliesLimited = limited });
        await Expect(await Later(dan), HttpStatusCode.Forbidden, "post_replies_limited");
        (await Later(ben, limited: true)).StatusCode.Should().Be(HttpStatusCode.BadRequest, "a reply has no such choice");
        await StackFixture.DataAsync(await Later(cy));
        await StackFixture.DataAsync(await Later(ben));
        await StackFixture.DataAsync(await Moderators());
        await SendDueAsync(at);
        (await StackFixture.DataAsync(await cy.Client.GetAsync("/api/v1/teams/scheduled"))).EnumerateArray().Single().GetProperty("failureCode").GetString()
            .Should().Be("post_replies_limited", "Cy moderates no longer");
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(team, channel)}/posts/{postId}"))).GetProperty("replyCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Thread_and_channel_and_a_workflow_have_no_more_right_than_their_person()
    {
        var (ann, ben, _, dan, team, channel) = await TeamAsync();
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync(Base(team, channel), new { name = "General", layout = (int)ChannelLayout.Threads }));
        var postId = await PostAsync(ben, team, channel, true);
        await Expect(await dan.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{postId}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "cả hai", alsoToChannel = true }), HttpStatusCode.Forbidden, "post_replies_limited");
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(team, channel)}/posts"))).GetArrayLength().Should().Be(1, "no channel message either");

        var messageId = (await StackFixture.DataAsync(await ben.Client.GetAsync($"{Base(team, channel)}/posts/{postId}"))).GetProperty("post").GetProperty("id").GetGuid();
        async Task<HttpResponseMessage> RunAsync(Person person)
        {
            var self = (await StackFixture.DataAsync(await person.Client.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
            var flow = (await StackFixture.DataAsync(await person.Client.PostAsJsonAsync("/api/v1/workflows", new
            {
                conversationId = self, draft = new { name = "Trả lời", text = "Đã nhận", weekdays = 0, minuteOfDay = 0, timeZone = "UTC", start = 3 },
            }))).GetProperty("id").GetGuid();
            return await person.Client.PostAsJsonAsync($"/api/v1/workflows/{flow}/run", new { runId = Guid.NewGuid(), conversationId = postId, messageId, teamId = team, channelId = channel });
        }

        await Expect(await RunAsync(dan), HttpStatusCode.Forbidden, "post_replies_limited");
        await StackFixture.DataAsync(await RunAsync(ben));
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"{Base(team, channel)}/posts/{postId}"))).GetProperty("replyCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task A_post_to_several_channels_and_a_draft_keep_the_choice()
    {
        var (ann, ben, _, dan, team, general) = await TeamAsync();
        async Task<Guid> ChannelAsync(string name) =>
            (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name }))).GetProperty("id").GetGuid();
        var (news, later) = (await ChannelAsync("Tin"), await ChannelAsync("Sau"));
        var posted = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync("/api/v1/teams/cross-post", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "Cho mọi kênh", repliesLimited = true,
            channels = new[] { new { teamId = team, channelId = general }, new { teamId = team, channelId = news } },
        }));
        posted.EnumerateArray().Should().HaveCount(2).And.OnlyContain(post => post.GetProperty("repliesLimited").GetBoolean());
        // A channel added to it afterwards gets the same rule.
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"{Base(team, general)}/posts/{posted[0].GetProperty("postId").GetGuid()}/channels",
            new { channels = new[] { general, news, later }.Select(id => new { teamId = team, channelId = id }) }));
        var copy = (await StackFixture.DataAsync(await dan.Client.GetAsync($"{Base(team, later)}/posts"))).EnumerateArray().Single().GetProperty("postId").GetGuid();
        await Expect(await ReplyAsync(dan, team, later, copy), HttpStatusCode.Forbidden, "post_replies_limited");

        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"{Base(team, news)}/draft", new { text = "nháp", repliesLimited = true, revision = 1, device = "a" }));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/teams/drafts"))).EnumerateArray().Single().GetProperty("repliesLimited").GetBoolean().Should().BeTrue();
    }

    private async Task SendDueAsync(DateTimeOffset now)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ScheduledSender>().ProcessDueAsync(now, CancellationToken.None);
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private static string Base(Guid team, Guid channel) => $"/api/v1/teams/{team}/channels/{channel}";

    private static async Task<Guid> PostAsync(Person person, Guid team, Guid channel, bool repliesLimited) =>
        (await StackFixture.DataAsync(await person.Client.PostAsJsonAsync($"{Base(team, channel)}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "Thông tin", repliesLimited }))).GetProperty("postId").GetGuid();

    private static Task<HttpResponseMessage> ReplyAsync(Person person, Guid team, Guid channel, Guid post) =>
        person.Client.PostAsJsonAsync($"{Base(team, channel)}/posts/{post}/replies", new { clientMessageId = Guid.CreateVersion7(), text = "trả lời" });

    /// <summary>Ann owns the team; Ben, Cy and Dan are members.</summary>
    private async Task<(Person Ann, Person Ben, Person Cy, Person Dan, Guid Team, Guid Channel)> TeamAsync()
    {
        var tenant = "limit-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Ann", "Ben", "Cy", "Dan" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        var team = await StackFixture.DataAsync(await people[0].Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Nhóm tin", firstChannelName = "Chung", memberIds = people.Skip(1).Select(person => person.Id) }));
        return (people[0], people[1], people[2], people[3], team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
    }

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
