using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Polls in chats and channels (T-041, docs/00 D30).</summary>
[Collection(StackCollection.Name)]
public sealed class PollsTests(StackFixture stack)
{
    [Fact]
    public async Task A_chat_poll_takes_votes_and_shows_results_and_names_only_as_its_creator_chose()
    {
        var (ann, ben, cat, outsider) = await PeopleAsync();
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Liên hoan", participantIds = new[] { ben.Id, cat.Id } }))).GetProperty("id").GetGuid();
        await Expect(await CreateAsync(ann, chat, "Ăn gì?", ["Lẩu"]), HttpStatusCode.BadRequest);
        await Expect(await CreateAsync(ann, chat, "Ăn gì?", Enumerable.Range(1, 11).Select(index => $"Món {index}").ToArray()), HttpStatusCode.BadRequest);
        await Expect(await CreateAsync(ann, chat, "Ăn gì?", ["Lẩu", "lẩu"]), HttpStatusCode.BadRequest);

        var message = await StackFixture.DataAsync(await CreateAsync(ann, chat, "Ăn gì?", ["Lẩu", "Nướng", "Chay"], recordNames: true));
        message.GetProperty("bodyText").GetString().Should().Be("Ăn gì?");
        var poll = message.GetProperty("poll");
        poll.GetProperty("options").EnumerateArray().Select(option => option.GetProperty("text").GetString()).Should().Equal("Lẩu", "Nướng", "Chay");
        var id = poll.GetProperty("id").GetGuid();

        // Before voting nobody but the creator sees counts; after voting, shared results show.
        (await ResultsAsync(cat, id)).GetProperty("counts").ValueKind.Should().Be(JsonValueKind.Null);
        await Expect(await ben.Client.PutAsJsonAsync($"/api/v1/polls/{id}/vote", new { choices = new[] { 1, 2 } }), HttpStatusCode.BadRequest);
        await Expect(await ben.Client.PutAsJsonAsync($"/api/v1/polls/{id}/vote", new { choices = new[] { 9 } }), HttpStatusCode.BadRequest);
        var benResults = await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/polls/{id}/vote", new { choices = new[] { 1 } }));
        benResults.GetProperty("counts").GetProperty("1").GetInt32().Should().Be(1);
        benResults.GetProperty("voters").ValueKind.Should().Be(JsonValueKind.Null);
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/polls/{id}/vote", new { choices = new[] { 2 } }));
        await StackFixture.DataAsync(await cat.Client.PutAsJsonAsync($"/api/v1/polls/{id}/vote", new { choices = new[] { 2 } }));

        // The creator sees who chose what, because names are recorded.
        var annResults = await ResultsAsync(ann, id);
        annResults.GetProperty("responses").GetInt32().Should().Be(2);
        annResults.GetProperty("counts").GetProperty("2").GetInt32().Should().Be(2);
        annResults.GetProperty("voters").EnumerateArray().Select(voter => voter.GetProperty("displayName").GetString()).Should().BeEquivalentTo("Ben", "Cat");

        // Only the creator closes it; then nobody votes. Someone outside the chat sees nothing.
        await Expect(await ben.Client.PostAsync($"/api/v1/polls/{id}/close", null), HttpStatusCode.Forbidden);
        (await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/polls/{id}/close", null))).GetProperty("closed").GetBoolean().Should().BeTrue();
        await Expect(await cat.Client.PutAsJsonAsync($"/api/v1/polls/{id}/vote", new { choices = new[] { 1 } }), HttpStatusCode.Conflict);
        await Expect(await outsider.Client.GetAsync($"/api/v1/polls/{id}"), HttpStatusCode.NotFound);

        // Without shared results or recorded names, respondents see their own choice only, the creator only counts.
        var quiet = (await StackFixture.DataAsync(await CreateAsync(ann, chat, "Mấy giờ?", ["18h", "19h"], shareResults: false)))
            .GetProperty("poll").GetProperty("id").GetGuid();
        var benQuiet = await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/polls/{quiet}/vote", new { choices = new[] { 2 } }));
        benQuiet.GetProperty("counts").ValueKind.Should().Be(JsonValueKind.Null);
        benQuiet.GetProperty("myChoices").EnumerateArray().Select(choice => choice.GetInt32()).Should().Equal(2);
        var annQuiet = await ResultsAsync(ann, quiet);
        annQuiet.GetProperty("counts").GetProperty("2").GetInt32().Should().Be(1);
        annQuiet.GetProperty("voters").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_poll_closes_at_its_deadline_and_its_creator_exports_the_results()
    {
        var (ann, ben, cat, _) = await PeopleAsync();
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Họp", participantIds = new[] { ben.Id, cat.Id } }))).GetProperty("id").GetGuid();
        Task<HttpResponseMessage> WithDeadline(DateTimeOffset closesAt) => ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/polls",
            new { clientMessageId = Guid.CreateVersion7(), question = "=Ngày nào?", options = new[] { "Thứ hai", "@Thứ ba" }, recordNames = true, closesAt });
        await Expect(await WithDeadline(DateTimeOffset.UtcNow.AddMinutes(-1)), HttpStatusCode.BadRequest);
        await Expect(await WithDeadline(DateTimeOffset.UtcNow.AddYears(2)), HttpStatusCode.BadRequest);

        var poll = (await StackFixture.DataAsync(await WithDeadline(DateTimeOffset.UtcNow.AddSeconds(3)))).GetProperty("poll");
        poll.GetProperty("closesAt").ValueKind.Should().Be(JsonValueKind.String);
        var id = poll.GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/polls/{id}/vote", new { choices = new[] { 2 } }));

        // Others cannot export; the creator gets counts and names, with cells that cannot run as formulas.
        (await cat.Client.GetAsync($"/api/v1/polls/{id}/export")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var csv = await ann.Client.GetStringAsync($"/api/v1/polls/{id}/export");
        csv.Should().Contain("'=Ngày nào?").And.Contain("Thứ hai,0").And.Contain("'@Thứ ba,1").And.Contain("Ben");

        await Task.Delay(3500);
        (await ResultsAsync(ben, id)).GetProperty("closed").GetBoolean().Should().BeTrue("the deadline passed");
        var late = await cat.Client.PutAsJsonAsync($"/api/v1/polls/{id}/vote", new { choices = new[] { 1 } });
        (late.StatusCode, (await late.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()).Should().Be((HttpStatusCode.Conflict, "poll_closed"));
    }

    [Fact]
    public async Task Polls_prepared_for_a_meeting_are_launched_into_its_chat_once()
    {
        var (ann, ben, _, _) = await PeopleAsync();
        var meeting = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Retro", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = ben.Id, required = true } },
        }))).GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());

        // Only those running the meeting prepare and see them; a bad poll is refused as anywhere else.
        await Expect(await ben.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/poll-drafts", new { question = "Mood?", options = new[] { "Good", "Bad" } }),
            HttpStatusCode.Forbidden);
        await Expect(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/poll-drafts", new { question = "Mood?", options = new[] { "Good" } }),
            HttpStatusCode.BadRequest);
        var draft = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/poll-drafts",
            new { question = "Mood?", options = new[] { "Good", "Bad" }, recordNames = true }))).GetProperty("id").GetGuid();
        var other = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/poll-drafts",
            new { question = "Next topic?", options = new[] { "A", "B" } }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/meetings/{id}/poll-drafts/{other}"));
        (await StackFixture.DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{id}/poll-drafts"))).GetArrayLength().Should().Be(1);
        await Expect(await ben.Client.GetAsync($"/api/v1/meetings/{id}/poll-drafts"), HttpStatusCode.Forbidden);

        // Launched: a poll in the meeting's chat that Ben answers; a second launch is refused.
        var launched = await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/meetings/{id}/poll-drafts/{draft}/launch", null));
        launched.GetProperty("launchedMessageId").ValueKind.Should().Be(JsonValueKind.String);
        await Expect(await ann.Client.PostAsync($"/api/v1/meetings/{id}/poll-drafts/{draft}/launch", null), HttpStatusCode.Conflict);
        var messages = await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/messages?limit=10"));
        var poll = messages.GetProperty("messages").EnumerateArray().Single(m => m.GetProperty("poll").ValueKind == JsonValueKind.Object).GetProperty("poll");
        poll.GetProperty("question").GetString().Should().Be("Mood?");
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/polls/{poll.GetProperty("id").GetGuid()}/vote", new { choices = new[] { 1 } }));
    }

    [Fact]
    public async Task A_channel_poll_is_for_the_channels_readers()
    {
        var (ann, ben, cat, _) = await PeopleAsync();
        var team = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Phòng", firstChannelName = "Chung", memberIds = new[] { ben.Id } }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var post = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/polls",
            new { clientMessageId = Guid.CreateVersion7(), question = "Họp thứ mấy?", options = new[] { "Thứ Hai", "Thứ Ba" }, multipleSelections = true }));
        var id = post.GetProperty("post").GetProperty("poll").GetProperty("id").GetGuid();
        (await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/polls/{id}/vote", new { choices = new[] { 1, 2 } })))
            .GetProperty("myChoices").GetArrayLength().Should().Be(2);
        await Expect(await cat.Client.GetAsync($"/api/v1/polls/{id}"), HttpStatusCode.NotFound);
        // A channel post is not a chat: the chat route refuses it.
        await Expect(await CreateAsync(ann, post.GetProperty("postId").GetGuid(), "Lén?", ["A", "B"]), HttpStatusCode.NotFound);
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<(Person Ann, Person Ben, Person Cat, Person Outsider)> PeopleAsync()
    {
        var tenant = "po-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Ann", "Ben", "Cat", "Out" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        return (people[0], people[1], people[2], people[3]);
    }

    private static Task<HttpResponseMessage> CreateAsync(Person author, Guid chat, string question, string[] options, bool recordNames = false, bool shareResults = true) =>
        author.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/polls", new { clientMessageId = Guid.CreateVersion7(), question, options, recordNames, shareResults });

    private static async Task<JsonElement> ResultsAsync(Person person, Guid poll) =>
        await StackFixture.DataAsync(await person.Client.GetAsync($"/api/v1/polls/{poll}"));

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status) =>
        response.StatusCode.Should().Be(status, await response.Content.ReadAsStringAsync());
}
