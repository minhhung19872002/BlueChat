using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>Message reminders (T-046): private to their person, on chat and channel messages, told once when due.</summary>
[Collection(StackCollection.Name)]
public sealed class MessageReminderTests(StackFixture stack)
{
    [Fact]
    public async Task A_reminder_on_a_chat_message_is_private_comes_due_once_and_can_be_completed_moved_or_removed()
    {
        var (ann, ben, cat) = await PeopleAsync();
        var chat = await DirectChatAsync(ann, ben);
        var message = await SendAsync(ann, chat, "send the report by Friday");

        // Nobody outside the chat may set one; a time in the past or more than a year ahead is refused.
        (await cat.Client.PutAsJsonAsync($"/api/v1/me/reminders/{message}", new { dueAt = DateTimeOffset.UtcNow.AddHours(1) }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ben.Client.PutAsJsonAsync($"/api/v1/me/reminders/{message}", new { dueAt = DateTimeOffset.UtcNow.AddHours(-1) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ben.Client.PutAsJsonAsync($"/api/v1/me/reminders/{message}", new { dueAt = DateTimeOffset.UtcNow.AddDays(400) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var later = DateTimeOffset.UtcNow.AddHours(2);
        var set = await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/me/reminders/{message}", new { dueAt = later }));
        set.GetProperty("status").GetInt32().Should().Be((int)ReminderStatus.Upcoming);
        set.GetProperty("conversationId").GetGuid().Should().Be(chat);
        set.GetProperty("message").GetProperty("bodyText").GetString().Should().Be("send the report by Friday");
        (await ListAsync(ann)).Should().BeEmpty("reminders are private to their person");
        (await ListAsync(ben, "Due")).Should().BeEmpty();

        // Not due yet: the sweep tells nothing. Moved to now: it comes due, once, in the feed.
        await SweepAsync();
        (await FeedAsync(ben)).Should().BeEmpty();
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/me/reminders/{message}", new { dueAt = DateTimeOffset.UtcNow }));
        await SweepAsync();
        await SweepAsync();
        var entry = (await FeedAsync(ben)).Should().ContainSingle().Subject;
        entry.GetProperty("kind").GetInt32().Should().Be((int)ActivityKind.Reminder);
        entry.GetProperty("messageId").GetGuid().Should().Be(message);
        entry.GetProperty("preview").GetString().Should().Be("send the report by Friday");
        (await FeedAsync(ann)).Should().BeEmpty();
        (await ListAsync(ben, "Due")).Should().ContainSingle();

        // Complete moves it to Completed; reopening and removing work; removing leaves the message alone.
        (await StackFixture.DataAsync(await ben.Client.PutAsync($"/api/v1/me/reminders/{message}/completed", null)))
            .GetProperty("status").GetInt32().Should().Be((int)ReminderStatus.Completed);
        (await ListAsync(ben, "Completed")).Should().ContainSingle();
        (await ListAsync(ben, "Due")).Should().BeEmpty();
        (await StackFixture.DataAsync(await ben.Client.DeleteAsync($"/api/v1/me/reminders/{message}/completed")))
            .GetProperty("status").GetInt32().Should().Be((int)ReminderStatus.Due);
        await StackFixture.DataAsync(await ben.Client.DeleteAsync($"/api/v1/me/reminders/{message}"));
        (await ListAsync(ben)).Should().BeEmpty();
        (await ben.Client.PutAsync($"/api/v1/me/reminders/{message}/completed", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/messages?limit=5"))).GetRawText().Should().Contain("send the report");
    }

    [Fact]
    public async Task A_reminder_on_a_channel_message_follows_the_channel_and_a_deleted_message_is_not_told()
    {
        var (ann, ben, _) = await PeopleAsync();
        var team = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = new[] { ben.Id } }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var post = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "stock count on Monday" }));
        var (postId, postMessage) = (post.GetProperty("postId").GetGuid(), post.GetProperty("post").GetProperty("id").GetGuid());

        var set = await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/me/reminders/{postMessage}", new { dueAt = DateTimeOffset.UtcNow }));
        set.GetProperty("teamId").GetGuid().Should().Be(teamId);
        set.GetProperty("channelId").GetGuid().Should().Be(channel);
        set.GetProperty("conversationId").GetGuid().Should().Be(postId);
        await SweepAsync();
        var entry = (await FeedAsync(ben)).Single(item => item.GetProperty("kind").GetInt32() == (int)ActivityKind.Reminder);
        entry.GetProperty("place").GetString().Should().Be("Kho · Chung");

        // A message deleted before its reminder comes due is not told, and leaves the list.
        var gone = await SendAsync(ann, await DirectChatAsync(ann, ben), "temporary");
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/me/reminders/{gone}", new { dueAt = DateTimeOffset.UtcNow.AddMinutes(1) }));
        var chat = (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/reminders"))).EnumerateArray()
            .Single(item => item.GetProperty("messageId").GetGuid() == gone).GetProperty("conversationId").GetGuid();
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/chats/{chat}/messages/{gone}"));
        var (scope, db) = stack.Db();
        await using (scope)
        {
            await db.MessageReminders.IgnoreQueryFilters().Where(r => r.MessageId == gone)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.DueAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        await SweepAsync();
        (await ListAsync(ben)).Select(item => item.GetProperty("messageId").GetGuid()).Should().Equal(postMessage);
        (await FeedAsync(ben)).Count(item => item.GetProperty("kind").GetInt32() == (int)ActivityKind.Reminder).Should().Be(1);
        var (scope2, db2) = stack.Db();
        await using (scope2)
        {
            (await db2.MessageReminders.IgnoreQueryFilters().SingleAsync(r => r.MessageId == gone)).NotifiedAt.Should().NotBeNull();
        }
    }

    [Fact]
    public async Task Reminder_notifications_follow_the_persons_choice_and_turning_them_off_the_feed_keeps_the_reminder()
    {
        var (ann, ben, _) = await PeopleAsync();
        var chat = await DirectChatAsync(ann, ben);
        var settings = await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/settings"));
        settings.GetProperty("reminderNotifications").GetString().Should().Be("both");
        var changed = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(settings.GetRawText())!;
        changed["reminderNotifications"] = JsonSerializer.SerializeToElement("banner");
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed));
        changed["reminderNotifications"] = JsonSerializer.SerializeToElement("never");
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // What Enter does in a compose box (T-339) is kept the same way: "send" by default, "newline", nothing else.
        settings.GetProperty("enterKey").GetString().Should().Be("send");
        changed["reminderNotifications"] = JsonSerializer.SerializeToElement("banner");
        changed["enterKey"] = JsonSerializer.SerializeToElement("newline");
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/settings"))).GetProperty("enterKey").GetString().Should().Be("newline");
        changed["enterKey"] = JsonSerializer.SerializeToElement("tab");
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        changed["enterKey"] = JsonSerializer.SerializeToElement("newline");

        // My quick reactions (T-427): empty by default (BlueChat's six), up to six distinct ones in my order.
        settings.GetProperty("quickReactions").GetArrayLength().Should().Be(0);
        changed["quickReactions"] = JsonSerializer.SerializeToElement(new[] { "🙏", "👍", "🔥" });
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/settings"))).GetProperty("quickReactions").EnumerateArray()
            .Select(e => e.GetString()).Should().Equal("🙏", "👍", "🔥");
        changed["quickReactions"] = JsonSerializer.SerializeToElement(new[] { "👍", "👍" });
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        changed["quickReactions"] = JsonSerializer.SerializeToElement(new[] { "1", "2", "3", "4", "5", "6", "7" });
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        changed["quickReactions"] = JsonSerializer.SerializeToElement(Array.Empty<string>());

        // The emoji skin tone (T-429): 0 (the default form) to 5.
        settings.GetProperty("skinTone").GetInt32().Should().Be(0);
        changed["skinTone"] = JsonSerializer.SerializeToElement(3);
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/settings"))).GetProperty("skinTone").GetInt32().Should().Be(3);
        changed["skinTone"] = JsonSerializer.SerializeToElement(6);
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        changed["skinTone"] = JsonSerializer.SerializeToElement(0);

        // Ctrl+Space to unmute for a moment (T-432): off until turned on.
        settings.GetProperty("keyboardUnmute").GetBoolean().Should().BeFalse();
        changed["keyboardUnmute"] = JsonSerializer.SerializeToElement(true);
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/settings"))).GetProperty("keyboardUnmute").GetBoolean().Should().BeTrue();

        // Single-character message shortcuts (T-536): mine over the defaults; a key used twice (also with a default), more than one
        // character or an unknown action is refused.
        settings.GetProperty("messageShortcuts").EnumerateObject().Should().BeEmpty();
        changed["messageShortcuts"] = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["reply"] = "q", ["forward"] = "" });
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/settings"))).GetProperty("messageShortcuts").GetProperty("reply").GetString().Should().Be("q");
        foreach (var bad in new[] { new Dictionary<string, string> { ["reply"] = "e" }, new() { ["reply"] = "qq" }, new() { ["pin"] = "p" },
                     new() { ["reply"] = "Q" } })
        {
            changed["messageShortcuts"] = JsonSerializer.SerializeToElement(bad);
            (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        changed["messageShortcuts"] = JsonSerializer.SerializeToElement(new Dictionary<string, string>());

        // Schedule send suggestions (T-487): on until turned off.
        settings.GetProperty("scheduleSendSuggestions").GetBoolean().Should().BeTrue();
        changed["scheduleSendSuggestions"] = JsonSerializer.SerializeToElement(false);
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/settings"))).GetProperty("scheduleSendSuggestions").GetBoolean().Should().BeFalse();

        // The chat list's system sections (T-823): Muted on, Meeting chats off, meetings above muted; the order names both, once.
        (settings.GetProperty("mutedChatsSection").GetBoolean(), settings.GetProperty("meetingChatsSection").GetBoolean()).Should().Be((true, false));
        settings.GetProperty("systemSectionOrder").EnumerateArray().Select(e => e.GetString()).Should().Equal("meetings", "muted");
        changed["meetingChatsSection"] = JsonSerializer.SerializeToElement(true);
        changed["systemSectionOrder"] = JsonSerializer.SerializeToElement(new[] { "muted", "meetings" });
        var sections = await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed));
        sections.GetProperty("meetingChatsSection").GetBoolean().Should().BeTrue();
        sections.GetProperty("systemSectionOrder").EnumerateArray().Select(e => e.GetString()).Should().Equal("muted", "meetings");
        changed["systemSectionOrder"] = JsonSerializer.SerializeToElement(new[] { "muted", "muted" });
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        changed["systemSectionOrder"] = JsonSerializer.SerializeToElement(new[] { "muted", "meetings" });

        // The ring for calls (T-357): "classic" by default, one of BlueChat's own rings, nothing else.
        settings.GetProperty("ringtone").GetString().Should().Be("classic");
        changed["enterKey"] = JsonSerializer.SerializeToElement("newline");
        changed["ringtone"] = JsonSerializer.SerializeToElement("soft");
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/settings"))).GetProperty("ringtone").GetString().Should().Be("soft");
        changed["ringtone"] = JsonSerializer.SerializeToElement("../alarm.mp3");
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        changed["ringtone"] = JsonSerializer.SerializeToElement("soft");
        // Forwarded calls' ringtone and the incoming call window (T-771): "classic" and small by default.
        (settings.GetProperty("forwardedRingtone").GetString(), settings.GetProperty("incomingCallWindow").GetString()).Should().Be(("classic", "small"));
        changed["forwardedRingtone"] = JsonSerializer.SerializeToElement("pulse");
        changed["incomingCallWindow"] = JsonSerializer.SerializeToElement("large");
        var calls = await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed));
        (calls.GetProperty("forwardedRingtone").GetString(), calls.GetProperty("incomingCallWindow").GetString()).Should().Be(("pulse", "large"));
        changed["incomingCallWindow"] = JsonSerializer.SerializeToElement("huge");
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        changed["incomingCallWindow"] = JsonSerializer.SerializeToElement("large");
        // Notifications during calls (T-501): shown unless turned off.
        settings.GetProperty("notificationsDuringCalls").GetBoolean().Should().BeTrue();
        settings.GetProperty("callWaitingBeep").GetBoolean().Should().BeTrue("the call waiting beep is on unless turned off (T-774)");
        changed["notificationsDuringCalls"] = JsonSerializer.SerializeToElement(false);
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/settings"))).GetProperty("notificationsDuringCalls").GetBoolean().Should().BeFalse();

        // Sign language mode and preferred signers (T-498): off and none by default; at most 20 people, each once.
        settings.GetProperty("signLanguage").GetBoolean().Should().BeFalse();
        settings.GetProperty("preferredSigners").GetArrayLength().Should().Be(0);
        var signer = Guid.NewGuid();
        changed["signLanguage"] = JsonSerializer.SerializeToElement(true);
        changed["preferredSigners"] = JsonSerializer.SerializeToElement(new[] { signer, signer });
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        changed["preferredSigners"] = JsonSerializer.SerializeToElement(Enumerable.Range(0, 21).Select(_ => Guid.NewGuid()).ToArray());
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        changed["preferredSigners"] = JsonSerializer.SerializeToElement(new[] { signer });
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed));
        var signing = await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/settings"));
        signing.GetProperty("signLanguage").GetBoolean().Should().BeTrue();
        signing.GetProperty("preferredSigners").EnumerateArray().Select(x => x.GetGuid()).Should().Equal(signer);
        // Names under the app bar's icons (T-365): shown by default, kept when turned off.
        settings.GetProperty("appBarLabels").GetBoolean().Should().BeTrue();
        changed["appBarLabels"] = JsonSerializer.SerializeToElement(false);
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", changed));
        (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/settings"))).GetProperty("appBarLabels").GetBoolean().Should().BeFalse();

        var message = await SendAsync(ann, chat, "call the supplier");
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/me/reminders/{message}", new { dueAt = DateTimeOffset.UtcNow }));
        await SweepAsync();
        (await FeedAsync(ben)).Should().BeEmpty("banner only");
        (await ListAsync(ben, "Due")).Should().ContainSingle();
        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.PushMessages.IgnoreQueryFilters().CountAsync(p => p.UserId == ben.Id && p.Kind == PushKind.Reminder && p.MessageId == message))
                .Should().Be(1);
        }
    }

    private async Task SweepAsync()
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<MessageReminderSweep>().RunAsync(CancellationToken.None);
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<(Person Ann, Person Ben, Person Cat)> PeopleAsync()
    {
        var tenant = "rm-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Ann", "Ben", "Cat" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        return (people[0], people[1], people[2]);
    }

    private static async Task<Guid> DirectChatAsync(Person from, Person to) =>
        (await StackFixture.DataAsync(await from.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = to.Id }))).GetProperty("id").GetGuid();

    private static async Task<Guid> SendAsync(Person author, Guid chat, string text) =>
        (await StackFixture.DataAsync(await author.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text }))).GetProperty("id").GetGuid();

    private static async Task<List<JsonElement>> ListAsync(Person person, string? status = null) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync("/api/v1/me/reminders" + (status is null ? "" : $"?status={status}")))).EnumerateArray().ToList();

    private static async Task<List<JsonElement>> FeedAsync(Person person) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync("/api/v1/activity"))).EnumerateArray().ToList();
}
