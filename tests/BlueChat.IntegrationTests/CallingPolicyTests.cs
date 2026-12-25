using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Media;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>The calling policy: calling off, busy on busy (T-233, docs/00 D56).</summary>
[Collection(StackCollection.Name)]
public sealed class CallingPolicyTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    [Fact]
    public async Task Calling_off_stops_starting_and_answering_and_busy_on_busy_answers_a_second_call_busy()
    {
        var tenant = "callpol-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cy = await PersonAsync(tenant, "Cy");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-pol");

        async Task<Guid> Policy(string name, object settings, Guid user)
        {
            var id = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Calling, name, settings })))
                .GetProperty("id").GetGuid();
            await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{id}/assignments", new { userIds = new[] { user } }));
            return id;
        }

        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Calling, name = "Global", settings = new { } }));
        var annBob = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var cyBob = (await DataAsync(await cy.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();

        // Bob has busy on busy: while in Ann's call, Cy's call does not ring him and Cy is told nobody can take it.
        await Policy("Busy", new { busyOnBusy = "Enabled" }, bob.Id);
        var first = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{annBob}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{first}/ticket", null));
        var busy = await cy.Client.PostAsJsonAsync($"/api/v1/chats/{cyBob}/calls", new { video = false });
        (busy.StatusCode, await CodeAsync(busy)).Should().Be((HttpStatusCode.Conflict, "call_nobody_available"));
        // The first call ends (the media node reports its room empty; here set as the sweep would).
        var tenantId = (await DataAsync(await admin.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            await db.Calls.Where(c => c.Id == first).ExecuteUpdateAsync(c => c.SetProperty(x => x.State, CallState.Ended).SetProperty(x => x.EndedAt, DateTimeOffset.UtcNow));
        }

        var second = await DataAsync(await cy.Client.PostAsJsonAsync($"/api/v1/chats/{cyBob}/calls", new { video = false }));
        ((CallResponse)second.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == bob.Id).GetProperty("response").GetInt32())
            .Should().Be(CallResponse.Pending, "out of the first call, he is rung again");
        await DataAsync(await cy.Client.PostAsync($"/api/v1/calls/{second.GetProperty("id").GetGuid()}/decline", null));

        // Ann's calling is turned off: she can neither start nor answer a call.
        await Policy("No calls", new { allowPrivateCalling = false }, ann.Id);
        var refused = await ann.Client.PostAsJsonAsync($"/api/v1/chats/{annBob}/calls", new { video = false });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "calling_disabled"));
        var fromBob = await bob.Client.PostAsJsonAsync($"/api/v1/chats/{annBob}/calls", new { video = false });
        (fromBob.StatusCode, await CodeAsync(fromBob)).Should().Be((HttpStatusCode.Conflict, "call_nobody_available"), "Ann cannot be rung");
        // The apps are told, so they offer no call (BUG-134).
        (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("privateCalling").GetBoolean().Should().BeFalse();
        (await DataAsync(await bob.Client.GetAsync("/api/v1/me"))).GetProperty("privateCalling").GetBoolean().Should().BeTrue();

        // Meeting and events policies too: meet now, scheduling, recording, webinars and town halls.
        var meetingPolicy = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Plain",
            settings = new { allowMeetNow = false, allowPrivateMeetingScheduling = false, allowCloudRecording = false } }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{meetingPolicy}/assignments", new { userIds = new[] { cy.Id } }));
        var eventsPolicy = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.LiveEvents, name = "No events",
            settings = new { allowWebinars = false, allowTownhalls = false, townhallEventAttendeeAccess = "EveryoneInCompanyExcludingGuests" } }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{eventsPolicy}/assignments", new { userIds = new[] { cy.Id } }));
        var cyMe = await DataAsync(await cy.Client.GetAsync("/api/v1/me"));
        string[] flags = ["meetNow", "scheduleMeetings", "scheduleChannelMeetings", "cloudRecording", "webinars", "townHalls", "publicWebinars", "publicTownHalls"];
        flags.Select(f => cyMe.GetProperty(f).GetBoolean()).Should().Equal(false, false, true, false, false, false, true, false);
    }

    [Fact]
    public async Task Busy_as_unanswered_sends_the_call_to_missed_and_people_choose_their_own_when_the_policy_lets_them()
    {
        var tenant = "busy-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cy = await PersonAsync(tenant, "Cy");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-busy");

        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Calling, name = "Global", settings = new { } }));
        var policy = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Calling, name = "Unanswered", settings = new { busyOnBusy = "Unanswered" } }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{policy}/assignments", new { userIds = new[] { bob.Id } }));
        var annBob = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var cyBob = (await DataAsync(await cy.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var first = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{annBob}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{first}/ticket", null));

        // "The user's unanswered settings will take effect": Cy is not told busy, Bob is not rung and has a missed call at once.
        var second = await DataAsync(await cy.Client.PostAsJsonAsync($"/api/v1/chats/{cyBob}/calls", new { video = false }));
        ((CallResponse)second.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == bob.Id).GetProperty("response").GetInt32())
            .Should().Be(CallResponse.Missed);
        var feed = await DataAsync(await bob.Client.GetAsync("/api/v1/activity"));
        feed.EnumerateArray().Should().Contain(item => item.GetProperty("kind").GetInt32() == (int)ActivityKind.MissedCall
            && item.GetProperty("actorId").GetGuid() == cy.Id);
        // That call ends unanswered (here set as the ring timeout would).
        var tenantId = (await DataAsync(await admin.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var secondId = second.GetProperty("id").GetGuid();
            await db.Calls.Where(c => c.Id == secondId).ExecuteUpdateAsync(c => c.SetProperty(x => x.State, CallState.Ended).SetProperty(x => x.EndedAt, DateTimeOffset.UtcNow));
        }


        // UserOverride: Bob's own setting decides — he asks for a busy signal.
        await DataAsync(await admin.Client.PutAsJsonAsync($"/api/v1/admin/policies/{policy}",
            new { type = (int)PolicyType.Calling, name = "Unanswered", settings = new { busyOnBusy = "UserOverride" } }));
        (await DataAsync(await bob.Client.GetAsync("/api/v1/me"))).GetProperty("chooseBusyOption").GetBoolean().Should().BeTrue();
        (await DataAsync(await cy.Client.GetAsync("/api/v1/me"))).GetProperty("chooseBusyOption").GetBoolean().Should().BeFalse();
        var settings = await DataAsync(await bob.Client.GetAsync("/api/v1/me/settings"));
        settings.GetProperty("busyOnBusy").GetString().Should().Be("Disabled");
        var mine = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(settings.GetRawText())!;
        mine["busyOnBusy"] = JsonSerializer.SerializeToElement("Enabled");
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine));
        var refused = await cy.Client.PostAsJsonAsync($"/api/v1/chats/{cyBob}/calls", new { video = false });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Conflict, "call_nobody_available"));
        mine["busyOnBusy"] = JsonSerializer.SerializeToElement("UserOverride");
        (await bob.Client.PutAsJsonAsync("/api/v1/me/settings", mine)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task The_meeting_policy_caps_the_bit_rate_of_what_someone_sends()
    {
        var tenant = "mbr-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-mbr");

        // T-756: Set-CsTeamsMeetingPolicy MediaBitRateKb; out-of-range values are refused.
        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Global", settings = new { } }));
        (await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "Too low", settings = new { mediaBitRateKb = 10 } })).StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        var policy = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "Branch office", settings = new { mediaBitRateKb = 800 } }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{policy}/assignments", new { userIds = new[] { bob.Id } }));
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var call = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        (await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{call}/ticket", null))).GetProperty("mediaBitRateKb").GetInt32().Should().Be(800);
        (await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{call}/ticket", null))).GetProperty("mediaBitRateKb").ValueKind
            .Should().Be(System.Text.Json.JsonValueKind.Null);
    }

    [Fact]
    public async Task The_meeting_policy_takes_away_someones_camera_microphone_or_screen_sharing_in_calls()
    {
        var tenant = "mpol-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-mpol");

        // T-232: Set-CsTeamsMeetingPolicy AllowIPVideo, ScreenSharingMode, AllowIPAudio — "in a user's meetings or calls".
        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Global", settings = new { } }));
        var policy = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "No video", settings = new { allowIPVideo = false, screenSharingMode = "Disabled" } }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{policy}/assignments", new { userIds = new[] { bob.Id } }));
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var call = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        var annRights = (CallPermissions)(await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{call}/ticket", null))).GetProperty("permissions").GetInt32();
        var bobRights = (CallPermissions)(await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{call}/ticket", null))).GetProperty("permissions").GetInt32();
        annRights.Should().HaveFlag(CallPermissions.Camera | CallPermissions.ScreenShare | CallPermissions.Microphone);
        bobRights.Should().HaveFlag(CallPermissions.Microphone);
        bobRights.HasFlag(CallPermissions.Camera).Should().BeFalse();
        bobRights.HasFlag(CallPermissions.ScreenShare).Should().BeFalse();
        // In a meeting too, where the meeting's options would give a presenter both.
        var meeting = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Sync", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = bob.Id, required = true } },
        }))).GetProperty("meeting");
        var meetingCall = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{meeting.GetProperty("conversationId").GetGuid()}/calls",
            new { video = true }))).GetProperty("id").GetGuid();
        var inMeeting = (CallPermissions)(await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{meetingCall}/ticket", null))).GetProperty("permissions").GetInt32();
        inMeeting.Should().HaveFlag(CallPermissions.Microphone).And.NotHaveFlag(CallPermissions.Camera).And.NotHaveFlag(CallPermissions.ScreenShare);

        // Audio off too: no microphone, and it is kept on him for the call (new meeting options would not give it back).
        await DataAsync(await admin.Client.PutAsJsonAsync($"/api/v1/admin/policies/{policy}",
            new { type = (int)PolicyType.Meeting, name = "No video", settings = new { allowIPVideo = false, allowIPAudio = false, screenSharingMode = "Disabled" } }));
        bobRights = (CallPermissions)(await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{call}/ticket", null))).GetProperty("permissions").GetInt32();
        bobRights.HasFlag(CallPermissions.Microphone).Should().BeFalse();
        var tenantId = (await DataAsync(await admin.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            ((CallPermissions)(await db.CallParticipants.SingleAsync(p => p.CallId == call && p.UserId == bob.Id)).PolicyDenied)
                .Should().Be(CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare);
        }

        // IPVideoMode Disabled (T-671): no video either way — no camera, and the node sends him no one's; also in the meeting.
        ((CallPermissions)(await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{call}/ticket", null))).GetProperty("permissions").GetInt32())
            .Should().NotHaveFlag(CallPermissions.NoVideo);
        await DataAsync(await admin.Client.PutAsJsonAsync($"/api/v1/admin/policies/{policy}",
            new { type = (int)PolicyType.Meeting, name = "No video", settings = new { ipVideoMode = "Disabled" } }));
        bobRights = (CallPermissions)(await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{call}/ticket", null))).GetProperty("permissions").GetInt32();
        bobRights.Should().HaveFlag(CallPermissions.NoVideo | CallPermissions.Microphone | CallPermissions.ScreenShare).And.NotHaveFlag(CallPermissions.Camera);
        inMeeting = (CallPermissions)(await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{meetingCall}/ticket", null))).GetProperty("permissions").GetInt32();
        inMeeting.Should().HaveFlag(CallPermissions.NoVideo).And.NotHaveFlag(CallPermissions.Camera);

        // IPAudioMode Disabled (T-672): no microphone, and he hears no one.
        await DataAsync(await admin.Client.PutAsJsonAsync($"/api/v1/admin/policies/{policy}",
            new { type = (int)PolicyType.Meeting, name = "No video", settings = new { ipAudioMode = "Disabled" } }));
        bobRights = (CallPermissions)(await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{call}/ticket", null))).GetProperty("permissions").GetInt32();
        bobRights.Should().HaveFlag(CallPermissions.NoAudio | CallPermissions.Camera).And.NotHaveFlag(CallPermissions.Microphone).And.NotHaveFlag(CallPermissions.NoVideo);
    }

    [Fact]
    public async Task A_meeting_policy_lets_only_organisers_admit_from_the_lobby()
    {
        // T-757: Set-CsTeamsMeetingPolicy UsersCanAdmitFromLobby, "This policy controls who can admit from the lobby."
        var tenant = "mla-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Global", settings = new { } }));
        async Task<Guid> MeetingAsync() => (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Sync", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }))).GetProperty("meeting").GetProperty("id").GetGuid();

        var before = await MeetingAsync();
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{before}/options"))).GetProperty("lobbyAdmitters").GetString().Should().Be("OrganizersAndPresenters");
        (await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Bad", settings = new { usersCanAdmitFromLobby = "Anyone" } }))
            .IsSuccessStatusCode.Should().BeFalse();
        var policy = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "Organisers admit", settings = new { usersCanAdmitFromLobby = "OrganizersOnly" } }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{policy}/assignments", new { userIds = new[] { ann.Id } }));

        // New meetings start with organisers only and keep it; one set up before takes it on its next save.
        var after = await MeetingAsync();
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{after}/options"))).GetRawText())!.AsObject();
        options["lobbyAdmitters"]!.GetValue<string>().Should().Be("Organizers");
        options["lobbyAdmitters"] = "OrganizersAndPresenters";
        (await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/meetings/{after}/options", options))).GetProperty("lobbyAdmitters").GetString().Should().Be("Organizers");
        var old = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{before}/options"))).GetRawText())!.AsObject();
        (await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/meetings/{before}/options", old))).GetProperty("lobbyAdmitters").GetString().Should().Be("Organizers");
    }

    [Fact]
    public async Task A_meeting_policy_without_reactions_takes_them_out_of_the_meetings_its_people_organise()
    {
        // T-614: Set-CsTeamsMeetingPolicy AllowMeetingReactions, "Set to false to disable Meeting Reactions".
        var tenant = "mrx-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-mrx");
        await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Global", settings = new { } }));
        async Task<(Guid Id, Guid Chat)> MeetingAsync(Person organiser)
        {
            var meeting = (await DataAsync(await organiser.Client.PostAsJsonAsync("/api/v1/meetings", new
            {
                title = "Sync", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
                invitees = new object[] { new { userId = organiser == ann ? bob.Id : ann.Id, required = true } },
            }))).GetProperty("meeting");
            return (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        }

        async Task<CallPermissions> RightsAsync(Person who, Guid chat)
        {
            var id = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
            return (CallPermissions)(await DataAsync(await who.Client.PostAsync($"/api/v1/calls/{id}/ticket", null))).GetProperty("permissions").GetInt32();
        }

        var before = await MeetingAsync(ann);
        (await RightsAsync(bob, before.Chat)).Should().HaveFlag(CallPermissions.React);

        var policy = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "No reactions", settings = new { allowMeetingReactions = false } }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.Client.PostAsJsonAsync($"/api/v1/admin/policies/{policy}/assignments", new { userIds = new[] { ann.Id } }));
        (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("meetingReactions").GetBoolean().Should().BeFalse();

        // A new meeting starts without them and cannot be given them; Bob in it has none.
        var after = await MeetingAsync(ann);
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{after.Id}/options"))).GetRawText())!.AsObject();
        options["reactions"]!.GetValue<bool>().Should().BeFalse();
        options["reactions"] = true;
        await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/meetings/{after.Id}/options", options));
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{after.Id}/options"))).GetProperty("reactions").GetBoolean().Should().BeFalse();
        (await RightsAsync(bob, after.Chat)).Should().NotHaveFlag(CallPermissions.React);

        // A meeting set up before the policy changed loses them too; Bob's own meetings keep them.
        (await RightsAsync(bob, before.Chat)).Should().NotHaveFlag(CallPermissions.React);
        var bobs = await MeetingAsync(bob);
        (await RightsAsync(ann, bobs.Chat)).Should().HaveFlag(CallPermissions.React);
    }
    [Fact]
    public async Task Two_people_share_at_once_unless_the_meeting_or_the_organisation_turns_it_off()
    {
        // T-959: on for every meeting by default, a meeting option of the organiser and a control of the organisation.
        var tenant = "two-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-two");
        var meeting = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Sync", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = bob.Id, required = true } },
        }))).GetProperty("meeting");
        var url = $"/api/v1/meetings/{meeting.GetProperty("id").GetGuid()}/options";
        async Task<CallPermissions> RightsAsync()
        {
            var id = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{meeting.GetProperty("conversationId").GetGuid()}/calls", new { video = true })))
                .GetProperty("id").GetGuid();
            return (CallPermissions)(await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{id}/ticket", null))).GetProperty("permissions").GetInt32();
        }

        async Task OptionAsync(bool on)
        {
            var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await ann.Client.GetAsync(url))).GetRawText())!.AsObject();
            options["simultaneousSharing"] = on;
            await DataAsync(await ann.Client.PutAsJsonAsync(url, options));
        }

        async Task<bool> OrganisationAsync(bool on) => (await DataAsync(await admin.Client.PutAsJsonAsync("/api/v1/admin/meeting-settings",
            new { feedbackSurveyForAnonymousUsers = true, simultaneousSharing = on }))).GetProperty("simultaneousSharing").GetBoolean();

        (await DataAsync(await ann.Client.GetAsync(url))).GetProperty("simultaneousSharing").GetBoolean().Should().BeTrue();
        (await DataAsync(await admin.Client.GetAsync("/api/v1/admin/meeting-settings"))).GetProperty("simultaneousSharing").GetBoolean().Should().BeTrue();
        (await RightsAsync()).Should().HaveFlag(CallPermissions.ShareTogether);
        await OptionAsync(false);
        (await RightsAsync()).Should().NotHaveFlag(CallPermissions.ShareTogether).And.HaveFlag(CallPermissions.ScreenShare);
        await OptionAsync(true);
        (await RightsAsync()).Should().HaveFlag(CallPermissions.ShareTogether);
        (await OrganisationAsync(false)).Should().BeFalse();
        (await RightsAsync()).Should().NotHaveFlag(CallPermissions.ShareTogether).And.HaveFlag(CallPermissions.ScreenShare);
        (await OrganisationAsync(true)).Should().BeTrue();
        (await RightsAsync()).Should().HaveFlag(CallPermissions.ShareTogether);
    }
}
