using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Realtime;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace BlueChat.IntegrationTests;

/// <summary>Drafts per chat (T-029), important (T-031) and urgent messages with reminders (T-032).</summary>
[Collection(StackCollection.Name)]
public sealed class ChatDraftsAndPriorityTests(StackFixture stack)
{
    [Fact]
    public async Task A_draft_follows_the_person_across_devices_and_ends_when_the_message_is_sent()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var original = (await SendAsync(bob.Client, chat, "question?", MessageImportance.Normal)).GetProperty("id").GetGuid();
        var saved = await DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/draft",
            new { text = "half an ans", replyToMessageId = original, importance = (int)MessageImportance.Important }));
        saved.GetProperty("text").GetString().Should().Be("half an ans");
        await DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/draft", new { text = "half an answer", replyToMessageId = original }));

        // A second device of Alice sees the same draft; Bob has none.
        using var secondDevice = stack.Client(stack.BlueId.Token(alice.User));
        var drafts = await DataAsync(await secondDevice.GetAsync("/api/v1/chats/drafts"));
        drafts.GetArrayLength().Should().Be(1);
        drafts[0].GetProperty("text").GetString().Should().Be("half an answer");
        drafts[0].GetProperty("replyToMessageId").GetGuid().Should().Be(original);
        (await DataAsync(await bob.Client.GetAsync("/api/v1/chats/drafts"))).GetArrayLength().Should().Be(0);

        await SendAsync(alice.Client, chat, "half an answer, now whole", MessageImportance.Normal);
        (await DataAsync(await alice.Client.GetAsync("/api/v1/chats/drafts"))).GetArrayLength().Should().Be(0);

        await DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/draft", new { text = "again" }));
        (await DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/draft", new { text = "  " }))).ValueKind.Should().Be(JsonValueKind.Null);
        (await DataAsync(await alice.Client.GetAsync("/api/v1/chats/drafts"))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Importance_can_be_set_when_sending_or_changed_by_editing()
    {
        var (alice, _, chat) = await DirectChatAsync();
        var sent = await SendAsync(alice.Client, chat, "heads up", MessageImportance.Important);
        sent.GetProperty("importance").GetInt32().Should().Be((int)MessageImportance.Important);
        var id = sent.GetProperty("id").GetGuid();

        var standard = await DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{id}",
            new { text = "heads up", importance = (int)MessageImportance.Normal }));
        standard.GetProperty("importance").GetInt32().Should().Be((int)MessageImportance.Normal);
        (await alice.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{id}", new { text = "heads up", importance = (int)MessageImportance.Urgent }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Urgent_messages_remind_every_two_minutes_ten_times_until_read()
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var carol = await PersonAsync(tenant, "Carol");
        var chat = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "On call", participantIds = new[] { bob.Id, carol.Id } }))).GetProperty("id").GetGuid();
        var urgent = await SendAsync(alice.Client, chat, "server down", MessageImportance.Urgent);
        var sentAt = urgent.GetProperty("sentAt").GetDateTimeOffset();

        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var bobReminders = new List<UserEvent>();
        var carolReminders = new List<UserEvent>();
        foreach (var (person, list) in new[] { (bob, bobReminders), (carol, carolReminders) })
        {
            await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(person.Id), (_, value) =>
            {
                var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
                if (userEvent.UserId != person.Id) return; // shard channel: other users' events too (BUG-060)
                if (userEvent.Type == "chat.urgent.reminder")
                {
                    lock (list) list.Add(userEvent);
                }
            });
        }

        // Nothing is due before two minutes have passed.
        await RunRemindersAsync(sentAt.AddMinutes(1));
        await RunRemindersAsync(sentAt.AddMinutes(2));
        await WaitForAsync(() => Count(bobReminders) == 1 && Count(carolReminders) == 1,
            () => $"bob {Count(bobReminders)}, carol {Count(carolReminders)}, bob remaining {Remaining(bobReminders)}, passes {string.Join(" ", passes)}");

        // Carol reads; only Bob keeps being reminded, for at most ten reminders in all.
        await DataAsync(await carol.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/read", new { sequence = urgent.GetProperty("sequence").GetInt64() }));
        for (var minute = 4; minute <= 30; minute += 2)
        {
            await RunRemindersAsync(sentAt.AddMinutes(minute));
        }

        // BUG-059: the state names total and distinct event ids, so a failure tells transport duplicates (same id) from
        // extra reminders made by the server (new ids).
        await WaitForAsync(() => Count(bobReminders) == MessageLimits.UrgentReminderCount,
            () => $"bob {Count(bobReminders)} events, {Distinct(bobReminders)} distinct ids, remaining {Remaining(bobReminders)}, passes {string.Join(" ", passes)}");
        Count(carolReminders).Should().Be(1,
            $"carol read after the first reminder (BUG-060): {Distinct(carolReminders)} distinct ids, remaining {Remaining(carolReminders)}, passes {string.Join(" ", passes)}");
        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.UrgentNotifications.IgnoreQueryFilters().CountAsync(row => row.MessageId == urgent.GetProperty("id").GetGuid()
                && row.DeletedAt == null)).Should().Be(0);
        }
    }

    /// <summary>BUG-059: a worker that keeps its context between passes must not overwrite another worker's progress.</summary>
    [Fact]
    public async Task A_worker_reusing_its_context_does_not_undo_another_workers_reminder()
    {
        var (alice, _, chat) = await DirectChatAsync();
        var urgent = await SendAsync(alice.Client, chat, "again", MessageImportance.Urgent);
        var sentAt = urgent.GetProperty("sentAt").GetDateTimeOffset();
        var messageId = urgent.GetProperty("id").GetGuid();
        await using var first = stack.Api.Services.CreateAsyncScope();
        var firstWorker = first.ServiceProvider.GetRequiredService<UrgentReminders>();
        await firstWorker.ProcessDueAsync(sentAt.AddMinutes(2), CancellationToken.None);
        await RunRemindersAsync(sentAt.AddMinutes(4));
        // The first worker now sees the row due again; it must read what the second worker wrote, not what it saw before.
        await firstWorker.ProcessDueAsync(sentAt.AddMinutes(6), CancellationToken.None);

        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.UrgentNotifications.IgnoreQueryFilters().SingleAsync(row => row.MessageId == messageId))
                .Remaining.Should().Be(MessageLimits.UrgentReminderCount - 3);
        }
    }

    [Fact]
    public async Task Two_workers_never_send_the_same_reminder_twice()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var urgent = await SendAsync(alice.Client, chat, "now", MessageImportance.Urgent);
        var due = urgent.GetProperty("sentAt").GetDateTimeOffset().AddMinutes(2);
        // Passes count other tests' due rows too (BUG-090): only this message's row is asserted on, sent exactly once.
        var handled = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RunRemindersAsync(due)));
        handled.Sum().Should().BeGreaterThanOrEqualTo(1);
        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.UrgentNotifications.IgnoreQueryFilters().SingleAsync(row => row.MessageId == urgent.GetProperty("id").GetGuid()))
                .Remaining.Should().Be(MessageLimits.UrgentReminderCount - 1);
        }

        bob.Id.Should().NotBe(alice.Id);
    }

    [Fact]
    public async Task The_messaging_policy_can_turn_off_urgent_messages()
    {
        var (alice, _, chat) = await DirectChatAsync();
        var (scope, db) = stack.Db(await TenantIdAsync(alice.Id));
        await using (scope)
        {
            db.Policies.Add(new Policy { Type = PolicyType.Messaging, Name = "Global", IsDefault = true, Settings = """{"allowUrgentMessages":false}""" });
            await db.SaveChangesAsync();
        }

        var response = await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "!!", importance = (int)MessageImportance.Urgent });
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private readonly List<string> passes = [];

    private async Task<int> RunRemindersAsync(DateTimeOffset now)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        // Rows due at "now" may include other tests' reminders; only this test's chats are asserted on.
        var total = 0;
        int handled;
        do
        {
            handled = await scope.ServiceProvider.GetRequiredService<UrgentReminders>().ProcessDueAsync(now, CancellationToken.None);
            lock (passes) passes.Add($"{now:HH:mm:ss}:{handled}");
            total += handled;
        }
        while (handled == UrgentReminders.BatchSize);
        return total;
    }

    private static int Count(List<UserEvent> list)
    {
        lock (list) return list.Count;
    }

    private static string Remaining(List<UserEvent> list)
    {
        lock (list) return string.Join(",", list.Select(item => item.Payload.GetProperty("remaining").GetInt32() + "@" + item.OccurredAt.ToString("HH:mm:ss")));
    }

    private static int Distinct(List<UserEvent> list)
    {
        lock (list) return list.Select(item => item.Id).Distinct().Count();
    }

    private static async Task WaitForAsync(Func<bool> condition, Func<string>? state = null)
    {
        // Generous: pub/sub delivery slows down while the whole suite runs in parallel.
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        condition().Should().BeTrue(state?.Invoke());
    }

    private async Task<Guid> TenantIdAsync(Guid userId)
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            return await db.Users.IgnoreQueryFilters().Where(user => user.Id == userId).Select(user => user.TenantId).SingleAsync();
        }
    }

    private sealed record Person(TestUser User, HttpClient Client, Guid Id);

    private async Task<(Person Alice, Person Bob, Guid Chat)> DirectChatAsync()
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var chat = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        return (alice, bob, chat);
    }

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(user));
        var me = await DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(user, client, me.GetProperty("userId").GetGuid());
    }

    private static async Task<JsonElement> SendAsync(HttpClient client, Guid conversationId, string text, MessageImportance importance) =>
        await DataAsync(await client.PostAsJsonAsync($"/api/v1/chats/{conversationId}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text, importance = (int)importance }));

    private static Task<JsonElement> DataAsync(HttpResponseMessage response) => StackFixture.DataAsync(response);
}
