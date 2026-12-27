using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>A meeting's Q&amp;A (spec §9.3, T-172): ask, moderate, vote, answer, dismiss, hidden names.</summary>
[Collection(StackCollection.Name)]
public sealed class MeetingQaTests(StackFixture stack)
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

    // Hidden attendee names need chosen presenters (T-507): none are chosen then, so everyone invited attends.
    private static object Options(bool moderated, bool hideNames = false, bool anonymous = false, bool off = false, bool repliesOff = false, bool questionsOff = false,
        bool votesOff = false, bool anonymousComments = false) => new
    {
        lobbyBypass = "Organization", presenters = hideNames ? "Specific" : "Everyone", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
        chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = hideNames, allowForwarding = true,
        qaModerated = moderated, qaAnonymousPosts = anonymous, qaOff = off, qaRepliesOff = repliesOff, qaQuestionsOff = questionsOff,
        qaVotesOff = votesOff, qaAnonymousComments = anonymousComments,
    };

    private static async Task<Guid> MeetingAsync(Person organiser, params Person[] invited) =>
        (await DataAsync(await organiser.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Town", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = invited.Select(p => new { userId = p.Id, required = true }).ToArray(),
        }))).GetProperty("meeting").GetProperty("id").GetGuid();

    private static async Task<JsonElement> AskAsync(Person who, Guid meeting, string text, bool anonymous = false) =>
        await DataAsync(await who.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text, anonymous }));

    private static Task<HttpResponseMessage> ReplyAsync(Person who, JsonElement question, string text, bool asOrganizer = false, bool anonymous = false) =>
        who.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question.GetProperty("id").GetGuid()}/replies", new { text, asOrganizer, anonymous });

    private static Task<HttpResponseMessage> ModerateAsync(Person who, JsonElement question, string action) =>
        who.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question.GetProperty("id").GetGuid()}/moderate", new { action });

    private static List<string?> Replies(JsonElement question) =>
        question.GetProperty("replies").EnumerateArray().Select(r => r.GetProperty("text").GetString()).ToList();

    [Fact]
    public async Task A_question_under_review_is_answered_privately_until_it_is_published()
    {
        // T-1021: "Private replies are only visible to moderators and the attendee who asked the question."
        var tenant = "qv-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var meeting = await MeetingAsync(org, an, binh);
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: true, anonymous: true, anonymousComments: true)));
        var question = await AskAsync(an, meeting, "Which room?");

        // The person who asked does not start a private conversation; nobody else knows of the question.
        await RefusedAsync(await ReplyAsync(an, question, "Hello?"), HttpStatusCode.Conflict, "question_not_published");
        await RefusedAsync(await ReplyAsync(binh, question, "B12"), HttpStatusCode.NotFound, "question_not_found");
        await RefusedAsync(await ReplyAsync(org, question, "x", anonymous: true), HttpStatusCode.BadRequest, "qa_anonymous_comments_off");
        var answered = await DataAsync(await ReplyAsync(org, question, "Which day do you mean?", asOrganizer: true));
        answered.GetProperty("state").GetInt32().Should().Be((int)QuestionState.Pending);
        answered.GetProperty("replies")[0].GetProperty("private").GetBoolean().Should().BeTrue();
        await DataAsync(await ReplyAsync(an, question, "Friday"));
        Replies((await ListAsync(org, meeting)).Single()).Should().Equal("Which day do you mean?", "Friday");
        Replies((await ListAsync(an, meeting)).Single()).Should().Equal("Which day do you mean?", "Friday");
        (await ListAsync(binh, meeting)).Should().BeEmpty();
        var csv = await org.Client.GetStringAsync($"/api/v1/meetings/{meeting}/questions/export");
        csv.Should().Contain("Private replies,Archived").And.Contain("Organizer: Which day do you mean? | An: Friday");

        // Published: the private replies are gone, for good.
        Replies(await DataAsync(await ModerateAsync(org, question, "Publish"))).Should().BeEmpty();
        Replies((await ListAsync(an, meeting)).Single()).Should().BeEmpty();
        Replies(await DataAsync(await ModerateAsync(org, question, "Dismiss"))).Should().BeEmpty();
        await RefusedAsync(await ReplyAsync(org, question, "x"), HttpStatusCode.Conflict, "question_not_published");

        // "Private replies aren't available for anonymous posts."
        var unnamed = await AskAsync(an, meeting, "Layoffs?", anonymous: true);
        await RefusedAsync(await ReplyAsync(org, unnamed, "x"), HttpStatusCode.Conflict, "question_private_anonymous");
    }

    [Fact]
    public async Task Questions_are_archived_one_or_all_and_come_back()
    {
        // T-1021: "When a question is archived, it's moved to the archived feed."
        var tenant = "qz-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var meeting = await MeetingAsync(org, an);
        var first = await AskAsync(an, meeting, "First?");
        await AskAsync(an, meeting, "Second?");
        await RefusedAsync(await ModerateAsync(an, first, "Archive"), HttpStatusCode.Forbidden, "meeting_organizer_only");
        await RefusedAsync(await an.Client.PostAsync($"/api/v1/meetings/{meeting}/questions/archive", null), HttpStatusCode.Forbidden, "meeting_organizer_only");
        (await DataAsync(await ModerateAsync(org, first, "Archive"))).GetProperty("archived").GetBoolean().Should().BeTrue();

        (await ListAsync(an, meeting)).Select(q => q.GetProperty("text").GetString()).Should().Equal("Second?");
        await RefusedAsync(await ReplyAsync(an, first, "x"), HttpStatusCode.NotFound, "question_not_found");
        await RefusedAsync(await ReplyAsync(org, first, "x"), HttpStatusCode.Conflict, "question_archived");
        await RefusedAsync(await ModerateAsync(org, first, "Answered"), HttpStatusCode.Conflict, "question_archived");
        (await ListAsync(org, meeting)).Should().HaveCount(2);

        // Those under review are not in the feed: "Archive all" leaves them.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: true)));
        await AskAsync(an, meeting, "Third?");
        (await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{meeting}/questions/archive", null))).GetArrayLength().Should().Be(1);
        (await ListAsync(an, meeting)).Select(q => q.GetProperty("text").GetString()).Should().Equal("Third?");

        await DataAsync(await ModerateAsync(org, first, "Unarchive"));
        (await ListAsync(an, meeting)).Select(q => q.GetProperty("text").GetString()).Should().Equal("First?", "Third?");
    }

    [Fact]
    public async Task Replies_are_anonymous_when_the_organiser_allows_it_and_stay_so()
    {
        // T-1021: "A posted question or comment isn't associated with the attendee."
        var tenant = "qn-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var meeting = await MeetingAsync(org, an);
        var question = await AskAsync(org, meeting, "How is it going?");
        await RefusedAsync(await ReplyAsync(an, question, "Badly", anonymous: true), HttpStatusCode.BadRequest, "qa_anonymous_comments_off");
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: false, anonymousComments: true)));
        await DataAsync(await ReplyAsync(an, question, "Badly", anonymous: true));
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: false)));

        var seen = (await ListAsync(org, meeting)).Single().GetProperty("replies")[0];
        seen.GetProperty("authorId").GetGuid().Should().Be(Guid.Empty);
        seen.GetProperty("authorName").GetString().Should().BeEmpty();
        seen.GetProperty("anonymous").GetBoolean().Should().BeTrue();
        seen.GetProperty("mine").GetBoolean().Should().BeFalse();
        (await ListAsync(an, meeting)).Single().GetProperty("replies")[0].GetProperty("mine").GetBoolean().Should().BeTrue();
        (await org.Client.GetStringAsync($"/api/v1/meetings/{meeting}/questions/export")).Should().Contain("Anonymous: Badly").And.NotContain("An: Badly");
    }

    [Fact]
    public async Task People_react_to_a_question_with_emojis_one_of_each_and_take_them_back()
    {
        // T-873: attendees "engage with others using upvotes and reactions".
        var tenant = "qx-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Town", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var question = (await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "When?" }))).GetProperty("id").GetGuid();
        var path = $"/api/v1/meetings/questions/{question}/reaction";
        await DataAsync(await an.Client.PutAsJsonAsync(path, new { emoji = "👍", on = true }));
        await DataAsync(await an.Client.PutAsJsonAsync(path, new { emoji = "👍", on = true }));
        await DataAsync(await org.Client.PutAsJsonAsync(path, new { emoji = "👍", on = true }));
        var seen = await DataAsync(await org.Client.PutAsJsonAsync(path, new { emoji = "❤️", on = true }));
        var reactions = seen.GetProperty("reactions").EnumerateArray().ToList();
        reactions.Select(r => (r.GetProperty("emoji").GetString(), r.GetProperty("count").GetInt32(), r.GetProperty("mine").GetBoolean()))
            .Should().Equal(("👍", 2, true), ("❤️", 1, true));
        await RefusedAsync(await an.Client.PutAsJsonAsync(path, new { emoji = "not an emoji", on = true }), HttpStatusCode.BadRequest, "validation_failed");

        await DataAsync(await an.Client.PutAsJsonAsync(path, new { emoji = "👍", on = false }));
        var mine = (await ListAsync(an, meeting)).Single().GetProperty("reactions").EnumerateArray().ToList();
        mine.Select(r => (r.GetProperty("emoji").GetString(), r.GetProperty("count").GetInt32(), r.GetProperty("mine").GetBoolean()))
            .Should().Equal(("👍", 1, false), ("❤️", 1, false));

        // T-874: votes and reactions left to the organisers; what is there stays.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: false, votesOff: true)));
        await RefusedAsync(await an.Client.PutAsJsonAsync(path, new { emoji = "👏", on = true }), HttpStatusCode.Forbidden, "question_votes_off");
        await RefusedAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/questions/{question}/vote", new { on = true }), HttpStatusCode.Forbidden,
            "question_votes_off");
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/questions/{question}/vote", new { on = true }));
        (await ListAsync(an, meeting)).Single().GetProperty("reactions").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task With_replies_off_only_those_who_manage_the_qa_reply_and_earlier_replies_stay()
    {
        // T-656: "To prevent attendees from replying to posted questions, turn off the Replies toggle."
        var tenant = "qr-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Town", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var question = (await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "When?" }))).GetProperty("id").GetGuid();
        await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/replies", new { text = "Soon, I hope" }));

        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: false, repliesOff: true)));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meeting}/options"))).GetProperty("qaRepliesOff").GetBoolean().Should().BeTrue();
        await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/replies", new { text = "x" }), HttpStatusCode.Forbidden,
            "question_replies_off");
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/replies", new { text = "Friday", asOrganizer = true }));
        (await ListAsync(an, meeting)).Single().GetProperty("replies").GetArrayLength().Should().Be(2, "earlier replies stay");
    }

    [Fact]
    public async Task With_questions_off_only_those_who_manage_the_qa_post_while_others_still_vote()
    {
        // T-657: "To prevent attendees from posting questions, turn off the Questions toggle."
        var tenant = "qq-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Town", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting").GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: false, questionsOff: true)));
        await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "When?" }), HttpStatusCode.Forbidden, "questions_off");
        var question = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "Which day suits?" }))).GetProperty("id").GetGuid();
        await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/questions/{question}/vote", new { on = true }));
        await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/replies", new { text = "Friday" }));
        (await ListAsync(an, meeting)).Single().GetProperty("votes").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task The_organiser_turns_the_qa_off_and_on_again_without_losing_questions()
    {
        var tenant = "qa-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Town", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var question = (await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "When?" }))).GetProperty("id").GetGuid();

        // Learn: organizers "can remove Q&A from meetings … to prevent attendees from using the feature".
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: false, off: true)));
        await RefusedAsync(await an.Client.GetAsync($"/api/v1/meetings/{meeting}/questions"), HttpStatusCode.Forbidden, "meeting_qa_off");
        await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "Now?" }), HttpStatusCode.Forbidden, "meeting_qa_off");
        await RefusedAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/questions/{question}/vote", new { on = true }), HttpStatusCode.Forbidden, "meeting_qa_off");
        await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/replies", new { text = "x" }), HttpStatusCode.Forbidden, "meeting_qa_off");
        (await ListAsync(org, meeting)).Should().ContainSingle("the organiser still sees the Q&A");

        // "Removing the Q&A … doesn't delete the meeting data": turned on again, the question is back.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: false)));
        (await ListAsync(an, meeting)).Single().GetProperty("text").GetString().Should().Be("When?");
    }

    private static async Task<List<JsonElement>> ListAsync(Person who, Guid meeting) =>
        (await DataAsync(await who.Client.GetAsync($"/api/v1/meetings/{meeting}/questions"))).EnumerateArray().ToList();

    [Fact]
    public async Task Moderated_questions_wait_for_the_organiser_then_people_vote_once_each_and_the_organiser_answers_or_dismisses()
    {
        var tenant = "qa-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var bo = await PersonAsync(tenant, "Bo");
        var stranger = await PersonAsync("qa-" + Guid.NewGuid().ToString("N")[..10], "Elsewhere");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Town hall", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = bo.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting").GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: true)));

        // Moderated: An's question waits; Bo does not see it, the organiser and An do.
        var asked = await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "  When is the release?  " }));
        var question = asked.GetProperty("id").GetGuid();
        asked.GetProperty("text").GetString().Should().Be("When is the release?");
        ((QuestionState)asked.GetProperty("state").GetInt32()).Should().Be(QuestionState.Pending);
        (await ListAsync(bo, meeting)).Should().BeEmpty();
        (await ListAsync(org, meeting)).Should().ContainSingle();
        (await ListAsync(an, meeting)).Should().ContainSingle();
        await RefusedAsync(await bo.Client.PutAsJsonAsync($"/api/v1/meetings/questions/{question}/vote", new { on = true }), HttpStatusCode.NotFound,
            "question_not_found");

        // Only the organiser moderates.
        await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/moderate", new { action = "Publish" }),
            HttpStatusCode.Forbidden, "meeting_organizer_only");
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/moderate", new { action = "Publish" }));

        // One vote each, taken back on request.
        await DataAsync(await bo.Client.PutAsJsonAsync($"/api/v1/meetings/questions/{question}/vote", new { on = true }));
        var twice = await DataAsync(await bo.Client.PutAsJsonAsync($"/api/v1/meetings/questions/{question}/vote", new { on = true }));
        twice.GetProperty("votes").GetInt32().Should().Be(1);
        twice.GetProperty("votedByMe").GetBoolean().Should().BeTrue();
        (await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/questions/{question}/vote", new { on = true }))).GetProperty("votes").GetInt32()
            .Should().Be(2);
        var back = await DataAsync(await bo.Client.PutAsJsonAsync($"/api/v1/meetings/questions/{question}/vote", new { on = false }));
        back.GetProperty("votes").GetInt32().Should().Be(1);
        back.GetProperty("votedByMe").GetBoolean().Should().BeFalse();

        (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/moderate", new { action = "Answered" })))
            .GetProperty("answered").GetBoolean().Should().BeTrue();

        // Hidden names: Bo no longer sees who asked; the organiser does.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: true, hideNames: true)));
        (await ListAsync(bo, meeting)).Single().GetProperty("authorName").GetString().Should().BeEmpty();
        (await ListAsync(org, meeting)).Single().GetProperty("authorName").GetString().Should().Be("An");

        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/moderate", new { action = "Dismiss" }));
        (await ListAsync(bo, meeting)).Should().BeEmpty("a dismissed question is gone for everyone else");
        (await stranger.Client.GetAsync($"/api/v1/meetings/{meeting}/questions")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task With_anonymous_posts_on_a_question_names_nobody_even_to_the_organiser_and_stays_anonymous_after()
    {
        var tenant = "qa-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var bo = await PersonAsync(tenant, "Bo");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "All hands", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = bo.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var url = $"/api/v1/meetings/{meeting}/questions";
        await RefusedAsync(await an.Client.PostAsJsonAsync(url, new { text = "Salaries?", anonymous = true }), HttpStatusCode.BadRequest, "qa_anonymous_off");

        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: true, anonymous: true)));
        var asked = await DataAsync(await an.Client.PostAsJsonAsync(url, new { text = "Salaries?", anonymous = true }));
        asked.GetProperty("mine").GetBoolean().Should().BeTrue();
        asked.GetProperty("anonymous").GetBoolean().Should().BeTrue();
        var id = asked.GetProperty("id").GetGuid();
        // Waiting for moderation, the organiser sees the question but not who asked it.
        var seen = (await ListAsync(org, meeting)).Single();
        seen.GetProperty("authorId").GetGuid().Should().Be(Guid.Empty);
        seen.GetProperty("authorName").GetString().Should().BeEmpty();
        seen.GetProperty("mine").GetBoolean().Should().BeFalse();
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{id}/moderate", new { action = "Publish" }));
        // A reply is not anonymous.
        await DataAsync(await bo.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{id}/replies", new { text = "Next week", asOrganizer = false }));

        // Turned off later, the question stays anonymous.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: true)));
        var later = (await ListAsync(bo, meeting)).Single();
        later.GetProperty("authorName").GetString().Should().BeEmpty();
        later.GetProperty("authorId").GetGuid().Should().Be(Guid.Empty);
        later.GetProperty("replies")[0].GetProperty("authorName").GetString().Should().Be("Bo");
        (await ListAsync(an, meeting)).Single().GetProperty("mine").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task People_answer_a_question_in_writing_and_those_running_the_meeting_may_answer_as_organiser()
    {
        var tenant = "qa-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var bo = await PersonAsync(tenant, "Bo");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Town", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = bo.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting").GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(moderated: false, hideNames: true)));
        var question = (await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "When?" }))).GetProperty("id").GetGuid();

        await DataAsync(await bo.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/replies", new { text = "Friday, I think" }));
        await RefusedAsync(await bo.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/replies", new { text = "x", asOrganizer = true }),
            HttpStatusCode.Forbidden, "meeting_organizer_only");
        var answered = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/replies", new { text = "Friday 10:00", asOrganizer = true }));
        answered.GetProperty("replies").GetArrayLength().Should().Be(2);

        // An sees both: Bo's name hidden (attendee names are hidden), the organiser's answer as Organizer with no person.
        var replies = (await ListAsync(an, meeting)).Single().GetProperty("replies").EnumerateArray().ToList();
        (replies[0].GetProperty("text").GetString(), replies[0].GetProperty("authorId").GetGuid(), replies[0].GetProperty("authorName").GetString())
            .Should().Be(("Friday, I think", Guid.Empty, ""));
        (replies[1].GetProperty("asOrganizer").GetBoolean(), replies[1].GetProperty("authorId").GetGuid()).Should().Be((true, Guid.Empty));
        (await ListAsync(bo, meeting)).Single().GetProperty("replies")[0].GetProperty("authorId").GetGuid().Should().Be(bo.Id, "one's own name stays");
        await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/replies", new { text = " " }), HttpStatusCode.BadRequest, "validation_failed");

        // The organiser exports the Q&A as CSV (Learn: "export the event's questions and answers to a CSV file"); a question that
        // looks like a formula stays text. Attendees cannot export.
        await DataAsync(await bo.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "=HYPERLINK(\"x\")" }));
        await RefusedAsync(await an.Client.GetAsync($"/api/v1/meetings/{meeting}/questions/export"), HttpStatusCode.Forbidden, "meeting_organizer_only");
        var export = await org.Client.GetAsync($"/api/v1/meetings/{meeting}/questions/export");
        export.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        var lines = (await export.Content.ReadAsStringAsync()).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        lines[0].Should().Be("Question,Asked by,Asked at,State,Answered,Votes,Replies,Private replies,Archived");
        lines[1].Should().StartWith("When?,An,").And.EndWith(",Published,No,0,\"Bo: Friday, I think | Organizer: Friday 10:00\",,No");
        lines[2].Should().StartWith("\"'=HYPERLINK(\"\"x\"\")\",Bo,");
    }

    [Fact]
    public async Task Presenters_manage_the_qa_when_the_organiser_allows_it()
    {
        var tenant = "qa-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var bo = await PersonAsync(tenant, "Bo");
        var meeting = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Launch", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = bo.Id, required = true } },
        }))).GetProperty("meeting").GetProperty("id").GetGuid();
        object Options(bool presentersManage) => new
        {
            lobbyBypass = "Organization", presenters = "Specific", presenterIds = new[] { bo.Id }, attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
            qaModerated = true, qaPresentersManage = presentersManage,
        };
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(false)));
        var question = (await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "Price?" }))).GetProperty("id").GetGuid();
        (await ListAsync(bo, meeting)).Should().BeEmpty("a presenter does not see waiting questions unless allowed");
        await RefusedAsync(await bo.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/moderate", new { action = "Publish" }),
            HttpStatusCode.NotFound, "question_not_found");

        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", Options(true)));
        (await ListAsync(bo, meeting)).Should().ContainSingle();
        await DataAsync(await bo.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/moderate", new { action = "Publish" }));
        await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/moderate", new { action = "Answered" }),
            HttpStatusCode.Forbidden, "meeting_organizer_only");
    }

    [Fact]
    public async Task Without_moderation_a_question_is_published_at_once_and_empty_ones_are_refused()
    {
        var tenant = "qa-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Open", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var asked = await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "Hello?" }));
        ((QuestionState)asked.GetProperty("state").GetInt32()).Should().Be(QuestionState.Published);
        (await ListAsync(org, meeting)).Should().ContainSingle();
        (await an.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "   " })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task My_past_meetings_are_listed_with_their_recaps_newest_first_and_filtered()
    {
        // T-346: meetings that met, mine as for their recap; filters by title, attended, recorded.
        var tenant = "rc-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var stranger = await PersonAsync(tenant, "Stranger");
        async Task<(Guid Meeting, Guid Chat)> MeetingAsync(string title)
        {
            var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
            {
                title, startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
                invitees = new object[] { new { userId = an.Id, required = true } },
            }));
            return (created.GetProperty("meeting").GetProperty("id").GetGuid(), created.GetProperty("meeting").GetProperty("conversationId").GetGuid());
        }

        var weekly = await MeetingAsync("Weekly sync");
        var review = await MeetingAsync("Design review");
        await MeetingAsync("Not yet held");
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{review.Meeting}/notes", new { html = "<p>Decided</p>", baseVersion = 0 }));
        Guid tenantId;
        var (lookup, lookupDb) = stack.Db();
        await using (lookup)
        {
            tenantId = (await lookupDb.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == org.Id)).TenantId;
        }

        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            // The weekly sync met first, with An there and a recording; the review met later without An.
            // The server stamps CreatedAt on save: two saves give the two calls their order.
            var first = new Call { ConversationId = weekly.Chat, StartedBy = org.Id, NodeId = "node-0", State = CallState.Ended };
            db.Calls.Add(first);
            db.CallAttendance.Add(new CallAttendance { CallId = first.Id, UserId = an.Id, JoinedAt = DateTimeOffset.UtcNow });
            db.Recordings.Add(new Recording { CallId = first.Id, ConversationId = weekly.Chat, StartedBy = org.Id, RecorderId = "rec-0", Status = RecordingStatus.Ready });
            await db.SaveChangesAsync();
            await Task.Delay(20);
            db.Calls.Add(new Call { ConversationId = review.Chat, StartedBy = org.Id, NodeId = "node-0", State = CallState.Ended });
            await db.SaveChangesAsync();
        }

        var all = await DataAsync(await an.Client.GetAsync("/api/v1/meetings/recaps"));
        all.EnumerateArray().Select(item => item.GetProperty("title").GetString()).Should().Equal("Design review", "Weekly sync");
        all[0].GetProperty("hasNotes").GetBoolean().Should().BeTrue();
        all[0].GetProperty("attended").GetBoolean().Should().BeFalse();
        all[1].GetProperty("hasRecording").GetBoolean().Should().BeTrue();
        (await DataAsync(await an.Client.GetAsync("/api/v1/meetings/recaps?attended=true"))).EnumerateArray()
            .Select(item => item.GetProperty("title").GetString()).Should().Equal("Weekly sync");
        (await DataAsync(await an.Client.GetAsync("/api/v1/meetings/recaps?recorded=true"))).GetArrayLength().Should().Be(1);
        (await DataAsync(await an.Client.GetAsync("/api/v1/meetings/recaps?q=design"))).EnumerateArray()
            .Select(item => item.GetProperty("meetingId").GetGuid()).Should().Equal(review.Meeting);
        var before = Uri.EscapeDataString(all[0].GetProperty("lastMetAt").GetDateTimeOffset().ToString("O"));
        (await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/recaps?before={before}"))).GetArrayLength().Should().Be(1);
        (await DataAsync(await stranger.Client.GetAsync("/api/v1/meetings/recaps"))).GetArrayLength().Should().Be(0);

        // "Missed" and "Followed" (T-613): An was invited to the review and never joined; following it marks it followed.
        (await DataAsync(await an.Client.GetAsync("/api/v1/meetings/recaps?missed=true"))).EnumerateArray()
            .Select(item => item.GetProperty("title").GetString()).Should().Equal("Design review");
        (await DataAsync(await an.Client.GetAsync("/api/v1/meetings/recaps?followed=true"))).GetArrayLength().Should().Be(0);
        await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{review.Meeting}/response", new { response = (int)MeetingResponse.Follow }));
        var followed = await DataAsync(await an.Client.GetAsync("/api/v1/meetings/recaps?followed=true"));
        followed.EnumerateArray().Select(item => item.GetProperty("title").GetString()).Should().Equal("Design review");
        followed[0].GetProperty("followed").GetBoolean().Should().BeTrue();
        (await DataAsync(await org.Client.GetAsync("/api/v1/meetings/recaps?missed=true"))).EnumerateArray()
            .Select(item => item.GetProperty("title").GetString()).Should().Equal("Design review", "Weekly sync");
    }

    [Fact]
    public async Task Meeting_notes_are_written_together_and_a_save_from_an_older_version_is_refused()
    {
        var tenant = "qa-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var stranger = await PersonAsync(tenant, "Stranger");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Notes", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting").GetProperty("id").GetGuid();

        (await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{meeting}/notes"))).GetProperty("version").GetInt32().Should().Be(0);
        var first = await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/notes",
            new { html = "<p>Agenda <script>alert(1)</script><b>one</b></p>", baseVersion = 0 }));
        first.GetProperty("version").GetInt32().Should().Be(1);
        first.GetProperty("html").GetString().Should().NotContain("script", "the sanitiser runs on notes too");

        // An edits from version 1; the organiser's save from version 0 again is refused rather than overwriting it.
        var second = await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/notes", new { html = "<p>Agenda <b>one</b>, two</p>", baseVersion = 1 }));
        second.GetProperty("version").GetInt32().Should().Be(2);
        await RefusedAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/notes", new { html = "<p>lost?</p>", baseVersion = 1 }),
            HttpStatusCode.Conflict, "note_changed");
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meeting}/notes"))).GetProperty("text").GetString().Should().Contain("two");

        // Someone the meeting is not theirs: not found.
        (await stranger.Client.GetAsync($"/api/v1/meetings/{meeting}/notes")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A meeting policy without shared notes (T-616, AllowSharedNotes): An reads them but writes no more.
        var tenantId = (await DataAsync(await an.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (policyScope, policyDb) = stack.Db(tenantId);
        await using (policyScope)
        {
            var off = new Policy { Type = PolicyType.Meeting, Name = "No shared notes", Settings = """{"allowSharedNotes":false}""" };
            policyDb.Policies.Add(off);
            policyDb.PolicyAssignments.Add(new PolicyAssignment { PolicyId = off.Id, UserId = an.Id, Type = PolicyType.Meeting });
            await policyDb.SaveChangesAsync();
        }

        (await DataAsync(await an.Client.GetAsync("/api/v1/me"))).GetProperty("sharedNotes").GetBoolean().Should().BeFalse();
        await RefusedAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/notes", new { html = "<p>mine</p>", baseVersion = 2 }),
            HttpStatusCode.Forbidden, "meeting_notes_disabled");
        (await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{meeting}/notes"))).GetProperty("version").GetInt32().Should().Be(2);

        // The recap after the meeting (T-177) brings the notes, the Q&A and the chat together; attendance only for the organiser.
        var chat = created.GetProperty("meeting").GetProperty("conversationId").GetGuid();
        await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Thanks all" }));
        var question = (await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "Next steps?" }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question}/moderate", new { action = "Answered" }));
        await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/questions", new { text = "Budget?" }));
        var recap = await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{meeting}/recap"));
        recap.GetProperty("notes").GetProperty("text").GetString().Should().Contain("two");
        recap.GetProperty("questions").GetInt32().Should().Be(2);
        recap.GetProperty("answeredQuestions").GetInt32().Should().Be(1);
        recap.GetProperty("chatMessages").GetInt32().Should().Be(1);
        recap.GetProperty("canSeeAttendance").GetBoolean().Should().BeFalse();
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meeting}/recap"))).GetProperty("canSeeAttendance").GetBoolean().Should().BeTrue();
        (await stranger.Client.GetAsync($"/api/v1/meetings/{meeting}/recap")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_organisers_meeting_policy_may_take_away_qa_and_preventing_copies()
    {
        // T-619 ("Organizer can restrict participants from copying or forwarding meeting chat messages") and T-620 ("Q&A").
        var tenant = "qp-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        async Task<Guid> MeetingAsync() => (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Town meeting", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }))).GetProperty("meeting").GetProperty("id").GetGuid();

        var before = await MeetingAsync();
        await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{before}/questions", new { text = "Budget?" }));
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var off = new Policy { Type = PolicyType.Meeting, Name = "Plain meetings", Settings = """{"copyRestriction":false,"qnAEngagementMode":"Disabled"}""" };
            db.Policies.Add(off);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = off.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        var me = await DataAsync(await org.Client.GetAsync("/api/v1/me"));
        (me.GetProperty("copyRestriction").GetBoolean(), me.GetProperty("meetingQa").GetBoolean()).Should().Be((false, false));
        var id = await MeetingAsync();
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["qaOff"]!.GetValue<bool>().Should().BeTrue();
        options["qaOff"] = false;
        options["preventCopying"] = true;
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        var saved = await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"));
        (saved.GetProperty("qaOff").GetBoolean(), saved.GetProperty("preventCopying").GetBoolean()).Should().Be((true, false));

        // Nobody asks, the organiser neither, also in the meeting set up before.
        await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/questions", new { text = "Budget?" }), HttpStatusCode.Forbidden, "meeting_qa_off");
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/questions", new { text = "Any?" }), HttpStatusCode.Forbidden, "meeting_qa_off");
        await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{before}/questions", new { text = "Again?" }), HttpStatusCode.Forbidden, "meeting_qa_off");
    }
}
