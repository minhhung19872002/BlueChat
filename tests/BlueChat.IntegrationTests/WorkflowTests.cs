using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Apps;
using BlueChat.Infrastructure.Persistence;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Workflows post a message into a chat or channel on a schedule, as their owner (T-911).</summary>
[Collection(StackCollection.Name)]
public sealed class WorkflowTests(StackFixture stack)
{
    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return (client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static object Draft(string name = "Standup", string text = "What is on today?", int weekdays = 127, int? dayOfMonth = null, int minuteOfDay = 540,
        string timeZone = "Asia/Ho_Chi_Minh") => new { name, text, weekdays, dayOfMonth, minuteOfDay, timeZone };

    /// <summary>Makes the workflow due at a time in the past and runs what is due; returns how it is then.</summary>
    private async Task<JsonElement> RunAsync(HttpClient owner, Guid id, TimeSpan late)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BlueChatDbContext>();
        var now = DateTimeOffset.UtcNow;
        await db.Workflows.IgnoreQueryFilters().Where(w => w.Id == id).ExecuteUpdateAsync(w => w.SetProperty(x => x.NextRunAt, now - late));
        await scope.ServiceProvider.GetRequiredService<WorkflowRunner>().RunDueAsync(now, CancellationToken.None);
        return (await DataAsync(await owner.GetAsync("/api/v1/workflows"))).EnumerateArray().Single(w => w.GetProperty("id").GetGuid() == id);
    }

    private static async Task<List<JsonElement>> MessagesAsync(HttpClient client, Guid chat) =>
        (await DataAsync(await client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"))).GetProperty("messages").EnumerateArray()
            .Where(m => m.GetProperty("via").ValueKind == JsonValueKind.String).ToList();

    [Fact]
    public async Task A_workflow_posts_as_its_owner_when_due_and_only_the_owner_manages_it()
    {
        var tenant = "flow-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, annId) = await PersonAsync(tenant, "Ann");
        var (ben, benId) = await PersonAsync(tenant, "Ben");
        var (cy, cyId) = await PersonAsync(tenant, "Cy");
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Team", participantIds = new[] { benId, cyId } }))).GetProperty("id").GetGuid();

        var made = await DataAsync(await ann.PostAsJsonAsync("/api/v1/workflows", new { conversationId = chat, draft = Draft() }));
        var id = made.GetProperty("id").GetGuid();
        made.GetProperty("nextRunAt").GetDateTimeOffset().Should().BeAfter(DateTimeOffset.UtcNow).And.BeBefore(DateTimeOffset.UtcNow.AddDays(1).AddMinutes(1));
        (await DataAsync(await ben.GetAsync("/api/v1/workflows"))).GetArrayLength().Should().Be(0);
        (await ben.DeleteAsync($"/api/v1/workflows/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var ran = await RunAsync(ann, id, TimeSpan.FromSeconds(5));
        ran.GetProperty("lastRunFailed").GetBoolean().Should().BeFalse();
        ran.GetProperty("nextRunAt").GetDateTimeOffset().Should().BeAfter(DateTimeOffset.UtcNow);
        var posted = (await MessagesAsync(ben, chat)).Single();
        (posted.GetProperty("senderId").GetGuid(), posted.GetProperty("bodyText").GetString(), posted.GetProperty("via").GetString())
            .Should().Be((annId, "What is on today?", "Standup"));

        // Hours late (the service was down): skipped, not sent at the wrong time of day.
        await RunAsync(ann, id, TimeSpan.FromHours(3));
        (await MessagesAsync(ben, chat)).Should().ContainSingle();

        // Edited, then turned off: nothing runs.
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/workflows/{id}", Draft(text: "New words", weekdays: 0, dayOfMonth: 31)));
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/workflows/{id}/enabled", new { enabled = false }));
        (await RunAsync(ann, id, TimeSpan.FromSeconds(5))).GetProperty("enabled").GetBoolean().Should().BeFalse();
        (await MessagesAsync(ben, chat)).Should().ContainSingle();
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/workflows/{id}/enabled", new { enabled = true }));
        await RunAsync(ann, id, TimeSpan.FromSeconds(5));
        (await MessagesAsync(ben, chat)).Should().HaveCount(2).And.Contain(m => m.GetProperty("bodyText").GetString() == "New words");

        // Its owner left the chat: refused three times in a row, then it is off.
        await DataAsync(await ann.PostAsync($"/api/v1/chats/{chat}/leave", null));
        (await RunAsync(ann, id, TimeSpan.FromSeconds(5))).GetProperty("lastRunFailed").GetBoolean().Should().BeTrue();
        (await RunAsync(ann, id, TimeSpan.FromSeconds(5))).GetProperty("enabled").GetBoolean().Should().BeTrue();
        (await RunAsync(ann, id, TimeSpan.FromSeconds(5))).GetProperty("enabled").GetBoolean().Should().BeFalse();
        (await MessagesAsync(ben, chat)).Should().HaveCount(2);

        (await DataAsync(await ann.DeleteAsync($"/api/v1/workflows/{id}"))).GetBoolean().Should().BeTrue();
        (await DataAsync(await ann.GetAsync("/api/v1/workflows"))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_workflow_posts_in_a_channel_and_bad_ones_are_refused()
    {
        var tenant = "flow-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var (ben, _) = await PersonAsync(tenant, "Ben");
        var made = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "Alerts", memberIds = Array.Empty<Guid>() }));
        var (team, channel) = (made.GetProperty("id").GetGuid(), made.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var id = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/workflows", new { teamId = team, channelId = channel, draft = Draft("Weekly", "Send your report") })))
            .GetProperty("id").GetGuid();
        await RunAsync(ann, id, TimeSpan.FromSeconds(5));
        (await (await ann.GetAsync($"/api/v1/teams/{team}/channels/{channel}/posts")).Content.ReadAsStringAsync()).Should().Contain("Send your report");

        async Task<string> RefusedAsync(HttpClient who, object body) =>
            (await (await who.PostAsJsonAsync("/api/v1/workflows", body)).Content.ReadFromJsonAsync<JsonElement>()).ToString();
        (await RefusedAsync(ann, new { teamId = team, channelId = channel, draft = Draft(weekdays: 0) })).Should().Contain("Choose at least one weekday");
        (await RefusedAsync(ann, new { teamId = team, channelId = channel, draft = Draft(timeZone: "Mars/Base") })).Should().Contain("Choose at least one weekday");
        (await RefusedAsync(ann, new { teamId = team, channelId = channel, draft = Draft(text: " ") })).Should().Contain("Enter a message");
        (await RefusedAsync(ann, new { draft = Draft() })).Should().Contain("Choose one chat or one channel");
        (await ben.PostAsJsonAsync("/api/v1/workflows", new { teamId = team, channelId = channel, draft = Draft() })).IsSuccessStatusCode.Should().BeFalse();
    }

    private async Task RunReactionsAsync()
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<WorkflowRunner>().RunReactionsAsync(DateTimeOffset.UtcNow, CancellationToken.None);
    }

    /// <summary>Waits a little: the API's own worker may be running the same rows.</summary>
    private static async Task<List<JsonElement>> SettledAsync(HttpClient client, Guid chat, int count)
    {
        for (var i = 0; i < 40; i++)
        {
            var found = await MessagesAsync(client, chat);
            if (found.Count >= count)
            {
                return found;
            }

            await Task.Delay(250);
        }

        return await MessagesAsync(client, chat);
    }

    [Fact]
    public async Task A_reaction_starts_a_workflow_that_answers_or_forwards_once_per_person_or_message()
    {
        var tenant = "flow-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, annId) = await PersonAsync(tenant, "Ann");
        var (ben, benId) = await PersonAsync(tenant, "Ben");
        var (_, cyId) = await PersonAsync(tenant, "Cy");
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Help", participantIds = new[] { benId, cyId } }))).GetProperty("id").GetGuid();
        var self = (await DataAsync(await ann.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
        async Task<Guid> SayAsync(string text) => (await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text })))
            .GetProperty("id").GetGuid();
        async Task ReactAsync(HttpClient who, Guid message, string emoji, bool present = true) =>
            await DataAsync(await who.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{message}/reactions{(present ? "" : "/remove")}", new { emoji }));
        object Reaction(string emoji, string text, bool firstOnly, bool anyone, Guid? forward = null) => new
        {
            name = "Desk", text, weekdays = 0, minuteOfDay = 0, timeZone = "UTC", start = 1, emoji, firstOnly, anyone, forwardConversationId = forward,
        };

        // Anyone's 🎫 is answered once, however many people react.
        var ticket = await DataAsync(await ann.PostAsJsonAsync("/api/v1/workflows", new { conversationId = chat, draft = Reaction("🎫", "Ticket noted", true, true) }));
        ticket.GetProperty("nextRunAt").ValueKind.Should().Be(JsonValueKind.Null);
        // Only my own 📌 copies the message to my own chat.
        await DataAsync(await ann.PostAsJsonAsync("/api/v1/workflows", new { conversationId = chat, draft = Reaction("📌", "", false, false, self) }));

        var broken = await SayAsync("The printer is broken");
        await ReactAsync(ben, broken, "🎫");
        await ReactAsync(ann, broken, "🎫");
        await ReactAsync(ben, broken, "🎫", present: false);
        await ReactAsync(ben, broken, "🎫");
        await ReactAsync(ben, broken, "📌");
        await RunReactionsAsync();
        var answer = (await SettledAsync(ben, chat, 1)).Single();
        (answer.GetProperty("senderId").GetGuid(), answer.GetProperty("bodyText").GetString(), answer.GetProperty("replyTo").GetProperty("id").GetGuid())
            .Should().Be((annId, "Ticket noted", broken));
        (await MessagesAsync(ann, self)).Should().BeEmpty("the other person's 📌 is not the owner's");

        await ReactAsync(ann, broken, "📌");
        await RunReactionsAsync();
        (await SettledAsync(ann, self, 1)).Single().GetProperty("forwarded")[0].GetProperty("messageId").GetGuid().Should().Be(broken);

        // Turned off: a reaction starts nothing.
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/workflows/{ticket.GetProperty("id").GetGuid()}/enabled", new { enabled = false }));
        await ReactAsync(ben, await SayAsync("Another one"), "🎫");
        await RunReactionsAsync();
        (await MessagesAsync(ben, chat)).Should().ContainSingle();

        // In a channel the answer goes into the post.
        var made = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "Alerts", memberIds = Array.Empty<Guid>() }));
        var (team, channel) = (made.GetProperty("id").GetGuid(), made.GetProperty("channels")[0].GetProperty("id").GetGuid());
        await DataAsync(await ann.PostAsJsonAsync("/api/v1/workflows", new { teamId = team, channelId = channel, draft = Reaction("👀", "On it", false, true) }));
        var posts = $"/api/v1/teams/{team}/channels/{channel}/posts";
        var post = (await DataAsync(await ann.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text = "Disk is full" }))).GetProperty("post");
        var (postId, first) = (post.GetProperty("conversationId").GetGuid(), post.GetProperty("id").GetGuid());
        await DataAsync(await ann.PutAsJsonAsync($"{posts}/{postId}/messages/{first}/reactions", new { emoji = "👀", present = true }));
        await RunReactionsAsync();
        var thread = "";
        for (var i = 0; i < 40 && !thread.Contains("On it", StringComparison.Ordinal); i++)
        {
            thread = await (await ann.GetAsync($"{posts}/{postId}")).Content.ReadAsStringAsync();
            await Task.Delay(100);
        }

        thread.Should().Contain("On it");

        // A forward somewhere the owner cannot post, or no emoji: refused.
        (await ann.PostAsJsonAsync("/api/v1/workflows", new { conversationId = chat, draft = Reaction("📌", "", false, false, Guid.NewGuid()) })).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
        (await (await ann.PostAsJsonAsync("/api/v1/workflows", new { conversationId = chat, draft = Reaction("abc", "x", false, false) })).Content.ReadAsStringAsync())
            .Should().Contain("Choose an emoji");
    }

    [Fact]
    public async Task A_new_message_with_a_keyword_starts_a_workflow_and_workflows_never_answer_each_other()
    {
        var tenant = "flow-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var (ben, benId) = await PersonAsync(tenant, "Ben");
        var (_, cyId) = await PersonAsync(tenant, "Cy");
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Help", participantIds = new[] { benId, cyId } }))).GetProperty("id").GetGuid();
        async Task SayAsync(HttpClient who, string text) =>
            await DataAsync(await who.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text }));
        object Keyword(string words, string text) => new { name = "Leave", text, weekdays = 0, minuteOfDay = 0, timeZone = "UTC", start = 2, keywords = words, anyone = true };
        // The answer itself has the keyword: it must not start the workflow again.
        var made = await DataAsync(await ann.PostAsJsonAsync("/api/v1/workflows", new { conversationId = chat, draft = Keyword(" nghỉ phép, Leave ,leave", "Leave form: see the wiki") }));
        made.GetProperty("keywords").GetString().Should().Be("nghỉ phép, Leave");
        await SayAsync(ben, "I am leaving the office");
        await SayAsync(ben, "Mai em xin NGHỈ PHÉP một ngày");
        await RunReactionsAsync();
        (await SettledAsync(ben, chat, 1)).Should().ContainSingle().Which.GetProperty("replyTo").GetProperty("preview").GetString().Should().Contain("NGHỈ PHÉP");
        await RunReactionsAsync();
        (await MessagesAsync(ben, chat)).Should().ContainSingle();

        // In a channel, a post and a reply are both looked at.
        var team = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "Alerts", memberIds = Array.Empty<Guid>() }));
        var (teamId, channelId) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        await DataAsync(await ann.PostAsJsonAsync("/api/v1/workflows", new { teamId, channelId, draft = Keyword("outage", "Call the duty phone") }));
        var posts = $"/api/v1/teams/{teamId}/channels/{channelId}/posts";
        var post = (await DataAsync(await ann.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text = "Is this an outage?" }))).GetProperty("post");
        await RunReactionsAsync();
        var thread = "";
        for (var i = 0; i < 40 && !thread.Contains("duty phone", StringComparison.Ordinal); i++)
        {
            thread = await (await ann.GetAsync($"{posts}/{post.GetProperty("conversationId").GetGuid()}")).Content.ReadAsStringAsync();
            await Task.Delay(100);
        }

        thread.Should().Contain("duty phone");
        (await (await ann.PostAsJsonAsync("/api/v1/workflows", new { conversationId = chat, draft = Keyword(" , ", "x") })).Content.ReadAsStringAsync()).Should().Contain("keywords");
    }

    [Fact]
    public async Task The_owner_runs_a_workflow_on_a_message_in_any_chat_or_channel()
    {
        var tenant = "flow-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, annId) = await PersonAsync(tenant, "Ann");
        var (ben, benId) = await PersonAsync(tenant, "Ben");
        var (cy, cyId) = await PersonAsync(tenant, "Cy");
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Help", participantIds = new[] { benId, cyId } }))).GetProperty("id").GetGuid();
        var self = (await DataAsync(await ann.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
        var said = (await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Where is the form?" }))).GetProperty("id").GetGuid();
        async Task<Guid> MakeAsync(string text, Guid? forward = null) => (await DataAsync(await ann.PostAsJsonAsync("/api/v1/workflows", new
        {
            conversationId = self, draft = new { name = "Form", text, weekdays = 0, minuteOfDay = 0, timeZone = "UTC", start = 3, forwardConversationId = forward },
        }))).GetProperty("id").GetGuid();
        var answer = await MakeAsync("See the wiki");
        // Made in one chat, offered in every other.
        (await DataAsync(await ann.GetAsync($"/api/v1/workflows?conversationId={chat}"))).GetArrayLength().Should().Be(1);

        var once = new { runId = Guid.NewGuid(), conversationId = chat, messageId = said };
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/workflows/{answer}/run", once));
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/workflows/{answer}/run", once));
        var sent = (await MessagesAsync(ben, chat)).Should().ContainSingle().Which;
        (sent.GetProperty("senderId").GetGuid(), sent.GetProperty("bodyText").GetString(), sent.GetProperty("replyTo").GetProperty("id").GetGuid()).Should().Be((annId, "See the wiki", said));

        var keep = await MakeAsync("", self);
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/workflows/{keep}/run", new { runId = Guid.NewGuid(), conversationId = chat, messageId = said, text = "To do" }));
        (await MessagesAsync(ann, self)).Single().GetProperty("bodyText").GetString().Should().Be("To do");

        var made = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "Alerts", memberIds = Array.Empty<Guid>() }));
        var (teamId, channelId) = (made.GetProperty("id").GetGuid(), made.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var posts = $"/api/v1/teams/{teamId}/channels/{channelId}/posts";
        var post = (await DataAsync(await ann.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text = "Form?" }))).GetProperty("post");
        var postId = post.GetProperty("conversationId").GetGuid();
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/workflows/{answer}/run",
            new { runId = Guid.NewGuid(), conversationId = postId, messageId = post.GetProperty("id").GetGuid(), teamId, channelId }));
        (await (await ann.GetAsync($"{posts}/{postId}")).Content.ReadAsStringAsync()).Should().Contain("See the wiki");

        // Someone else's workflow, a chat I am not in, a workflow turned off: refused.
        (await cy.PostAsJsonAsync($"/api/v1/workflows/{answer}/run", once)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var theirs = (await DataAsync(await ben.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
        var secret = (await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{theirs}/messages", new { clientMessageId = Guid.NewGuid(), text = "Private" }))).GetProperty("id").GetGuid();
        (await ann.PostAsJsonAsync($"/api/v1/workflows/{keep}/run", new { runId = Guid.NewGuid(), conversationId = theirs, messageId = secret })).IsSuccessStatusCode.Should().BeFalse();
        (await MessagesAsync(ann, self)).Should().ContainSingle();
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/workflows/{answer}/enabled", new { enabled = false }));
        (await ann.PostAsJsonAsync($"/api/v1/workflows/{answer}/run", once)).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_co_owner_changes_a_workflow_which_then_posts_in_their_own_name()
    {
        var tenant = "flow-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, annId) = await PersonAsync(tenant, "Ann");
        var (ben, benId) = await PersonAsync(tenant, "Ben");
        var (cy, cyId) = await PersonAsync(tenant, "Cy");
        var (_, danId) = await PersonAsync(tenant, "Dan");
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Help", participantIds = new[] { benId, cyId } }))).GetProperty("id").GetGuid();
        object Draft(string text) => new { name = "Desk", text, weekdays = 0, minuteOfDay = 0, timeZone = "UTC", start = 1, emoji = "🎫", anyone = true };
        var id = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/workflows", new { conversationId = chat, draft = Draft("Noted") }))).GetProperty("id").GetGuid();
        var url = $"/api/v1/workflows/{id}";
        (await ben.PutAsJsonAsync(url, Draft("Mine now"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ann.PutAsJsonAsync($"{url}/co-owners", new { userIds = new[] { danId } })).StatusCode.Should().Be(HttpStatusCode.Conflict, "Dan is not in the chat");

        var shared = await DataAsync(await ann.PutAsJsonAsync($"{url}/co-owners", new { userIds = new[] { benId, annId } }));
        shared.GetProperty("coOwners").EnumerateArray().Select(p => p.GetProperty("displayName").GetString()).Should().Equal("Ben");
        var seen = (await DataAsync(await ben.GetAsync($"/api/v1/workflows?conversationId={chat}"))).EnumerateArray().Single();
        seen.GetProperty("ownerName").GetString().Should().Be("Ann");
        (await DataAsync(await cy.GetAsync($"/api/v1/workflows?conversationId={chat}"))).GetArrayLength().Should().Be(0);

        var changed = await DataAsync(await ben.PutAsJsonAsync(url, Draft("Ben has it")));
        (changed.GetProperty("ownerId").GetGuid(), changed.GetProperty("coOwners")[0].GetProperty("userId").GetGuid()).Should().Be((benId, annId));
        var said = (await DataAsync(await cy.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Printer" }))).GetProperty("id").GetGuid();
        await DataAsync(await cy.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{said}/reactions", new { emoji = "🎫" }));
        await RunReactionsAsync();
        var answer = (await SettledAsync(cy, chat, 1)).Single();
        (answer.GetProperty("senderId").GetGuid(), answer.GetProperty("bodyText").GetString()).Should().Be((benId, "Ben has it"));

        // A co-owner may leave the list, and then sees it no more.
        await DataAsync(await ann.PutAsJsonAsync($"{url}/co-owners", new { userIds = Array.Empty<Guid>() }));
        (await ann.DeleteAsync(url)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public void The_next_run_follows_the_owners_clock()
    {
        static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        // Tuesday 2026-12-22, 09:00 in Ho Chi Minh City is 02:00 UTC.
        WorkflowRules.Next(127, null, 540, "Asia/Ho_Chi_Minh", At("2026-12-22T01:00:00Z")).Should().Be(At("2026-12-22T02:00:00Z"));
        WorkflowRules.Next(127, null, 540, "Asia/Ho_Chi_Minh", At("2026-12-22T02:00:00Z")).Should().Be(At("2026-12-23T02:00:00Z"));
        WorkflowRules.Next(0b000_0001, null, 540, "Asia/Ho_Chi_Minh", At("2026-12-22T01:00:00Z")).Should().Be(At("2026-12-28T02:00:00Z"));
        // The 31st is the last day of a shorter month.
        WorkflowRules.Next(0, 31, 540, "Asia/Ho_Chi_Minh", At("2027-02-01T00:00:00Z")).Should().Be(At("2027-02-28T02:00:00Z"));
        // The clock keeps showing 09:00 across summer time; 02:30 does not exist on the night it starts.
        WorkflowRules.Next(127, null, 540, "Europe/Paris", At("2027-03-27T09:00:00Z")).Should().Be(At("2027-03-28T07:00:00Z"));
        WorkflowRules.Next(127, null, 150, "Europe/Paris", At("2027-03-27T09:00:00Z")).Should().Be(At("2027-03-28T01:30:00Z"));
    }
}
