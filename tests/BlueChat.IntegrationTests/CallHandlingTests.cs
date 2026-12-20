using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Forwarding, also ringing and call groups for one-on-one calls (T-528).</summary>
[Collection(StackCollection.Name)]
public sealed class CallHandlingTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    [Fact]
    public async Task A_call_is_forwarded_or_also_rings_a_contact_or_the_call_group()
    {
        var tenant = "fwd-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var cara = await PersonAsync(tenant, "Cara");
        var dan = await PersonAsync(tenant, "Dan");
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo("node-fwd", "wss://node-fwd.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
                new Dictionary<Guid, int>());
        }

        var chat = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();

        // Bob forwards his calls to Cara: she is rung for him, he is not; she answers from outside the chat.
        await SettingsAsync(bob, new() { ["callHandling"] = "forward", ["callTarget"] = "person", ["callTargetUserId"] = cara.Id });
        var call = await CallAsync(alice, chat);
        Responses(call).Should().BeEquivalentTo(new Dictionary<Guid, (int, string?)>
        {
            [alice.Id] = ((int)CallResponse.Joined, null), [bob.Id] = ((int)CallResponse.Missed, null), [cara.Id] = ((int)CallResponse.Pending, "Bob"),
        });
        await DataAsync(await cara.Client.PostAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}/ticket", null));
        await EndAsync(alice, call);
        // The history says who took it for whom (T-531): Cara's has it though she is not in the chat; Bob's says Cara answered.
        var forwarded = call.GetProperty("id").GetGuid();
        var caraRow = (await DataAsync(await cara.Client.GetAsync("/api/v1/calls"))).EnumerateArray().Single(e => e.GetProperty("callId").GetGuid() == forwarded);
        caraRow.GetProperty("onBehalfOf").GetProperty("displayName").GetString().Should().Be("Bob");
        var bobRow = (await DataAsync(await bob.Client.GetAsync("/api/v1/calls"))).EnumerateArray().Single(e => e.GetProperty("callId").GetGuid() == forwarded);
        bobRow.GetProperty("answeredBy").GetProperty("displayName").GetString().Should().Be("Cara");

        // "Also ring": Bob and Cara ring together; Bob answering stops Cara's ringing, with no missed call for her.
        await SettingsAsync(bob, new() { ["callHandling"] = "alsoRing" });
        call = await CallAsync(alice, chat);
        Responses(call)[bob.Id].Should().Be(((int)CallResponse.Pending, null));
        Responses(call)[cara.Id].Should().Be(((int)CallResponse.Pending, "Bob"));
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}/ticket", null));
        Responses(await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}")))[cara.Id].Item1.Should().Be((int)CallResponse.Declined);
        await EndAsync(alice, call);

        // With a delay (T-764, "up to 20 seconds"): only Bob rings at first; Cara is rung once it has passed, and only once.
        await SettingsAsync(bob, new() { ["alsoRingDelaySeconds"] = 10 });
        call = await CallAsync(alice, chat);
        Responses(call).Keys.Should().BeEquivalentTo([alice.Id, bob.Id]);
        var startedAt = call.GetProperty("startedAt").GetDateTimeOffset();
        foreach (var at in new[] { startedAt.AddSeconds(5), startedAt.AddSeconds(11), startedAt.AddSeconds(12) })
        {
            await using var sweep = stack.Api.Services.CreateAsyncScope();
            await sweep.ServiceProvider.GetRequiredService<CallSweep>().RunAsync(at, CancellationToken.None);
            var now = Responses(await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}")));
            if (at == startedAt.AddSeconds(5))
            {
                now.ContainsKey(cara.Id).Should().BeFalse();
            }
            else
            {
                now[cara.Id].Should().Be(((int)CallResponse.Pending, "Bob"));
                now.Count.Should().Be(3);
            }
        }

        await EndAsync(alice, call);
        await SettingsAsync(bob, new() { ["alsoRingDelaySeconds"] = 0 });

        // The call group rings only members who turned call group calls on: Dan, not Cara.
        await SettingsAsync(bob, new() { ["callTarget"] = "callGroup", ["callGroup"] = new[] { cara.Id, dan.Id } });
        await SettingsAsync(dan, new() { ["callGroupCalls"] = true });
        call = await CallAsync(alice, chat);
        Responses(call).Keys.Should().BeEquivalentTo([alice.Id, bob.Id, dan.Id]);
        Responses(call)[dan.Id].Should().Be(((int)CallResponse.Pending, "Bob"));
        await EndAsync(alice, call);

        // "In the order below" (T-765): forwarded to the group, Cara (first) rings alone; 10 seconds later she stops and Dan rings.
        await SettingsAsync(cara, new() { ["callGroupCalls"] = true });
        await SettingsAsync(bob, new() { ["callHandling"] = "forward", ["callGroupOrder"] = "inOrder" });
        call = await CallAsync(alice, chat);
        Responses(call).Keys.Should().BeEquivalentTo([alice.Id, bob.Id, cara.Id]);
        Responses(call)[cara.Id].Should().Be(((int)CallResponse.Pending, "Bob"));
        await using (var sweep = stack.Api.Services.CreateAsyncScope())
        {
            await sweep.ServiceProvider.GetRequiredService<CallSweep>().RunAsync(call.GetProperty("startedAt").GetDateTimeOffset().AddSeconds(11), CancellationToken.None);
        }

        var turned = Responses(await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}")));
        (turned[cara.Id].Item1, turned[dan.Id]).Should().Be(((int)CallResponse.Missed, ((int)CallResponse.Pending, "Bob")));
        await EndAsync(alice, call);
        await SettingsAsync(bob, new() { ["callHandling"] = "alsoRing", ["callGroupOrder"] = "everyone" });
        await SettingsAsync(cara, new() { ["callGroupCalls"] = false });

        // Each member sets how each call group notifies them (T-767): Dan sees he is in Bob's; muted, he is not rung; a banner rings him
        // for Bob (the app shows it without ringing).
        (await DataAsync(await dan.Client.GetAsync("/api/v1/me/call-group-memberships"))).EnumerateArray().Select(m => m.GetProperty("displayName").GetString())
            .Should().Equal("Bob");
        await SettingsAsync(dan, new() { ["callGroupNotifications"] = new Dictionary<Guid, string> { [bob.Id] = "mute" } });
        call = await CallAsync(alice, chat);
        Responses(call).Keys.Should().BeEquivalentTo([alice.Id, bob.Id]);
        await EndAsync(alice, call);
        await SettingsAsync(dan, new() { ["callGroupNotifications"] = new Dictionary<Guid, string> { [bob.Id] = "banner" } });
        call = await CallAsync(alice, chat);
        call.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == dan.Id).GetProperty("onBehalfOf").GetGuid().Should().Be(bob.Id);
        await EndAsync(alice, call);
        await SettingsAsync(dan, new() { ["callGroupNotifications"] = new Dictionary<Guid, string>() });
        // "You can only use InOrder, if the call group has 5 or less members."
        (await bob.Client.PutAsJsonAsync("/api/v1/me/settings", await MergedAsync(bob, new()
        {
            ["callGroupOrder"] = "inOrder", ["callGroup"] = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray(),
        }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // "If unanswered" to a contact after 5 seconds (T-766): Bob rings alone; then he has missed it and Dan rings for him, 30 seconds more.
        await SettingsAsync(bob, new() { ["callHandling"] = "ring", ["ringSeconds"] = 5, ["unansweredTarget"] = "person", ["unansweredTargetUserId"] = dan.Id });
        call = await CallAsync(alice, chat);
        Responses(call).Keys.Should().BeEquivalentTo([alice.Id, bob.Id]);
        var unansweredAt = call.GetProperty("startedAt").GetDateTimeOffset();
        foreach (var at in new[] { 6, 20 })
        {
            await using var sweep = stack.Api.Services.CreateAsyncScope();
            await sweep.ServiceProvider.GetRequiredService<CallSweep>().RunAsync(unansweredAt.AddSeconds(at), CancellationToken.None);
        }

        var redirected = await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}"));
        redirected.GetProperty("state").GetInt32().Should().Be((int)CallState.Ringing);
        (Responses(redirected)[bob.Id].Item1, Responses(redirected)[dan.Id]).Should().Be(((int)CallResponse.Missed, ((int)CallResponse.Pending, "Bob")));
        await using (var sweep = stack.Api.Services.CreateAsyncScope())
        {
            await sweep.ServiceProvider.GetRequiredService<CallSweep>().RunAsync(unansweredAt.AddSeconds(36), CancellationToken.None);
        }

        (await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}"))).GetProperty("state").GetInt32().Should().Be((int)CallState.Ended);
        (await alice.Client.GetAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}/voicemail")).StatusCode.Should().NotBe(HttpStatusCode.OK, "it went to Dan, not voicemail");
        await SettingsAsync(bob, new() { ["callHandling"] = "alsoRing", ["ringSeconds"] = 30, ["unansweredTarget"] = "voicemail" });

        // Forwarding to my delegates (T-529) rings them without their opting in: Cara.
        await SettingsAsync(bob, new() { ["callTarget"] = "delegates", ["delegates"] = new[] { cara.Id } });
        // Cara hears she was made Bob's delegate, once, and sees whom she takes calls for (T-530).
        (await DataAsync(await cara.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Count(e => e.GetProperty("kind").GetInt32() == (int)ActivityKind.AddedAsDelegate && e.GetProperty("actorName").GetString() == "Bob").Should().Be(1);
        (await DataAsync(await cara.Client.GetAsync("/api/v1/me/delegators"))).EnumerateArray().Select(d => d.GetProperty("displayName").GetString())
            .Should().Equal("Bob");
        (await DataAsync(await dan.Client.GetAsync("/api/v1/me/delegators"))).GetArrayLength().Should().Be(0);
        call = await CallAsync(alice, chat);
        Responses(call).Keys.Should().BeEquivalentTo([alice.Id, bob.Id, cara.Id]);
        Responses(call)[cara.Id].Should().Be(((int)CallResponse.Pending, "Bob"));
        // Bob answers: Cara, his delegate, sees he is on a call and with whom (T-532).
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}/ticket", null));
        (await DataAsync(await cara.Client.GetAsync("/api/v1/me/delegators")))[0].GetProperty("onCallWith").EnumerateArray()
            .Select(p => p.GetProperty("displayName").GetString()).Should().Equal("Alice");
        // Bob locks the call: Cara cannot join it; unlocked, she joins as his delegate and gets a ticket (T-533). Dan, nobody's delegate, cannot.
        var callId = call.GetProperty("id").GetGuid();
        (await cara.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/delegates-locked", new { locked = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await DataAsync(await bob.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/delegates-locked", new { locked = true }))).GetProperty("delegatesLocked")
            .GetBoolean().Should().BeTrue();
        (await DataAsync(await cara.Client.GetAsync("/api/v1/me/delegators")))[0].GetProperty("callLocked").GetBoolean().Should().BeTrue();
        var locked = await cara.Client.PostAsync($"/api/v1/calls/{callId}/delegate-join", null);
        locked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await locked.Content.ReadAsStringAsync()).Should().Contain("call_locked");
        await DataAsync(await bob.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/delegates-locked", new { locked = false }));
        (await dan.Client.PostAsync($"/api/v1/calls/{callId}/delegate-join", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        // Bob asks for a tone when his delegates join (T-534): the call says so once a delegate is in it.
        await SettingsAsync(bob, new() { ["announceDelegateJoins"] = true });
        (await DataAsync(await cara.Client.PostAsync($"/api/v1/calls/{callId}/delegate-join", null))).GetProperty("announceDelegates").GetBoolean().Should().BeTrue();
        await DataAsync(await cara.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        Responses(await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{callId}")))[cara.Id].Should().Be(((int)CallResponse.Joined, "Bob"));
        await EndAsync(alice, call);
        (await DataAsync(await cara.Client.GetAsync("/api/v1/me/delegators")))[0].GetProperty("onCallWith").ValueKind.Should().Be(JsonValueKind.Null);

        // Bob lets Cara manage his call and delegate settings (T-540): she reads and changes them; Dan, not allowed, cannot.
        // Only delegates may manage, and only call settings change: his other settings stay.
        (await bob.Client.PutAsJsonAsync("/api/v1/me/settings", await MergedAsync(bob, new() { ["delegatesWhoManage"] = new[] { dan.Id } })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await SettingsAsync(bob, new() { ["delegatesWhoManage"] = new[] { cara.Id }, ["keyboardUnmute"] = true });
        (await DataAsync(await cara.Client.GetAsync("/api/v1/me/delegators")))[0].GetProperty("canManage").GetBoolean().Should().BeTrue();
        (await dan.Client.GetAsync($"/api/v1/me/delegators/{bob.Id}/call-settings")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var his = await DataAsync(await cara.Client.GetAsync($"/api/v1/me/delegators/{bob.Id}/call-settings"));
        his.GetProperty("callTarget").GetString().Should().Be("delegates");
        var edited = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(his.GetRawText())!;
        edited["callHandling"] = JsonSerializer.SerializeToElement("alsoRing");
        edited["delegates"] = JsonSerializer.SerializeToElement(new[] { cara.Id, dan.Id });
        (await DataAsync(await cara.Client.PutAsJsonAsync($"/api/v1/me/delegators/{bob.Id}/call-settings", edited))).GetProperty("delegates").GetArrayLength()
            .Should().Be(2);
        var bobs = await DataAsync(await bob.Client.GetAsync("/api/v1/me/settings"));
        bobs.GetProperty("callHandling").GetString().Should().Be("alsoRing");
        bobs.GetProperty("keyboardUnmute").GetBoolean().Should().BeTrue();
        // Dan hears he was made Bob's delegate, from Bob.
        (await DataAsync(await dan.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Any(e => e.GetProperty("kind").GetInt32() == (int)ActivityKind.AddedAsDelegate && e.GetProperty("actorName").GetString() == "Bob").Should().BeTrue();
        await SettingsAsync(bob, new() { ["delegates"] = new[] { cara.Id }, ["delegatesWhoManage"] = Array.Empty<Guid>() });

        // Cara calls Dan on Bob's behalf (T-539): the call is in Bob and Dan's chat, rings Dan, and Cara is in it for Bob.
        // Dan, nobody's delegate, cannot call for Bob; nor can Cara call for someone who did not make her a delegate.
        (await dan.Client.PostAsJsonAsync("/api/v1/calls/on-behalf", new { delegatorId = bob.Id, userId = alice.Id, video = false }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await cara.Client.PostAsJsonAsync("/api/v1/calls/on-behalf", new { delegatorId = alice.Id, userId = dan.Id, video = false }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        var placed = await DataAsync(await cara.Client.PostAsJsonAsync("/api/v1/calls/on-behalf", new { delegatorId = bob.Id, userId = dan.Id, video = false }));
        placed.GetProperty("startedBy").GetGuid().Should().Be(bob.Id);
        Responses(placed)[dan.Id].Item1.Should().Be((int)CallResponse.Pending);
        Responses(placed)[cara.Id].Should().Be(((int)CallResponse.Pending, "Bob"));
        await DataAsync(await cara.Client.PostAsync($"/api/v1/calls/{placed.GetProperty("id").GetGuid()}/ticket", null));
        var bobDan = (await DataAsync(await bob.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = dan.Id }))).GetProperty("id").GetGuid();
        placed.GetProperty("conversationId").GetGuid().Should().Be(bobDan);
        // A second call while that one goes on is refused.
        (await cara.Client.PostAsJsonAsync("/api/v1/calls/on-behalf", new { delegatorId = bob.Id, userId = dan.Id, video = false }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Bob puts the call on hold and Cara resumes it for him (T-541): she comes in for Bob, whose own leg ends. Not while it is not
        // held, not while it is locked, never for someone who is not a delegate.
        var placedId = placed.GetProperty("id").GetGuid();
        (await cara.Client.PostAsync($"/api/v1/calls/{placedId}/delegate-resume", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await bob.Client.PutAsJsonAsync($"/api/v1/calls/{placedId}/hold", new { on = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DataAsync(await cara.Client.GetAsync("/api/v1/me/delegators")))[0].GetProperty("onHold").GetBoolean().Should().BeTrue();
        (await dan.Client.PostAsync($"/api/v1/calls/{placedId}/delegate-resume", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await DataAsync(await bob.Client.PutAsJsonAsync($"/api/v1/calls/{placedId}/delegates-locked", new { locked = true }));
        (await cara.Client.PostAsync($"/api/v1/calls/{placedId}/delegate-resume", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await DataAsync(await bob.Client.PutAsJsonAsync($"/api/v1/calls/{placedId}/delegates-locked", new { locked = false }));
        // Without "Pick up held calls" (T-545) Cara cannot resume it, and her list says so.
        await SettingsAsync(bob, new() { ["delegatesWithoutHeldPickUp"] = new[] { cara.Id } });
        (await DataAsync(await cara.Client.GetAsync("/api/v1/me/delegators")))[0].GetProperty("canPickUpHeld").GetBoolean().Should().BeFalse();
        (await cara.Client.PostAsync($"/api/v1/calls/{placedId}/delegate-resume", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await SettingsAsync(bob, new() { ["delegatesWithoutHeldPickUp"] = Array.Empty<Guid>() });
        var resumed = await DataAsync(await cara.Client.PostAsync($"/api/v1/calls/{placedId}/delegate-resume", null));
        resumed.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == bob.Id)
            .GetProperty("handedOverToName").GetString().Should().Be("Cara");
        (await DataAsync(await cara.Client.GetAsync("/api/v1/me/delegators")))[0].GetProperty("onCallWith").ValueKind.Should().Be(JsonValueKind.Null);

        // Cara, now in it for Bob, holds it; Bob sees that and resumes it himself (T-546), and Cara's leg ends.
        await DataAsync(await cara.Client.PostAsync($"/api/v1/calls/{placedId}/ticket", null));
        await DataAsync(await dan.Client.PostAsync($"/api/v1/calls/{placedId}/ticket", null));
        (await DataAsync(await bob.Client.GetAsync("/api/v1/calls/held-for-me"))).GetArrayLength().Should().Be(0);
        (await cara.Client.PutAsJsonAsync($"/api/v1/calls/{placedId}/hold", new { on = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        var heldForBob = await DataAsync(await bob.Client.GetAsync("/api/v1/calls/held-for-me"));
        heldForBob[0].GetProperty("delegateName").GetString().Should().Be("Cara");
        heldForBob[0].GetProperty("others").EnumerateArray().Select(p => p.GetProperty("displayName").GetString()).Should().Equal("Dan");
        (await DataAsync(await dan.Client.GetAsync("/api/v1/calls/held-for-me"))).GetArrayLength().Should().Be(0);
        var back = await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{placedId}/delegate-resume", null));
        back.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == cara.Id)
            .GetProperty("handedOverToName").GetString().Should().Be("Bob");
        Responses(back)[bob.Id].Item1.Should().Be((int)CallResponse.Pending);
        (await DataAsync(await bob.Client.GetAsync("/api/v1/calls/held-for-me"))).GetArrayLength().Should().Be(0);
        await EndAsync(bob, placed);
        await SettingsAsync(bob, new() { ["callTarget"] = "callGroup" });

        // Forwarding to nobody who can take it leaves the call ringing Bob; a call group of more than 25 is refused.
        await SettingsAsync(bob, new() { ["callHandling"] = "forward", ["callGroup"] = new[] { cara.Id } });
        call = await CallAsync(alice, chat);
        Responses(call).Keys.Should().BeEquivalentTo([alice.Id, bob.Id]);
        Responses(call)[bob.Id].Item1.Should().Be((int)CallResponse.Pending);
        await EndAsync(alice, call);
        var tooMany = await bob.Client.PutAsJsonAsync("/api/v1/me/settings", await MergedAsync(bob, new() { ["callGroup"] = Enumerable.Range(0, 26).Select(_ => Guid.NewGuid()) }));
        tooMany.StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_call_is_parked_picked_up_with_its_code_or_rings_again_after_five_minutes()
    {
        var tenant = "park-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var cara = await PersonAsync(tenant, "Cara");
        var chat = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var node = new MediaNodeInfo("node-park", "wss://node-park.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow);
        await MediaNodes.ReportAsync(valkey.GetDatabase(), node, new Dictionary<Guid, int>());
        var call = await CallAsync(alice, chat);
        var callId = call.GetProperty("id").GetGuid();
        // Someone is in it on the node, so the sweep keeps it going.
        await MediaNodes.ReportAsync(valkey.GetDatabase(), node with { ReportedAt = DateTimeOffset.UtcNow }, new Dictionary<Guid, int> { [callId] = 1 });

        // Ringing, not yet answered: nothing to park. Answered: Bob parks it and gets a six-digit code; Cara (not in the chat) is refused.
        (await bob.Client.PostAsync($"/api/v1/calls/{callId}/park", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var code = (await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/park", null))).GetProperty("code").GetString()!;
        code.Should().MatchRegex("^[0-9]{6}$");
        (await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("parked").GetBoolean().Should().BeTrue();
        (await cara.Client.PostAsync($"/api/v1/calls/{callId}/park", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A wrong code finds nothing; the right one lets Cara pick it up once, then join with a ticket.
        (await cara.Client.PostAsync("/api/v1/calls/parked/000000x/pick-up", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var picked = await DataAsync(await cara.Client.PostAsync($"/api/v1/calls/parked/{code}/pick-up", null));
        picked.GetProperty("parked").GetBoolean().Should().BeFalse();
        (await cara.Client.PostAsync($"/api/v1/calls/parked/{code}/pick-up", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await DataAsync(await cara.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        // Parked again and left: after five minutes it rings Bob again.
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/park", null));
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CallSweep>().RunAsync(DateTimeOffset.UtcNow.AddMinutes(6), CancellationToken.None);
        }

        var after = await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{callId}"));
        after.GetProperty("parked").GetBoolean().Should().BeFalse();
        Responses(after)[bob.Id].Item1.Should().Be((int)CallResponse.Pending);
    }

    [Fact]
    public async Task The_calling_policy_decides_whether_calls_are_forwarded_to_a_person_a_call_group_or_delegates()
    {
        // T-636: AllowCallForwardingToUser, AllowCallGroups, AllowDelegation (Set-CsTeamsCallingPolicy).
        var tenant = "fwp-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var cara = await PersonAsync(tenant, "Cara");
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo("node-fwp", "wss://node-fwp.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
                new Dictionary<Guid, int>());
        }

        var tenantId = (await DataAsync(await bob.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var policy = new Policy { Type = PolicyType.Calling, Name = "Delegates only",
                Settings = """{"allowCallForwardingToUser":false,"allowCallGroups":false}""" };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = bob.Id, Type = PolicyType.Calling });
            await db.SaveChangesAsync();
        }

        var me = await DataAsync(await bob.Client.GetAsync("/api/v1/me"));
        (me.GetProperty("callForwarding").GetBoolean(), me.GetProperty("callGroups").GetBoolean(), me.GetProperty("delegation").GetBoolean())
            .Should().Be((false, false, true));
        var chat = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();

        // Forwarding to a person: the call rings Bob alone.
        await SettingsAsync(bob, new() { ["callHandling"] = "forward", ["callTarget"] = "person", ["callTargetUserId"] = cara.Id });
        var call = await CallAsync(alice, chat);
        Responses(call).Keys.Should().BeEquivalentTo([alice.Id, bob.Id]);
        Responses(call)[bob.Id].Item1.Should().Be((int)CallResponse.Pending);
        await EndAsync(alice, call);

        // Delegates stay allowed.
        await SettingsAsync(bob, new() { ["callTarget"] = "delegates", ["delegates"] = new[] { cara.Id } });
        call = await CallAsync(alice, chat);
        Responses(call)[cara.Id].Should().Be(((int)CallResponse.Pending, "Bob"));
        await EndAsync(alice, call);
    }

    [Fact]
    public async Task Music_on_hold_follows_the_calling_policy_of_the_one_who_holds()
    {
        // T-638: MusicOnHoldEnabledType "Disabled": those held hear no music.
        var tenant = "moh-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo("node-moh", "wss://node-moh.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
                new Dictionary<Guid, int>());
        }

        var chat = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var callId = (await CallAsync(alice, chat)).GetProperty("id").GetGuid();
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        async Task<JsonElement> SilentAsync() => (await DataAsync(await bob.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("silentHold");

        // Alice holds with the default policy: music.
        (await alice.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/hold", new { on = true })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SilentAsync()).ValueKind.Should().Be(JsonValueKind.Null);

        var tenantId = (await DataAsync(await alice.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var policy = new Policy { Type = PolicyType.Calling, Name = "Silent hold", Settings = """{"musicOnHoldEnabledType":"Disabled"}""" };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = alice.Id, Type = PolicyType.Calling });
            await db.SaveChangesAsync();
        }

        (await SilentAsync()).EnumerateArray().Select(e => e.GetGuid()).Should().Equal(alice.Id);
        (await alice.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/hold", new { on = false })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SilentAsync()).ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Real_time_text_is_in_the_ticket_as_the_calling_policy_says_for_one_on_one_calls()
    {
        // T-639: RealTimeText, "on by default"; the calling policy for 1:1 calls, the meeting policy for group calls.
        var tenant = "rtt-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var cara = await PersonAsync(tenant, "Cara");
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo("node-rtt", "wss://node-rtt.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
                new Dictionary<Guid, int>());
        }

        async Task<BlueChat.Media.CallPermissions> PermissionsAsync(Person who, Guid callId)
        {
            var ticket = (await DataAsync(await who.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("ticket").GetString()!;
            var payload = ticket.Split('.')[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + ((4 - payload.Length % 4) % 4), '=');
            return (BlueChat.Media.CallPermissions)JsonDocument.Parse(Convert.FromBase64String(payload)).RootElement.GetProperty("perm").GetInt32();
        }

        var direct = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var call = (await CallAsync(alice, direct)).GetProperty("id").GetGuid();
        (await PermissionsAsync(bob, call)).Should().HaveFlag(BlueChat.Media.CallPermissions.RealTimeText);
        var tenantId = (await DataAsync(await bob.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var policy = new Policy { Type = PolicyType.Calling, Name = "No RTT in calls", Settings = """{"realTimeText":false}""" };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = bob.Id, Type = PolicyType.Calling });
            await db.SaveChangesAsync();
        }

        var other = (await DataAsync(await cara.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        call = (await CallAsync(cara, other)).GetProperty("id").GetGuid();
        (await PermissionsAsync(bob, call)).Should().NotHaveFlag(BlueChat.Media.CallPermissions.RealTimeText);

        // A group call follows the meeting policy, which still allows it.
        var group = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Three", participantIds = new[] { bob.Id, cara.Id } })))
            .GetProperty("id").GetGuid();
        call = (await CallAsync(alice, group)).GetProperty("id").GetGuid();
        (await PermissionsAsync(bob, call)).Should().HaveFlag(BlueChat.Media.CallPermissions.RealTimeText).And.HaveFlag(BlueChat.Media.CallPermissions.Annotate);

        // Annotations (T-640) follow the person's meeting policy.
        var (annotScope, annotDb) = stack.Db(tenantId);
        await using (annotScope)
        {
            var noMarks = new Policy { Type = PolicyType.Meeting, Name = "No annotations", Settings = """{"allowAnnotations":false}""" };
            annotDb.Policies.Add(noMarks);
            annotDb.PolicyAssignments.Add(new PolicyAssignment { PolicyId = noMarks.Id, UserId = cara.Id, Type = PolicyType.Meeting });
            await annotDb.SaveChangesAsync();
        }

        (await PermissionsAsync(cara, call)).Should().NotHaveFlag(BlueChat.Media.CallPermissions.Annotate).And.HaveFlag(BlueChat.Media.CallPermissions.React);
    }

    [Fact]
    public async Task A_one_on_one_call_is_transferred_to_someone_who_rings_for_the_one_who_transferred_it()
    {
        // T-779: "Transfer now".
        var tenant = "xfer-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var cara = await PersonAsync(tenant, "Cara");
        var chat = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var node = new MediaNodeInfo("node-xfer", "wss://node-xfer.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow);
        await MediaNodes.ReportAsync(valkey.GetDatabase(), node, new Dictionary<Guid, int>());
        var callId = (await CallAsync(alice, chat)).GetProperty("id").GetGuid();
        await MediaNodes.ReportAsync(valkey.GetDatabase(), node with { ReportedAt = DateTimeOffset.UtcNow }, new Dictionary<Guid, int> { [callId] = 1 });

        // Not answered yet: nothing to transfer.
        (await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/transfer", new { userId = cara.Id })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        // Not to someone already in it.
        (await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/transfer", new { userId = alice.Id })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // Call context (T-784): a summary needs a topic; only Cara reads them.
        (await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/transfer", new { userId = cara.Id, summary = "Invoice 42" })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
        var moved = await DataAsync(await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/transfer",
            new { userId = cara.Id, topic = "Billing question", summary = "Invoice 42 was charged twice." }));
        Responses(moved)[cara.Id].Should().Be(((int)CallResponse.Pending, "Bob"), "Cara rings, for Bob");
        moved.GetProperty("contextFor").GetGuid().Should().Be(cara.Id);
        var context = await DataAsync(await cara.Client.GetAsync($"/api/v1/calls/{callId}/context"));
        (context.GetProperty("topic").GetString(), context.GetProperty("summary").GetString(), context.GetProperty("fromName").GetString())
            .Should().Be(("Billing question", "Invoice 42 was charged twice.", "Bob"));
        (await alice.Client.GetAsync($"/api/v1/calls/{callId}/context")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await DataAsync(await cara.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        Responses(await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{callId}")))[cara.Id].Should().Be(((int)CallResponse.Joined, "Bob"));
        // Three in it now: not a one-on-one call to transfer any more.
        (await alice.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/transfer", new { userId = bob.Id })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // T-836: Bob's transfer history suggests Cara next time; nobody else has any.
        (await DataAsync(await bob.Client.GetAsync("/api/v1/calls/transfer-suggestions"))).EnumerateArray()
            .Select(p => p.GetProperty("displayName").GetString()).Should().Equal("Cara");
        (await DataAsync(await alice.Client.GetAsync("/api/v1/calls/transfer-suggestions"))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task A_transfer_with_ring_back_rings_the_one_who_transferred_it_when_unanswered()
    {
        // T-780: "turn on Ring back if there's no answer".
        var tenant = "ringback-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var dan = await PersonAsync(tenant, "Dan");
        var chat = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var node = new MediaNodeInfo("node-ringback", "wss://node-ringback.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow);
        await MediaNodes.ReportAsync(valkey.GetDatabase(), node, new Dictionary<Guid, int>());
        var callId = (await CallAsync(alice, chat)).GetProperty("id").GetGuid();
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/transfer", new { userId = dan.Id, ringBack = true }));

        // Dan does not answer within the ring time: he missed it, and it rings Bob again.
        var later = DateTimeOffset.UtcNow.AddSeconds(31);
        await MediaNodes.ReportAsync(valkey.GetDatabase(), node with { ReportedAt = later }, new Dictionary<Guid, int> { [callId] = 1 });
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CallSweep>().RunAsync(later, CancellationToken.None);
        }

        var responses = Responses(await DataAsync(await alice.Client.GetAsync($"/api/v1/calls/{callId}")));
        responses[dan.Id].Item1.Should().Be((int)CallResponse.Missed);
        responses[bob.Id].Item1.Should().Be((int)CallResponse.Pending, "Bob is rung again");
    }

    [Fact]
    public async Task A_held_call_is_merged_into_the_call_I_am_in_and_its_people_move_over()
    {
        // T-786: "More actions > Call merge".
        var tenant = "merge-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var cara = await PersonAsync(tenant, "Cara");
        var withBob = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var withCara = (await DataAsync(await cara.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = alice.Id }))).GetProperty("id").GetGuid();
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var node = new MediaNodeInfo("node-merge", "wss://node-merge.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow);
        await MediaNodes.ReportAsync(valkey.GetDatabase(), node, new Dictionary<Guid, int>());
        var first = (await CallAsync(alice, withBob)).GetProperty("id").GetGuid();
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{first}/ticket", null));
        var second = (await CallAsync(cara, withCara)).GetProperty("id").GetGuid();
        await MediaNodes.ReportAsync(valkey.GetDatabase(), node with { ReportedAt = DateTimeOffset.UtcNow }, new Dictionary<Guid, int> { [first] = 2, [second] = 1 });

        // Alice is not in the second call yet: nothing to merge.
        (await alice.Client.PostAsJsonAsync($"/api/v1/calls/{first}/merge", new { callId = second })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await DataAsync(await alice.Client.PostAsync($"/api/v1/calls/{second}/ticket", null));
        // Bob is in only one of them.
        (await bob.Client.PostAsJsonAsync($"/api/v1/calls/{first}/merge", new { callId = second })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var merged = await DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/calls/{first}/merge", new { callId = second }));
        Responses(merged)[cara.Id].Should().Be(((int)CallResponse.Pending, null), "Cara is brought in");
        (await DataAsync(await cara.Client.GetAsync($"/api/v1/calls/{second}"))).GetProperty("mergedInto").GetGuid().Should().Be(first);
        await DataAsync(await cara.Client.PostAsync($"/api/v1/calls/{first}/ticket", null));
        Responses(await DataAsync(await bob.Client.GetAsync($"/api/v1/calls/{first}")))[cara.Id].Item1.Should().Be((int)CallResponse.Joined);
        (await alice.Client.PostAsJsonAsync($"/api/v1/calls/{first}/merge", new { callId = second })).StatusCode.Should().Be(HttpStatusCode.Forbidden, "once");
    }

    [Fact]
    public async Task A_one_on_one_call_is_end_to_end_encrypted_only_when_both_turned_it_on_and_then_refuses_transfer_park_and_recording()
    {
        // T-790: "Both people on the call must turn on E2EE for the technology to work."
        var tenant = "e2ee-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var cara = await PersonAsync(tenant, "Cara");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Calling, name = "Global",
            settings = new { callingEndtoEndEncryptionEnabledType = "DisabledUserOverride" } }));
        (await DataAsync(await alice.Client.GetAsync("/api/v1/me"))).GetProperty("endToEndCalls").GetBoolean().Should().BeTrue();
        var chat = (await DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var node = new MediaNodeInfo("node-e2ee", "wss://node-e2ee.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow);
        await MediaNodes.ReportAsync(valkey.GetDatabase(), node, new Dictionary<Guid, int>());

        (await alice.Client.PutAsJsonAsync("/api/v1/me/settings", await MergedAsync(alice, new() { ["endToEndEncryptedCalls"] = true }))).EnsureSuccessStatusCode();
        var plain = await CallAsync(alice, chat);
        plain.GetProperty("endToEnd").GetBoolean().Should().BeFalse("Bob has not turned it on");
        (await alice.Client.PutAsJsonAsync($"/api/v1/calls/{plain.GetProperty("id").GetGuid()}/e2ee", new { publicKey = "AAAA" })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{plain.GetProperty("id").GetGuid()}/decline", null));

        (await bob.Client.PutAsJsonAsync("/api/v1/me/settings", await MergedAsync(bob, new() { ["endToEndEncryptedCalls"] = true }))).EnsureSuccessStatusCode();
        var secret = await CallAsync(alice, chat);
        secret.GetProperty("endToEnd").GetBoolean().Should().BeTrue();
        var callId = secret.GetProperty("id").GetGuid();
        await MediaNodes.ReportAsync(valkey.GetDatabase(), node with { ReportedAt = DateTimeOffset.UtcNow }, new Dictionary<Guid, int> { [callId] = 1 });
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var keyed = await DataAsync(await alice.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/e2ee", new { publicKey = "BAbc+/0=" }));
        keyed.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == alice.Id).GetProperty("e2eeKey").GetString()
            .Should().Be("BAbc+/0=");
        (await alice.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/e2ee", new { publicKey = "not base64!" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        async Task RefusedAsync(HttpResponseMessage response) =>
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("call_end_to_end");
        await RefusedAsync(await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/transfer", new { userId = cara.Id }));
        await RefusedAsync(await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/participants", new { userId = cara.Id }));
        await RefusedAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/park", null));
        await RefusedAsync(await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }));
    }

    private static Dictionary<Guid, (int, string?)> Responses(JsonElement call) => call.GetProperty("participants").EnumerateArray().ToDictionary(
        p => p.GetProperty("userId").GetGuid(),
        p => (p.GetProperty("response").GetInt32(), p.TryGetProperty("onBehalfOfName", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null));

    private static async Task<JsonElement> CallAsync(Person caller, Guid chat)
    {
        var call = await DataAsync(await caller.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }));
        return await DataAsync(await caller.Client.GetAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}"));
    }

    /// <summary>Ends the call as ringing does after 30 seconds, or as everyone hanging up does once it was answered.</summary>
    private async Task EndAsync(Person caller, JsonElement call)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CallSweep>().RunAsync(call.GetProperty("startedAt").GetDateTimeOffset().AddMinutes(10), CancellationToken.None);
        (await DataAsync(await caller.Client.GetAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}"))).GetProperty("state").GetInt32().Should().Be((int)CallState.Ended);
    }

    private static async Task<Dictionary<string, JsonElement>> MergedAsync(Person person, Dictionary<string, object> change)
    {
        var mine = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await DataAsync(await person.Client.GetAsync("/api/v1/me/settings"))).GetRawText())!;
        foreach (var (key, value) in change)
        {
            mine[key] = JsonSerializer.SerializeToElement(value);
        }

        return mine;
    }

    private static async Task SettingsAsync(Person person, Dictionary<string, object> change) =>
        await DataAsync(await person.Client.PutAsJsonAsync("/api/v1/me/settings", await MergedAsync(person, change)));

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }));
        var me = await DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(client, me.GetProperty("userId").GetGuid());
    }
}
