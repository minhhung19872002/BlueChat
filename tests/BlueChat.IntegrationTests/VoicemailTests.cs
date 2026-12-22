using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Voicemail (T-760): the caller of an unanswered one-on-one call leaves a message; the person called lists, plays, marks and deletes it.</summary>
[Collection(StackCollection.Name)]
public sealed class VoicemailTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    /// <summary>The start of a WebM file, as a browser's MediaRecorder writes it, then some bytes.</summary>
    private static readonly byte[] Recording = [0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81, 0x01, 0x42, 0xF7, 0x81, 1, 2, 3, 4, 5, 6, 7, 8];

    private static async Task<HttpResponseMessage> LeaveAsync(Person caller, Guid call, int seconds = 12)
    {
        using var body = new ByteArrayContent(Recording);
        body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        return await caller.Client.PostAsync($"/api/v1/calls/{call}/voicemail?seconds={seconds}", body);
    }

    [Fact]
    public async Task A_call_transferred_to_someones_voicemail_lets_the_other_person_leave_them_a_message()
    {
        // T-781: "Transfer to their work voicemail".
        var tenant = "vmx-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cy = await PersonAsync(tenant, "Cy");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-vmx");
        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Calling, name = "Global", settings = new { } }));
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var call = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{call}/ticket", null));

        var moved = await DataAsync(await bob.Client.PostAsJsonAsync($"/api/v1/calls/{call}/transfer", new { userId = cy.Id, toVoicemail = true }));
        moved.GetProperty("voicemailFrom").GetGuid().Should().Be(ann.Id);
        moved.GetProperty("participants").EnumerateArray().Should().NotContain(p => p.GetProperty("userId").GetGuid() == cy.Id, "Cy is not rung");
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{call}/voicemail"))).GetProperty("recipientId").GetGuid().Should().Be(cy.Id);
        (await bob.Client.GetAsync($"/api/v1/calls/{call}/voicemail")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await DataAsync(await LeaveAsync(ann, call));
        var item = (await DataAsync(await cy.Client.GetAsync("/api/v1/me/voicemails")))[0];
        item.GetProperty("callerId").GetGuid().Should().Be(ann.Id);
        item.GetProperty("conversationId").GetGuid().Should().NotBe(chat, "calling back reaches Ann in Cy's own chat with her");
        (await CodeAsync(await LeaveAsync(ann, call))).Should().Be("voicemail_unavailable", "one message per call");
    }

    [Fact]
    public async Task Calls_to_someone_in_do_not_disturb_go_to_voicemail_except_from_their_priority_contacts()
    {
        // T-891: "Users receive calls in all presence states except for Do not disturb, in which case incoming calls go to voicemail."
        var tenant = "vm-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, bob, cy) = (await PersonAsync(tenant, "Ann"), await PersonAsync(tenant, "Bob"), await PersonAsync(tenant, "Cy"));
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-vm-dnd");
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var group = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Three", participantIds = new[] { bob.Id, cy.Id } })))
            .GetProperty("id").GetGuid();
        async Task<JsonElement> CallAsync(Guid where) => await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{where}/calls", new { video = false }));
        static int ResponseOf(JsonElement call, Person person) => call.GetProperty("participants").EnumerateArray()
            .Single(p => p.GetProperty("userId").GetGuid() == person.Id).GetProperty("response").GetInt32();

        // The sweep ends calls that rang long enough; one that goes to voicemail ends at the next pass.
        async Task SweepAsync(JsonElement call, int secondsLater)
        {
            await using var scope = stack.Api.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Calls.CallSweep>()
                .RunAsync(call.GetProperty("startedAt").GetDateTimeOffset().AddSeconds(secondsLater), CancellationToken.None);
            (await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}"))).GetProperty("state").GetInt32()
                .Should().Be((int)CallState.Ended);
        }

        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/presence/status", new { status = (int)PresenceAvailability.DoNotDisturb }));
        var held = await CallAsync(chat);
        ResponseOf(held, bob).Should().Be((int)CallResponse.Missed, "not rung");
        await SweepAsync(held, 5);
        await DataAsync(await LeaveAsync(ann, held.GetProperty("id").GetGuid()));
        (await DataAsync(await bob.Client.GetAsync("/api/v1/me/voicemails"))).GetArrayLength().Should().Be(1);

        // In a group call the others ring.
        var together = await CallAsync(group);
        (ResponseOf(together, bob), ResponseOf(together, cy)).Should().Be(((int)CallResponse.Missed, (int)CallResponse.Pending));
        await SweepAsync(together, 600);

        // "Even if the user is in a Do not disturb state, the user still receives calls from these people."
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/presence/priority", new { userIds = new[] { ann.Id } }));
        var rings = await CallAsync(chat);
        ResponseOf(rings, bob).Should().Be((int)CallResponse.Pending);
        await SweepAsync(rings, 600);
    }

    [Fact]
    public async Task A_caller_leaves_a_voicemail_after_a_declined_call_and_the_person_called_plays_marks_and_deletes_it()
    {
        var tenant = "vm-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cy = await PersonAsync(tenant, "Cy");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-vm");
        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Calling, name = "Global", settings = new { } }));
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        async Task<Guid> DeclinedCallAsync()
        {
            var call = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
            await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{call}/decline", null));
            return call;
        }

        // Not while it still rings; not for anyone but the caller.
        var ringing = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        (await CodeAsync(await ann.Client.GetAsync($"/api/v1/calls/{ringing}/voicemail"))).Should().Be("voicemail_unavailable");
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{ringing}/decline", null));

        // Bob records a greeting (T-761); Ann hears it before recording; Cy cannot fetch it.
        (await bob.Client.GetAsync("/api/v1/me/voicemail-greeting")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        using (var greeting = new ByteArrayContent(Recording))
        {
            await DataAsync(await bob.Client.PutAsync("/api/v1/me/voicemail-greeting", greeting));
        }

        (await (await bob.Client.GetAsync("/api/v1/me/voicemail-greeting")).Content.ReadAsByteArrayAsync()).Should().Equal(Recording);
        var heard = await ann.Client.GetAsync($"/api/v1/calls/{ringing}/voicemail/greeting");
        (heard.StatusCode, heard.Content.Headers.ContentType!.MediaType).Should().Be((HttpStatusCode.OK, "audio/webm"));
        (await cy.Client.GetAsync($"/api/v1/calls/{ringing}/voicemail/greeting")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        using (var noise = new ByteArrayContent([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]))
        {
            (await CodeAsync(await bob.Client.PutAsync("/api/v1/me/voicemail-greeting", noise))).Should().Be("voicemail_audio_invalid");
        }

        var target = await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{ringing}/voicemail"));
        target.GetProperty("greeting").GetBoolean().Should().BeTrue();
        (target.GetProperty("recipientId").GetGuid(), target.GetProperty("recipientName").GetString(), target.GetProperty("maxSeconds").GetInt32())
            .Should().Be((bob.Id, "Bob", 180));
        (await cy.Client.GetAsync($"/api/v1/calls/{ringing}/voicemail")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await bob.Client.GetAsync($"/api/v1/calls/{ringing}/voicemail")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await LeaveAsync(ann, ringing, 181)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await DataAsync(await LeaveAsync(ann, ringing));
        (await CodeAsync(await LeaveAsync(ann, ringing))).Should().Be("voicemail_unavailable", "one message per call");

        // Bob's list: the caller, the length, when, unread; he plays it, marks it read, then deletes it.
        var list = await DataAsync(await bob.Client.GetAsync("/api/v1/me/voicemails"));
        list.GetArrayLength().Should().Be(1);
        var item = list[0];
        (item.GetProperty("callerId").GetGuid(), item.GetProperty("callerName").GetString(), item.GetProperty("durationSeconds").GetInt32(),
            item.GetProperty("conversationId").GetGuid(), item.GetProperty("read").GetBoolean()).Should().Be((ann.Id, "Ann", 12, chat, false));
        var id = item.GetProperty("id").GetGuid();
        (await DataAsync(await ann.Client.GetAsync("/api/v1/me/voicemails"))).GetArrayLength().Should().Be(0);
        (await ann.Client.GetAsync($"/api/v1/me/voicemails/{id}/audio")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var audio = await bob.Client.GetAsync($"/api/v1/me/voicemails/{id}/audio");
        audio.Content.Headers.ContentType!.MediaType.Should().Be("audio/webm");
        (await audio.Content.ReadAsByteArrayAsync()).Should().Equal(Recording);
        await DataAsync(await bob.Client.PutAsJsonAsync($"/api/v1/me/voicemails/{id}/read", new { read = true }));
        (await DataAsync(await bob.Client.GetAsync("/api/v1/me/voicemails")))[0].GetProperty("read").GetBoolean().Should().BeTrue();
        await DataAsync(await bob.Client.DeleteAsync($"/api/v1/me/voicemails/{id}"));
        await DataAsync(await bob.Client.DeleteAsync("/api/v1/me/voicemail-greeting"));
        (await bob.Client.GetAsync("/api/v1/me/voicemail-greeting")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await DataAsync(await bob.Client.GetAsync("/api/v1/me/voicemails"))).GetArrayLength().Should().Be(0);

        // Bob turns voicemail off in his settings: no message; his calling policy can turn it off, or on whatever he set.
        var mine = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await bob.Client.GetAsync("/api/v1/me/settings"))).GetRawText())!.AsObject();
        mine["voicemail"].Should().NotBeNull();
        mine["voicemail"] = false;
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));
        var off = await DeclinedCallAsync();
        (await CodeAsync(await ann.Client.GetAsync($"/api/v1/calls/{off}/voicemail"))).Should().Be("voicemail_unavailable");
        var always = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Calling, name = "Voicemail", settings = new { allowVoicemail = "AlwaysEnabled" } }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{always}/assignments", new { userIds = new[] { bob.Id } }));
        await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{off}/voicemail"));
        mine["voicemail"] = true;
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));
        await DataAsync(await admin.Client.PutAsJsonAsync($"/api/v1/admin/policies/{always}",
            new { type = (int)PolicyType.Calling, name = "Voicemail", settings = new { allowVoicemail = "AlwaysDisabled" } }));
        (await CodeAsync(await ann.Client.GetAsync($"/api/v1/calls/{await DeclinedCallAsync()}/voicemail"))).Should().Be("voicemail_unavailable");
    }

    [Fact]
    public async Task A_one_on_one_call_rings_as_long_as_the_person_called_set_then_goes_to_voicemail()
    {
        // T-762: "Ring for this many seconds before redirecting" (Microsoft Learn "Configure call forwarding and delegation settings").
        var tenant = "ring-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cy = await PersonAsync(tenant, "Cy");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-ring");
        var mine = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await bob.Client.GetAsync("/api/v1/me/settings"))).GetRawText())!.AsObject();
        mine["ringSeconds"]!.GetValue<int>().Should().Be(30);
        mine["ringSeconds"] = 25;
        (await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        mine["ringSeconds"] = 10;
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));

        var toBob = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var toCy = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = cy.Id }))).GetProperty("id").GetGuid();
        var bobCall = await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{toBob}/calls", new { video = false }));
        var cyCall = await DataAsync(await cy.Client.PostAsJsonAsync($"/api/v1/chats/{toCy}/calls", new { video = false }));
        var at = new[] { bobCall, cyCall }.Max(c => c.GetProperty("startedAt").GetDateTimeOffset()).AddSeconds(15);
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CallSweep>().RunAsync(at, CancellationToken.None);
        }

        var state = async (JsonElement call) => (CallState)(await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}")))
            .GetProperty("state").GetInt32();
        (await state(bobCall)).Should().Be(CallState.Ended, "Bob's calls ring 10 seconds");
        (await state(cyCall)).Should().Be(CallState.Ringing, "Cy's ring the usual 30");
        await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{bobCall.GetProperty("id").GetGuid()}/voicemail"));
    }

    [Fact]
    public async Task Forward_to_voicemail_sends_calls_straight_to_voicemail_unless_the_policy_turns_voicemail_off()
    {
        // T-763: "Forward to voicemail: All calls are being forwarded to voicemail."
        var tenant = "fwvm-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-fwvm");
        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Calling, name = "Global", settings = new { } }));
        var mine = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await bob.Client.GetAsync("/api/v1/me/settings"))).GetRawText())!.AsObject();
        mine["callHandling"] = "forward";
        mine["callTarget"] = "voicemail";
        mine["voicemail"] = false;
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));
        (await DataAsync(await bob.Client.GetAsync("/api/v1/me"))).GetProperty("voicemailAllowed").GetBoolean().Should().BeTrue();

        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var call = await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }));
        var id = call.GetProperty("id").GetGuid();
        call.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == bob.Id).GetProperty("response").GetInt32()
            .Should().Be((int)CallResponse.Missed, "Bob is not rung");
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CallSweep>().RunAsync(call.GetProperty("startedAt").GetDateTimeOffset().AddSeconds(1), CancellationToken.None);
        }

        (await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{id}"))).GetProperty("state").GetInt32().Should().Be((int)CallState.Ended);
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{id}/voicemail"))).GetProperty("greetingText").ValueKind.Should().Be(JsonValueKind.Null);
        // The default greeting's language (T-848): the organisation's until Bob picks one; an unknown one is refused.
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{id}/voicemail"))).GetProperty("greetingLanguage").GetString().Should().NotBeNullOrEmpty();
        mine["greetingLanguage"] = "xx";
        (await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        mine["greetingLanguage"] = "vi";
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{id}/voicemail"))).GetProperty("greetingLanguage").GetString().Should().Be("vi");

        // Call answer rules (T-849): a transfer names the person; "greeting then end" and "end without greeting" take no message.
        var target = async () => await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{id}/voicemail"));
        (await target()).GetProperty("answerRule").GetString().Should().Be("record");
        mine["voicemailAnswerRule"] = "recordOrTransfer";
        mine["voicemailTransferUserId"] = admin.Id.ToString();
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));
        var offered = await target();
        offered.GetProperty("answerRule").GetString().Should().Be("recordOrTransfer");
        offered.GetProperty("transferToId").GetGuid().Should().Be(admin.Id);
        offered.GetProperty("transferToName").GetString().Should().Be("Admin");
        mine["voicemailTransferUserId"] = null;
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));
        (await target()).GetProperty("answerRule").GetString().Should().Be("record", "nobody to transfer to");
        mine["voicemailAnswerRule"] = "greetingThenEnd";
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));
        (await target()).GetProperty("answerRule").GetString().Should().Be("greetingThenEnd");
        (await CodeAsync(await LeaveAsync(ann, id))).Should().Be("voicemail_unavailable");
        mine["voicemailAnswerRule"] = "endWithoutGreeting";
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));
        (await ann.Client.GetAsync($"/api/v1/calls/{id}/voicemail")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        mine["voicemailAnswerRule"] = "sometimes";
        (await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        mine["voicemailAnswerRule"] = "record";
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));

        // Typed greetings (T-772): read aloud when nothing is recorded; the out-of-office one while Bob is out of office.
        mine["voicemailGreetingText"] = "Bob here, leave a message.";
        mine["outOfOfficeGreetingText"] = "Bob is away until Monday.";
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{id}/voicemail"))).GetProperty("greetingText").GetString().Should().Be("Bob here, leave a message.");
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/presence/out-of-office",
            new { start = DateTimeOffset.UtcNow.AddHours(-1), end = DateTimeOffset.UtcNow.AddDays(2), message = "Away" }));
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{id}/voicemail"))).GetProperty("greetingText").GetString().Should().Be("Bob is away until Monday.");
        mine["outOfOfficeGreeting"] = "never";
        mine["voicemailGreetingText"] = new string('x', 501);
        (await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        mine["voicemailGreetingText"] = "Bob here, leave a message.";
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/calls/{id}/voicemail"))).GetProperty("greetingText").GetString().Should().Be("Bob here, leave a message.");

        // Voicemail turned off by the policy: the call rings Bob as usual.
        var off = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Calling, name = "No voicemail", settings = new { allowVoicemail = "AlwaysDisabled" } }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{off}/assignments", new { userIds = new[] { bob.Id } }));
        (await DataAsync(await bob.Client.GetAsync("/api/v1/me"))).GetProperty("voicemailAllowed").GetBoolean().Should().BeFalse();
        var rings = await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }));
        rings.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == bob.Id).GetProperty("response").GetInt32()
            .Should().Be((int)CallResponse.Pending);
    }
}
