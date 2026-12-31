using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Calls;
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

/// <summary>Town halls: view-only audience, presenters first, attendees in at the start, moderated Q&amp;A (T-189, T-190, docs/00 D61).</summary>
[Collection(StackCollection.Name)]
public sealed class TownHallTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string? email = null)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<(HttpStatusCode, string?)> RefusedAsync(HttpResponseMessage r) =>
        (r.StatusCode, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

    [Fact]
    public async Task The_organisation_discovers_the_town_halls_shown_to_it()
    {
        // T-1042: only what its organisers show, only while the organisation may come in, never another organisation.
        var tenant = "td-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var ann = await PersonAsync(tenant, "Ann");
        var outsider = await PersonAsync("td-" + Guid.NewGuid().ToString("N")[..10], "Outsider");
        async Task<Guid> TownHallAsync(string title, object? discoverable) => (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title, descriptionHtml = "<p>All about 2027</p>", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1),
            timeZone = "UTC", presenterIds = Array.Empty<Guid>(), @public = false, discoverable = discoverable ?? false,
        }))).GetProperty("id").GetGuid();
        async Task<List<JsonElement>> SeenAsync(Person by) => (await DataAsync(await by.Client.GetAsync("/api/v1/events/discover"))).EnumerateArray().ToList();

        var (shown, quiet) = (await TownHallAsync("Year ahead", true), await TownHallAsync("Board only", null));
        var seen = (await SeenAsync(ann)).Should().ContainSingle().Subject;
        seen.GetProperty("meetingId").GetGuid().Should().Be(shown).And.NotBe(quiet);
        (seen.GetProperty("type").GetInt32(), seen.GetProperty("live").GetBoolean(), seen.GetProperty("organizerName").GetString(), seen.GetProperty("descriptionHtml").GetString())
            .Should().Be(((int)MeetingType.TownHall, false, "Organiser", "<p>All about 2027</p>"));
        (await SeenAsync(outsider)).Should().BeEmpty();

        // Its organiser decides later too; one that no longer lets the organisation in is not shown either.
        async Task SetAsync(Guid id, string option, object value)
        {
            var options = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!;
            options[option] = JsonSerializer.SerializeToElement(value);
            await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        }

        await SetAsync(quiet, "discoverable", true);
        (await SeenAsync(ann)).Should().HaveCount(2);
        await SetAsync(quiet, "lobbyBypass", "Invited");
        await SetAsync(shown, "discoverable", false);
        (await SeenAsync(ann)).Should().BeEmpty();
    }

    [Fact]
    public async Task The_organiser_publishes_a_town_halls_recording_to_the_organisation()
    {
        // T-1044: the organisation watches it and finds the past event in Discover; who attended gets a mail; the events policy may forbid it.
        var tenant = "tr-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var ann = await PersonAsync(tenant, "Ann", $"ann@{tenant}.test");
        var bea = await PersonAsync(tenant, "Bea");
        var outsider = await PersonAsync("tr-" + Guid.NewGuid().ToString("N")[..10], "Outsider");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "Year in review", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC",
            presenterIds = Array.Empty<Guid>(), @public = false, discoverable = true,
        }));
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var call = new Call { ConversationId = chat, StartedBy = org.Id, NodeId = "node-tr", EndedAt = DateTimeOffset.UtcNow };
        var ready = new Recording { CallId = call.Id, ConversationId = chat, StartedBy = org.Id, RecorderId = "rec-0", Status = RecordingStatus.Ready, DurationMs = 1000,
            Manifest = """{"version":1,"durationMs":1000,"streams":[]}""" };
        var (scope, db) = stack.Db(tenantId);
        using (scope)
        {
            db.Calls.Add(call);
            db.Recordings.Add(ready);
            db.CallAttendance.Add(new CallAttendance { CallId = call.Id, UserId = ann.Id, JoinedAt = DateTimeOffset.UtcNow.AddHours(-1), LeftAt = DateTimeOffset.UtcNow });
            var held = await db.Meetings.SingleAsync(m => m.Id == id);
            (held.StartAt, held.EndAt) = (DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-1));
            await db.SaveChangesAsync();
        }

        Task<HttpResponseMessage> PublishAsync(Person by, Guid? recording) =>
            by.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/townhall/recording", new { recordingId = recording });
        async Task<HttpStatusCode> WatchAsync(Person by) => (await by.Client.GetAsync($"/api/v1/recordings/{ready.Id}")).StatusCode;
        async Task<List<JsonElement>> PastAsync(Person by) => (await DataAsync(await by.Client.GetAsync("/api/v1/events/discover?past=true"))).EnumerateArray().ToList();

        // Not published: only the event's own people watch it.
        (await WatchAsync(bea)).Should().NotBe(HttpStatusCode.OK);
        (await PastAsync(bea)).Should().BeEmpty();
        (await PublishAsync(bea, ready.Id)).IsSuccessStatusCode.Should().BeFalse("only its organiser publishes");
        (await PublishAsync(org, Guid.NewGuid())).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var recap = await DataAsync(await PublishAsync(org, ready.Id));
        (recap.GetProperty("publishedRecordingId").GetGuid(), recap.GetProperty("publishesRecording").GetBoolean()).Should().Be((ready.Id, true));
        (await WatchAsync(bea)).Should().Be(HttpStatusCode.OK);
        (await WatchAsync(outsider)).Should().Be(HttpStatusCode.NotFound);
        (await PastAsync(bea)).Should().ContainSingle().Which.GetProperty("recordingId").GetGuid().Should().Be(ready.Id);
        (await PastAsync(outsider)).Should().BeEmpty();
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}"))).GetProperty("publishedRecordingId").GetGuid().Should().Be(ready.Id);
        // Published again, nobody is mailed twice.
        await DataAsync(await PublishAsync(org, ready.Id));
        var (mails, mailDb) = stack.Db(tenantId);
        using (mails)
        {
            var mail = await mailDb.MeetingMails.SingleAsync(m => m.MeetingId == id && m.Method == MeetingMailMethods.Recording);
            mail.Email.Should().Be(await mailDb.Users.Where(u => u.Id == ann.Id).Select(u => u.Email).SingleAsync());
            mail.JoinUrl.Should().EndWith($"/recordings/{ready.Id}");
        }

        // Taken back.
        await DataAsync(await PublishAsync(org, null));
        (await WatchAsync(bea)).Should().NotBe(HttpStatusCode.OK);
        (await PastAsync(bea)).Should().BeEmpty();

        var (policyScope, policyDb) = stack.Db(tenantId);
        using (policyScope)
        {
            var policy = new Policy { Type = PolicyType.LiveEvents, Name = "Invite-only events publish", Settings = """{"allowedTownhallTypesForRecordingPublish":"InviteOnly"}""" };
            policyDb.Policies.Add(policy);
            policyDb.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = org.Id, Type = PolicyType.LiveEvents });
            await policyDb.SaveChangesAsync();
        }

        (await RefusedAsync(await PublishAsync(org, ready.Id))).Should().Be((HttpStatusCode.Forbidden, "townhall_recording_publish_off"));
    }

    [Theory]
    [InlineData(BlueChat.Infrastructure.Policies.RecordingPublishTypes.Everyone, true, true, true)]
    [InlineData(BlueChat.Infrastructure.Policies.RecordingPublishTypes.EveryoneInCompanyIncludingGuests, false, true, true)]
    [InlineData(BlueChat.Infrastructure.Policies.RecordingPublishTypes.InviteOnly, false, false, true)]
    [InlineData(BlueChat.Infrastructure.Policies.RecordingPublishTypes.None, false, false, false)]
    public void Which_town_halls_may_publish_their_recording(BlueChat.Infrastructure.Policies.RecordingPublishTypes types, bool open, bool organisation, bool invited)
    {
        bool Allowed(BlueChat.Application.Features.Meetings.LobbyBypass audience) =>
            BlueChat.Application.Features.Meetings.TownHallRecordings.PublishAllowed(types, audience);
        (Allowed(BlueChat.Application.Features.Meetings.LobbyBypass.Everyone), Allowed(BlueChat.Application.Features.Meetings.LobbyBypass.Organization),
            Allowed(BlueChat.Application.Features.Meetings.LobbyBypass.Invited)).Should().Be((open, organisation, invited));
    }

    [Fact]
    public async Task Organisers_and_presenters_have_an_event_group_chat_that_follows_who_presents()
    {
        // T-497: organisers, co-organisers and presenters chat before, during and after the event; attendees are not in it.
        var tenant = "tc-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        var ann = await PersonAsync(tenant, "Ann");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "Launch", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC",
            presenterIds = new[] { speaker.Id }, @public = false,
        }));
        var (id, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { }));
        meeting.GetProperty("eventStaff").GetBoolean().Should().BeTrue();
        (await DataAsync(await speaker.Client.GetAsync($"/api/v1/meetings/{id}"))).GetProperty("eventStaff").GetBoolean().Should().BeTrue();
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{id}"))).GetProperty("eventStaff").GetBoolean().Should().BeFalse();

        var chat = (await DataAsync(await speaker.Client.PostAsync($"/api/v1/meetings/{id}/event-chat", null))).GetProperty("conversationId").GetGuid();
        (await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/event-chat", null))).GetProperty("conversationId").GetGuid().Should().Be(chat);
        (await RefusedAsync(await ann.Client.PostAsync($"/api/v1/meetings/{id}/event-chat", null))).Should().Be((HttpStatusCode.Forbidden, "event_chat_staff_only"));
        await DataAsync(await speaker.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Slides ready", importance = 0 }));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"))).GetProperty("messages").EnumerateArray()
            .Should().Contain(m => m.GetProperty("bodyText").GetString() == "Slides ready");
        (await ann.Client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // No longer a presenter: out of the chat the next time it is opened; they keep what they saw, nothing after.
        var options = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!;
        options["presenterIds"] = JsonSerializer.SerializeToElement(Array.Empty<Guid>());
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/event-chat", null));
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Plan B", importance = 0 }));
        var seen = (await DataAsync(await speaker.Client.GetAsync($"/api/v1/chats/{chat}/messages?beforeSequence=999999"))).GetProperty("messages").EnumerateArray()
            .Select(m => m.GetProperty("bodyText").GetString()).ToList();
        seen.Should().Contain("Slides ready").And.NotContain("Plan B");
        (await RefusedAsync(await speaker.Client.PostAsync($"/api/v1/meetings/{id}/event-chat", null))).Item1.Should().Be(HttpStatusCode.Forbidden);

        // A plain meeting has none.
        var plain = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Sync", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }))).GetProperty("meeting").GetProperty("id").GetGuid();
        (await RefusedAsync(await org.Client.PostAsync($"/api/v1/meetings/{plain}/event-chat", null))).Should().Be((HttpStatusCode.BadRequest, "event_chat_events_only"));
    }

    [Fact]
    public async Task Attendees_get_and_answer_the_town_halls_polls_while_the_events_policy_allows_apps_for_everyone()
    {
        // T-811: "Get real-time feedback from your audience by creating a poll during a town hall."; BroadcastPremiumApps.
        var tenant = "tp-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var ann = await PersonAsync(tenant, "Ann");
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-tp");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "All hands", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = Array.Empty<Guid>(),
            @public = false,
        }));
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }));
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null));
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { }));
        var poll = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/polls",
            new { clientMessageId = Guid.CreateVersion7(), question = "Which topic next?", options = new[] { "Roadmap", "Hiring" }, shareResults = true })))
            .GetProperty("poll").GetProperty("id").GetGuid();

        // Ann reads none of the event's chat, but gets its poll and answers it.
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages").EnumerateArray().Should().BeEmpty();
        var listed = (await DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{id}/townhall/polls"))).EnumerateArray().Single();
        (listed.GetProperty("id").GetGuid(), listed.GetProperty("question").GetString()).Should().Be((poll, "Which topic next?"));
        var answered = await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/polls/{poll}/vote", new { choices = new[] { 1 } }));
        answered.GetProperty("myChoices").EnumerateArray().Select(c => c.GetInt32()).Should().Equal(1);
        (await DataAsync(await org.Client.GetAsync($"/api/v1/polls/{poll}"))).GetProperty("responses").GetInt32().Should().Be(1);
        // The organiser reads the poll in the chat itself: the list is for attendees.
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/townhall/polls"))).EnumerateArray().Should().BeEmpty();

        // Apps for everyone off in the organiser's events policy: attendees get no polls.
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.LiveEvents, name = "No apps for everyone", settings = new { broadcastPremiumApps = false } }));
        (await DataAsync(await ann.Client.GetAsync($"/api/v1/meetings/{id}/townhall/polls"))).EnumerateArray().Should().BeEmpty();
        (await ann.Client.PutAsJsonAsync($"/api/v1/polls/{poll}/vote", new { choices = new[] { 2 } })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_organiser_turns_on_the_attendee_chat_where_the_events_policy_allows_and_everyone_in_the_town_hall_may_write()
    {
        // T-647: organisers "can turn on Meeting chat in their Meeting options to allow attendees to send and view chat messages";
        // TownhallChatExperience None: "Organizers with this policy can't turn on chat for their attendees."
        var tenant = "tc-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var ann = await PersonAsync(tenant, "Ann");
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-tc");
        (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("townhallChat").GetBoolean().Should().BeTrue();
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "Launch", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = Array.Empty<Guid>(),
            @public = false,
        }));
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("attendeeChat").GetBoolean().Should().BeFalse("off until turned on");

        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null));
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { }));
        CallPermissions PermissionsOf(JsonElement ticket) => (CallPermissions)ticket.GetProperty("permissions").GetInt32();
        PermissionsOf(await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().NotHaveFlag(CallPermissions.Comment);

        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { attendeeChat = true }));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("attendeeChat").GetBoolean().Should().BeTrue();
        PermissionsOf(await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().HaveFlag(CallPermissions.Comment);
        PermissionsOf(await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().HaveFlag(CallPermissions.Comment);

        // The events policy takes it away: the option cannot be turned on again.
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.LiveEvents, name = "No attendee chat", settings = new { townhallChatExperience = "None" } }));
        (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("townhallChat").GetBoolean().Should().BeFalse();
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { attendeeChat = false }));
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { attendeeChat = true }));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("attendeeChat").GetBoolean().Should().BeFalse();

        // Other meetings have no attendee chat.
        var plain = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Sync", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }))).GetProperty("meeting").GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{plain}/options", new { attendeeChat = true }));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{plain}/options"))).GetProperty("attendeeChat").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task The_events_policy_sets_how_sharp_and_how_rich_a_town_halls_presenters_video_is()
    {
        // T-670 "TownhallMaxResolution" (default MicrosoftManaged: 720p here) and "HighBitrateForTownhall" (default Disabled).
        var tenant = "tr-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-tr");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "Launch", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = Array.Empty<Guid>(),
            @public = false,
        }));
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{meeting.GetProperty("conversationId").GetGuid()}/calls", new { video = true })))
            .GetProperty("id").GetGuid();
        async Task<(int, bool)> VideoAsync()
        {
            var video = (await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("video");
            return (video.GetProperty("maxHeight").GetInt32(), video.GetProperty("highBitrate").GetBoolean());
        }

        (await VideoAsync()).Should().Be((720, false));
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.LiveEvents, name = "Events",
            settings = new { townhallMaxResolution = "Max1080p", highBitrateForTownhall = "Enabled" } }));
        (await VideoAsync()).Should().Be((1080, true));

        // Other meetings carry no such limit.
        var plain = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Sync", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var plainCall = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{plain.GetProperty("meeting").GetProperty("conversationId").GetGuid()}/calls",
            new { video = true }))).GetProperty("id").GetGuid();
        var none = (await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{plainCall}/ticket", null))).GetProperty("video");
        none.ValueKind.Should().NotBe(JsonValueKind.Object);
    }

    [Fact]
    public async Task Someone_given_production_control_starts_and_ends_the_town_hall_but_changes_no_roles()
    {
        var tenant = "tp-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        var other = await PersonAsync(tenant, "Other");
        var ann = await PersonAsync(tenant, "Ann");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-tp");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "Launch", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = new[] { speaker.Id },
            @public = false,
        }));
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);

        // By default only the organisers control production: the presenter cannot start it.
        (await RefusedAsync(await speaker.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null))).Item1.Should().Be(HttpStatusCode.Forbidden);

        // "Specific people" must already be in the town hall (T-334).
        var options = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!;
        options["productionControl"].GetString().Should().Be("Organizers");
        options["productionControl"] = JsonSerializer.SerializeToElement("Specific");
        options["producerIds"] = JsonSerializer.SerializeToElement(new[] { other.Id });
        (await RefusedAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options))).Should()
            .Be((HttpStatusCode.BadRequest, "meeting_producer_not_invited"));
        options["producerIds"] = JsonSerializer.SerializeToElement(new[] { speaker.Id });
        // "Manage what attendees see" off: production control stays (start, end) but no one manages the audience's screen.
        options["attendeeView"] = JsonSerializer.SerializeToElement("Off");
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        var offCall = (await DataAsync(await speaker.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        ((CallPermissions)(await DataAsync(await speaker.Client.PostAsync($"/api/v1/calls/{offCall}/ticket", null))).GetProperty("permissions").GetInt32())
            .Should().NotHaveFlag(CallPermissions.Produce);
        options["attendeeView"] = JsonSerializer.SerializeToElement("Preview");
        var saved = await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        saved.GetProperty("attendeeView").GetString().Should().Be("Preview");
        saved.GetProperty("producerIds").EnumerateArray().Select(x => x.GetGuid()).Should().Equal(speaker.Id);

        // The producer opens the room, starts the town hall, then ends it for everyone; changing a role stays the organisers'.
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { }));
        var callId = offCall; // the same room: options apply to people as they join
        var ticket = await DataAsync(await speaker.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        ((CallPermissions)ticket.GetProperty("permissions").GetInt32()).Should().HaveFlag(CallPermissions.Produce, "they manage what attendees see");
        await DataAsync(await speaker.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null));
        var annTicket = await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        ((CallPermissions)annTicket.GetProperty("permissions").GetInt32()).Should().NotHaveFlag(CallPermissions.Produce);
        (await RefusedAsync(await speaker.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/participants/{ann.Id}/role", new { role = (int)CallRole.Presenter })))
            .Item1.Should().Be(HttpStatusCode.Forbidden);
        ((CallState)(await DataAsync(await speaker.Client.PostAsync($"/api/v1/calls/{callId}/end", null))).GetProperty("state").GetInt32()).Should().Be(CallState.Ended);
    }

    [Fact]
    public async Task Organisers_and_presenters_preview_the_live_town_hall_as_its_audience_without_being_counted()
    {
        // T-660: "preview a town hall as an attendee to monitor the event experience from the audience's point of view".
        var tenant = "tv-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        var ann = await PersonAsync(tenant, "Ann");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-tv");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "Launch", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = new[] { speaker.Id },
            @public = false,
        }));
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        (await RefusedAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/preview", null))).Should().Be((HttpStatusCode.Conflict, "townhall_not_live"));
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null));
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { }));
        (await RefusedAsync(await ann.Client.PostAsync($"/api/v1/meetings/{id}/townhall/preview", null))).Item1.Should().Be(HttpStatusCode.Forbidden);

        var preview = await DataAsync(await speaker.Client.PostAsync($"/api/v1/meetings/{id}/townhall/preview", null));
        preview.GetProperty("role").GetInt32().Should().Be((int)CallRole.Attendee);
        var rights = (CallPermissions)preview.GetProperty("permissions").GetInt32();
        rights.Should().NotHaveFlag(CallPermissions.Microphone).And.NotHaveFlag(CallPermissions.Camera).And.NotHaveFlag(CallPermissions.Produce);
        preview.GetProperty("participant").GetString().Should().NotBe(speaker.Id.ToString("N"), "the preview never replaces the presenter's own connection");
        (await DataAsync(await speaker.Client.PostAsync($"/api/v1/meetings/{id}/townhall/preview", null))).GetProperty("participant").GetString()
            .Should().Be(preview.GetProperty("participant").GetString(), "opening it again takes over the earlier preview");
        // Not in the room's people, so not in the attendance.
        (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("participants").EnumerateArray()
            .Select(p => p.GetProperty("userId").GetGuid()).Should().NotContain(speaker.Id);
    }

    [Fact]
    public async Task Restarting_sends_the_audience_back_to_wait_for_the_start_while_the_organisers_stay()
    {
        // T-658: attendees "return to the join screen, where they can rejoin"; presenters and producers "join the green room".
        var tenant = "tr-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        var ann = await PersonAsync(tenant, "Ann");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-tr");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "Launch", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = new[] { speaker.Id },
            @public = false,
        }));
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await speaker.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        // Not live yet: nothing to restart.
        (await RefusedAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/restart", null))).Should().Be((HttpStatusCode.Conflict, "townhall_not_live"));
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null));
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { }));
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var heard = new System.Collections.Concurrent.ConcurrentQueue<NodeCommand>();
        await valkey.GetSubscriber().SubscribeAsync(RedisChannel.Pattern(NodeCommand.ChannelFor("*")), (_, value) =>
        {
            if (NodeCommand.Parse(value.ToString()) is { CallId: var call } command && call == callId) heard.Enqueue(command);
        });

        // Only those with production control restart it.
        (await RefusedAsync(await speaker.Client.PostAsync($"/api/v1/meetings/{id}/townhall/restart", null))).Item1.Should().Be(HttpStatusCode.Forbidden);
        var restarted = await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/restart", null));
        restarted.GetProperty("eventStartedAt").ValueKind.Should().Be(JsonValueKind.Null);
        var until = DateTime.UtcNow.AddSeconds(10);
        while (heard.IsEmpty && DateTime.UtcNow < until) await Task.Delay(20);
        heard.Should().ContainSingle().Which.Should().Be(new NodeCommand(callId, NodeAction.Restart, ann.Id.ToString("N")), "only the audience is sent back");

        // Ann waits for the start again; the organisers and presenters are still in; once started, Ann comes back in.
        (await RefusedAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().Be((HttpStatusCode.Conflict, "call_in_lobby"));
        await DataAsync(await speaker.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null));
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
    }

    [Fact]
    public async Task Attendees_watch_only_wait_for_the_start_see_the_stage_not_each_other_and_their_questions_are_moderated()
    {
        var tenant = "th-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-th");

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

        // A town hall kept to the organisation takes nobody without an account, even with its link (BUG-074).
        using (var guest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/guest/meetings/{code}/join") { Content = JsonContent.Create(new { name = "Outsider" }) })
        {
            (await RefusedAsync(await stack.Client(language: "en").SendAsync(guest))).Should().Be((HttpStatusCode.Forbidden, "anonymous_join_disabled"));
        }

        // Ann's question waits for a moderator before Bob sees it.
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/questions", new { text = "When is the next release?" }));
        (await DataAsync(await bob.Client.GetAsync($"/api/v1/meetings/{id}/questions"))).GetArrayLength().Should().Be(0);
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/questions"))).GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task An_attendee_who_opened_the_room_by_arriving_first_is_announced_when_let_in_so_the_count_of_watchers_is_right()
    {
        var tenant = "th-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var ann = await PersonAsync(tenant, "Ann");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-th");

        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "Early bird", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = Array.Empty<Guid>(),
            @public = false,
        }));
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        // Ann is first: opening the link starts the room's call, and she waits.
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { }));
        var callId = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        (await RefusedAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).Should().Be((HttpStatusCode.Conflict, "call_in_lobby"));
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null));

        // Let in, she comes in: the organiser's app hears she is in (BUG-127), as it would of anyone else.
        await using var events = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var inRoom = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await events.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(org.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId == org.Id && userEvent.Type == "call.changed" && userEvent.Payload.GetProperty("call").GetProperty("participants").EnumerateArray()
                    .Any(p => p.GetProperty("userId").GetGuid() == ann.Id && p.GetProperty("response").GetInt32() == (int)CallResponse.Joined))
            {
                inRoom.TrySetResult(userEvent);
            }
        });
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await inRoom.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_public_town_hall_lets_people_without_an_account_watch_once_it_has_started()
    {
        var tenant = "th-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-th2");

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
    [Fact]
    public async Task A_town_halls_external_presenter_comes_in_with_their_own_link_before_the_start_even_when_only_the_organisation_may_watch()
    {
        // T-864: "Easily add up to 20 presenters from outside your org to your town hall."; "a unique join link that will allow them to enter the
        // event without waiting in the lobby."
        var tenant = "te-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-te");
        var startAt = DateTimeOffset.UtcNow.AddMinutes(5);
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "Results", startAt, endAt = startAt.AddHours(1), timeZone = "UTC", presenterIds = new[] { speaker.Id }, @public = false,
        }));
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        var url = $"/api/v1/meetings/{id}/webinar/external-presenters";
        var email = $"sam-{tenant}@ext.test";
        (await speaker.Client.PostAsJsonAsync(url, new { name = "Sam", email })).StatusCode.Should().Be(HttpStatusCode.Forbidden, "only the organiser adds presenters");
        var link = (await DataAsync(await org.Client.PostAsJsonAsync(url, new { name = "Sam", email }))).GetProperty("link").GetString()!;
        link.Should().Contain($"/presenter/{code}?t=");
        var token = link[(link.IndexOf("?t=", StringComparison.Ordinal) + 3)..];

        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }));
        var anon = stack.Client(language: "en");
        (await RefusedAsync(await anon.PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join", new { name = "Viewer" }))).Should().Be((HttpStatusCode.Forbidden, "anonymous_join_disabled"));
        var join = await DataAsync(await anon.PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join", new { webinarToken = token }));
        ((GuestState)join.GetProperty("state").GetInt32()).Should().Be(GuestState.Admitted, "presenters are in before the start");
        ((CallRole)join.GetProperty("ticket").GetProperty("role").GetInt32()).Should().Be(CallRole.Presenter);

        // Invited by mail with that link; told of a new time, and that they are off.
        using var http = new HttpClient { BaseAddress = stack.MailApi };
        async Task<List<JsonElement>> MailsAsync(int count)
        {
            for (var i = 0; ; i++)
            {
                await stack.Api.Services.GetRequiredService<BlueChat.Infrastructure.Meetings.MeetingMails>().RunAsync(CancellationToken.None);
                var found = (await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + email)}")).GetProperty("messages").EnumerateArray().ToList();
                if (found.Count >= count || i == 100)
                {
                    return found;
                }

                await Task.Delay(100);
            }
        }

        var first = (await MailsAsync(1)).Should().ContainSingle().Subject;
        (await http.GetFromJsonAsync<JsonElement>($"/api/v1/message/{first.GetProperty("ID").GetString()}")).GetProperty("Text").GetString().Should().Contain($"/presenter/{code}?t={token}");
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", new
        {
            title = "Results", startAt = startAt.AddDays(1), endAt = startAt.AddDays(1).AddHours(1), timeZone = "UTC", invitees = new[] { new { userId = speaker.Id } },
        }));
        (await MailsAsync(2)).Should().HaveCount(2, "the new time");
        await DataAsync(await org.Client.DeleteAsync($"{url}/{(await DataAsync(await org.Client.GetAsync(url)))[0].GetProperty("id").GetGuid()}"));
        (await MailsAsync(3)).Should().HaveCount(3, "taken off");
        (await anon.PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join", new { webinarToken = token })).StatusCode.Should().NotBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Once_the_origin_is_busy_the_audience_goes_to_an_edge_that_relays_from_it_and_the_stage_stays()
    {
        var tenant = "th-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var viewer = await PersonAsync(tenant, "Viewer");
        var edge = "node-e" + Guid.NewGuid().ToString("N")[..6];
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        async Task UpAsync(string id, int people, int capacity) => await MediaNodes.ReportAsync(valkey.GetDatabase(),
            new MediaNodeInfo(id, $"wss://{id}.media.test/media/ws", people, capacity, DateTimeOffset.UtcNow, $"ws://{id}:8080"), new Dictionary<Guid, int>());

        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "Big one", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = Array.Empty<Guid>(), @public = false,
        }));
        var (id, chat, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        await UpAsync("node-origin", 0, 300);
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/townhall/start", null));
        // The node the call is hosted on (other tests' nodes are live too): its reports are what this test says.
        string origin;
        var (scope, db) = stack.Db();
        await using (scope)
        {
            origin = db.Calls.IgnoreQueryFilters().Single(c => c.Id == callId).NodeId;
        }

        await DataAsync(await viewer.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { }));

        static JsonElement Claims(JsonElement ticket) => JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(
            ticket.GetProperty("ticket").GetString()!.Split('.')[1])).RootElement;

        // With room on the origin, everyone joins there.
        await UpAsync(origin, 5, 10);
        await UpAsync(edge, 0, 300);
        var early = await DataAsync(await viewer.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        Claims(early).GetProperty("node").GetString().Should().Be(origin);

        // The origin at 80 %: the audience goes to an edge; the edge (not the browser) gets the origin's relay and a Relay ticket.
        var commands = new System.Collections.Concurrent.ConcurrentQueue<(string Channel, NodeCommand Command)>();
        await valkey.GetSubscriber().SubscribeAsync(RedisChannel.Pattern(NodeCommand.ChannelFor("*")), (channel, value) =>
        {
            if (NodeCommand.Parse(value.ToString()) is { CallId: var id, Action: NodeAction.Upstream } command && id == callId) commands.Enqueue((channel.ToString(), command));
        });
        await UpAsync(origin, 8, 10);
        var later = await DataAsync(await viewer.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var claims = Claims(later);
        var chosen = claims.GetProperty("node").GetString();
        chosen.Should().NotBe(origin, "an edge with room (this test's or another live one)");
        later.GetProperty("signalUrl").GetString().Should().Be($"wss://{chosen}.media.test/media/ws");
        claims.TryGetProperty("upt", out _).Should().BeFalse("a browser never holds a Relay ticket (security review)");
        for (var i = 0; i < 100 && commands.IsEmpty; i++)
        {
            await Task.Delay(50);
        }

        commands.TryDequeue(out var sent).Should().BeTrue();
        sent.Channel.Should().Be(NodeCommand.ChannelFor(chosen!));
        sent.Command.Upstream.Should().Be($"ws://{origin}:8080/media/relay");
        var relay = JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(sent.Command.Ticket!.Split('.')[1])).RootElement;
        (relay.GetProperty("node").GetString(), (CallPermissions)relay.GetProperty("perm").GetInt32()).Should().Be((origin, CallPermissions.Relay));

        // The organiser stays on the origin.
        Claims(await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("node").GetString().Should().Be(origin);

        // People on both nodes count for the call (each node reports its own).
        await MediaNodes.ReportPeopleAsync(valkey.GetDatabase(), origin, callId, [org.Id]);
        await MediaNodes.ReportPeopleAsync(valkey.GetDatabase(), edge, callId, [viewer.Id]);
        (await stack.Api.Services.GetRequiredService<MediaNodes>().PeopleAsync(callId)).Should().BeEquivalentTo([org.Id, viewer.Id]);
    }
}
