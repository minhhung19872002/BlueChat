using System.Net;
using System.Net.Http.Json;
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

/// <summary>A meeting's room applies its options (spec §9.3, T-148, T-151 lobby, T-152 roles).</summary>
[Collection(StackCollection.Name)]
public sealed class MeetingRoomTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private async Task NodeUpAsync(string id)
    {
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo(id, $"wss://{id}.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
            new Dictionary<Guid, int>());
    }

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    private static CallPermissions Permissions(JsonElement ticket) => (CallPermissions)ticket.GetProperty("permissions").GetInt32();

    private static CallRole Role(JsonElement ticket) => (CallRole)ticket.GetProperty("role").GetInt32();

    private static CallResponse ResponseOf(JsonElement call, Guid userId) => (CallResponse)call.GetProperty("participants").EnumerateArray()
        .Single(p => p.GetProperty("userId").GetGuid() == userId).GetProperty("response").GetInt32();

    [Fact]
    public async Task Without_raised_hands_allowed_attendees_get_no_hand_and_organisers_and_presenters_keep_theirs()
    {
        // T-704: "In Participation, turn the Allow raise hands toggle off."
        var tenant = "hand-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-hands");
        var created = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Review", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = binh.Id, required = true } },
        }))).GetProperty("meeting");
        var (id, chat) = (created.GetProperty("id").GetGuid(), created.GetProperty("conversationId").GetGuid());
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("raiseHands").GetBoolean().Should().BeTrue("on by default");
        object Options(bool raiseHands) => new
        {
            lobbyBypass = "Organization", presenters = "Specific", presenterIds = new[] { an.Id }, attendeeMic = true, attendeeCamera = true, chat = "On",
            reactions = true, raiseHands, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
        };
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options(false)));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("raiseHands").GetBoolean().Should().BeFalse();
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        Permissions(await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().NotHaveFlag(CallPermissions.NoHand);
        Permissions(await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().NotHaveFlag(CallPermissions.NoHand, "a presenter");
        Permissions(await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().HaveFlag(CallPermissions.Spotlight, "presenters spotlight (T-720)");
        Permissions(await DataAsync(await binh.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().NotHaveFlag(CallPermissions.Spotlight);
        Permissions(await DataAsync(await binh.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().HaveFlag(CallPermissions.NoHand);

        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options(true)));
        Permissions(await DataAsync(await binh.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().NotHaveFlag(CallPermissions.NoHand);
    }

    [Fact]
    public async Task Organisers_and_presenters_run_a_timer_on_the_stage_that_everyone_sees()
    {
        // T-746: a timer on the meeting stage, started, paused, resumed, reset and stopped.
        var tenant = "tmr-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-timer");
        var created = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Standup", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = binh.Id, required = true } },
        }))).GetProperty("meeting");
        var (id, chat) = (created.GetProperty("id").GetGuid(), created.GetProperty("conversationId").GetGuid());
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Organization", presenters = "Specific", presenterIds = new[] { an.Id }, attendeeMic = true, attendeeCamera = true, chat = "On",
            reactions = true, raiseHands = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
        }));
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await binh.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        // An attendee may not; the presenter starts five minutes, which everyone sees.
        var refused = await binh.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/timer", new { action = 0, seconds = 300 });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/timer", new { action = 0, seconds = 5 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var timer = (await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/timer", new { action = 0, seconds = 300 }))).GetProperty("timer");
        timer.GetProperty("seconds").GetInt32().Should().Be(300);
        timer.GetProperty("endsAt").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow.AddMinutes(5), TimeSpan.FromSeconds(30));
        (await DataAsync(await binh.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("timer").GetProperty("seconds").GetInt32().Should().Be(300);

        // Paused it keeps what is left; resumed it runs again; reset is back to five minutes, paused; stopped it goes.
        timer = (await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/timer", new { action = 1 }))).GetProperty("timer");
        timer.GetProperty("endsAt").ValueKind.Should().Be(JsonValueKind.Null);
        timer.GetProperty("remainingSeconds").GetInt32().Should().BeInRange(270, 300);
        (await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/timer", new { action = 1 })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        timer = (await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/timer", new { action = 2 }))).GetProperty("timer");
        timer.GetProperty("endsAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        timer = (await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/timer", new { action = 3 }))).GetProperty("timer");
        timer.GetProperty("remainingSeconds").GetInt32().Should().Be(300);
        (await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/timer", new { action = 4 }))).GetProperty("timer").ValueKind
            .Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Past_capacity_attendees_join_view_only_presenters_keep_their_room_and_without_the_policy_nobody_more_gets_in()
    {
        // T-719 (Learn "View-only meeting experience", updated 2026-09-03, read 2026-12-16).
        var tenant = "full-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var cuong = await PersonAsync(tenant, "Cuong");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-full");
        var response = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "All hands", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = binh.Id, required = true }, new { userId = cuong.Id, required = true } },
        }));
        var created = response.GetProperty("meeting");
        var (id, chat) = (created.GetProperty("id").GetGuid(), created.GetProperty("conversationId").GetGuid());
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Organization", presenters = "Specific", presenterIds = new[] { an.Id }, attendeeMic = true, attendeeCamera = true, chat = "On",
            reactions = true, raiseHands = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
        }));
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        // The organiser and 949 others in: 950, the attendees' share of the 1,000 (50 kept for presenters).
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            for (var i = 0; i < 949; i++)
            {
                db.CallParticipants.Add(new CallParticipant { CallId = callId, UserId = Guid.NewGuid(), Response = CallResponse.Joined, Role = CallRole.Attendee });
            }

            await db.SaveChangesAsync();
        }

        var presenter = await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        presenter.GetProperty("viewOnly").GetBoolean().Should().BeFalse("50 places are kept for presenters");
        var watcher = await DataAsync(await binh.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        watcher.GetProperty("viewOnly").GetBoolean().Should().BeTrue();
        var watching = Permissions(watcher);
        watching.Should().NotHaveFlag(CallPermissions.Microphone).And.NotHaveFlag(CallPermissions.Camera).And.NotHaveFlag(CallPermissions.ScreenShare)
            .And.NotHaveFlag(CallPermissions.React).And.HaveFlag(CallPermissions.NoHand);
        // Joining again keeps it view-only; the organiser always has a place.
        (await DataAsync(await binh.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("viewOnly").GetBoolean().Should().BeTrue();
        (await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("viewOnly").GetBoolean().Should().BeFalse();
        // T-722: the call says it is full (organisers and presenters see a banner) and marks who watches view-only (not in People).
        var full = await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}"));
        full.GetProperty("atCapacity").GetBoolean().Should().BeTrue();
        full.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == binh.Id).GetProperty("viewOnly").GetBoolean().Should().BeTrue();

        // Someone in through the link who lands view-only neither reads nor writes the meeting chat; an invitee keeps it (T-723).
        var dung = await PersonAsync(tenant, "Dung");
        await DataAsync(await dung.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{created.GetProperty("joinCode").GetString()}/join",
            new { passcode = response.GetProperty("passcode").GetString() }));
        (await DataAsync(await dung.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("viewOnly").GetBoolean().Should().BeTrue();
        await RefusedAsync(await dung.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hello", importance = 0 }), HttpStatusCode.Forbidden, "audience_chat_disabled");
        (await binh.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hello", importance = 0 })).IsSuccessStatusCode.Should().BeTrue("an invitee keeps the chat");

        // The organiser's policy turns the view-only experience off: nobody more gets in.
        (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var off = new Policy { Type = PolicyType.Meeting, Name = "No view-only", Settings = """{"streamingAttendeeMode":false}""" };
            db.Policies.Add(off);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = off.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        await RefusedAsync(await cuong.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Conflict, "meeting_full");
    }

    [Fact]
    public async Task The_organisation_limits_what_presenters_do_to_others_except_where_the_meeting_manages_what_attendees_see()
    {
        // T-665: "Limit presenter role permissions": no muting, removing, lowering hands or turning attendees' mics and cameras on or off.
        var tenant = "lim-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-limit");
        var created = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Class", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = binh.Id, required = true } },
        }))).GetProperty("meeting");
        var (id, chat) = (created.GetProperty("id").GetGuid(), created.GetProperty("conversationId").GetGuid());
        object Options(string presenters, bool manage = false) => new
        {
            lobbyBypass = "Organization", presenters, presenterIds = presenters == "Specific" ? new[] { an.Id } : Array.Empty<Guid>(), attendeeMic = true,
            attendeeCamera = true, chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
            manageAttendeeView = manage,
        };
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("Everyone")));
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await binh.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        Permissions(await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().NotHaveFlag(CallPermissions.HandsOff,
            "off by default");
        await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "Mute", userIds = new[] { binh.Id } }));

        // The organisation's default meeting policy turns the limit on.
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 1, name = "Global", settings = new { limitPresenterRolePermissions = true } }));
        var ticket = await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        Permissions(ticket).Should().HaveFlag(CallPermissions.HandsOff).And.HaveFlag(CallPermissions.ScreenShare, "presenting itself stays");
        Permissions(await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().NotHaveFlag(CallPermissions.HandsOff);
        (await DataAsync(await an.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("presentersLimited").GetBoolean().Should().BeTrue();
        foreach (var action in new[] { "Mute", "Remove", "DisableMic", "AllowCamera" })
        {
            await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action, userIds = new[] { binh.Id } }),
                HttpStatusCode.Forbidden, "presenter_role_limited");
        }

        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "DisableMic", userIds = new[] { binh.Id } }));

        // Managing what attendees see: presenters "can still lower raised hands, and enable and disable attendees' mics and cameras"; never mute or remove.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("Specific", manage: true)));
        Permissions(await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().NotHaveFlag(CallPermissions.HandsOff);
        await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "AllowMic", userIds = new[] { binh.Id } }));
        await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "Remove", userIds = new[] { binh.Id } }),
            HttpStatusCode.Forbidden, "presenter_role_limited");
    }

    [Fact]
    public async Task People_edit_their_display_name_for_the_meeting_only_where_the_policy_and_the_organiser_allow_it()
    {
        // T-664: "Let people edit their display name"; off by default for every organisation and every meeting.
        var tenant = "name-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-name");
        var created = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Panel", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }))).GetProperty("meeting");
        var (id, chat) = (created.GetProperty("id").GetGuid(), created.GetProperty("conversationId").GetGuid());
        object Options(bool edit) => new
        {
            lobbyBypass = "Organization", presenters = "Everyone", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
            letPeopleEditName = edit,
        };
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        // Without the policy the organiser cannot turn it on; nobody renames.
        (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("participantNameChange").GetBoolean().Should().BeFalse();
        (await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options(true)))).GetProperty("letPeopleEditName").GetBoolean()
            .Should().BeFalse();
        await RefusedAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/name", new { name = "An (Sales)" }), HttpStatusCode.Forbidden, "call_rename_off");
        (await DataAsync(await an.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("namesEditable").GetBoolean().Should().BeFalse();

        // The administrator turns the policy on; the meeting still needs its option.
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 1, name = "Global", settings = new { participantNameChange = true } }));
        (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("participantNameChange").GetBoolean().Should().BeTrue();
        await RefusedAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/name", new { name = "An (Sales)" }), HttpStatusCode.Forbidden, "call_rename_off");
        (await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options(true)))).GetProperty("letPeopleEditName").GetBoolean()
            .Should().BeTrue();

        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var heard = new System.Collections.Concurrent.ConcurrentQueue<NodeCommand>();
        await valkey.GetSubscriber().SubscribeAsync(RedisChannel.Pattern(NodeCommand.ChannelFor("*")), (_, value) =>
        {
            // Saving the options also sends everyone's rights; only the rename counts here.
            if (NodeCommand.Parse(value.ToString()) is { Action: NodeAction.Rename } command && command.CallId == callId) heard.Enqueue(command);
        });
        await RefusedAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/name", new { name = new string('a', 101) }), HttpStatusCode.BadRequest,
            "call_name_invalid");
        var renamed = await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/name", new { name = "  An (Sales)  " }));
        renamed.GetProperty("namesEditable").GetBoolean().Should().BeTrue();
        var mine = renamed.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == an.Id);
        (mine.GetProperty("displayName").GetString(), mine.GetProperty("nameEdited").GetBoolean()).Should().Be(("An (Sales)", true));
        for (var i = 0; i < 200 && heard.IsEmpty; i++) await Task.Delay(25);
        // Every node serving the call is told.
        heard.Should().NotBeEmpty().And.OnlyContain(c => c.Name == "An (Sales)" && c.Participant == an.Id.ToString("N"));

        // Reconnecting keeps the meeting name; the organiser sees it too.
        var ticket = (await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("ticket").GetString()!;
        var payload = ticket.Split('.')[1].Replace('-', '+').Replace('_', '/');
        var claims = JsonDocument.Parse(Convert.FromBase64String(payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '='))).RootElement;
        claims.GetProperty("name").GetString().Should().Be("An (Sales)");
        (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("participants").EnumerateArray()
            .Single(p => p.GetProperty("userId").GetGuid() == an.Id).GetProperty("nameEdited").GetBoolean().Should().BeTrue();

        // Empty goes back to their own name.
        var back = await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/name", new { name = "" }));
        back.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == an.Id).GetProperty("nameEdited").GetBoolean()
            .Should().BeFalse();
    }

    [Fact]
    public async Task The_organisers_meeting_policy_asks_for_consent_before_anyone_joins()
    {
        // T-494: "Enable pre-meeting participant consent" with the organisation's own message; asked once per call.
        var tenant = "room-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        await NodeUpAsync("node-consent");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Board", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var chat = created.GetProperty("meeting").GetProperty("conversationId").GetGuid();
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        (await DataAsync(await an.Client.GetAsync($"/api/v1/calls/{callId}/consent"))).GetProperty("required").GetBoolean().Should().BeFalse();

        (await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 1, name = "Global",
            settings = new { requirePreMeetingConsent = true, preMeetingConsentMessage = new string('x', 1501) } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var policy = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 1, name = "Global",
            settings = new { requirePreMeetingConsent = true, preMeetingConsentMessage = "This meeting may be recorded for compliance." } }));
        var consent = await DataAsync(await an.Client.GetAsync($"/api/v1/calls/{callId}/consent"));
        consent.GetProperty("required").GetBoolean().Should().BeTrue();
        consent.GetProperty("message").GetString().Should().Be("This meeting may be recorded for compliance.");

        consent.GetProperty("title").ValueKind.Should().Be(JsonValueKind.Null);

        // T-1045: a title, and a text of its own for people using Vietnamese; the others read the default one.
        (await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 1, name = "Global",
            settings = new { requirePreMeetingConsent = true, preMeetingConsentMessageVietnamese = new string('x', 1501) } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/policies/{policy.GetProperty("id").GetGuid()}", new { type = 1, name = "Global", settings = new { requirePreMeetingConsent = true,
            preMeetingConsentTitle = "Terms", preMeetingConsentMessage = "Agree?", preMeetingConsentTitleVietnamese = "Điều khoản", preMeetingConsentMessageVietnamese = "Đồng ý?" } }));
        async Task<(string?, string?)> AskedAsync(string language)
        {
            using var ask = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/calls/{callId}/consent");
            ask.Headers.AcceptLanguage.ParseAdd(language);
            var asked = await DataAsync(await an.Client.SendAsync(ask));
            return (asked.GetProperty("title").GetString(), asked.GetProperty("message").GetString());
        }

        (await AskedAsync("vi")).Should().Be(("Điều khoản", "Đồng ý?"));
        (await AskedAsync("en")).Should().Be(("Terms", "Agree?"));

        await RefusedAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Forbidden, "meeting_consent_required");
        await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/ticket", new { consent = true }));
        // Agreeing is on the audit log, once (T-1045).
        var agreed = (await DataAsync(await admin.GetAsync("/api/v1/admin/audit?action=meeting.consent"))).EnumerateArray().ToList();
        agreed.Should().ContainSingle().Which.GetProperty("userId").GetGuid().Should().Be(an.Id);
        // A new ticket for the same call (reconnecting) does not ask again.
        await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
    }

    [Fact]
    public async Task Preventing_screen_captures_gives_voices_only_to_apps_that_cannot_keep_captures_out()
    {
        // T-592 (Microsoft Support "Prevent screen captures in Microsoft Teams meetings", read 2026-12-15): on unsupported clients
        // "Attendees will join an audio-only experience".
        var tenant = "cap-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var dan = await PersonAsync(tenant, "Dan");
        await NodeUpAsync("node-capture");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Results", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = dan.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var options = await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"));
        options.GetProperty("preventScreenCapture").GetBoolean().Should().BeFalse();
        var changed = System.Text.Json.Nodes.JsonNode.Parse(options.GetRawText())!.AsObject();
        changed["preventScreenCapture"] = true;
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", changed));
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();

        const int camera = 2, screenShare = 4, audioOnly = 512;
        var browser = await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        browser.GetProperty("preventScreenCapture").GetBoolean().Should().BeTrue();
        var heard = browser.GetProperty("permissions").GetInt32();
        (heard & audioOnly).Should().Be(audioOnly);
        (heard & (camera | screenShare)).Should().Be(0);

        var app = await DataAsync(await dan.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/ticket", new { captureProtected = true }));
        app.GetProperty("preventScreenCapture").GetBoolean().Should().BeTrue();
        var seen = app.GetProperty("permissions").GetInt32();
        (seen & audioOnly).Should().Be(0);
        (seen & camera).Should().Be(camera);
    }

    [Fact]
    public async Task An_end_to_end_encrypted_meeting_hands_out_a_group_key_and_turns_off_recording_breakouts_rtt_and_guests()
    {
        // T-791 (learn.microsoft.com "Manage end-to-end encryption for Microsoft Teams meetings and one-to-one calls", updated 2026-10-06).
        var tenant = "e2em-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("endToEndMeetings").GetBoolean().Should().BeTrue();
        await NodeUpAsync("node-e2em");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Board", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var options = await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"));
        options.GetProperty("endToEndEncryption").GetBoolean().Should().BeFalse();
        var changed = System.Text.Json.Nodes.JsonNode.Parse(options.GetRawText())!.AsObject();
        changed["endToEndEncryption"] = true;
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", changed));

        var call = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }));
        call.GetProperty("endToEnd").GetBoolean().Should().BeTrue();
        var callId = call.GetProperty("id").GetGuid();
        const int rtt = 1024;
        var ticket = await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        (ticket.GetProperty("permissions").GetInt32() & rtt).Should().Be(0);
        await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/e2ee", new { publicKey = "QUJDRA==" }));
        await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/e2ee", new { publicKey = "RUZHSA==" }));

        // The organiser, first in, hands out generation 1 wrapped for An; an older or equal generation is refused.
        var keyed = await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/e2ee/group",
            new { epoch = 1, keys = new[] { new { userId = an.Id, wrapped = "d3JhcHBlZA==" } } }));
        keyed.GetProperty("e2eeEpoch").GetInt32().Should().Be(1);
        keyed.GetProperty("e2eeLeader").GetGuid().Should().Be(org.Id);
        keyed.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == an.Id).GetProperty("e2eeWrapped").GetString()
            .Should().Be("d3JhcHBlZA==");
        (await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/e2ee/group", new { epoch = 1, keys = Array.Empty<object>() })).StatusCode
            .Should().Be(HttpStatusCode.Conflict);

        async Task RefusedAsync(HttpResponseMessage response, string code) =>
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/recording", new { on = true }), "call_end_to_end");
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts", new { count = 2, automatic = false }), "call_end_to_end");
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/ticket", new { companion = true }), "call_end_to_end");
        var code = meeting.GetProperty("joinCode").GetString()!;
        await RefusedAsync(await stack.Client(language: "en").PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join",
            new { name = "Guest", passcode = created.GetProperty("passcode").GetString() }), "meeting_end_to_end");
    }

    [Fact]
    public async Task A_cart_captioner_posts_captions_through_the_organisers_link_and_people_in_the_meeting_get_them()
    {
        // T-793 (Microsoft Support "Use CART captions in a Microsoft Teams meeting (human generated captions)", read 2026-12-20).
        var tenant = "cart-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        await NodeUpAsync("node-cart");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "All hands", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/cart-link"))).ValueKind.Should().Be(JsonValueKind.Null);
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["cartCaptions"] = true;
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        var link = (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/cart-link"))).GetString()!;
        link.Should().MatchRegex("/api/v1/cart/[0-9a-f]{64}$");
        (await an.Client.GetAsync($"/api/v1/meetings/{id}/cart-link")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "only organisers copy the link");
        var path = new Uri(link).AbsolutePath;

        var anonymous = stack.Client(language: "en");
        async Task<HttpResponseMessage> CaptionAsync(string text, int seq, string at = "") =>
            await anonymous.PostAsync($"{(at == "" ? path : at)}?seq={seq}&lang=en-us", new StringContent(text, System.Text.Encoding.UTF8, "text/plain"));
        (await CaptionAsync("Too early", 1)).StatusCode.Should().Be(HttpStatusCode.Conflict, "no meeting going on");

        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        (await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("cartCaptions").GetBoolean().Should().BeTrue();
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var heard = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(an.Id), (_, value) =>
        {
            var userEvent = System.Text.Json.JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId == an.Id && userEvent.Type == "call.cart") heard.TrySetResult(userEvent);
        });
        // The media node gets it too, for guests and people of other organisations (T-1038).
        var node = new TaskCompletionSource<NodeCommand>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(RedisChannel.Literal(NodeCommand.ChannelFor("node-cart")), (_, value) =>
        {
            if (NodeCommand.Parse(value.ToString()) is { Action: NodeAction.Caption } command && command.CallId == callId) node.TrySetResult(command);
        });
        (await CaptionAsync("Welcome, everyone.", 2)).StatusCode.Should().Be(HttpStatusCode.OK);
        var caption = (await heard.Task.WaitAsync(TimeSpan.FromSeconds(10))).Payload;
        (caption.GetProperty("callId").GetGuid(), caption.GetProperty("text").GetString(), caption.GetProperty("sequence").GetInt64(), caption.GetProperty("language").GetString())
            .Should().Be((callId, "Welcome, everyone.", 2L, "en-us"));
        (await node.Task.WaitAsync(TimeSpan.FromSeconds(10))).Should().Be(new NodeCommand(callId, NodeAction.Caption, Text: "Welcome, everyone.", Sequence: 2));
        (await CaptionAsync("", 3)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CaptionAsync("Guess", 4, "/api/v1/cart/" + new string('a', 64))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Turned off, the link stops working.
        options["cartCaptions"] = false;
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        (await CaptionAsync("Still here?", 5)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_meeting_policy_turns_cart_captions_on_by_default_or_off_for_the_organisers_meetings()
    {
        // T-797 (learn.microsoft.com "Set-CsTeamsMeetingPolicy", updated 2026-12-11): AllowCartCaptionsScheduling.
        var tenant = "cartpol-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var policy = new Policy { Type = PolicyType.Meeting, Name = "CART", Settings = "{}" };
        async Task SetAsync(string mode)
        {
            var (scope, db) = stack.Db(tenantId);
            await using (scope)
            {
                if (await db.Policies.FindAsync(policy.Id) is { } saved)
                {
                    saved.Settings = $$"""{"allowCartCaptionsScheduling":"{{mode}}"}""";
                }
                else
                {
                    policy.Settings = $$"""{"allowCartCaptionsScheduling":"{{mode}}"}""";
                    db.Policies.Add(policy);
                    db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = org.Id, Type = PolicyType.Meeting });
                }

                await db.SaveChangesAsync();
            }
        }

        async Task<Guid> ScheduleAsync() => (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Briefing", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }))).GetProperty("meeting").GetProperty("id").GetGuid();

        // EnabledUserOverride: new meetings start with CART captions and a captioner's link.
        await SetAsync("EnabledUserOverride");
        var id = await ScheduleAsync();
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("cartCaptions").GetBoolean().Should().BeTrue();
        var path = new Uri((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/cart-link"))).GetString()!).AbsolutePath;
        (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("cartCaptions").GetBoolean().Should().BeTrue();

        // Disabled: the option is gone from new and saved meetings, and the link already handed out stops working.
        await SetAsync("Disabled");
        (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("cartCaptions").GetBoolean().Should().BeFalse();
        var caption = await stack.Client(language: "en").PostAsync($"{path}?seq=1", new StringContent("Hello", System.Text.Encoding.UTF8, "text/plain"));
        caption.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var later = await ScheduleAsync();
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{later}/options"))).GetProperty("cartCaptions").GetBoolean().Should().BeFalse();
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{later}/options"))).GetRawText())!.AsObject();
        options["cartCaptions"] = true;
        (await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{later}/options", options))).GetProperty("cartCaptions").GetBoolean().Should().BeFalse();
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{later}/cart-link"))).ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task An_interpreter_switches_between_their_two_languages_and_everyone_sees_it()
    {
        // T-598 (Microsoft Support "Use language interpretation in Microsoft Teams meetings", read 2026-12-15).
        var tenant = "interp-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var bo = await PersonAsync(tenant, "Bo");
        await NodeUpAsync("node-interp");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Summit", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = bo.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["interpretation"] = true;
        options["interpreters"] = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(new[] { new { userId = an.Id, from = "en", to = "vi" } }));
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await bo.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        string? Into(JsonElement call) => call.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == an.Id)
            .GetProperty("interpretingInto").GetString();

        Into(await DataAsync(await bo.Client.GetAsync($"/api/v1/calls/{callId}"))).Should().BeNull("An interprets into the language in the options");
        Into(await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/interpreting", new { language = "en" }))).Should().Be("en");
        Into(await DataAsync(await bo.Client.GetAsync($"/api/v1/calls/{callId}"))).Should().Be("en");
        // Only one of An's two languages; only interpreters switch.
        await RefusedAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/interpreting", new { language = "fr" }), HttpStatusCode.BadRequest,
            "call_interpreting_language");
        await RefusedAsync(await bo.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/interpreting", new { language = "en" }), HttpStatusCode.Forbidden,
            "call_not_interpreter");
        Into(await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/interpreting", new { language = "vi" }))).Should().BeNull();
    }

    [Fact]
    public async Task Those_running_the_meeting_make_someone_in_it_an_interpreter_and_an_attendee_again()
    {
        // T-599 (Microsoft Support "Use language interpretation in Microsoft Teams meetings", read 2026-12-15).
        var tenant = "interp-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var bo = await PersonAsync(tenant, "Bo");
        await NodeUpAsync("node-interp2");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Summit", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = bo.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await bo.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var url = $"/api/v1/calls/{callId}/participants/{bo.Id}/interpreter";

        // Only in a meeting scheduled with interpretation.
        await RefusedAsync(await org.Client.PutAsJsonAsync(url, new { from = "en", to = "vi" }), HttpStatusCode.Conflict, "meeting_interpretation_off");
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["interpretation"] = true;
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        (await DataAsync(await bo.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("interpreters").GetArrayLength().Should().Be(0);

        var made = await DataAsync(await org.Client.PutAsJsonAsync(url, new { from = "en", to = "vi" }));
        made.GetProperty("interpreters").EnumerateArray().Single().GetProperty("userId").GetGuid().Should().Be(bo.Id);
        var seen = await DataAsync(await an.Client.GetAsync($"/api/v1/calls/{callId}"));
        seen.GetProperty("interpreters")[0].GetProperty("to").GetString().Should().Be("vi", "everyone in the meeting sees it");
        // Bo now switches direction as interpreters do.
        await DataAsync(await bo.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/interpreting", new { language = "en" }));

        await RefusedAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/participants/{an.Id}/interpreter", new { from = "en", to = "fr" }),
            HttpStatusCode.Forbidden, "meeting_organizer_only");
        await RefusedAsync(await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/participants/{org.Id}/interpreter", new { from = "en", to = "fr" }),
            HttpStatusCode.BadRequest, "meeting_interpreter_not_attendee");
        await RefusedAsync(await org.Client.PutAsJsonAsync(url, new { from = "vi", to = "vi" }), HttpStatusCode.BadRequest, "meeting_interpreters_invalid");

        var back = await DataAsync(await org.Client.DeleteAsync(url));
        back.GetProperty("interpreters").GetArrayLength().Should().Be(0);
        await RefusedAsync(await bo.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/interpreting", new { language = "en" }), HttpStatusCode.Forbidden,
            "call_not_interpreter");
    }

    [Fact]
    public async Task With_a_green_room_attendees_wait_until_a_presenter_or_organiser_starts_the_meeting()
    {
        // T-600 (Microsoft Support "Using the green room in Microsoft Teams", read 2026-12-15).
        var tenant = "green-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var bo = await PersonAsync(tenant, "Bo");
        await NodeUpAsync("node-green");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Launch", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = bo.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["greenRoom"] = true;
        options["presenters"] = "Everyone";
        await RefusedAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options), HttpStatusCode.BadRequest, "meeting_green_room_presenters");
        options["presenters"] = "Specific";
        options["presenterIds"] = new System.Text.Json.Nodes.JsonArray(an.Id.ToString());
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        (await DataAsync(await bo.Client.GetAsync($"/api/v1/meetings/{id}"))).GetProperty("greenRoom").GetBoolean().Should().BeTrue();

        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        // Bo, an attendee, waits; he cannot start it.
        await RefusedAsync(await bo.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Conflict, "call_in_lobby");
        await RefusedAsync(await bo.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null), HttpStatusCode.Forbidden, "meeting_organizer_only");
        // A presenter starts it: Bo comes in.
        (await DataAsync(await an.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null))).GetProperty("eventStartedAt").ValueKind
            .Should().Be(JsonValueKind.String);
        await DataAsync(await bo.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
    }

    [Fact]
    public async Task Managing_what_attendees_see_leaves_attendees_without_mic_or_camera_and_needs_specific_presenters()
    {
        // T-601 (Microsoft Support "Manage what attendees see in Microsoft Teams", read 2026-12-15).
        var tenant = "view-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var bo = await PersonAsync(tenant, "Bo");
        await NodeUpAsync("node-view");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Briefing", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = bo.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["manageAttendeeView"] = true;
        options["presenters"] = "Organization";
        await RefusedAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options), HttpStatusCode.BadRequest, "meeting_attendee_view_presenters");
        options["presenters"] = "Specific";
        options["presenterIds"] = new System.Text.Json.Nodes.JsonArray(an.Id.ToString());
        var saved = await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        saved.GetProperty("attendeeMic").GetBoolean().Should().BeFalse();
        saved.GetProperty("attendeeCamera").GetBoolean().Should().BeFalse();
        (await DataAsync(await bo.Client.GetAsync($"/api/v1/meetings/{id}"))).GetProperty("managesAttendeeView").GetBoolean().Should().BeTrue();

        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        Permissions(await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should()
            .HaveFlag(CallPermissions.Microphone).And.HaveFlag(CallPermissions.Camera);
        Permissions(await DataAsync(await bo.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should()
            .NotHaveFlag(CallPermissions.Microphone).And.NotHaveFlag(CallPermissions.Camera);

        // "Bring on screen" an attendee (T-602): Bo speaks and shows his camera; taken off, both go again.
        var brought = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "BringOnScreen", userIds = new[] { bo.Id } }));
        brought.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == bo.Id).GetProperty("broughtOnScreen").GetBoolean()
            .Should().BeTrue();
        Permissions(await DataAsync(await bo.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should()
            .HaveFlag(CallPermissions.Microphone).And.HaveFlag(CallPermissions.Camera).And.NotHaveFlag(CallPermissions.ScreenShare);
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "TakeOffScreen", userIds = new[] { bo.Id } }));
        Permissions(await DataAsync(await bo.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().NotHaveFlag(CallPermissions.Microphone);

        // Without managing what attendees see, nobody is brought on screen.
        options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["manageAttendeeView"] = false;
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "BringOnScreen", userIds = new[] { bo.Id } }),
            HttpStatusCode.Conflict, "meeting_attendee_view_off");
    }

    [Fact]
    public async Task Organisers_message_the_lobby_and_each_waiting_person_sees_what_came_while_they_waited()
    {
        // T-711 (Microsoft Support "Using the lobby in Microsoft Teams meetings", read 2026-12-16: lobby chat).
        var tenant = "lchat-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var dan = await PersonAsync(tenant, "Dan");
        await NodeUpAsync("node-lobbychat");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Interviews", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = dan.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["lobbyBypass"] = "Organizers";
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var messages = $"/api/v1/calls/{callId}/lobby/messages";

        // "If the lobby is empty, lobby chat won't be available."
        await RefusedAsync(await org.Client.PostAsJsonAsync(messages, new { text = "Hello" }), HttpStatusCode.Conflict, "lobby_empty");
        await RefusedAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Conflict, "call_in_lobby");
        await RefusedAsync(await an.Client.PostAsJsonAsync(messages, new { text = "Let me in" }), HttpStatusCode.Forbidden, "lobby_chat_forbidden");
        await RefusedAsync(await org.Client.PostAsJsonAsync(messages, new { text = " " }), HttpStatusCode.BadRequest, "validation_failed");
        var first = await DataAsync(await org.Client.PostAsJsonAsync(messages, new { text = "We start in five minutes." }));
        first.GetProperty("senderName").GetString().Should().Be("Organiser");
        await RefusedAsync(await dan.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Conflict, "call_in_lobby");
        await DataAsync(await org.Client.PostAsJsonAsync(messages, new { text = "One at a time, please." }));

        static IEnumerable<string?> Texts(JsonElement list) => list.EnumerateArray().Select(item => item.GetProperty("text").GetString());
        Texts(await DataAsync(await an.Client.GetAsync(messages))).Should().Equal("We start in five minutes.", "One at a time, please.");
        Texts(await DataAsync(await dan.Client.GetAsync(messages))).Should().Equal(["One at a time, please."], "sent before Dan came");

        // Let in, An sees none of it; the organiser keeps all of it.
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = new[] { an.Id }, admit = true }));
        (await DataAsync(await an.Client.GetAsync(messages))).GetArrayLength().Should().Be(0);
        Texts(await DataAsync(await org.Client.GetAsync(messages))).Should().HaveCount(2);

        // "Organizers can chat with lobby participants" off in the organiser's meeting policy (T-802): Dan still waits, nothing more is sent.
        (await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("lobbyChat").GetBoolean().Should().BeTrue();
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var off = new Policy { Type = PolicyType.Meeting, Name = "No lobby chat", Settings = """{"lobbyChat":false}""" };
            db.Policies.Add(off);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = off.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        await RefusedAsync(await org.Client.PostAsJsonAsync(messages, new { text = "Still there?" }), HttpStatusCode.Forbidden, "lobby_chat_off");
        (await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("lobbyChat").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task The_join_screen_shows_who_is_in_only_when_the_meeting_says_so()
    {
        // T-604 (Microsoft Support "Meeting options in Microsoft Teams", read 2026-12-15: "Show meeting info on join screen").
        var tenant = "join-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var walkIn = await PersonAsync(tenant, "Walk-in");
        await NodeUpAsync("node-joininfo");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Open hour", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var hidden = await DataAsync(await walkIn.Client.GetAsync($"/api/v1/meetings/by-code/{code}"));
        hidden.GetProperty("peopleIn").ValueKind.Should().Be(JsonValueKind.Null);
        hidden.GetProperty("organizerIn").ValueKind.Should().Be(JsonValueKind.Null);

        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["showJoinInfo"] = true;
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        var shown = await DataAsync(await walkIn.Client.GetAsync($"/api/v1/meetings/by-code/{code}"));
        shown.GetProperty("peopleIn").GetInt32().Should().Be(1);
        shown.GetProperty("organizerIn").GetBoolean().Should().BeTrue();

        // AllowedUsersForMeetingDetails (T-618): by default only for those who bypass the lobby; someone who would wait sees nothing.
        options["lobbyBypass"] = "Organizers";
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        (await DataAsync(await walkIn.Client.GetAsync($"/api/v1/meetings/by-code/{code}"))).GetProperty("peopleIn").ValueKind.Should().Be(JsonValueKind.Null);
        // Someone without an account waits in the lobby by the same rule.
        var passcode = created.GetProperty("passcode").GetString();
        async Task<JsonElement> GuestAsync() => await DataAsync(await stack.Client(language: "en").PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join", new { name = "Vy", passcode }));
        var guest = await GuestAsync();
        guest.GetProperty("state").GetInt32().Should().Be(1);
        guest.GetProperty("peopleIn").ValueKind.Should().Be(JsonValueKind.Null);
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var policy = new Policy { Type = PolicyType.Meeting, Name = "Details for all", Settings = """{"allowedUsersForMeetingDetails":"Everyone"}""" };
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        (await DataAsync(await walkIn.Client.GetAsync($"/api/v1/meetings/by-code/{code}"))).GetProperty("peopleIn").GetInt32().Should().Be(1);
        guest = await GuestAsync();
        (guest.GetProperty("peopleIn").GetInt32(), guest.GetProperty("organizerIn").GetBoolean()).Should().Be((1, true));
        var (noneScope, noneDb) = stack.Db(tenantId);
        await using (noneScope)
        {
            await noneDb.Policies.Where(p => p.Id == policy.Id).ExecuteUpdateAsync(set => set.SetProperty(p => p.Settings, """{"allowedUsersForMeetingDetails":"None"}"""));
        }

        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/by-code/{code}"))).GetProperty("peopleIn").ValueKind.Should().Be(JsonValueKind.Null,
            "None turns it off for everyone, the organiser too");
    }

    [Fact]
    public async Task Watermarks_reach_each_person_with_their_own_address()
    {
        // T-596 (Microsoft Learn "Require a watermark for sensitive Teams meetings", updated 2026-07-09, read 2026-12-15).
        var tenant = "mark-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        await NodeUpAsync("node-mark");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Figures", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        var plain = await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        plain.GetProperty("watermark").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);

        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["watermarkSharedContent"] = true;
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        var email = (await DataAsync(await an.Client.GetAsync("/api/v1/me"))).GetProperty("email").GetString();
        var marked = (await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("watermark");
        marked.GetProperty("sharedContent").GetBoolean().Should().BeTrue();
        marked.GetProperty("video").GetBoolean().Should().BeFalse();
        // Their address, or their name when the directory has none.
        marked.GetProperty("text").GetString().Should().Be(email ?? "An");
        var organiser = (await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("watermark");
        organiser.GetProperty("text").GetString().Should().NotBe(marked.GetProperty("text").GetString(), "each person sees their own");
        (marked.GetProperty("sharedContentOpacity").GetInt32(), marked.GetProperty("sharedContentPattern").GetString()).Should().Be((22, "Tiled"));

        // T-759: the organiser's meeting policy sets how it looks ("WatermarkForScreenSharingOpacity", "…Pattern"); out-of-range is refused.
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        (await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Bad",
            settings = new { watermarkForScreenSharingOpacity = 100 } })).StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Global",
            settings = new { watermarkForScreenSharingOpacity = 40, watermarkForScreenSharingPattern = "Centered", watermarkForCameraVideoOpacity = 10 } }));
        var looked = (await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("watermark");
        (looked.GetProperty("sharedContentOpacity").GetInt32(), looked.GetProperty("sharedContentPattern").GetString(),
            looked.GetProperty("videoOpacity").GetInt32(), looked.GetProperty("videoPattern").GetString()).Should().Be((40, "Centered", 10, "Tiled"));
    }

    [Fact]
    public async Task Hidden_attendee_names_mark_attendees_tickets_stay_hidden_and_need_chosen_presenters()
    {
        // T-507 (Microsoft Support "Hide attendee names in Microsoft Teams meetings and webinars", read 2026-12-14).
        var tenant = "hide-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var dan = await PersonAsync(tenant, "Dan");
        await NodeUpAsync("node-hide");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Town meeting", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "Asia/Ho_Chi_Minh",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = dan.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        object Options(bool hide, string presenters = "Specific") => new
        {
            lobbyBypass = "Invited", lobbyAdmitters = "OrganizersAndPresenters", presenters, presenterIds = new[] { an.Id }, attendeeMic = true,
            attendeeCamera = true, chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = hide, allowForwarding = true,
        };
        await RefusedAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options(true, "Everyone")),
            HttpStatusCode.BadRequest, "meeting_hidden_names_presenters");
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options(true)));
        await RefusedAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options(false)),
            HttpStatusCode.BadRequest, "meeting_hidden_names_stay");

        // The attendee's ticket carries the mark; the organiser's and the presenter's do not.
        var callId = (await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        Permissions(await DataAsync(await dan.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().HaveFlag(CallPermissions.Masked);
        Permissions(await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().NotHaveFlag(CallPermissions.Masked);
        Permissions(await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().NotHaveFlag(CallPermissions.Masked);
    }

    [Fact]
    public async Task Hidden_attendee_names_give_other_attendees_a_stand_in_throughout_the_meeting_chat()
    {
        // T-508 (Microsoft Support "Hide attendee names in Microsoft Teams meetings and webinars", read 2026-12-14).
        var tenant = "mask-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var dan = await PersonAsync(tenant, "Dan");
        var carol = await PersonAsync(tenant, "Carol");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Open forum", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "Asia/Ho_Chi_Minh",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = dan.Id, required = true }, new { userId = carol.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Invited", lobbyAdmitters = "OrganizersAndPresenters", presenters = "Specific", presenterIds = new[] { an.Id }, attendeeMic = true,
            attendeeCamera = true, chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = true, allowForwarding = true,
        }));

        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var heard = new List<UserEvent>();
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(carol.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId == carol.Id) lock (heard) heard.Add(userEvent);
        });

        var fromDan = await DataAsync(await dan.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "A question" }));
        await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "An answer" }));
        var thanks = await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "", html = $"<p>Thanks <span data-type=\"mention\" data-id=\"{dan.Id}\">@Dan</span></p>",
        }));
        // Carol's reply quotes it (T-510).
        await DataAsync(await carol.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "Agreed", replyToMessageId = thanks.GetProperty("id").GetGuid(),
        }));
        await DataAsync(await dan.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{fromDan.GetProperty("id").GetGuid()}/reactions", new { emoji = "👍" }));
        (await dan.Client.PostAsync($"/api/v1/chats/{chat}/typing", null)).IsSuccessStatusCode.Should().BeTrue();

        async Task<Dictionary<string, Guid>> SendersAsync(Person reader) =>
            (await DataAsync(await reader.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages").EnumerateArray()
                .Where(m => m.GetProperty("bodyText").GetString() is { Length: > 0 })
                .ToDictionary(m => m.GetProperty("bodyText").GetString()!, m => m.GetProperty("senderId").GetGuid());

        // Carol, an attendee, gets a stand-in for Dan everywhere and never his id or name; the presenter shows as himself.
        var carolSees = await SendersAsync(carol);
        var standIn = carolSees["A question"];
        standIn.Should().NotBe(dan.Id);
        carolSees["An answer"].Should().Be(an.Id);
        // The presenter's mention of Dan names only an attendee, under the stand-in.
        carolSees["Thanks @Attendee"].Should().Be(an.Id);
        (await DataAsync(await carol.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages").EnumerateArray()
            .Single(m => m.GetProperty("bodyText").GetString() == "Agreed").GetProperty("replyTo").GetProperty("preview").GetString().Should().Be("Thanks @Attendee");
        var page = (await DataAsync(await carol.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetRawText();
        page.Should().NotContain(dan.Id.ToString()).And.NotContain("Dan").And.Contain(standIn.ToString());
        (await DataAsync(await carol.Client.GetAsync($"/api/v1/chats/{chat}/changes?after=0"))).GetRawText()
            .Should().NotContain(dan.Id.ToString()).And.Contain(standIn.ToString());
        var members = (await DataAsync(await carol.Client.GetAsync($"/api/v1/chats/{chat}/members"))).EnumerateArray().ToList();
        members.Should().NotContain(m => m.GetProperty("userId").GetGuid() == dan.Id || m.GetProperty("displayName").GetString() == "Dan");
        var hidden = members.Single(m => m.GetProperty("userId").GetGuid() == standIn);
        hidden.GetProperty("displayName").GetString().Should().BeEmpty();
        members.Should().Contain(m => m.GetProperty("userId").GetGuid() == an.Id && m.GetProperty("displayName").GetString() == "An");
        members.Should().Contain(m => m.GetProperty("userId").GetGuid() == carol.Id);

        // The reaction and the realtime notices name the same stand-in.
        var reacted = (await DataAsync(await carol.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages").EnumerateArray()
            .Single(m => m.GetProperty("bodyText").GetString() == "A question").GetProperty("reactions").EnumerateArray().Single();
        reacted.GetProperty("userIds").EnumerateArray().Select(u => u.GetGuid()).Should().Equal(standIn);
        for (var i = 0; i < 50 && !heard.Any(e => e.Type == "chat.typing"); i++) await Task.Delay(100);
        lock (heard)
        {
            heard.Should().Contain(e => e.Type == "chat.typing" && e.Payload.GetProperty("userId").GetGuid() == standIn);
            heard.Where(e => e.Type == "chat.message.created").Select(e => e.Payload.GetProperty("message"))
                .Should().Contain(m => m.GetProperty("senderId").GetGuid() == standIn && m.GetProperty("senderName").GetString() == "");
            heard.Should().NotContain(e => e.Payload.GetRawText().Contains(dan.Id.ToString()));
        }

        // The organiser and Dan himself see the real ids; the stand-in is the same for every attendee.
        (await SendersAsync(org))["A question"].Should().Be(dan.Id);
        (await SendersAsync(org)).Should().ContainKey("Thanks @Dan");
        (await SendersAsync(dan))["A question"].Should().Be(dan.Id);
        (await SendersAsync(dan))["An answer"].Should().Be(an.Id);
        (await SendersAsync(carol))["A question"].Should().Be(standIn);

        // Dan reacting to Carol's message reaches her feed as the stand-in, with no name.
        var fromCarol = await DataAsync(await carol.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "Me too" }));
        await DataAsync(await dan.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{fromCarol.GetProperty("id").GetGuid()}/reactions", new { emoji = "👍" }));
        var reaction = (await DataAsync(await carol.Client.GetAsync("/api/v1/activity?filter=all"))).EnumerateArray()
            .Single(item => item.GetProperty("kind").GetInt32() == (int)ActivityKind.Reaction);
        reaction.GetProperty("actorId").GetGuid().Should().Be(standIn);
        reaction.GetProperty("actorName").GetString().Should().Be("Attendee");

        // A presenter mentioning everyone and Dan (T-509): Carol's feed names only an attendee.
        await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "",
            html = $"<p><span data-type=\"mention\" data-id=\"everyone\">@everyone</span> ask <span data-type=\"mention\" data-id=\"{dan.Id}\">@Dan</span></p>",
        }));
        var everyone = (await DataAsync(await carol.Client.GetAsync("/api/v1/activity?filter=all"))).EnumerateArray()
            .Single(item => item.GetProperty("kind").GetInt32() == (int)ActivityKind.EveryoneMention);
        everyone.GetProperty("preview").GetString().Should().Be("@everyone ask @Attendee");
        (await DataAsync(await org.Client.GetAsync("/api/v1/activity?filter=all"))).EnumerateArray()
            .Single(item => item.GetProperty("kind").GetInt32() == (int)ActivityKind.EveryoneMention).GetProperty("preview").GetString().Should().Be("@everyone ask @Dan");
    }

    [Fact]
    public async Task The_options_decide_roles_what_each_may_send_who_waits_in_the_lobby_and_whether_anyone_new_gets_in()
    {
        var tenant = "room-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var dan = await PersonAsync(tenant, "Dan");
        var carol = await PersonAsync(tenant, "Carol");
        var eve = await PersonAsync(tenant, "Eve");
        await NodeUpAsync("node-room");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Review", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "Asia/Ho_Chi_Minh",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = dan.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat, code, passcode) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(),
            meeting.GetProperty("joinCode").GetString()!, created.GetProperty("passcode").GetString()!);
        object Options(string bypass, bool locked = false, string admitters = "OrganizersAndPresenters") => new
        {
            lobbyBypass = bypass, lobbyAdmitters = admitters, presenters = "Specific", presenterIds = new[] { an.Id }, attendeeMic = false, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked, hideAttendeeNames = false, allowForwarding = true,
        };
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("Invited")));

        // Starting the meeting rings nobody: the room is open at once.
        var call = await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }));
        var callId = call.GetProperty("id").GetGuid();
        ((CallState)call.GetProperty("state").GetInt32()).Should().Be(CallState.Active);
        call.GetProperty("participants").GetArrayLength().Should().Be(0, "nobody is rung or counted until they join");

        // Roles and what their tickets let them send: the organiser moderates, An presents, Dan attends without a mic.
        var forOrg = await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        Role(forOrg).Should().Be(CallRole.Organizer);
        forOrg.GetProperty("meetingId").GetGuid().Should().Be(id, "the room says which meeting it is (its Q&A, its options)");
        Permissions(forOrg).Should().HaveFlag(CallPermissions.Moderate).And.HaveFlag(CallPermissions.ScreenShare);
        var forAn = await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        Role(forAn).Should().Be(CallRole.Presenter);
        Permissions(forAn).Should().Be(CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare | CallPermissions.React | CallPermissions.RealTimeText | CallPermissions.Annotate
            | CallPermissions.Spotlight | CallPermissions.ShareTogether);
        var forDan = await DataAsync(await dan.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        Role(forDan).Should().Be(CallRole.Attendee);
        Permissions(forDan).Should().Be(CallPermissions.Camera | CallPermissions.React | CallPermissions.RealTimeText | CallPermissions.Annotate);

        // Carol comes in with the passcode but was not invited: she waits in the lobby.
        await DataAsync(await carol.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { passcode }));
        await RefusedAsync(await carol.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Conflict, "call_in_lobby");
        // Giving up takes her off the list; knocking again puts her back.
        ResponseOf(await DataAsync(await carol.Client.PostAsync($"/api/v1/calls/{callId}/decline", null)), carol.Id).Should().Be(CallResponse.Declined);
        await RefusedAsync(await carol.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Conflict, "call_in_lobby");
        var seen = await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}"));
        ResponseOf(seen, carol.Id).Should().Be(CallResponse.Lobby);
        seen.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == carol.Id)
            .GetProperty("displayName").GetString().Should().Be("Carol", "the lobby list shows who waits");

        // An attendee cannot let her in; a presenter in the room can.
        await RefusedAsync(await dan.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = new[] { carol.Id }, admit = true }),
            HttpStatusCode.Forbidden, "lobby_admit_forbidden");
        var admitted = await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = new[] { carol.Id }, admit = true }));
        ResponseOf(admitted, carol.Id).Should().Be(CallResponse.Admitted);
        var forCarol = await DataAsync(await carol.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        Role(forCarol).Should().Be(CallRole.Attendee);
        ResponseOf(await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}")), carol.Id).Should().Be(CallResponse.Joined);

        // Locked: nobody new gets in; those still in (or dropped within two minutes) come back, those who left do not (T-721).
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("Organization", locked: true)));
        await DataAsync(await eve.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { passcode }));
        await RefusedAsync(await eve.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Forbidden, "meeting_locked");
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await MediaNodes.ReportPeopleAsync(valkey.GetDatabase(), "node-room", callId, [dan.Id]);
        }

        await DataAsync(await dan.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var lockedTenant = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (lockScope, lockDb) = stack.Db(lockedTenant);
        await using (lockScope)
        {
            lockDb.CallAttendance.Add(new CallAttendance { CallId = callId, UserId = carol.Id, JoinedAt = DateTimeOffset.UtcNow.AddMinutes(-20), LeftAt = DateTimeOffset.UtcNow.AddMinutes(-10) });
            lockDb.CallAttendance.Add(new CallAttendance { CallId = callId, UserId = an.Id, JoinedAt = DateTimeOffset.UtcNow.AddMinutes(-20), LeftAt = DateTimeOffset.UtcNow.AddSeconds(-30) });
            await lockDb.SaveChangesAsync();
        }

        await RefusedAsync(await carol.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Forbidden, "meeting_locked");
        await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null)); // dropped 30 s ago: reconnects

        // Only the organiser goes straight in: Eve waits, everyone waiting is let in or turned away.
        // Only the organisers admit (T-368): the presenter in the room no longer can.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("Organizers", admitters: "Organizers")));
        await RefusedAsync(await eve.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Conflict, "call_in_lobby");
        await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = new[] { eve.Id }, admit = true }),
            HttpStatusCode.Forbidden, "lobby_admit_forbidden");
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("lobbyAdmitters").GetString().Should().Be("Organizers");
        await RefusedAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("Organizers", admitters: "Everyone")),
            HttpStatusCode.BadRequest, "bad_request");
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = Array.Empty<Guid>(), admit = false }),
            HttpStatusCode.BadRequest, "validation_failed");
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = new[] { eve.Id }, admit = false }));
        await RefusedAsync(await eve.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Forbidden, "call_denied");
    }

    [Fact]
    public async Task The_organiser_and_presenters_moderate_the_room_through_its_media_node()
    {
        var tenant = "room-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var dan = await PersonAsync(tenant, "Dan");
        var node = "node-mod-" + Guid.NewGuid().ToString("N")[..6];
        await NodeUpAsync(node);
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var commands = new System.Collections.Concurrent.ConcurrentQueue<NodeCommand>();
        // The API picks whichever live node has the most room (other tests register theirs in the same Valkey) and sends a call's
        // commands to every live node (its audience may be on edges, docs/00 D62): listen on every node's control channel and
        // keep this call's commands as one channel gets them.
        var callId = Guid.Empty;
        string? heardOn = null;
        await valkey.GetSubscriber().SubscribeAsync(RedisChannel.Pattern(NodeCommand.ChannelFor("*")), (channel, value) =>
        {
            if (NodeCommand.Parse(value.ToString()) is { } command && command.CallId == callId
                && (Interlocked.CompareExchange(ref heardOn, channel.ToString(), null) ?? channel.ToString()) == channel.ToString())
            {
                commands.Enqueue(command);
            }
        });
        async Task<List<NodeCommand>> NextAsync(int count)
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            while (commands.Count < count && DateTime.UtcNow < until) await Task.Delay(20);
            commands.Should().HaveCount(count);
            var taken = new List<NodeCommand>();
            while (commands.TryDequeue(out var c)) taken.Add(c);
            return taken;
        }

        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Standup", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = dan.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        foreach (var person in new[] { org, an, dan })
        {
            await DataAsync(await person.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        }

        string N(Person p) => p.Id.ToString("N");

        // The organiser makes Dan an attendee during the meeting: his rights change on the node at once.
        var changed = await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/participants/{dan.Id}/role", new { role = (int)CallRole.Attendee }));
        changed.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == dan.Id).GetProperty("role").GetInt32()
            .Should().Be((int)CallRole.Attendee);
        (await NextAsync(1)).Should().Equal(new NodeCommand(callId, NodeAction.Permissions, N(dan), CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.React | CallPermissions.RealTimeText | CallPermissions.Annotate));
        // A presenter switches others between presenter and attendee (T-724); an attendee does not.
        await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/participants/{dan.Id}/role", new { role = (int)CallRole.Presenter }));
        await NextAsync(1);
        await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/participants/{dan.Id}/role", new { role = (int)CallRole.Attendee }));
        await NextAsync(1);
        await RefusedAsync(await dan.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/participants/{an.Id}/role", new { role = (int)CallRole.Attendee }),
            HttpStatusCode.Forbidden, "call_moderation_forbidden");
        await RefusedAsync(await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/participants/{dan.Id}/role", new { role = (int)CallRole.Organizer }),
            HttpStatusCode.BadRequest, "validation_failed");

        // An attendee cannot moderate; a presenter mutes everyone but herself and the organiser.
        await RefusedAsync(await dan.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "Mute", userIds = new[] { an.Id } }),
            HttpStatusCode.Forbidden, "call_moderation_forbidden");
        await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "Mute" }));
        (await NextAsync(1)).Should().Equal(new NodeCommand(callId, NodeAction.Mute, N(dan)));

        // Dan's microphone is turned off for the meeting (T-164): the node stops it at once, a new ticket keeps it off, until allowed.
        var locked = await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "DisableMic", userIds = new[] { dan.Id } }));
        locked.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == dan.Id).GetProperty("micDisabled").GetBoolean().Should().BeTrue();
        (await NextAsync(1)).Should().Equal(new NodeCommand(callId, NodeAction.Permissions, N(dan), CallPermissions.Camera | CallPermissions.React | CallPermissions.RealTimeText | CallPermissions.Annotate));
        ((CallPermissions)(await DataAsync(await dan.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("permissions").GetInt32())
            .Should().Be(CallPermissions.Camera | CallPermissions.React | CallPermissions.RealTimeText | CallPermissions.Annotate);
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "AllowMic", userIds = new[] { dan.Id } }));
        (await NextAsync(1)).Should().Equal(new NodeCommand(callId, NodeAction.Permissions, N(dan), CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.React | CallPermissions.RealTimeText | CallPermissions.Annotate));

        // New options while the meeting is on: everyone in the room gets the rights they give now.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Organization", presenters = "Organizers", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = false,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
        }));
        (await NextAsync(3)).Should().BeEquivalentTo(new[]
        {
            new NodeCommand(callId, NodeAction.Permissions, N(org),
                CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare | CallPermissions.Moderate | CallPermissions.React | CallPermissions.RealTimeText | CallPermissions.Annotate | CallPermissions.ShareTogether),
            new NodeCommand(callId, NodeAction.Permissions, N(an), CallPermissions.Microphone | CallPermissions.React | CallPermissions.RealTimeText | CallPermissions.Annotate),
            new NodeCommand(callId, NodeAction.Permissions, N(dan), CallPermissions.Microphone | CallPermissions.React | CallPermissions.RealTimeText | CallPermissions.Annotate),
        });

        // Removed: off the node, and no ticket for this call any more.
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "Remove", userIds = new[] { dan.Id } }));
        (await NextAsync(1)).Should().Equal(new NodeCommand(callId, NodeAction.Remove, N(dan)));
        await RefusedAsync(await dan.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Forbidden, "call_denied");

        // Only the organiser ends it for everyone.
        await RefusedAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/end", null), HttpStatusCode.Forbidden, "call_moderation_forbidden");
        var ended = await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/end", null));
        ((CallState)ended.GetProperty("state").GetInt32()).Should().Be(CallState.Ended);
        (await NextAsync(1)).Should().Equal(new NodeCommand(callId, NodeAction.End));
    }

    [Fact]
    public async Task The_chat_option_opens_the_meetings_chat_always_only_while_the_meeting_is_on_or_never()
    {
        var tenant = "room-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        await NodeUpAsync("node-chat");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Chatty", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        Task<HttpResponseMessage> SayAsync(Person who) =>
            who.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hello" });
        async Task SetChatAsync(string value) => await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Organization", presenters = "Everyone", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = value, reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
        }));

        (await SayAsync(an)).StatusCode.Should().Be(HttpStatusCode.OK, "chat is on by default, before the meeting too");

        await SetChatAsync("InMeetingOnly");
        await RefusedAsync(await SayAsync(an), HttpStatusCode.Forbidden, "meeting_chat_closed");
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        (await SayAsync(an)).StatusCode.Should().Be(HttpStatusCode.OK, "the meeting is on");
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/end", null));
        await RefusedAsync(await SayAsync(an), HttpStatusCode.Forbidden, "meeting_chat_closed");

        await SetChatAsync("Off");
        await RefusedAsync(await SayAsync(org), HttpStatusCode.Forbidden, "meeting_chat_off");
        (await an.Client.GetAsync($"/api/v1/chats/{chat}/messages?limit=10")).StatusCode.Should().Be(HttpStatusCode.OK, "the history stays readable");
    }

    [Fact]
    public async Task Attendance_follows_who_the_node_reports_in_the_room_and_only_the_organiser_reads_it()
    {
        var tenant = "room-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An, \"the\" =lead");
        await NodeUpAsync("node-attend");
        // Booked for later, so the calendar does not make them "in a meeting" by itself (T-101): only the room does here.
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Weekly", startAt = DateTimeOffset.UtcNow.AddHours(3), endAt = DateTimeOffset.UtcNow.AddHours(4), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        // The node reports who is in; the sweep (every 5 s in production) turns changes into stretches.
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var t0 = DateTimeOffset.UtcNow;
        Person[] sharing = [];
        async Task InRoomAsync(DateTimeOffset at, params Person[] people)
        {
            // As the node does every 5 s: alive (its people count only while it is), and who is in — with the timer's own pass
            // kept out in between, as it would record the change at the real time (BUG-088).
            await CallSweep.OnePass.WaitAsync();
            try
            {
                await NodeUpAsync("node-attend");
                await MediaNodes.ReportPeopleAsync(valkey.GetDatabase(), "node-attend", callId, people.Select(p => p.Id), sharing.Select(p => p.Id));
                await using var scope = stack.Api.Services.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<CallSweep>().RunAsync(at, CancellationToken.None);
            }
            finally
            {
                CallSweep.OnePass.Release();
            }
        }

        async Task<(PresenceAvailability, string?)> PresenceOfAnAsync()
        {
            var seen = (await DataAsync(await org.Client.GetAsync($"/api/v1/presence?ids={an.Id}")))[0];
            return ((PresenceAvailability)seen.GetProperty("availability").GetInt32(), seen.GetProperty("activity").GetString());
        }

        await InRoomAsync(t0, org, an);
        // In the room, presence says so by itself (T-101): busy, in a meeting; it goes back when they leave.
        var presence = (await DataAsync(await org.Client.GetAsync($"/api/v1/presence?ids={an.Id}")))[0];
        ((PresenceAvailability)presence.GetProperty("availability").GetInt32(), presence.GetProperty("activity").GetString())
            .Should().Be((PresenceAvailability.Busy, "InAMeeting"));
        await InRoomAsync(t0.AddSeconds(5), org, an); // nothing changed: nothing written
        // Sharing their screen, An is presenting: Do not disturb's mark (Learn presence-admins), back to the meeting when it stops;
        // the stretch in the room goes on.
        sharing = [an];
        await InRoomAsync(t0.AddSeconds(10), org, an);
        (await PresenceOfAnAsync()).Should().Be((PresenceAvailability.DoNotDisturb, "Presenting"));
        // "Set my status to Do not disturb when I'm sharing my screen" turned off (T-892): in the meeting, like the others; calls and
        // notifications come through.
        async Task<bool> HeldAsync()
        {
            await using var scope = stack.Api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Persistence.BlueChatDbContext>();
            var tenantId = await db.Users.IgnoreQueryFilters().Where(u => u.Id == an.Id).Select(u => u.TenantId).SingleAsync();
            return await BlueChat.Infrastructure.Presence.DoNotDisturb.HoldsAsync(db, tenantId, an.Id, org.Id, DateTimeOffset.UtcNow, CancellationToken.None);
        }

        (await HeldAsync()).Should().BeTrue();
        await DataAsync(await an.Client.PutAsJsonAsync("/api/v1/me/settings", new { doNotDisturbWhenSharing = false }));
        (await PresenceOfAnAsync()).Should().Be((PresenceAvailability.Busy, "InAMeeting"));
        (await HeldAsync()).Should().BeFalse();
        await DataAsync(await an.Client.PutAsJsonAsync("/api/v1/me/settings", new { doNotDisturbWhenSharing = true }));
        sharing = [];
        await InRoomAsync(t0.AddSeconds(20), org, an);
        (await PresenceOfAnAsync()).Should().Be((PresenceAvailability.Busy, "InAMeeting"));
        await InRoomAsync(t0.AddSeconds(60), org);
        (await DataAsync(await org.Client.GetAsync($"/api/v1/presence?ids={an.Id}")))[0].GetProperty("activity").ValueKind.Should().Be(JsonValueKind.Null);
        await InRoomAsync(t0.AddSeconds(120), org, an);
        await InRoomAsync(t0.AddSeconds(180));

        var report = await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}/attendance"));
        var people = report.GetProperty("people").EnumerateArray().ToList();
        people.Should().HaveCount(2);
        var forOrg = people.Single(p => p.GetProperty("userId").GetGuid() == org.Id);
        forOrg.GetProperty("seconds").GetInt32().Should().Be(180);
        forOrg.GetProperty("role").GetInt32().Should().Be((int)CallRole.Organizer);
        var forAn = people.Single(p => p.GetProperty("userId").GetGuid() == an.Id);
        forAn.GetProperty("stretches").GetArrayLength().Should().Be(2, "An left and came back");
        forAn.GetProperty("seconds").GetInt32().Should().Be(120);
        forAn.GetProperty("lastLeave").GetDateTimeOffset().Should().BeCloseTo(t0.AddSeconds(180), TimeSpan.FromMilliseconds(1));

        var csv = await org.Client.GetAsync($"/api/v1/calls/{callId}/attendance.csv");
        csv.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        var text = await csv.Content.ReadAsStringAsync();
        var lines = text.TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        lines[0].Should().Be("Name,Email,Role,First join,Last leave,Duration (s)");
        lines.Should().HaveCount(3);
        lines.Should().Contain(l => l.StartsWith("\"An, \"\"the\"\" =lead\",", StringComparison.Ordinal) && l.EndsWith(",120", StringComparison.Ordinal),
            "quotes and commas are escaped (RFC 4180)");

        var rooms = await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/rooms"));
        rooms.EnumerateArray().Single().GetProperty("people").GetInt32().Should().Be(2);
        await RefusedAsync(await an.Client.GetAsync($"/api/v1/calls/{callId}/attendance"), HttpStatusCode.Forbidden, "meeting_organizer_only");
        await RefusedAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/rooms"), HttpStatusCode.Forbidden, "meeting_organizer_only");

        // The organisation's application reads the same reports through the organiser (Graph attendanceReports).
        var app = stack.Client(stack.BlueId.Token(new TestUser("app-hr", tenant, "HR") { TokenType = "app", Client = "hr-org", Scopes = "",
            Roles = ["Meetings.ReadWrite.All"] }), "en");
        var reports = await DataAsync(await app.GetAsync($"/api/v1/users/{org.Id}/meetings/{id}/attendance-reports"));
        reports.EnumerateArray().Single().GetProperty("callId").GetGuid().Should().Be(callId);
        var viaApp = await DataAsync(await app.GetAsync($"/api/v1/users/{org.Id}/meetings/{id}/attendance-reports/{callId}"));
        viaApp.GetProperty("people").GetArrayLength().Should().Be(2);
        (await app.GetAsync($"/api/v1/users/{an.Id}/meetings/{id}/attendance-reports")).StatusCode.Should().Be(HttpStatusCode.NotFound, "An is only invited");
        (await app.GetAsync($"/api/v1/users/{org.Id}/meetings/{id}/attendance-reports/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // "Identify me in attendance reports" off (T-705): An's attendance stays, without name, email or user id, everywhere it is read.
        await DataAsync(await an.Client.PutAsJsonAsync("/api/v1/me/settings", new { identifyInAttendance = false }));
        var masked = (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}/attendance"))).GetProperty("people").EnumerateArray().ToList();
        masked.Should().HaveCount(2);
        masked.Should().NotContain(p => p.GetProperty("userId").GetGuid() == an.Id);
        var anonymous = masked.Single(p => p.GetProperty("hidden").GetBoolean());
        (anonymous.GetProperty("displayName").GetString(), anonymous.GetProperty("email").ValueKind).Should().Be(("", JsonValueKind.Null));
        anonymous.GetProperty("seconds").GetInt32().Should().Be(120);
        (await (await org.Client.GetAsync($"/api/v1/calls/{callId}/attendance.csv")).Content.ReadAsStringAsync()).Should().Contain("(identity hidden),,")
            .And.NotContain("=lead");
        (await DataAsync(await app.GetAsync($"/api/v1/users/{org.Id}/meetings/{id}/attendance-reports/{callId}"))).GetRawText().Should().NotContain(an.Id.ToString());
        await DataAsync(await an.Client.PutAsJsonAsync("/api/v1/me/settings", new { identifyInAttendance = true }));

        // "Include attendees in the report" (T-800), An's own meeting policy, and "Attendee information" (T-801), the organiser's.
        var reportTenant = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var policies = new Dictionary<Guid, Policy>();
        async Task PolicyAsync(Guid userId, string settings)
        {
            var (scope, db) = stack.Db(reportTenant);
            await using (scope)
            {
                if (policies.TryGetValue(userId, out var known) && await db.Policies.FindAsync(known.Id) is { } saved)
                {
                    saved.Settings = settings;
                }
                else
                {
                    var policy = new Policy { Type = PolicyType.Meeting, Name = $"Report {userId:N}", Settings = settings };
                    policies[userId] = policy;
                    db.Policies.Add(policy);
                    db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = userId, Type = PolicyType.Meeting });
                }

                await db.SaveChangesAsync();
            }
        }

        async Task<bool> AnShownAsync() => (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}/attendance"))).GetProperty("people")
            .EnumerateArray().Any(p => p.GetProperty("userId").GetGuid() == an.Id);
        await PolicyAsync(an.Id, """{"allowTrackingInReport":"Never"}""");
        (await AnShownAsync()).Should().BeFalse("Never: attendees can't opt in");
        (await DataAsync(await an.Client.GetAsync("/api/v1/me"))).GetProperty("attendanceTracking").GetString().Should().Be("Never");
        await DataAsync(await an.Client.PutAsJsonAsync("/api/v1/me/settings", new { identifyInAttendance = false }));
        await PolicyAsync(an.Id, """{"allowTrackingInReport":"Always"}""");
        (await AnShownAsync()).Should().BeTrue("Always: attendees can't opt out");
        await PolicyAsync(an.Id, """{"allowTrackingInReport":"DisabledUserOverride"}""");
        (await AnShownAsync()).Should().BeFalse();
        await DataAsync(await an.Client.PutAsJsonAsync("/api/v1/me/settings", new { identifyInAttendance = true }));
        (await AnShownAsync()).Should().BeTrue("opted in");

        await PolicyAsync(org.Id, """{"infoShownInReportMode":"IdentityOnly"}""");
        var who = await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}/attendance"));
        who.GetProperty("identityOnly").GetBoolean().Should().BeTrue();
        who.GetProperty("people").EnumerateArray().Should().OnlyContain(p => p.GetProperty("seconds").GetInt32() == 0 && p.GetProperty("firstJoin").ValueKind == JsonValueKind.Null);
        var (cleanScope, cleanDb) = stack.Db(reportTenant);
        await using (cleanScope)
        {
            var ids = policies.Values.Select(p => p.Id).ToList();
            await cleanDb.PolicyAssignments.Where(a => ids.Contains(a.PolicyId)).ExecuteDeleteAsync();
        }

        // The meeting's options turn the report off (T-369): neither the organiser nor the application gets it, nor the recap's link;
        // turned on again, it is all there (who was in is still recorded).
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { attendanceReport = false }));
        await RefusedAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}/attendance"), HttpStatusCode.Forbidden, "attendance_report_off");
        await RefusedAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/rooms"), HttpStatusCode.Forbidden, "attendance_report_off");
        (await app.GetAsync($"/api/v1/users/{org.Id}/meetings/{id}/attendance-reports/{callId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/recap"))).GetProperty("canSeeAttendance").GetBoolean().Should().BeFalse();
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { attendanceReport = true }));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}/attendance"))).GetProperty("people").GetArrayLength().Should().Be(2);

        // The organiser's meeting policy (T-617, AllowEngagementReport): Disabled takes the report away whatever the option says;
        // ForceEnabled keeps it on, and the option cannot turn it off.
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var policy = new Policy { Type = PolicyType.Meeting, Name = "No reports", Settings = """{"allowEngagementReport":"Disabled"}""" };
        var (policyScope, policyDb) = stack.Db(tenantId);
        await using (policyScope)
        {
            policyDb.Policies.Add(policy);
            policyDb.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await policyDb.SaveChangesAsync();
        }

        (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("engagementReport").GetString().Should().Be("Disabled");
        await RefusedAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}/attendance"), HttpStatusCode.Forbidden, "attendance_report_off");
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/recap"))).GetProperty("canSeeAttendance").GetBoolean().Should().BeFalse();
        var (forceScope, forceDb) = stack.Db(tenantId);
        await using (forceScope)
        {
            await forceDb.Policies.Where(p => p.Id == policy.Id).ExecuteUpdateAsync(set => set.SetProperty(p => p.Settings, """{"allowEngagementReport":"ForceEnabled"}"""));
        }

        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { attendanceReport = false }));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("attendanceReport").GetBoolean().Should().BeTrue();
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/rooms"))).GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Co_organisers_run_the_room_with_the_organiser_but_only_the_organiser_picks_them()
    {
        var tenant = "room-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var dan = await PersonAsync(tenant, "Dan");
        var carol = await PersonAsync(tenant, "Carol");
        await NodeUpAsync("node-coorg");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Planning", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true }, new { userId = dan.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        object Options(Guid[] coOrganizers, bool reactions = true) => new
        {
            lobbyBypass = "Organizers", presenters = "Organizers", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
            coOrganizerIds = coOrganizers,
        };
        await RefusedAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options([carol.Id])), HttpStatusCode.BadRequest,
            "meeting_coorganizer_not_invited");
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options([an.Id])));

        // An goes straight in (only organisers bypass the lobby) as co-organiser, with the moderator right; Dan waits.
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        var forAn = await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        Role(forAn).Should().Be(CallRole.CoOrganizer);
        Permissions(forAn).Should().HaveFlag(CallPermissions.Moderate);
        await RefusedAsync(await dan.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Conflict, "call_in_lobby");
        await DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = new[] { dan.Id }, admit = true }));
        await DataAsync(await dan.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        // An changes the options, but not who the co-organisers are; the organiser's role and An's own are not An's to change.
        await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options([an.Id], reactions: false)));
        await RefusedAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options([an.Id, dan.Id])), HttpStatusCode.Forbidden,
            "meeting_organizer_only");
        await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/participants/{dan.Id}/role", new { role = (int)CallRole.Presenter }));
        await RefusedAsync(await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/participants/{an.Id}/role", new { role = (int)CallRole.Attendee }),
            HttpStatusCode.NotFound, "call_participant_not_found");
        await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/rooms"));

        // A presenter does not remove a co-organiser; a co-organiser ends the meeting for everyone.
        var removal = await DataAsync(await dan.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "Remove", userIds = new[] { an.Id } }));
        removal.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == an.Id).GetProperty("response").GetInt32()
            .Should().Be((int)CallResponse.Joined);
        var ended = await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/end", null));
        ((CallState)ended.GetProperty("state").GetInt32()).Should().Be(CallState.Ended);
    }

    [Fact]
    public async Task A_meetings_link_expires_sixty_days_after_its_last_time_or_use()
    {
        // T-897, Learn "Limits and specifications for Microsoft Teams", meeting expiration.
        var tenant = "expiry-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-expiry");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Old", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString());
        async Task AgeAsync(int usedDaysAgo, int endedDaysAgo, string? recurrence = null, MeetingType type = MeetingType.Scheduled)
        {
            var (used, end) = (DateTimeOffset.UtcNow.AddDays(-usedDaysAgo), DateTimeOffset.UtcNow.AddDays(-endedDaysAgo));
            await using var scope = stack.Api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Persistence.BlueChatDbContext>();
            await db.Meetings.IgnoreQueryFilters().Where(m => m.Id == id).ExecuteUpdateAsync(set => set.SetProperty(m => m.CreatedAt, DateTimeOffset.UtcNow.AddDays(-800))
                .SetProperty(m => m.UpdatedAt, used).SetProperty(m => m.StartAt, end.AddHours(-1)).SetProperty(m => m.EndAt, end)
                .SetProperty(m => m.Recurrence, recurrence).SetProperty(m => m.Type, type));
        }

        async Task<bool> ExpiredAsync() => (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/by-code/{code}"))).GetProperty("expired").GetBoolean();

        (await ExpiredAsync()).Should().BeFalse();
        await AgeAsync(usedDaysAgo: 100, endedDaysAgo: 59);
        (await ExpiredAsync()).Should().BeFalse("60 days after its time");
        await AgeAsync(usedDaysAgo: 59, endedDaysAgo: 100);
        (await ExpiredAsync()).Should().BeFalse("changed since: 60 more days");
        await AgeAsync(usedDaysAgo: 360, endedDaysAgo: 700, recurrence: "FREQ=WEEKLY");
        (await ExpiredAsync()).Should().BeFalse("a series without an end: a year after its last use");
        await AgeAsync(usedDaysAgo: 367, endedDaysAgo: 700, recurrence: "FREQ=WEEKLY");
        (await ExpiredAsync()).Should().BeTrue();
        await AgeAsync(usedDaysAgo: 100, endedDaysAgo: 100, recurrence: "FREQ=WEEKLY;COUNT=10");
        (await ExpiredAsync()).Should().BeFalse("its last occurrence was 37 days ago");
        await AgeAsync(usedDaysAgo: 1, endedDaysAgo: 1, type: MeetingType.MeetNow);
        (await ExpiredAsync()).Should().BeTrue("Meet now counts from when its link was made");

        await AgeAsync(usedDaysAgo: 100, endedDaysAgo: 61);
        (await ExpiredAsync()).Should().BeTrue();
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { passcode = (string?)null }),
            HttpStatusCode.Conflict, "meeting_expired");
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }), HttpStatusCode.Conflict, "meeting_expired");
        await RefusedAsync(await stack.Client(language: "en").PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join",
            new { name = "Gus", passcode = created.GetProperty("passcode").GetString() }), HttpStatusCode.Conflict, "meeting_expired");

        // A room still open can be joined; once used, the link works on.
        await AgeAsync(usedDaysAgo: 100, endedDaysAgo: 59);
        var call = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }));
        await AgeAsync(usedDaysAgo: 100, endedDaysAgo: 61);
        (await ExpiredAsync()).Should().BeFalse();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{call.GetProperty("id").GetGuid()}/end", null));
        (await ExpiredAsync()).Should().BeFalse("joined today: 60 more days");
    }

    [Fact]
    public async Task A_cancelled_meeting_does_not_open_its_room()
    {
        var tenant = "room-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        await NodeUpAsync("node-room");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Off", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meeting = created.GetProperty("meeting");
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{meeting.GetProperty("id").GetGuid()}/cancel", null));
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{meeting.GetProperty("conversationId").GetGuid()}/calls", new { video = false }),
            HttpStatusCode.Conflict, "meeting_cancelled");
    }
}
