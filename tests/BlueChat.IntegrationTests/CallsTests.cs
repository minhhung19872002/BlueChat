using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Realtime;
using BlueChat.Media;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Calls in chats (T-130–T-133, docs/00 D34): start, ring, ticket, answer, decline, missed, ended.</summary>
[Collection(StackCollection.Name)]
public sealed class CallsTests(StackFixture stack)
{
    private sealed record Person(TestUser User, HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(user));
        var me = await DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(user, client, me.GetProperty("userId").GetGuid());
    }

    private async Task<(Person Alice, Person Bob, Guid Chat)> DirectChatAsync()
    {
        var tenant = "call-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var chat = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        return (alice, bob, chat);
    }

    /// <summary>What a media node writes every few seconds (the node itself is tested in tests/phase0/call-browsers.mjs).</summary>
    private async Task NodeUpAsync(string id, params (Guid Call, int People)[] calls)
    {
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo(id, $"wss://{id}.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
            calls.ToDictionary(c => c.Call, c => c.People));
    }

    private async Task SweepAsync(DateTimeOffset now)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CallSweep>().RunAsync(now, CancellationToken.None);
    }

    private static async Task<List<JsonElement>> CallMessagesAsync(Person person, Guid chat) =>
        (await DataAsync(await person.Client.GetAsync($"/api/v1/chats/{chat}/messages?limit=50"))).GetProperty("messages").EnumerateArray()
        .Where(m => m.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.Object && e.GetProperty("type").GetString()!.StartsWith("call.", StringComparison.Ordinal))
        .ToList();

    [Fact]
    public async Task Joining_again_says_I_am_in_on_another_device_and_a_second_device_gets_its_own_participant_id()
    {
        // T-718 (Microsoft Support "Join a Microsoft Teams meeting on a second device", read 2026-12-16).
        var (alice, bob, chat) = await DirectChatAsync();
        await using var liveNode = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-2dev");
        var callId = (await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        var first = await DataAsync(await alice.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        first.GetProperty("elsewhere").GetBoolean().Should().BeFalse();
        first.GetProperty("participant").GetString().Should().Be(alice.Id.ToString("N"));

        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await NodeUpAsync("node-2dev", (callId, 1));
            await MediaNodes.ReportPeopleAsync(valkey.GetDatabase(), "node-2dev", callId, [alice.Id]);
        }

        (await DataAsync(await alice.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("elsewhere").GetBoolean().Should().BeTrue();
        (await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("elsewhere").GetBoolean().Should().BeFalse();
        // "Add this device": another participant id, the same each time, never the person's own.
        var phone = await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/ticket", new { companion = true }));
        var phoneId = phone.GetProperty("participant").GetString();
        phoneId.Should().NotBe(alice.Id.ToString("N")).And.HaveLength(32);
        phone.GetProperty("elsewhere").GetBoolean().Should().BeFalse();
        (await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/ticket", new { companion = true }))).GetProperty("participant").GetString()
            .Should().Be(phoneId);
    }

    [Fact]
    public async Task A_call_ends_for_everyone_after_thirty_hours_even_with_people_in_it()
    {
        // T-663: Duration "30 hours" for meetings and events.
        var (alice, bob, chat) = await DirectChatAsync();
        await using var liveNode = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-30h");
        var callId = (await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await alice.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var nodeId = "node-30h";
        await NodeUpAsync(nodeId, (callId, 2));
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var heard = new System.Collections.Concurrent.ConcurrentQueue<NodeCommand>();
        await valkey.GetSubscriber().SubscribeAsync(RedisChannel.Pattern(NodeCommand.ChannelFor("*")), (_, value) =>
        {
            if (NodeCommand.Parse(value.ToString()) is { } command && command.CallId == callId) heard.Enqueue(command);
        });

        var started = DateTimeOffset.UtcNow;
        await SweepAsync(started.AddHours(29));
        (await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("state").GetInt32().Should().Be((int)CallState.Active);
        await SweepAsync(started.AddHours(30).AddMinutes(1));
        (await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("state").GetInt32().Should().Be((int)CallState.Ended);
        for (var i = 0; i < 200 && heard.IsEmpty; i++) await Task.Delay(25);
        heard.Select(c => c.Action).Should().Contain(NodeAction.End, "everyone on the node is let go");
    }

    [Fact]
    public async Task A_call_from_a_group_chat_holds_twenty_people()
    {
        var tenant = "c20-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var cara = await PersonAsync(tenant, "Cara");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-c20");
        var chat = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Crowd", participantIds = new[] { bob.Id, cara.Id } })))
            .GetProperty("id").GetGuid();
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var rang = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(bob.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId == bob.Id && userEvent.Type == "call.ringing") rang.TrySetResult(userEvent);
        });
        var call = (await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        // It rings with the group's name (T-942).
        var ringing = await rang.Task.WaitAsync(TimeSpan.FromSeconds(20));
        (ringing.Payload.GetProperty("groupCall").GetBoolean(), ringing.Payload.GetProperty("place").GetString()).Should().Be((true, "Crowd"));
        await DataAsync(await alice.Client.PostAsync($"/api/v1/calls/{call}/ticket", null));

        // 19 more already in (written straight to the database): 20, so Bob is turned away (T-332); Alice still gets her ticket again.
        var tenantId = (await DataAsync(await alice.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.CallParticipants.AddRange(Enumerable.Range(0, 19).Select(_ => new CallParticipant
            {
                TenantId = tenantId, CallId = call, UserId = Guid.NewGuid(), Response = CallResponse.Joined, JoinedAt = DateTimeOffset.UtcNow,
            }));
            await db.SaveChangesAsync();
        }

        var refused = await bob.Client.PostAsync($"/api/v1/calls/{call}/ticket", null);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("call_full");
        await DataAsync(await alice.Client.PostAsync($"/api/v1/calls/{call}/ticket", null));
    }

    [Fact]
    public async Task A_call_rings_the_other_person_and_their_ticket_is_signed_for_the_chosen_node()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        await using var liveNode = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-a");
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var rang = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(bob.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId != bob.Id) return; // shard channel: other users' events too (BUG-060)
            if (userEvent.Type == "call.ringing") rang.TrySetResult(userEvent);
        });

        var call = await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }));
        var callId = call.GetProperty("id").GetGuid();
        call.GetProperty("state").GetInt32().Should().Be((int)CallState.Ringing);
        var ringing = await rang.Task.WaitAsync(TimeSpan.FromSeconds(10));
        ringing.Payload.GetProperty("callerName").GetString().Should().Be("Alice");
        ringing.Payload.GetProperty("groupCall").GetBoolean().Should().BeFalse();
        ringing.Payload.GetProperty("call").GetProperty("video").GetBoolean().Should().BeTrue();
        // Devices where BlueChat is not open ring through Web Push (T-132): one call push for Bob, none for Alice.
        var (pushScope, pushDb) = stack.Db();
        await using (pushScope)
        {
            (await pushDb.PushMessages.IgnoreQueryFilters().CountAsync(m => m.UserId == bob.Id && m.Kind == PushKind.Call && m.ConversationId == chat)).Should().Be(1);
            (await pushDb.PushMessages.IgnoreQueryFilters().CountAsync(m => m.UserId == alice.Id && m.Kind == PushKind.Call)).Should().Be(0);
        }

        // Bob answers by asking for a ticket: the call is active, and the ticket verifies with the published key.
        var ticket = await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        ticket.GetProperty("signalUrl").GetString().Should().Be("wss://node-a.media.test/media/ws");
        using var anonymous = stack.Client();
        var jwks = await (await anonymous.GetAsync("/api/v1/calls/ticket-keys")).Content.ReadFromJsonAsync<JsonElement>();
        var jwk = jwks.GetProperty("keys")[0];
        jwk.TryGetProperty("d", out _).Should().BeFalse("only the public key is published");
        using var key = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = System.Buffers.Text.Base64Url.DecodeFromChars(jwk.GetProperty("x").GetString()),
                Y = System.Buffers.Text.Base64Url.DecodeFromChars(jwk.GetProperty("y").GetString()),
            },
        });
        var claims = CallTicket.Verify(ticket.GetProperty("ticket").GetString()!, new Dictionary<string, ECDsa> { [jwk.GetProperty("kid").GetString()!] = key },
            "node-a", DateTimeOffset.UtcNow, out var error);
        error.Should().BeNull();
        claims!.CallId.Should().Be(callId);
        claims.UserId.Should().Be(bob.Id);
        claims.Permissions.Should().HaveFlag(CallPermissions.Microphone).And.HaveFlag(CallPermissions.Camera);

        var now = await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{callId}"));
        now.GetProperty("state").GetInt32().Should().Be((int)CallState.Active);
        now.GetProperty("participants").EnumerateArray().Select(p => p.GetProperty("response").GetInt32()).Should().AllBeEquivalentTo((int)CallResponse.Joined);

        // Someone outside the chat neither sees the call nor gets a ticket.
        var stranger = await PersonAsync(alice.User.Tenant, "Mallory");
        (await stranger.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Someone_outside_the_chat_is_added_to_the_call_rings_and_may_join()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        await using var liveNode = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-e");
        var carol = await PersonAsync(alice.User.Tenant, "Carol");
        var dan = await PersonAsync(alice.User.Tenant, "Dan");
        var callId = (await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        (await dan.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/participants", new { userId = dan.Id })).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "only people in the call may add someone");
        var call = await DataAsync(await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/participants", new { userId = carol.Id }));
        call.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == carol.Id)
            .GetProperty("response").GetInt32().Should().Be((int)CallResponse.Pending);

        var ticket = await DataAsync(await carol.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        ticket.GetProperty("ticket").GetString().Should().NotBeNullOrEmpty("Carol joins although she is not in the chat");
        (await dan.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.PushMessages.IgnoreQueryFilters().CountAsync(m => m.UserId == carol.Id && m.Kind == PushKind.Call)).Should().Be(1);
        }
    }

    [Fact]
    public async Task Pressing_call_at_the_same_time_gives_one_call_and_no_node_means_media_unavailable()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            foreach (var id in await valkey.GetDatabase().SetMembersAsync("bc:media:nodes"))
            {
                await valkey.GetDatabase().KeyDeleteAsync(MediaNodes.NodePrefix + id);
            }
        }

        var none = await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false });
        none.StatusCode.Should().Be((HttpStatusCode)503);
        (await none.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("media_unavailable");

        await using var liveNode = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-b");
        var both = await Task.WhenAll(
            alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }),
            bob.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }));
        var ids = new List<Guid>();
        foreach (var r in both)
        {
            ids.Add((await DataAsync(r)).GetProperty("id").GetGuid());
        }

        ids.Distinct().Should().ContainSingle("one unfinished call per chat (lesson 1)");
    }

    [Fact]
    public async Task An_unanswered_call_becomes_a_missed_call_in_the_chat_and_in_the_activity_feed()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        await using var liveNode = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-c");
        var call = await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }));
        var callId = call.GetProperty("id").GetGuid();
        var started = call.GetProperty("startedAt").GetDateTimeOffset();

        await SweepAsync(started.AddSeconds(29));
        (await DataAsync(await bob.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("state").GetInt32().Should().Be((int)CallState.Ringing);

        await SweepAsync(started.AddSeconds(31));
        var ended = await DataAsync(await bob.Client.GetAsync($"/api/v1/calls/{callId}"));
        ended.GetProperty("state").GetInt32().Should().Be((int)CallState.Ended);
        ended.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == bob.Id)
            .GetProperty("response").GetInt32().Should().Be((int)CallResponse.Missed);
        (await CallMessagesAsync(bob, chat)).Select(m => m.GetProperty("event").GetProperty("type").GetString()).Should().Equal("call.missed");

        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.ActivityItems.IgnoreQueryFilters().CountAsync(a => a.UserId == bob.Id && a.Kind == ActivityKind.MissedCall && a.ConversationId == chat)).Should().Be(1);
            (await db.ActivityItems.IgnoreQueryFilters().CountAsync(a => a.UserId == alice.Id && a.Kind == ActivityKind.MissedCall)).Should().Be(0);
        }

        // And Bob's feed shows it (BUG-082: entries without a message were hidden).
        (await DataAsync(await bob.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Should().Contain(e => e.GetProperty("kind").GetInt32() == (int)ActivityKind.MissedCall);

        // Sweeping again changes nothing (a call ends once).
        await SweepAsync(started.AddSeconds(60));
        (await CallMessagesAsync(bob, chat)).Should().ContainSingle();
        (await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Call history (T-138): Bob sees a missed incoming call from Alice; Alice an outgoing one.
        var bobs = (await DataAsync(await bob.Client.GetAsync("/api/v1/calls"))).EnumerateArray().ToList();
        bobs.Should().ContainSingle();
        bobs[0].GetProperty("outgoing").GetBoolean().Should().BeFalse();
        bobs[0].GetProperty("myResponse").GetInt32().Should().Be((int)CallResponse.Missed);
        bobs[0].GetProperty("others").EnumerateArray().Single().GetProperty("displayName").GetString().Should().Be("Alice");
        var alices = (await DataAsync(await alice.Client.GetAsync("/api/v1/calls"))).EnumerateArray().Single();
        alices.GetProperty("outgoing").GetBoolean().Should().BeTrue();
        alices.GetProperty("durationSeconds").ValueKind.Should().Be(JsonValueKind.Null, "never answered");

        // "Remove from view" (T-788): gone from Bob's history only; not for someone who was not in the call.
        var removed = bobs[0].GetProperty("callId").GetGuid();
        var stranger = await PersonAsync(alice.User.Tenant, "Stranger");
        (await stranger.Client.DeleteAsync($"/api/v1/calls/{removed}/history")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await bob.Client.DeleteAsync($"/api/v1/calls/{removed}/history")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DataAsync(await bob.Client.GetAsync("/api/v1/calls"))).GetArrayLength().Should().Be(0);
        (await DataAsync(await alice.Client.GetAsync("/api/v1/calls"))).GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task The_line_of_a_finished_call_is_unread_only_for_those_who_were_not_in_it_or_had_more_to_read()
    {
        // BUG-325: hanging up left the chat bold with a dot for the other one, who had just been in the call.
        var (alice, bob, chat) = await DirectChatAsync();
        await using var liveNode = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-unread");
        async Task CallAndHangUpAsync(bool answered)
        {
            var call = (await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
            await DataAsync(await alice.Client.PostAsync($"/api/v1/calls/{call}/ticket", null));
            if (answered)
            {
                await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{call}/ticket", null));
                await NodeUpAsync("node-unread", (call, 2));
            }

            await DataAsync(await alice.Client.PostAsync($"/api/v1/calls/{call}/hang-up", null));
        }

        async Task<int> UnreadAsync(Person person) => (await DataAsync(await person.Client.GetAsync("/api/v1/chats"))).EnumerateArray()
            .Single(c => c.GetProperty("id").GetGuid() == chat).GetProperty("unreadCount").GetInt32();

        await CallAndHangUpAsync(answered: true);
        (await UnreadAsync(bob)).Should().Be(0, "Bob was in the call");
        await CallAndHangUpAsync(answered: false);
        (await UnreadAsync(bob)).Should().Be(1, "a missed call is news to Bob");
        await CallAndHangUpAsync(answered: true);
        (await UnreadAsync(bob)).Should().Be(2, "what he had not read before the call stays unread");
    }

    [Fact]
    public async Task Hanging_up_stops_the_ringing_and_ends_a_one_to_one_call_for_both_but_not_a_group_call()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        await using var liveNode = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-h");
        async Task<Guid> CallAsync() => (await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        async Task<CallState> HangUpAsync(HttpClient client, Guid call) =>
            (CallState)(await DataAsync(await client.PostAsync($"/api/v1/calls/{call}/hang-up", null))).GetProperty("state").GetInt32();

        // Alice gives up before Bob answers: his phone stops ringing at once and he has a missed call.
        var first = await CallAsync();
        await DataAsync(await alice.Client.PostAsync($"/api/v1/calls/{first}/ticket", null));
        (await HangUpAsync(bob.Client, first)).Should().Be(CallState.Ringing, "only the caller can give up; Bob declines");
        (await HangUpAsync(alice.Client, first)).Should().Be(CallState.Ended);

        // Answered: over for both when either hangs up, unless one of them is in on a second device.
        var second = await CallAsync();
        second.Should().NotBe(first);
        await DataAsync(await alice.Client.PostAsync($"/api/v1/calls/{second}/ticket", null));
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{second}/ticket", null));
        await NodeUpAsync("node-h", (second, 3));
        (await HangUpAsync(bob.Client, second)).Should().Be(CallState.Active);
        await NodeUpAsync("node-h", (second, 2));
        (await HangUpAsync(bob.Client, second)).Should().Be(CallState.Ended);
        (await HangUpAsync(alice.Client, second)).Should().Be(CallState.Ended, "hanging up twice changes nothing");
        (await CallMessagesAsync(bob, chat)).Select(m => m.GetProperty("event").GetProperty("type").GetString()).Should().Equal("call.missed", "call.ended");
    }

    [Fact]
    public async Task Declining_a_one_to_one_call_ends_it_and_an_answered_call_ends_after_being_empty_for_30_seconds()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        await using var liveNode = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-d");
        var first = (await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        (await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{first}/decline", null))).GetProperty("state").GetInt32().Should().Be((int)CallState.Ended);

        var second = (await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        second.Should().NotBe(first);
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{second}/ticket", null));
        var answered = (await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{second}"))).GetProperty("answeredAt").GetDateTimeOffset();

        // The node reports two people: the call stays up long after 30 s.
        await NodeUpAsync("node-d", (second, 2));
        await SweepAsync(answered.AddMinutes(5));
        (await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{second}"))).GetProperty("state").GetInt32().Should().Be((int)CallState.Active);

        // Nobody left (the report expired); 30 s later the call ends.
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await valkey.GetDatabase().KeyDeleteAsync(MediaNodes.CallKey(second, "node-d"));
        }

        var (scope, db) = stack.Db();
        await using (scope)
        {
            var lastSeen = (await db.Calls.IgnoreQueryFilters().SingleAsync(c => c.Id == second)).LastOccupiedAt!.Value;
            await SweepAsync(lastSeen.AddSeconds(10));
            (await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{second}"))).GetProperty("state").GetInt32().Should().Be((int)CallState.Active);
            await SweepAsync(lastSeen.AddSeconds(31));
        }

        (await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{second}"))).GetProperty("state").GetInt32().Should().Be((int)CallState.Ended);
        var events = (await CallMessagesAsync(alice, chat)).Select(m => m.GetProperty("event")).ToList();
        events.Select(e => e.GetProperty("type").GetString()).Should().Equal("call.declined", "call.ended");
        int.Parse(events[1].GetProperty("title").GetString()!, System.Globalization.CultureInfo.InvariantCulture).Should().BeGreaterThan(290, "the duration in seconds");
    }
}
