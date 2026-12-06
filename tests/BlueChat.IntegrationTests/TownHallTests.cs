using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Calls;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Realtime;
using BlueChat.Media;
using BlueChat.TestSupport;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Town halls: view-only audience, presenters first, attendees in at the start, moderated Q&amp;A (T-189, T-190, docs/00 D61).</summary>
[Collection(StackCollection.Name)]
public sealed class TownHallTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<(HttpStatusCode, string?)> RefusedAsync(HttpResponseMessage r) =>
        (r.StatusCode, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

    [Fact]
    public async Task Attendees_watch_only_wait_for_the_start_see_the_stage_not_each_other_and_their_questions_are_moderated()
    {
        var tenant = "th-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo("node-th", "wss://node-th.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
                new Dictionary<Guid, int>());
        }

        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "All hands", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = new[] { speaker.Id },
            @public = false,
        }));
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        ((MeetingType)meeting.GetProperty("type").GetInt32()).Should().Be(MeetingType.TownHall);

        // Attendees can never be given a mic or camera; questions are moderated.
        var options = await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"));
        options.GetProperty("qaModerated").GetBoolean().Should().BeTrue();
        var opened = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(options.GetRawText())!;
        opened["attendeeMic"] = JsonSerializer.SerializeToElement(true);
        var saved = await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", opened));
        saved.GetProperty("attendeeMic").GetBoolean().Should().BeFalse("a town hall's audience is view-only");

        // The link alone lets people of the organisation in (no passcode); the presenter opens the room before the start.
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { }));
        await DataAsync(await bob.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { }));
        var callId = (await DataAsync(await speaker.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        var forSpeaker = await DataAsync(await speaker.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        ((CallPermissions)forSpeaker.GetProperty("permissions").GetInt32()).Should().HaveFlag(CallPermissions.Microphone);

        // Before the start attendees wait; starting lets them in.
        (await RefusedAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().Be((HttpStatusCode.Conflict, "call_in_lobby"));
        (await RefusedAsync(await speaker.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null))).Item1.Should().Be(HttpStatusCode.Forbidden);
        // Ann's app hears she is let in (her own row comes with the short view).
        await using var events = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var letIn = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await events.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(ann.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId != ann.Id || userEvent.Type != "call.changed") return; // shard channel (BUG-060)
            if (userEvent.Payload.GetProperty("call").GetProperty("participants").EnumerateArray()
                .Any(p => p.GetProperty("userId").GetGuid() == ann.Id && p.GetProperty("response").GetInt32() == (int)CallResponse.Admitted))
            {
                letIn.TrySetResult(userEvent);
            }
        });
        (await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null))).GetProperty("eventStartedAt").ValueKind
            .Should().Be(JsonValueKind.String);
        await letIn.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var forAnn = await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        ((CallRole)forAnn.GetProperty("role").GetInt32()).Should().Be(CallRole.Attendee);
        ((CallPermissions)forAnn.GetProperty("permissions").GetInt32()).Should().Be(CallPermissions.React, "watch and react only");
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null)); // after the start: straight in

        // Attendees see the stage and how many watch, not each other; the organiser sees everyone.
        var seenByAnn = await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{callId}"));
        seenByAnn.GetProperty("participants").EnumerateArray().Select(p => p.GetProperty("userId").GetGuid()).Should().BeEquivalentTo([speaker.Id, ann.Id]);
        seenByAnn.GetProperty("audience").GetInt32().Should().Be(2);
        (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("participants").EnumerateArray()
            .Select(p => p.GetProperty("userId").GetGuid()).Should().Contain([ann.Id, bob.Id]);

        // Ann's question waits for a moderator before Bob sees it.
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/questions", new { text = "When is the next release?" }));
        (await DataAsync(await bob.Client.GetAsync($"/api/v1/meetings/{id}/questions"))).GetArrayLength().Should().Be(0);
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/questions"))).GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task A_public_town_hall_lets_people_without_an_account_watch_once_it_has_started()
    {
        var tenant = "th-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo("node-th2", "wss://node-th2.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
                new Dictionary<Guid, int>());
        }

        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "Open house", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = Array.Empty<Guid>(),
            @public = true,
        }));
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }));

        var anon = stack.Client(language: "en");
        async Task<GuestState> GuestAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/guest/meetings/{code}/join") { Content = JsonContent.Create(new { name = "Viewer" }) };
            return (GuestState)(await DataAsync(await anon.SendAsync(request))).GetProperty("state").GetInt32();
        }

        (await GuestAsync()).Should().Be(GuestState.Lobby, "before the start");
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null));
        (await GuestAsync()).Should().Be(GuestState.Admitted);
    }
}
