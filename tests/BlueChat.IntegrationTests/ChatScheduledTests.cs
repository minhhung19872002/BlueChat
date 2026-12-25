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

/// <summary>Scheduled messages (T-030): schedule, edit, reschedule, cancel, send at the time, never twice.</summary>
[Collection(StackCollection.Name)]
public sealed class ChatScheduledTests(StackFixture stack)
{
    [Fact]
    public async Task A_rescheduled_and_edited_message_is_sent_once_at_its_new_time()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var at = DateTimeOffset.UtcNow.AddHours(1);
        var scheduled = await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/scheduled",
            new { text = "good morning", sendAt = at, importance = (int)MessageImportance.Important }));
        var id = scheduled.GetProperty("id").GetGuid();
        (await DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{chat}/scheduled"))).GetArrayLength().Should().Be(0, "only the sender sees it");

        var later = at.AddHours(1);
        await DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/scheduled/{id}", new { text = "good morning, team", sendAt = later }));

        (await SendDueAsync(at)).Should().Be(0, "nothing is due at the old time");
        await SendDueAsync(later);
        var messages = (await DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages");
        messages.GetArrayLength().Should().Be(1);
        messages[0].GetProperty("bodyText").GetString().Should().Be("good morning, team");
        messages[0].GetProperty("senderId").GetGuid().Should().Be(alice.Id);
        messages[0].GetProperty("importance").GetInt32().Should().Be((int)MessageImportance.Important);

        (await DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/scheduled"))).GetArrayLength().Should().Be(0);
        await ExpectCodeAsync(await alice.Client.PutAsJsonAsync($"/api/v1/chats/scheduled/{id}", new { text = "too late", sendAt = later.AddHours(1) }),
            HttpStatusCode.Conflict, "scheduled_message_not_pending");
        await ExpectCodeAsync(await bob.Client.DeleteAsync($"/api/v1/chats/scheduled/{id}"), HttpStatusCode.NotFound, "scheduled_message_not_found");
    }

    [Fact]
    public async Task A_cancelled_message_is_never_sent_and_past_times_are_refused()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var at = DateTimeOffset.UtcNow.AddMinutes(30);
        var id = (await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/scheduled", new { text = "never", sendAt = at })))
            .GetProperty("id").GetGuid();
        await DataAsync(await alice.Client.DeleteAsync($"/api/v1/chats/scheduled/{id}"));
        await SendDueAsync(at.AddMinutes(1));
        (await DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages").GetArrayLength().Should().Be(0);

        (await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/scheduled", new { text = "past", sendAt = DateTimeOffset.UtcNow.AddMinutes(-1) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var (_, _, foreign) = await DirectChatAsync();
        await ExpectCodeAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{foreign}/scheduled", new { text = "x", sendAt = at }),
            HttpStatusCode.NotFound, "conversation_not_found");
    }

    [Fact]
    public async Task Parallel_workers_and_a_retry_after_a_crash_still_send_one_message()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var at = DateTimeOffset.UtcNow.AddMinutes(10);
        var id = (await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/scheduled", new { text = "once", sendAt = at })))
            .GetProperty("id").GetGuid();
        (await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SendDueAsync(at)))).Sum().Should().BeGreaterThanOrEqualTo(1);

        // Simulate a node that sent the message but died before marking the row as sent.
        var (scope, db) = stack.Db();
        await using (scope)
        {
            var row = await db.ScheduledMessages.IgnoreQueryFilters().SingleAsync(item => item.Id == id);
            row.Status.Should().Be(ScheduledMessageStatus.Sent);
            await db.ScheduledMessages.IgnoreQueryFilters().Where(item => item.Id == id)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, ScheduledMessageStatus.Pending));
        }

        await SendDueAsync(at);
        (await DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task A_message_scheduled_before_leaving_the_chat_fails_and_tells_the_sender()
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var carol = await PersonAsync(tenant, "Carol");
        var chat = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/group",
            new { title = "Plans", participantIds = new[] { bob.Id, carol.Id } }))).GetProperty("id").GetGuid();
        var at = DateTimeOffset.UtcNow.AddMinutes(20);
        var id = (await DataAsync(await carol.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/scheduled", new { text = "later", sendAt = at })))
            .GetProperty("id").GetGuid();
        await DataAsync(await carol.Client.PostAsync($"/api/v1/chats/{chat}/leave", null));

        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var failed = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(carol.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId != carol.Id) return; // shard channel: other users' events too (BUG-060)
            if (userEvent.Type == "chat.scheduled.failed") failed.TrySetResult(userEvent);
        });
        await SendDueAsync(at);

        var notice = await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        notice.Payload.GetProperty("id").GetGuid().Should().Be(id);
        notice.Payload.GetProperty("code").GetString().Should().Be("conversation_not_found");
        notice.Payload.GetProperty("text").GetString().Should().Be("later");
        var texts = (await DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages")
            .EnumerateArray().Select(message => message.GetProperty("bodyText").GetString()).ToList();
        texts.Should().NotContain("later");

        // BUG-241: it says why, and can be sent at another time once the reason is gone, or deleted.
        var row = (await DataAsync(await carol.Client.GetAsync($"/api/v1/chats/{chat}/scheduled")))[0];
        row.GetProperty("status").GetInt32().Should().Be((int)ScheduledMessageStatus.Failed);
        row.GetProperty("failureReason").GetString().Should().NotBeNullOrEmpty().And.NotContain("conversation_not_found");
        await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/members", new { userIds = new[] { carol.Id }, history = 2 }));
        var again = at.AddMinutes(20);
        var waiting = await DataAsync(await carol.Client.PutAsJsonAsync($"/api/v1/chats/scheduled/{id}", new { text = "later after all", sendAt = again }));
        waiting.GetProperty("status").GetInt32().Should().Be((int)ScheduledMessageStatus.Pending);
        waiting.GetProperty("failureReason").ValueKind.Should().Be(JsonValueKind.Null);
        await SendDueAsync(again);
        (await DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages")
            .EnumerateArray().Count(message => message.GetProperty("bodyText").GetString() == "later after all").Should().Be(1);

        var second = (await DataAsync(await carol.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/scheduled", new { text = "never", sendAt = again.AddMinutes(20) })))
            .GetProperty("id").GetGuid();
        await DataAsync(await carol.Client.PostAsync($"/api/v1/chats/{chat}/leave", null));
        await SendDueAsync(again.AddMinutes(20));
        (await carol.Client.DeleteAsync($"/api/v1/chats/scheduled/{second}")).IsSuccessStatusCode.Should().BeTrue();
        (await DataAsync(await carol.Client.GetAsync($"/api/v1/chats/{chat}/scheduled"))).GetArrayLength().Should().Be(0);
    }

    private async Task<int> SendDueAsync(DateTimeOffset now)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ScheduledSender>().ProcessDueAsync(now, CancellationToken.None);
    }

    private sealed record Person(HttpClient Client, Guid Id);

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
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        var me = await DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(client, me.GetProperty("userId").GetGuid());
    }

    private static Task<JsonElement> DataAsync(HttpResponseMessage response) => StackFixture.DataAsync(response);

    private static async Task ExpectCodeAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
