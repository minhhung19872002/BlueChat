using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Meetings;
using BlueChat.Infrastructure.Realtime;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

namespace BlueChat.IntegrationTests;

/// <summary>Scheduled meetings (spec §9.2, T-140): who sees them, who changes them, SEQUENCE, the meeting's chat.</summary>
[Collection(StackCollection.Name)]
public sealed class MeetingsTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static object Body(string title, DateTimeOffset start, object[] invitees, string? rrule = null, string zone = "Asia/Ho_Chi_Minh") => new
    {
        title, descriptionHtml = "<p>Agenda</p>", startAt = start, endAt = start.AddMinutes(30), timeZone = zone, recurrence = rrule, invitees,
    };

    [Fact]
    public async Task Open_calendars_are_told_when_a_meeting_is_made_answered_changed_or_cancelled()
    {
        // BUG-199: the invited person's calendar showed the meeting only after leaving the page and coming back.
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var told = System.Threading.Channels.Channel.CreateUnbounded<Guid>();
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        foreach (var channel in new[] { org.Id, an.Id, binh.Id }.Select(id => ValkeyUserEventPublisher.ChannelFor(id)).Distinct())
        {
            await valkey.GetSubscriber().SubscribeAsync(channel, (_, value) =>
            {
                var e = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
                if (e.Type == "meeting.changed" && (e.UserId == org.Id || e.UserId == an.Id || e.UserId == binh.Id))
                {
                    told.Writer.TryWrite(e.UserId);
                }
            });
        }

        async Task ToldAsync(string what, params Guid[] people)
        {
            var seen = new List<Guid>();
            while (seen.Count < people.Length)
            {
                seen.Add(await told.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20)));
            }

            await Task.Delay(300);
            while (told.Reader.TryRead(out var more))
            {
                seen.Add(more);
            }

            seen.Should().BeEquivalentTo(people, what);
        }

        var start = DateTimeOffset.UtcNow.AddDays(3);
        object[] both = [new { userId = an.Id, required = true }, new { userId = binh.Id, required = true }];
        var id = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Plan", start, both)))).GetProperty("meeting").GetProperty("id").GetGuid();
        await ToldAsync("invited", org.Id, an.Id, binh.Id);
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = (int)MeetingResponse.Accepted }));
        await ToldAsync("answered", org.Id, an.Id);
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Plan", start.AddHours(1), [new { userId = an.Id, required = true }])));
        await ToldAsync("changed, and Binh taken off it", org.Id, an.Id, binh.Id);
        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/cancel", null));
        await ToldAsync("cancelled", org.Id, an.Id);
    }

    [Fact]
    public async Task The_scheduler_shades_the_time_outside_someones_work_hours()
    {
        // T-485: Binh works 09:00-17:00 Monday to Friday in Vietnam (02:00-10:00 UTC); the weekend and the evening are outside them.
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var binh = await PersonAsync(tenant, "Binh");
        var me = await PersonAsync(tenant, "Me");
        await StackFixture.DataAsync(await binh.Client.PutAsJsonAsync("/api/v1/presence/work-hours",
            new { startMinute = 540, endMinute = 1020, days = 0b0111110, timeZone = "Asia/Ho_Chi_Minh" }));
        var saturday = new DateTimeOffset(2027, 2, 27, 0, 0, 0, TimeSpan.Zero);
        var found = await StackFixture.DataAsync(await me.Client.PostAsJsonAsync("/api/v1/meetings/availability",
            new { userIds = new[] { binh.Id, me.Id }, from = saturday, to = saturday.AddDays(3) }));
        var people = found.EnumerateArray().ToDictionary(p => p.GetProperty("userId").GetGuid(), p => p.GetProperty("busy"));
        people[binh.Id].EnumerateArray().Select(slot => (slot.GetProperty("startAt").GetDateTimeOffset(), slot.GetProperty("endAt").GetDateTimeOffset(),
            slot.GetProperty("kind").GetInt32())).Should().Equal(
            (saturday, saturday.AddDays(2).AddHours(2), 3), (saturday.AddDays(2).AddHours(10), saturday.AddDays(3), 3));
        people[me.Id].GetArrayLength().Should().Be(0, "no work hours set");
    }

    [Fact]
    public async Task The_scheduler_gives_the_time_zone_people_set_and_never_guesses_one()
    {
        // T-983: the zone in their settings, else that of their work hours (both on their profile card); nothing set is null, not the organisation's.
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var me = await PersonAsync(tenant, "Me");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var chi = await PersonAsync(tenant, "Chi");
        var dung = await PersonAsync(tenant, "Dung");
        var hours = new { startMinute = 540, endMinute = 1020, days = 0b0111110, timeZone = "Europe/Paris" };
        await StackFixture.DataAsync(await an.Client.PutAsJsonAsync("/api/v1/presence/work-hours", hours));
        await StackFixture.DataAsync(await binh.Client.PutAsJsonAsync("/api/v1/presence/work-hours", hours));
        var settings = (await StackFixture.DataAsync(await an.Client.GetAsync("/api/v1/me/settings"))).Deserialize<Dictionary<string, object?>>()!;
        settings["timeZone"] = "Asia/Tokyo";
        await StackFixture.DataAsync(await an.Client.PutAsJsonAsync("/api/v1/me/settings", settings));
        // A usual week of work locations alone also stores a zone, which the profile card does not show: it stays private.
        await StackFixture.DataAsync(await dung.Client.PutAsJsonAsync("/api/v1/presence/work-plan",
            new { days = new int?[] { null, 1, 1, 1, 1, 1, null }, timeZone = "America/New_York" }));

        var day = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
        async Task<List<(Guid, string?)>> ZonesAsync(Person who) => (await StackFixture.DataAsync(await who.Client.PostAsJsonAsync("/api/v1/meetings/availability",
            new { userIds = new[] { an.Id, binh.Id, chi.Id, dung.Id }, from = day, to = day.AddDays(1) }))).EnumerateArray()
            .Select(p => (p.GetProperty("userId").GetGuid(), p.GetProperty("timeZone").GetString())).ToList();
        (await ZonesAsync(me)).Should().Equal((an.Id, "Asia/Tokyo"), (binh.Id, "Europe/Paris"), (chi.Id, null), (dung.Id, null));
        (await ZonesAsync(await PersonAsync("meet-" + Guid.NewGuid().ToString("N")[..10], "Elsewhere"))).Should().BeEmpty("people of another organisation are unknown");
        var guest = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Gail") with { Guest = true }), "en");
        (await guest.PostAsJsonAsync("/api/v1/meetings/availability", new { userIds = new[] { an.Id }, from = day, to = day.AddDays(1) }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "guests do not see profiles either");
    }

    [Fact]
    public async Task The_scheduler_shows_when_people_are_busy_or_tentative_and_nothing_else()
    {
        // T-347: organiser and accepted = busy; tentative or unanswered = tentative; declined and cancelled = free; series expanded.
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var me = await PersonAsync(tenant, "Me");
        var day = new DateTimeOffset(2027, 3, 1, 2, 0, 0, TimeSpan.Zero);
        async Task<Guid> MeetAsync(string title, DateTimeOffset start, string? rrule = null) => (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body(title, start, [new { userId = an.Id, required = true }, new { userId = binh.Id, required = true }], rrule, "UTC"))))
            .GetProperty("meeting").GetProperty("id").GetGuid();
        var morning = await MeetAsync("Secret plan", day);
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{morning}/response", new { response = (int)MeetingResponse.Accepted }));
        await StackFixture.DataAsync(await binh.Client.PostAsJsonAsync($"/api/v1/meetings/{morning}/response", new { response = (int)MeetingResponse.Declined }));
        await MeetAsync("Daily", day.AddHours(3), "FREQ=DAILY;COUNT=5");
        var cancelled = await MeetAsync("Dropped", day.AddHours(5));
        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{cancelled}/cancel", null));

        var response = await me.Client.PostAsJsonAsync("/api/v1/meetings/availability", new { userIds = new[] { an.Id, binh.Id, org.Id }, from = day.AddHours(-1), to = day.AddDays(2) });
        var raw = await response.Content.ReadAsStringAsync();
        raw.Should().NotContain("Secret plan", "only times are shown");
        var people = (await StackFixture.DataAsync(response)).EnumerateArray().ToDictionary(p => p.GetProperty("userId").GetGuid(), p => p.GetProperty("busy"));
        people[an.Id].EnumerateArray().Select(slot => (slot.GetProperty("startAt").GetDateTimeOffset(), slot.GetProperty("kind").GetInt32())).Should().Equal(
            (day, 0), (day.AddHours(3), 1), (day.AddDays(1).AddHours(3), 1));
        people[binh.Id].GetArrayLength().Should().Be(2, "declined the morning, has not answered the daily");
        people[org.Id].EnumerateArray().Select(slot => slot.GetProperty("kind").GetInt32()).Should().Equal(0, 0, 0);

        // T-349: each person's own "Show as" wins: An shows the morning as out of office, the daily series as free.
        var daily = (await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings?from={Uri.EscapeDataString(day.ToString("O"))}&to={Uri.EscapeDataString(day.AddDays(1).ToString("O"))}")))
            .EnumerateArray().First(m => m.GetProperty("title").GetString() == "Daily").GetProperty("id").GetGuid();
        (await StackFixture.DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/{morning}/show-as", new { showAs = (int)MeetingShowAs.OutOfOffice })))
            .GetProperty("myShowAs").GetInt32().Should().Be((int)MeetingShowAs.OutOfOffice);
        await StackFixture.DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/{daily}/show-as", new { showAs = (int)MeetingShowAs.Free }));
        (await me.Client.PutAsJsonAsync($"/api/v1/meetings/{morning}/show-as", new { showAs = 1 })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var shown = await StackFixture.DataAsync(await me.Client.PostAsJsonAsync("/api/v1/meetings/availability", new { userIds = new[] { an.Id }, from = day.AddHours(-1), to = day.AddDays(2) }));
        shown[0].GetProperty("busy").EnumerateArray().Select(slot => (slot.GetProperty("startAt").GetDateTimeOffset(), slot.GetProperty("kind").GetInt32()))
            .Should().Equal((day, 2));
        (await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{morning}"))).GetProperty("myShowAs").GetInt32().Should().Be(0, "the organiser's own stays Busy");

        // T-1005: each person's own reminder, which leaves their "Show as" alone; null is as their settings say, which is 15 minutes to begin with.
        async Task<JsonElement> RemindAsync(int? minutes) => await StackFixture.DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/{morning}/reminder", new { minutes }));
        var reminded = await RemindAsync(60);
        (reminded.GetProperty("myReminder").GetInt32(), reminded.GetProperty("myShowAs").GetInt32()).Should().Be((60, (int)MeetingShowAs.OutOfOffice));
        (await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{morning}"))).TryGetProperty("myReminder", out var theirs).Should().Be(theirs.ValueKind == JsonValueKind.Null, "it is An's own");
        (await an.Client.PutAsJsonAsync($"/api/v1/meetings/{morning}/reminder", new { minutes = 7 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await me.Client.PutAsJsonAsync($"/api/v1/meetings/{morning}/reminder", new { minutes = 15 })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (!(await RemindAsync(null)).TryGetProperty("myReminder", out var usual) || usual.ValueKind == JsonValueKind.Null).Should().BeTrue();
        (await StackFixture.DataAsync(await an.Client.GetAsync("/api/v1/me"))).GetRawText().Should().Contain("\"meetingReminder\":15");

        // T-727: each person files the meeting under their own colour categories.
        (await StackFixture.DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/{morning}/categories", new { categories = new[] { "green", "red", "green" } })))
            .GetProperty("myCategories").EnumerateArray().Select(c => c.GetString()).Should().Equal("red", "green");
        (await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{morning}"))).GetProperty("myCategories").GetArrayLength().Should().Be(0, "An's own only");
        (await an.Client.PutAsJsonAsync($"/api/v1/meetings/{morning}/categories", new { categories = new[] { "pink" } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await me.Client.PutAsJsonAsync($"/api/v1/meetings/{morning}/categories", new { categories = new[] { "red" } })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Moving the morning meeting: it does not count against its own new time.
        (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings/availability", new { userIds = new[] { an.Id }, from = day, to = day.AddHours(1), except = morning })))
            [0].GetProperty("busy").GetArrayLength().Should().Be(0);
        (await me.Client.PostAsJsonAsync("/api/v1/meetings/availability", new { userIds = new[] { an.Id }, from = day, to = day.AddDays(15) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var other = await PersonAsync("meet-" + Guid.NewGuid().ToString("N")[..10], "Elsewhere");
        (await StackFixture.DataAsync(await other.Client.PostAsJsonAsync("/api/v1/meetings/availability", new { userIds = new[] { an.Id }, from = day, to = day.AddDays(1) })))
            .GetArrayLength().Should().Be(0, "people of another organisation are unknown");
    }

    [Fact]
    public async Task A_meeting_is_seen_by_its_people_changed_by_its_organiser_and_every_change_raises_its_sequence()
    {
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var outsider = await PersonAsync(tenant, "Outsider");
        var monday = DateTime.UtcNow.Date.AddDays(7 - ((int)DateTime.UtcNow.DayOfWeek + 6) % 7);
        var start = new DateTimeOffset(monday.AddHours(3), TimeSpan.Zero); // a Monday, 10:00 in Hanoi

        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Sprint review", start, [new { userId = an.Id, required = true }, new { email = "Guest@Example.COM", required = false }],
                rrule: "FREQ=WEEKLY;BYDAY=MO,WE;COUNT=10")));
        var passcode = created.GetProperty("passcode").GetString()!;
        passcode.Should().HaveLength(6);
        var meeting = created.GetProperty("meeting");
        var id = meeting.GetProperty("id").GetGuid();
        meeting.GetProperty("joinCode").GetString().Should().MatchRegex("^[1-9][0-9]{11}$");
        meeting.GetProperty("sequence").GetInt32().Should().Be(0);
        meeting.GetProperty("invitees").EnumerateArray().Select(i => i.GetProperty("email").GetString()).Should().Contain("guest@example.com");

        // An is invited: sees it in her range, answers; the outsider does not see it at all.
        var hers = await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings?from={Uri.EscapeDataString(start.AddDays(-1).ToString("O"))}&to={Uri.EscapeDataString(start.AddDays(1).ToString("O"))}"));
        hers.EnumerateArray().Select(m => m.GetProperty("id").GetGuid()).Should().Contain(id);
        // Weekly on Monday and Wednesday, ten times: the next three weeks hold six of them (T-141).
        var weeks = await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings?from={Uri.EscapeDataString(start.ToString("O"))}&to={Uri.EscapeDataString(start.AddDays(21).ToString("O"))}"));
        var times = weeks.EnumerateArray().Where(m => m.GetProperty("id").GetGuid() == id).Select(m => m.GetProperty("startAt").GetDateTimeOffset()).ToList();
        times.Should().HaveCount(6).And.BeInAscendingOrder().And.OnlyContain(t => t.DayOfWeek == DayOfWeek.Monday || t.DayOfWeek == DayOfWeek.Wednesday);
        var answered = await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = (int)MeetingResponse.Tentative }));
        answered.GetProperty("myResponse").GetInt32().Should().Be((int)MeetingResponse.Tentative);
        // "RSVP with note" (T-549): the organiser is told of the answer, with the note; a note over 500 characters is refused.
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response",
            new { response = (int)MeetingResponse.Declined, note = " Out that week " }));
        var told = (await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Where(e => e.GetProperty("kind").GetInt32() == (int)ActivityKind.MeetingResponse).ToList();
        told.Should().HaveCount(2);
        told.Select(e => e.GetProperty("detail").GetString()).Should().Contain($"{(int)MeetingResponse.Declined}|Sprint review");
        told.Select(e => e.TryGetProperty("preview", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null).Should().Contain("Out that week");
        (await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = (int)MeetingResponse.Accepted, note = new string('x', 501) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = (int)MeetingResponse.Tentative }));
        (await outsider.Client.GetAsync($"/api/v1/meetings/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await an.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Taken over", start, []))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // The organiser adds Binh and drops the guest: SEQUENCE 1, An keeps her answer, Binh joins the meeting's chat.
        var updated = await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}",
            Body("Sprint review (moved)", start.AddHours(1), [new { userId = an.Id, required = true }, new { userId = binh.Id, required = false }])));
        updated.GetProperty("sequence").GetInt32().Should().Be(1);
        updated.GetProperty("title").GetString().Should().Be("Sprint review (moved)");
        var invitees = updated.GetProperty("invitees").EnumerateArray().ToList();
        invitees.Should().HaveCount(2);
        invitees.Single(i => i.GetProperty("userId").GetGuid() == an.Id).GetProperty("response").GetInt32().Should().Be((int)MeetingResponse.Tentative);
        var chat = updated.GetProperty("conversationId").GetGuid();
        (await binh.Client.GetAsync($"/api/v1/chats/{chat}/messages?limit=5")).StatusCode.Should().Be(HttpStatusCode.OK);

        var cancelled = await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/cancel", null));
        cancelled.GetProperty("cancelled").GetBoolean().Should().BeTrue();
        cancelled.GetProperty("sequence").GetInt32().Should().Be(2);
        (await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Again", start, []))).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var (scope, db) = stack.Db();
        await using (scope)
        {
            var row = await db.Meetings.IgnoreQueryFilters().SingleAsync(m => m.Id == id);
            row.PasscodeHash.Should().StartWith("pbkdf2$").And.NotContain(passcode);
            MeetingRules.PasscodeMatches(passcode, row.PasscodeHash).Should().BeTrue();
            MeetingRules.PasscodeMatches("wrong1", row.PasscodeHash).Should().BeFalse();
            (await db.Conversations.IgnoreQueryFilters().SingleAsync(c => c.Id == chat)).Type.Should().Be(ConversationType.Meeting);
        }
    }

    private async Task<List<string>> CalendarsTo(string address, int count)
    {
        using var http = new HttpClient { BaseAddress = stack.MailApi };
        // Up to a minute: on a busy machine (the whole suite with browsers) the mail took longer than 15 s once (BUG-069).
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            await stack.Api.Services.GetRequiredService<MeetingMails>().RunAsync(CancellationToken.None);
            var search = await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + address)}");
            var ids = search.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("ID").GetString()!).ToList();
            if (ids.Count >= count || DateTime.UtcNow > deadline)
            {
                var raws = new List<string>();
                foreach (var id in ids)
                {
                    raws.Add(await http.GetStringAsync($"/api/v1/message/{id}/raw"));
                }

                return raws;
            }

            await Task.Delay(200);
        }
    }

    /// <summary>The text/calendar part of a raw message, decoded.</summary>
    private static string Calendar(string raw)
    {
        var at = raw.IndexOf("Content-Type: text/calendar", StringComparison.Ordinal);
        at.Should().BeGreaterThan(0, "an iMIP mail carries a text/calendar part");
        var body = raw[(raw.IndexOf("\r\n\r\n", at, StringComparison.Ordinal) + 4)..];
        body = body[..body.IndexOf("--", StringComparison.Ordinal)];
        return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(body.Replace("\r\n", "", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task An_invitee_proposes_another_time_and_the_organiser_moves_the_meeting_to_it()
    {
        // T-1007.
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var start = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(9), TimeSpan.Zero);
        object[] people = [new { userId = an.Id, required = true }, new { userId = binh.Id, required = false }];
        var id = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Planning", start, people))))
            .GetProperty("meeting").GetProperty("id").GetGuid();
        Task<HttpResponseMessage> AnswerAsync(Person who, MeetingResponse response, DateTimeOffset? at, Guid? meeting = null) =>
            who.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting ?? id}/response",
                new { response = (int)response, proposal = at is { } from ? new { startAt = from, endAt = from.AddMinutes(45) } : null });
        async Task<JsonElement> SeenAsync(Person who, Guid invitee) => (await StackFixture.DataAsync(await who.Client.GetAsync($"/api/v1/meetings/{id}")))
            .GetProperty("invitees").EnumerateArray().Single(i => i.GetProperty("userId").GetGuid() == invitee);
        static DateTimeOffset? Proposed(JsonElement invitee) =>
            invitee.TryGetProperty("proposedStartAt", out var at) && at.ValueKind == JsonValueKind.String ? at.GetDateTimeOffset() : null;

        // With a tentative answer or a decline, never with yes, and never a time gone by.
        var other = start.AddHours(5);
        (await AnswerAsync(an, MeetingResponse.Accepted, other)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await AnswerAsync(an, MeetingResponse.Tentative, DateTimeOffset.UtcNow.AddHours(-1))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await StackFixture.DataAsync(await AnswerAsync(an, MeetingResponse.Tentative, other));
        await StackFixture.DataAsync(await AnswerAsync(binh, MeetingResponse.Declined, other.AddHours(1)));
        // The organiser sees both, each person their own.
        Proposed(await SeenAsync(org, an.Id)).Should().Be(other);
        Proposed(await SeenAsync(org, binh.Id)).Should().Be(other.AddHours(1));
        Proposed(await SeenAsync(an, an.Id)).Should().Be(other);
        Proposed(await SeenAsync(an, binh.Id)).Should().BeNull();
        (await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Count(e => e.GetProperty("kind").GetInt32() == (int)ActivityKind.MeetingResponse && e.GetProperty("detail").GetString() == "5|Planning").Should().Be(2);
        // The next answer without one takes it back; what the organiser still sees is then not taken.
        await StackFixture.DataAsync(await AnswerAsync(binh, MeetingResponse.Accepted, null));
        Proposed(await SeenAsync(org, binh.Id)).Should().BeNull();
        Task<HttpResponseMessage> AcceptAsync(Person who, Guid proposer, DateTimeOffset at) =>
            who.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/proposal/accept", new { userId = proposer, startAt = at });
        (await AcceptAsync(org, binh.Id, other.AddHours(1))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await AcceptAsync(org, an.Id, other.AddHours(2))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await AcceptAsync(an, an.Id, other)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var moved = await StackFixture.DataAsync(await AcceptAsync(org, an.Id, other));
        moved.GetProperty("startAt").GetDateTimeOffset().Should().Be(other);
        moved.GetProperty("endAt").GetDateTimeOffset().Should().Be(other.AddMinutes(45));
        moved.GetProperty("title").GetString().Should().Be("Planning");
        var row = await SeenAsync(org, an.Id);
        Proposed(row).Should().BeNull();
        row.GetProperty("response").GetInt32().Should().Be((int)MeetingResponse.None, "who proposed has not answered the new time");
        (await SeenAsync(org, binh.Id)).GetProperty("response").GetInt32().Should().Be((int)MeetingResponse.Accepted);

        // A series takes none, nor a meeting whose organiser turned it off.
        var series = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Weekly", start, people, "FREQ=WEEKLY;COUNT=3"))))
            .GetProperty("meeting").GetProperty("id").GetGuid();
        (await AnswerAsync(an, MeetingResponse.Tentative, other, series)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var options = System.Text.Json.Nodes.JsonNode.Parse((await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!;
        options["allowTimeProposals"]!.GetValue<bool>().Should().BeTrue();
        options["allowTimeProposals"] = false;
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        (await AnswerAsync(an, MeetingResponse.Tentative, other.AddHours(3))).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task An_invitee_forwards_a_meeting_unless_the_organiser_turned_forwarding_off()
    {
        // T-458: forwarded people become optional invitees and join the chat; the organiser is told; the organiser can turn it off.
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var chi = await PersonAsync(tenant, "Chi");
        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Design review", DateTimeOffset.UtcNow.AddDays(2), [new { userId = an.Id, required = true }])));
        var id = created.GetProperty("meeting").GetProperty("id").GetGuid();
        async Task<List<JsonElement>> Feed(Person who) =>
            (await StackFixture.DataAsync(await who.Client.GetAsync("/api/v1/activity?filter=all"))).EnumerateArray().ToList();

        // Only an invitee forwards: not the organiser (who changes the meeting instead), not someone outside it.
        (await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/forward", new { userIds = new[] { binh.Id } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await chi.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/forward", new { userIds = new[] { binh.Id } })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var forwarded = await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/forward",
            new { userIds = new[] { binh.Id }, note = "You should be there" }));
        var binhRow = forwarded.GetProperty("invitees").EnumerateArray().Single(i => i.GetProperty("userId").GetGuid() == binh.Id);
        binhRow.GetProperty("required").GetBoolean().Should().BeFalse();
        (await binh.Client.GetAsync($"/api/v1/meetings/{id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await binh.Client.GetAsync($"/api/v1/chats/{forwarded.GetProperty("conversationId").GetGuid()}/messages?limit=5")).StatusCode.Should().Be(HttpStatusCode.OK);
        var invite = (await Feed(binh)).Single(i => i.GetProperty("kind").GetInt32() == (int)ActivityKind.MeetingInvite);
        invite.GetProperty("preview").GetString().Should().Be("You should be there");
        invite.GetProperty("actorName").GetString().Should().Be("An");
        var told = (await Feed(org)).Single(i => i.GetProperty("kind").GetInt32() == (int)ActivityKind.MeetingForwarded);
        told.GetProperty("preview").GetString().Should().Be("Binh");
        told.GetProperty("actorName").GetString().Should().Be("An");

        // Off: nobody forwards it any more.
        var options = await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"));
        options.GetProperty("allowInviteForwarding").GetBoolean().Should().BeTrue();
        var off = System.Text.Json.Nodes.JsonNode.Parse(options.GetRawText())!.AsObject();
        off["allowInviteForwarding"] = false;
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", off));
        var refused = await binh.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/forward", new { userIds = new[] { chi.Id } });
        (refused.StatusCode, (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString())
            .Should().Be((HttpStatusCode.Forbidden, "meeting_invite_forwarding_off"));
    }

    [Fact]
    public async Task An_invitee_forwards_one_occurrence_of_a_recurring_meeting()
    {
        // T-747: forwarded "this occurrence" only, the person sees just that one on their calendar.
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var start = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(2).AddHours(3), TimeSpan.Zero);
        var id = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Standup", start, [new { userId = an.Id, required = true }], rrule: "FREQ=DAILY;COUNT=5")))).GetProperty("meeting").GetProperty("id").GetGuid();
        string Range(DateTimeOffset from, DateTimeOffset to) =>
            $"/api/v1/meetings?from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}";

        // Not an occurrence: refused.
        (await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/forward", new { userIds = new[] { binh.Id }, occurrenceStart = start.AddHours(1) }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/forward",
            new { userIds = new[] { binh.Id }, occurrenceStart = start.AddDays(2) }));
        var binhs = (await StackFixture.DataAsync(await binh.Client.GetAsync(Range(start.AddDays(-1), start.AddDays(6))))).EnumerateArray()
            .Where(m => m.GetProperty("id").GetGuid() == id).ToList();
        binhs.Should().ContainSingle().Which.GetProperty("startAt").GetDateTimeOffset().Should().Be(start.AddDays(2));
        // An still sees all five.
        (await StackFixture.DataAsync(await an.Client.GetAsync(Range(start.AddDays(-1), start.AddDays(6))))).EnumerateArray()
            .Count(m => m.GetProperty("id").GetGuid() == id).Should().Be(5);
    }

    [Fact]
    public async Task Someone_can_be_invited_to_several_single_occurrences_and_each_is_theirs_on_its_own()
    {
        // T-1014: a speaker who comes to the second and the third of four.
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var guest = $"some-{Guid.NewGuid():N}@example.com";
        var first = new DateTimeOffset(2027, 1, 4, 2, 0, 0, TimeSpan.Zero);
        DateTimeOffset Week(int n) => first.AddDays(7 * n);
        const string weekly = "FREQ=WEEKLY;BYDAY=MO;COUNT=4";
        object[] series = [new { userId = an.Id, required = true }];
        var made = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Weekly", first, series, weekly)))).GetProperty("meeting");
        var (id, chat) = (made.GetProperty("id").GetGuid(), made.GetProperty("conversationId").GetGuid());
        string At(DateTimeOffset t) => Uri.EscapeDataString(t.ToString("O"));
        Task<HttpResponseMessage> ChangeAsync(DateTimeOffset at, object change) => org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/occurrences?occurrence={At(at)}", change);
        object Adding(DateTimeOffset at) => new
        {
            startAt = at, endAt = at.AddMinutes(30), invitees = new object[] { new { userId = binh.Id, required = true }, new { email = guest, required = true } },
        };
        async Task<List<DateTimeOffset>> SeenAsync(Guid? meeting = null) => (await StackFixture.DataAsync(
                await binh.Client.GetAsync($"/api/v1/meetings?from={At(first.AddDays(-1))}&to={At(first.AddDays(30))}"))).EnumerateArray()
            .Where(m => meeting is null || m.GetProperty("id").GetGuid() == meeting).Select(m => m.GetProperty("startAt").GetDateTimeOffset()).ToList();
        async Task<DateTimeOffset?> ChatUntilAsync()
        {
            var (scope, db) = stack.Db();
            await using (scope)
            {
                return await db.ConversationMembers.IgnoreQueryFilters().Where(m => m.ConversationId == chat && m.UserId == binh.Id && m.DeletedAt == null)
                    .Select(m => m.AccessEndsAt).SingleAsync();
            }
        }

        await StackFixture.DataAsync(await ChangeAsync(Week(1), Adding(Week(1))));
        await StackFixture.DataAsync(await ChangeAsync(Week(3), Adding(Week(3))));
        await StackFixture.DataAsync(await ChangeAsync(Week(2), Adding(Week(2))));
        (await SeenAsync()).Should().Equal(Week(1), Week(2), Week(3));
        (await ChatUntilAsync()).Should().Be(Week(3).AddMinutes(30));
        (await CalendarsTo(guest, 3)).Select(Calendar).Should().HaveCount(3).And.OnlyContain(c => c.Contains("RECURRENCE-ID") && !c.Contains("RRULE:FREQ=WEEKLY"));

        // Off the last one: the other two stay, and the chat ends with them.
        await StackFixture.DataAsync(await ChangeAsync(Week(3), new { startAt = Week(3), endAt = Week(3).AddMinutes(30), removed = new object[] { new { userId = binh.Id, required = true } } }));
        (await SeenAsync()).Should().Equal(Week(1), Week(2));
        (await ChatUntilAsync()).Should().Be(Week(2).AddMinutes(30));

        // The series moves an hour: so do both of theirs.
        object[] everyone = [.. series, new { userId = binh.Id, required = true }, new { email = guest, required = true }];
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Weekly", first.AddHours(1), everyone, weekly)));
        (await SeenAsync()).Should().Equal(Week(1).AddHours(1), Week(2).AddHours(1));

        // Split between the two: one stays with the series before, one goes on with the new series.
        var from = Week(2).AddHours(1);
        var rest = (await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/following?occurrence={At(from)}",
            Body("Weekly, later", from, everyone, "FREQ=WEEKLY;BYDAY=MO;COUNT=2")))).GetProperty("id").GetGuid();
        (await SeenAsync(id)).Should().Equal(Week(1).AddHours(1));
        (await SeenAsync(rest)).Should().Equal(from);
    }

    [Fact]
    public async Task The_organiser_adds_people_to_one_occurrence_and_they_are_written_to_about_that_one_alone()
    {
        // T-960: "Specific occurrences of a recurring meeting can be edited to include additional individuals".
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var guest = $"one-{Guid.NewGuid():N}@example.com";
        var first = new DateTimeOffset(2027, 1, 4, 2, 0, 0, TimeSpan.Zero);
        var (second, third) = (first.AddDays(7), first.AddDays(14));
        const string weekly = "FREQ=WEEKLY;BYDAY=MO;COUNT=3";
        object[] series = [new { userId = an.Id, required = true }];
        var id = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Weekly", first, series, weekly))))
            .GetProperty("meeting").GetProperty("id").GetGuid();
        string At(DateTimeOffset t) => Uri.EscapeDataString(t.ToString("O"));
        Task<HttpResponseMessage> ChangeAsync(DateTimeOffset at, params object[] people) => org.Client.PutAsJsonAsync(
            $"/api/v1/meetings/{id}/occurrences?occurrence={At(at)}", new { startAt = at, endAt = at.AddMinutes(30), invitees = people });
        async Task<List<JsonElement>> SeenAsync(HttpClient who) => (await StackFixture.DataAsync(
            await who.GetAsync($"/api/v1/meetings?from={At(first.AddDays(-1))}&to={At(first.AddDays(20))}"))).EnumerateArray().ToList();

        // An, invited to the series already, stays as they are.
        await StackFixture.DataAsync(await ChangeAsync(second, new { userId = an.Id, required = false }, new { userId = binh.Id, required = true },
            new { email = guest, required = false }));
        (await SeenAsync(binh.Client)).Should().ContainSingle().Which.GetProperty("startAt").GetDateTimeOffset().Should().Be(second);
        (await SeenAsync(an.Client)).Should().HaveCount(3);
        (await SeenAsync(org.Client)).Select(m => m.GetProperty("invitees").GetArrayLength()).Should().Equal(1, 3, 1);
        (await StackFixture.DataAsync(await binh.Client.GetAsync("/api/v1/activity?limit=100"))).GetRawText().Should().Contain("Weekly");
        var invitation = Calendar((await CalendarsTo(guest, 1)).Should().ContainSingle().Subject);
        invitation.Should().Contain("RECURRENCE-ID;TZID=Asia/Ho_Chi_Minh:20270111T090000").And.NotContain("RRULE:FREQ=WEEKLY");

        // The organiser is no invitee.
        (await ChangeAsync(third, new { userId = org.Id, required = true })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await SeenAsync(binh.Client)).Should().ContainSingle();

        // BUG-360: a change of the whole series, and its cancellation, reach the guest for their occurrence alone, at its new time.
        object[] everyone = [.. series, new { userId = binh.Id, required = true }, new { email = guest, required = false }];
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Weekly", first.AddHours(1), everyone, weekly)));
        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/cancel", null));
        var mails = (await CalendarsTo(guest, 3)).Select(Calendar).ToList();
        mails.Should().HaveCount(3).And.OnlyContain(c => c.Contains("RECURRENCE-ID") && !c.Contains("RRULE:FREQ=WEEKLY"));
        mails.Count(c => c.Contains("DTSTART;TZID=Asia/Ho_Chi_Minh:20270111T100000")).Should().Be(2);

        // Invited to the whole series now, by the organiser (Binh) or by someone forwarding the series (Chi), they see all of it.
        var chi = await PersonAsync(tenant, "Chi");
        var other = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Other", first, series, weekly))))
            .GetProperty("meeting").GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{other}/occurrences?occurrence={At(second)}", new
        {
            startAt = second, endAt = second.AddMinutes(30), invitees = new object[] { new { userId = binh.Id, required = true }, new { userId = chi.Id, required = true } },
        }));
        async Task<int> CountAsync(HttpClient who) => (await SeenAsync(who)).Count(m => m.GetProperty("id").GetGuid() == other);
        ((await CountAsync(binh.Client)), (await CountAsync(chi.Client))).Should().Be((1, 1));
        // Forwarded another occurrence, Chi has both (T-1014).
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{other}/forward", new { userIds = new[] { chi.Id }, occurrenceStart = third }));
        (await CountAsync(chi.Client)).Should().Be(2);
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{other}/forward", new { userIds = new[] { chi.Id } }));
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{other}", Body("Other", first,
            [.. series, new { userId = binh.Id, required = true, wholeSeries = true }, new { userId = chi.Id, required = false }], weekly)));
        ((await CountAsync(binh.Client)), (await CountAsync(chi.Client))).Should().Be((3, 3));
    }

    [Fact]
    public async Task The_organiser_takes_people_off_one_occurrence_and_they_keep_the_others()
    {
        // T-1013: "If it's a recurring meeting, you can choose whether you want to edit the entire series or only one occurrence".
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var guest = $"off-{Guid.NewGuid():N}@example.com";
        var first = new DateTimeOffset(2027, 1, 4, 2, 0, 0, TimeSpan.Zero);
        var (second, third) = (first.AddDays(7), first.AddDays(14));
        const string weekly = "FREQ=WEEKLY;BYDAY=MO;COUNT=3";
        object[] series = [new { userId = an.Id, required = true }, new { email = guest, required = true }];
        var id = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Weekly", first, series, weekly))))
            .GetProperty("meeting").GetProperty("id").GetGuid();
        string At(DateTimeOffset t) => Uri.EscapeDataString(t.ToString("O"));
        Task<HttpResponseMessage> ChangeAsync(DateTimeOffset at, object[] add, object[] remove) => org.Client.PutAsJsonAsync(
            $"/api/v1/meetings/{id}/occurrences?occurrence={At(at)}", new { startAt = at, endAt = at.AddMinutes(30), invitees = add, removed = remove });
        async Task<List<JsonElement>> SeenAsync(HttpClient who) => (await StackFixture.DataAsync(
            await who.GetAsync($"/api/v1/meetings?from={At(first.AddDays(-1))}&to={At(first.AddDays(20))}"))).EnumerateArray().ToList();
        async Task<List<DateTimeOffset>> StartsAsync(HttpClient who) => (await SeenAsync(who)).Select(m => m.GetProperty("startAt").GetDateTimeOffset()).ToList();
        async Task<List<DateTimeOffset>> BusyAsync(Guid who) => (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings/availability",
            new { userIds = new[] { who }, from = second.AddHours(-2), to = second.AddHours(20) })))[0].GetProperty("busy").EnumerateArray()
            .Select(slot => slot.GetProperty("startAt").GetDateTimeOffset()).ToList();
        var answer = new { response = (int)MeetingResponse.Declined, occurrenceStart = second };

        (await BusyAsync(an.Id)).Should().Equal(second);
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", answer));
        await StackFixture.DataAsync(await ChangeAsync(second, [], [new { userId = an.Id, required = true }, new { email = guest, required = true }]));
        (await StartsAsync(an.Client)).Should().Equal(first, third);
        (await SeenAsync(org.Client)).Select(m => m.GetProperty("invitees").GetArrayLength()).Should().Equal(2, 0, 2);
        (await BusyAsync(an.Id)).Should().BeEmpty();
        (await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", answer)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var cancelled = (await CalendarsTo(guest, 2)).Select(Calendar).Should().ContainSingle(c => c.Contains("METHOD:CANCEL")).Subject;
        cancelled.Should().Contain("RECURRENCE-ID;TZID=Asia/Ho_Chi_Minh:20270111T090000").And.NotContain("RRULE:FREQ=WEEKLY");

        // The series an hour later keeps them off that day, also in their own calendar app.
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Weekly", first.AddHours(1), series, weekly)));
        (await StartsAsync(an.Client)).Should().Equal(first.AddHours(1), third.AddHours(1));
        (await CalendarsTo(guest, 3)).Select(Calendar).Should().ContainSingle(c => c.Contains("RRULE:FREQ=WEEKLY") && c.Contains("EXDATE;TZID=Asia/Ho_Chi_Minh:20270111T100000"));

        // Invited to it again, their old answer to it does not count; someone invited to that one alone is no longer invited at all.
        var now = second.AddHours(1);
        await StackFixture.DataAsync(await ChangeAsync(now, [new { userId = an.Id, required = true }, new { userId = binh.Id, required = true }], []));
        (await SeenAsync(an.Client)).Select(m => m.GetProperty("myResponse").GetInt32()).Should().Equal(0, 0, 0);
        (await StartsAsync(binh.Client)).Should().Equal(now);
        (await BusyAsync(binh.Id)).Should().Equal(now);
        await StackFixture.DataAsync(await ChangeAsync(now, [], [new { userId = binh.Id, required = true }]));
        (await SeenAsync(binh.Client)).Should().BeEmpty();
        (await SeenAsync(an.Client)).Should().HaveCount(3);

        // From the second on a series of its own: off the third stays off it.
        await StackFixture.DataAsync(await ChangeAsync(third.AddHours(1), [], [new { userId = an.Id, required = true }]));
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/following?occurrence={At(now)}", Body("Later", now, series, "FREQ=WEEKLY;BYDAY=MO;COUNT=2")));
        (await StartsAsync(an.Client)).Should().Equal(first.AddHours(1), now);

        // Someone invited to the first alone is not busy at the others (BUG-361).
        await StackFixture.DataAsync(await ChangeAsync(first.AddHours(1), [new { userId = binh.Id, required = true }], []));
        (await BusyAsync(binh.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task An_invitee_leaves_the_meeting_chat_and_the_organiser_cannot()
    {
        // T-589: "If you're a meeting owner, you can't delete or leave the meeting chat. However, if you're a participant ... you can".
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var start = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(3), TimeSpan.Zero);
        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Planning", start, [new { userId = an.Id, required = true }])));
        var chat = created.GetProperty("meeting").GetProperty("conversationId").GetGuid();
        var refused = await org.Client.PostAsync($"/api/v1/chats/{chat}/leave", null);
        (refused.StatusCode, (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString())
            .Should().Be((HttpStatusCode.BadRequest, "meeting_chat_organizer_leave"));
        await StackFixture.DataAsync(await an.Client.PostAsync($"/api/v1/chats/{chat}/leave", null));
        var sent = await an.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "still here?" });
        sent.IsSuccessStatusCode.Should().BeFalse();
        // The history stays readable for them.
        (await an.Client.GetAsync($"/api/v1/chats/{chat}/messages?limit=5")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_invitee_takes_a_cancelled_meeting_off_their_own_calendar_only()
    {
        // T-456: "Remove from calendar" for a cancelled meeting; the organiser and the other invitees keep it.
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var start = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3).AddHours(3), TimeSpan.Zero);
        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Planning", start, [new { userId = an.Id, required = true }, new { userId = binh.Id, required = true }])));
        var id = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var range = $"/api/v1/meetings?from={Uri.EscapeDataString(start.AddDays(-1).ToString("O"))}&to={Uri.EscapeDataString(start.AddDays(1).ToString("O"))}";
        async Task<bool> Sees(Person who) =>
            (await StackFixture.DataAsync(await who.Client.GetAsync(range))).EnumerateArray().Any(m => m.GetProperty("id").GetGuid() == id);

        // Not while it is still on, and never for the organiser, who is not an invitee.
        var early = await an.Client.PostAsync($"/api/v1/meetings/{id}/remove-from-calendar", null);
        (early.StatusCode, (await early.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString())
            .Should().Be((HttpStatusCode.Conflict, "meeting_not_cancelled"));
        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/cancel", null));
        (await org.Client.PostAsync($"/api/v1/meetings/{id}/remove-from-calendar", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await Sees(an)).Should().BeTrue();
        await StackFixture.DataAsync(await an.Client.PostAsync($"/api/v1/meetings/{id}/remove-from-calendar", null));
        (await Sees(an)).Should().BeFalse();
        (await Sees(binh)).Should().BeTrue();
        (await Sees(org)).Should().BeTrue();

        // A recurring series cancelled as a whole goes too; a single cancelled occurrence says it is only that one (T-457).
        var series = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Standup", start, [new { userId = an.Id, required = true }], rrule: "FREQ=DAILY;COUNT=5")))).GetProperty("meeting").GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{series}/occurrences/cancel?occurrence={Uri.EscapeDataString(start.ToString("O"))}", null));
        var one = (await StackFixture.DataAsync(await an.Client.GetAsync(range))).EnumerateArray()
            .Single(m => m.GetProperty("id").GetGuid() == series && m.GetProperty("cancelled").GetBoolean());
        one.GetProperty("occurrenceCancelled").GetBoolean().Should().BeTrue();
        (await an.Client.PostAsync($"/api/v1/meetings/{series}/remove-from-calendar", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{series}/cancel", null));
        (await StackFixture.DataAsync(await an.Client.GetAsync(range))).EnumerateArray().Where(m => m.GetProperty("id").GetGuid() == series)
            .Should().OnlyContain(m => !m.GetProperty("occurrenceCancelled").GetBoolean());
        await StackFixture.DataAsync(await an.Client.PostAsync($"/api/v1/meetings/{series}/remove-from-calendar", null));
        (await StackFixture.DataAsync(await an.Client.GetAsync(range))).EnumerateArray().Should().NotContain(m => m.GetProperty("id").GetGuid() == series);
    }

    [Fact]
    public async Task Invitees_get_icalendar_requests_and_cancellations_by_mail_with_the_passcode_that_never_waits_in_the_queue()
    {
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var guest = $"guest-{Guid.NewGuid():N}@example.com";
        var start = DateTimeOffset.UtcNow.AddDays(3);
        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Design review", start, [new { email = guest, required = true }])));
        var id = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var passcode = created.GetProperty("passcode").GetString()!;
        var code = created.GetProperty("meeting").GetProperty("joinCode").GetString()!;
        var (queueScope, queue) = stack.Db();
        await using (queueScope)
        {
            (await queue.MeetingMails.IgnoreQueryFilters().Where(m => m.MeetingId == id).ToListAsync()).Should().ContainSingle().Which.Passcode.Should().BeNull();
        }

        var first = Calendar((await CalendarsTo(guest, 1)).Single());
        first.Should().Contain("METHOD:REQUEST").And.Contain("SEQUENCE:0").And.Contain($"mailto:{guest}").And.Contain("SUMMARY:Design review");
        first.Replace("\r\n ", "", StringComparison.Ordinal).Should().Contain(passcode).And.Contain(code[..3]);

        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Design review", start.AddHours(1), [new { email = guest, required = true }])));
        var raws = await CalendarsTo(guest, 2);
        var update = raws.Select(Calendar).Single(c => c.Contains("SEQUENCE:1", StringComparison.Ordinal));
        update.Should().Contain("METHOD:REQUEST");
        update.Replace("\r\n ", "", StringComparison.Ordinal).Should().Contain(passcode, "every invitation has it (T-1000)");

        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/cancel", null));
        var cancel = (await CalendarsTo(guest, 3)).Select(Calendar).Single(c => c.Contains("METHOD:CANCEL", StringComparison.Ordinal));
        cancel.Should().Contain("SEQUENCE:2").And.Contain("STATUS:CANCELLED").And.NotContain(passcode);

        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.MeetingMails.IgnoreQueryFilters().Where(m => m.MeetingId == id).ToListAsync())
                .Should().HaveCount(3).And.OnlyContain(m => m.SentAt != null && m.Passcode == null);
        }
    }

    [Fact]
    public async Task A_guest_answers_from_the_mail_link_on_a_confirmation_page_and_a_tampered_link_does_nothing()
    {
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var guest = $"guest-{Guid.NewGuid():N}@example.com";
        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Partner sync", DateTimeOffset.UtcNow.AddDays(4), [new { email = guest, required = true }])));
        var meeting = created.GetProperty("meeting");
        var id = meeting.GetProperty("id").GetGuid();
        var raw = (await CalendarsTo(guest, 1)).Single();
        raw.Should().Contain("Content-Type: text/html");

        var links = stack.Api.Services.GetRequiredService<MeetingResponseLinks>();
        Guid tenantId;
        var (scope, db) = stack.Db();
        await using (scope)
        {
            tenantId = (await db.Meetings.IgnoreQueryFilters().SingleAsync(m => m.Id == id)).TenantId;
        }

        var url = new Uri(links.Url(tenantId, id, guest, MeetingResponse.Accepted));
        using var anonymous = stack.Client();
        var page = await anonymous.GetAsync(url.PathAndQuery);
        page.StatusCode.Should().Be(HttpStatusCode.OK);
        (await page.Content.ReadAsStringAsync()).Should().Contain("Partner sync").And.Contain("<form method=\"post\"");
        async Task<MeetingResponse> AnswerAsync()
        {
            var (s2, d2) = stack.Db();
            await using (s2)
            {
                return (await d2.MeetingInvitees.IgnoreQueryFilters().SingleAsync(i => i.MeetingId == id)).Response;
            }
        }

        (await AnswerAsync()).Should().Be(MeetingResponse.None, "opening the link (as a mail scanner does) changes nothing");
        var token = System.Web.HttpUtility.ParseQueryString(url.Query)["t"]!;
        var post = await anonymous.PostAsync("/invite/respond", new FormUrlEncodedContent(new Dictionary<string, string> { ["t"] = token, ["r"] = "accepted" }));
        post.StatusCode.Should().Be(HttpStatusCode.OK);
        (await AnswerAsync()).Should().Be(MeetingResponse.Accepted);

        var tampered = await anonymous.PostAsync("/invite/respond", new FormUrlEncodedContent(new Dictionary<string, string> { ["t"] = token[..^4] + "AAAA", ["r"] = "declined" }));
        tampered.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await AnswerAsync()).Should().Be(MeetingResponse.Accepted);

        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/cancel", null));
        (await anonymous.PostAsync("/invite/respond", new FormUrlEncodedContent(new Dictionary<string, string> { ["t"] = token, ["r"] = "declined" })))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Options_start_at_the_defaults_only_the_organiser_changes_them_and_bad_values_are_refused()
    {
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Board", DateTimeOffset.UtcNow.AddDays(1), [new { userId = an.Id, required = true }])));
        var id = created.GetProperty("meeting").GetProperty("id").GetGuid();

        var defaults = await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/options"));
        defaults.GetProperty("lobbyBypass").GetString().Should().Be("Organization");
        defaults.GetProperty("presenters").GetString().Should().Be("Everyone");
        defaults.GetProperty("attendeeMic").GetBoolean().Should().BeTrue();

        var wanted = new { lobbyBypass = "Invited", presenters = "Specific", presenterIds = new[] { an.Id }, attendeeMic = false, attendeeCamera = true,
            chat = "InMeetingOnly", reactions = false, recordAutomatically = true, locked = false, hideAttendeeNames = true, allowForwarding = false };
        (await an.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", wanted)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var saved = await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", wanted));
        saved.GetProperty("chat").GetString().Should().Be("InMeetingOnly");
        var read = await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/options"));
        read.GetProperty("lobbyBypass").GetString().Should().Be("Invited");
        read.GetProperty("presenterIds").EnumerateArray().Select(x => x.GetGuid()).Should().Equal(an.Id);
        read.GetProperty("attendeeMic").GetBoolean().Should().BeFalse();
        read.GetProperty("allowForwarding").GetBoolean().Should().BeFalse();

        (await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { lobbyBypass = "Nobody" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { presenters = "Specific", presenterIds = new[] { Guid.NewGuid() } }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Interpreters_are_invitees_with_a_language_pair_and_go_when_interpretation_is_turned_off()
    {
        // T-597 (Microsoft Support "Use language interpretation in Microsoft Teams meetings", read 2026-12-15).
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var co = await PersonAsync(tenant, "Co");
        var outsider = await PersonAsync(tenant, "Out");
        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Summit", DateTimeOffset.UtcNow.AddDays(1), [new { userId = an.Id, required = true }, new { userId = co.Id, required = true }])));
        var id = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var current = await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"));
        current.GetProperty("interpretation").GetBoolean().Should().BeFalse();
        System.Text.Json.Nodes.JsonObject With(bool on, params object[] interpreters)
        {
            var body = System.Text.Json.Nodes.JsonNode.Parse(current.GetRawText())!.AsObject();
            body["interpretation"] = on;
            body["coOrganizerIds"] = new System.Text.Json.Nodes.JsonArray(co.Id.ToString());
            body["interpreters"] = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(interpreters));
            return body;
        }

        var saved = await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options",
            With(true, new { userId = an.Id, from = "en", to = "vi" })));
        saved.GetProperty("interpreters")[0].GetProperty("to").GetString().Should().Be("vi");
        (await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("interpreters").GetArrayLength().Should().Be(1);

        foreach (var who in new[] { outsider.Id, co.Id, org.Id })
        {
            var refused = await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", With(true, new { userId = who, from = "en", to = "vi" }));
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await refused.Content.ReadAsStringAsync()).Should().Contain("meeting_interpreter_not_attendee");
        }

        (await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", With(true, new { userId = an.Id, from = "en", to = "en" })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", With(true, new { userId = an.Id, from = "English", to = "vi" })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var seventeen = Enumerable.Range(0, 17).Select(i => (object)new { userId = an.Id, from = "en", to = $"{(char)('a' + i)}{(char)('a' + i)}" }).ToArray();
        (await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", With(true, seventeen))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", With(false, new { userId = an.Id, from = "en", to = "vi" }))))
            .GetProperty("interpreters").GetArrayLength().Should().Be(0);

        // T-770: "Disabled, prevents the option to be enabled in Meeting Options."
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await StackFixture.DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "Global", settings = new { liveInterpretationEnabledType = "Disabled" } }));
        (await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("interpretation").GetBoolean().Should().BeFalse();
        var off = await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", With(true, new { userId = an.Id, from = "en", to = "vi" })));
        (off.GetProperty("interpretation").GetBoolean(), off.GetProperty("interpreters").GetArrayLength()).Should().Be((false, 0));
    }

    [Fact]
    public async Task With_forwarding_off_the_meeting_chat_is_not_forwarded_out_by_anyone()
    {
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Board", DateTimeOffset.UtcNow.AddDays(1), [new { userId = an.Id, required = true }])));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var said = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "the numbers before release" }));
        var direct = (await StackFixture.DataAsync(await an.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = org.Id }))).GetProperty("id").GetGuid();
        Task<HttpResponseMessage> ForwardAsync(HttpClient client) => client.PostAsJsonAsync($"/api/v1/chats/{direct}/messages", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "",
            forward = new[] { new { conversationId = chat, messageId = said.GetProperty("id").GetGuid() } },
        });

        // Forwarding is on by default; turned off, the chat of the meeting stays in it (the organiser included).
        (await ForwardAsync(an.Client)).StatusCode.Should().Be(HttpStatusCode.OK);
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { allowForwarding = false }));
        var refused = await ForwardAsync(an.Client);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("meeting_forwarding_off");
        (await ForwardAsync(org.Client)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // The chat list says so, for the web to leave out Forward.
        (await StackFixture.DataAsync(await an.Client.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == chat)
            .GetProperty("forwardingOff").GetBoolean().Should().BeTrue();
        (await StackFixture.DataAsync(await an.Client.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == direct)
            .GetProperty("forwardingOff").GetBoolean().Should().BeFalse();

        // "Turn off copying and forwarding of meeting chat" (T-595): forwarding stays refused even with forwarding allowed, and the
        // list says copying is off too.
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { allowForwarding = true, preventCopying = true }));
        (await ForwardAsync(an.Client)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var listed = (await StackFixture.DataAsync(await an.Client.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == chat);
        listed.GetProperty("copyOff").GetBoolean().Should().BeTrue();
        listed.GetProperty("forwardingOff").GetBoolean().Should().BeTrue();
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { allowForwarding = true, preventCopying = false }));
        (await ForwardAsync(an.Client)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Joining_by_code_needs_the_passcode_only_from_people_not_invited_and_never_crosses_organisations()
    {
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var carol = await PersonAsync(tenant, "Carol");
        var stranger = await PersonAsync("meet-" + Guid.NewGuid().ToString("N")[..10], "Elsewhere");
        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("All hands", DateTimeOffset.UtcNow.AddDays(1), [new { userId = an.Id, required = true }])));
        var code = created.GetProperty("meeting").GetProperty("joinCode").GetString()!;
        var passcode = created.GetProperty("passcode").GetString()!;
        var spaced = string.Join(' ', code.Chunk(3).Select(c => new string(c)));

        var forAn = await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings/by-code/{Uri.EscapeDataString(spaced)}"));
        forAn.GetProperty("needsPasscode").GetBoolean().Should().BeFalse("An is invited");
        forAn.GetProperty("organizerName").GetString().Should().Be("Organiser");

        var forCarol = await StackFixture.DataAsync(await carol.Client.GetAsync($"/api/v1/meetings/by-code/{code}"));
        forCarol.GetProperty("needsPasscode").GetBoolean().Should().BeTrue();
        forCarol.GetProperty("conversationId").ValueKind.Should().Be(JsonValueKind.Null, "the chat is not shown before the passcode");
        (await carol.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { passcode = "wrong1" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var joined = await StackFixture.DataAsync(await carol.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { passcode }));
        var chat = joined.GetProperty("conversationId").GetGuid();
        (await carol.Client.GetAsync($"/api/v1/chats/{chat}/messages?limit=5")).StatusCode.Should().Be(HttpStatusCode.OK, "she is in the meeting's chat now");
        (await StackFixture.DataAsync(await carol.Client.GetAsync($"/api/v1/meetings/by-code/{code}"))).GetProperty("needsPasscode").GetBoolean().Should().BeFalse();

        (await stranger.Client.GetAsync($"/api/v1/meetings/by-code/{code}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await stranger.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { passcode })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_id_and_passcode_are_checked_without_joining_and_a_wrong_id_reads_like_a_wrong_passcode()
    {
        // T-999, "Join with an ID".
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var carol = await PersonAsync(tenant, "Carol");
        var stranger = await PersonAsync("meet-" + Guid.NewGuid().ToString("N")[..10], "Elsewhere");
        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("All hands", DateTimeOffset.UtcNow.AddDays(1), [new { userId = an.Id, required = true }])));
        var code = created.GetProperty("meeting").GetProperty("joinCode").GetString()!;
        var passcode = created.GetProperty("passcode").GetString();
        var unknown = (code[0] == '9' ? "1" : "9") + code[1..];
        Task<HttpResponseMessage> CheckAsync(Person person, string id, string? with) =>
            person.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{Uri.EscapeDataString(id)}/check", new { passcode = with });

        (await CheckAsync(carol, string.Join(' ', code.Chunk(3).Select(c => new string(c))), $" {passcode} ")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await CheckAsync(an, code, null)).StatusCode.Should().Be(HttpStatusCode.OK, "An is invited");
        (await StackFixture.DataAsync(await carol.Client.GetAsync($"/api/v1/meetings/by-code/{code}"))).GetProperty("needsPasscode").GetBoolean()
            .Should().BeTrue("checking is not joining");

        var refusals = new List<string>();
        foreach (var answer in new[]
                 {
                     await CheckAsync(carol, code, "wrong1"), await CheckAsync(carol, code, null), await CheckAsync(carol, code, new string('x', 40)),
                     await CheckAsync(carol, unknown, passcode), await CheckAsync(carol, "123", passcode), await CheckAsync(stranger, code, passcode),
                 })
        {
            answer.StatusCode.Should().Be(HttpStatusCode.NotFound);
            var body = System.Text.Json.Nodes.JsonNode.Parse(await answer.Content.ReadAsStringAsync())!.AsObject();
            body.Remove("traceId");
            body.Remove("instance");
            refusals.Add(body.ToJsonString());
        }

        refusals.Distinct().Should().ContainSingle("nothing tells which IDs exist");

        // Asking here is a guess like joining is (BUG-338): five of Carol's so far.
        for (var i = 5; i < BlueChat.Infrastructure.Calls.GuestJoinLimit.PerAddress.Limit; i++)
        {
            (await CheckAsync(carol, code, "wrong1")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        (await CheckAsync(carol, code, passcode)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await carol.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { passcode })).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await CheckAsync(an, code, null)).StatusCode.Should().Be(HttpStatusCode.OK, "someone invited guesses nothing");
    }

    [Fact]
    public async Task Editing_a_series_moves_every_occurrence_and_keeps_the_cancelled_day_and_single_answers()
    {
        // T-946. Before, a changed occurrence of the old times stayed on the calendar beside the new ones.
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var first = new DateTimeOffset(2027, 1, 4, 2, 0, 0, TimeSpan.Zero); // Mondays 09:00 in Hanoi
        const string weekly = "FREQ=WEEKLY;BYDAY=MO;COUNT=4";
        object[] invited = [new { userId = an.Id, required = true }];
        var id = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Weekly", first, invited, weekly))))
            .GetProperty("meeting").GetProperty("id").GetGuid();
        string At(DateTimeOffset t) => Uri.EscapeDataString(t.ToString("O"));
        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/occurrences/cancel?occurrence={At(first.AddDays(7))}", null));
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/occurrences?occurrence={At(first.AddDays(14))}",
            new { startAt = first.AddDays(15), endAt = first.AddDays(15).AddMinutes(30) }));
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = 3, occurrenceStart = first.AddDays(21) }));
        async Task<List<(DateTimeOffset, bool, int?)>> ListAsync() =>
            (await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings?from={At(first.AddDays(-1))}&to={At(first.AddDays(40))}"))).EnumerateArray()
                .Select(m => (m.GetProperty("startAt").GetDateTimeOffset(), m.GetProperty("cancelled").GetBoolean(),
                    m.GetProperty("myResponse").ValueKind == JsonValueKind.Null ? null : (int?)m.GetProperty("myResponse").GetInt32())).ToList();
        (await ListAsync()).Should().Equal((first, false, 0), (first.AddDays(7), true, 0), (first.AddDays(15), false, 0), (first.AddDays(21), false, 3));

        // A new title alone leaves the occurrences as they are.
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Weekly plan", first, invited, weekly)));
        (await ListAsync()).Should().Equal((first, false, 0), (first.AddDays(7), true, 0), (first.AddDays(15), false, 0), (first.AddDays(21), false, 3));

        // From 09:00 to 14:00: the cancelled day stays cancelled, the moved one is back in the series, An's own answer stays.
        var later = first.AddHours(5);
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Weekly plan", later, invited, weekly)));
        (await ListAsync()).Should().Equal((later, false, 0), (later.AddDays(7), true, 0), (later.AddDays(14), false, 0), (later.AddDays(21), false, 3));

        // Every two weeks: the days the series no longer meets are gone, also the cancelled one.
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Weekly plan", later, invited, "FREQ=WEEKLY;INTERVAL=2;BYDAY=MO;COUNT=2")));
        (await ListAsync()).Should().Equal((later, false, 0), (later.AddDays(14), false, 0));
    }

    [Fact]
    public async Task A_series_whose_chosen_days_leave_out_the_start_day_begins_on_its_first_day_also_in_the_invitation()
    {
        // BUG-277: every weekday, scheduled on a Saturday. The calendar began on Monday, but the meeting and the invitation (DTSTART) said Saturday.
        var org = await PersonAsync("meet-" + Guid.NewGuid().ToString("N")[..10], "Organiser");
        var guest = $"first-{Guid.NewGuid():N}@example.com";
        object[] invited = [new { email = guest, required = true }];
        var saturday = new DateTimeOffset(2027, 1, 2, 2, 0, 0, TimeSpan.Zero); // 09:00 in Hanoi
        var created = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Stand-up", saturday, invited, "FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR;COUNT=5")))).GetProperty("meeting");
        var id = created.GetProperty("id").GetGuid();
        created.GetProperty("startAt").GetDateTimeOffset().Should().Be(saturday.AddDays(2));
        created.GetProperty("endAt").GetDateTimeOffset().Should().Be(saturday.AddDays(2).AddMinutes(30));
        Calendar((await CalendarsTo(guest, 1)).Single()).Should().Contain("DTSTART;TZID=Asia/Ho_Chi_Minh:20270104T090000")
            .And.Contain("RRULE:FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR;COUNT=5");

        // Changed to Tuesdays and Thursdays until a day: the first is Tuesday; the last day counts whole, written in UTC.
        var updated = await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}",
            Body("Stand-up", saturday.AddDays(2), invited, "FREQ=WEEKLY;BYDAY=TU,TH;UNTIL=20270114")));
        updated.GetProperty("startAt").GetDateTimeOffset().Should().Be(saturday.AddDays(3));
        updated.GetProperty("recurrence").GetString().Should().Be("FREQ=WEEKLY;BYDAY=TU,TH;UNTIL=20270114T165959Z");
        var listed = (await StackFixture.DataAsync(await org.Client.GetAsync(
            $"/api/v1/meetings?from={Uri.EscapeDataString(saturday.ToString("O"))}&to={Uri.EscapeDataString(saturday.AddDays(30).ToString("O"))}"))).EnumerateArray();
        listed.Select(m => m.GetProperty("startAt").GetDateTimeOffset()).Should().Equal(
            saturday.AddDays(3), saturday.AddDays(5), saturday.AddDays(10), saturday.AddDays(12));
        (await CalendarsTo(guest, 2)).Select(Calendar).Should().Contain(c => c.Contains("DTSTART;TZID=Asia/Ho_Chi_Minh:20270105T090000"));

        // A rule that never meets is refused, new or changed.
        foreach (var never in new[] { "FREQ=DAILY;UNTIL=20270101", "FREQ=DAILY;INTERVAL=7;BYDAY=TU" })
        {
            foreach (var response in new[]
                     {
                         await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Never", saturday, [], never)),
                         await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Never", saturday, [], never)),
                     })
            {
                response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
                (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("meeting_recurrence_empty");
            }
        }
    }

    [Fact]
    public async Task One_occurrence_of_a_recurring_meeting_moves_or_is_cancelled_alone_and_invitees_get_that_occurrence_by_mail()
    {
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var guest = $"occ-{Guid.NewGuid():N}@example.com";
        var first = new DateTimeOffset(2027, 1, 4, 2, 0, 0, TimeSpan.Zero); // Mondays 09:00 in Hanoi
        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Weekly", first, [new { email = guest, required = true }], "FREQ=WEEKLY;BYDAY=MO;COUNT=4")));
        var id = created.GetProperty("meeting").GetProperty("id").GetGuid();
        string At(DateTimeOffset t) => Uri.EscapeDataString(t.ToString("O"));
        async Task<List<JsonElement>> ListAsync(DateTimeOffset from, DateTimeOffset to) =>
            (await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings?from={At(from)}&to={At(to)}"))).EnumerateArray().ToList();

        // The second Monday is cancelled, the third moves to Tuesday 10:00.
        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/occurrences/cancel?occurrence={At(first.AddDays(7))}", null));
        var moved = await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/occurrences?occurrence={At(first.AddDays(14))}",
            new { startAt = first.AddDays(15).AddHours(1), endAt = first.AddDays(15).AddHours(1).AddMinutes(30) }));
        moved.GetProperty("startAt").GetDateTimeOffset().Should().Be(first.AddDays(15).AddHours(1));

        var all = await ListAsync(first.AddDays(-1), first.AddDays(30));
        all.Select(m => (m.GetProperty("startAt").GetDateTimeOffset(), m.GetProperty("cancelled").GetBoolean())).Should().Equal(
            (first, false), (first.AddDays(7), true), (first.AddDays(15).AddHours(1), false), (first.AddDays(21), false));
        all[2].GetProperty("occurrenceStart").GetDateTimeOffset().Should().Be(first.AddDays(14), "the moved one keeps its identity");

        // Moved into a range its original time is outside of: still listed there.
        (await ListAsync(first.AddDays(15), first.AddDays(16))).Should().ContainSingle();

        // Not an occurrence, a meeting that does not recur, or someone else: refused.
        (await org.Client.PostAsync($"/api/v1/meetings/{id}/occurrences/cancel?occurrence={At(first.AddDays(1))}", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var single = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Once", first, [])))).GetProperty("meeting").GetProperty("id").GetGuid();
        (await org.Client.PostAsync($"/api/v1/meetings/{single}/occurrences/cancel?occurrence={At(first)}", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // The guest gets the series, then a CANCEL and a REQUEST for those occurrences only (RECURRENCE-ID).
        var calendars = (await CalendarsTo(guest, 3)).Select(Calendar).ToList();
        calendars.Should().Contain(c => c.Contains("METHOD:CANCEL") && c.Contains("RECURRENCE-ID;TZID=Asia/Ho_Chi_Minh:20270111T090000"));
        calendars.Should().Contain(c => c.Contains("METHOD:REQUEST") && c.Contains("RECURRENCE-ID;TZID=Asia/Ho_Chi_Minh:20270118T090000")
            && c.Contains("DTSTART;TZID=Asia/Ho_Chi_Minh:20270119T100000"));

        // The series' mail says how it repeats, in words (BUG-353); those about one occurrence do not.
        using var mailbox = new HttpClient { BaseAddress = stack.MailApi };
        var found = await mailbox.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + guest)}");
        var said = new List<string>();
        foreach (var mail in found.GetProperty("messages").EnumerateArray())
        {
            var message = await mailbox.GetFromJsonAsync<JsonElement>($"/api/v1/message/{mail.GetProperty("ID").GetString()}");
            said.Add(message.GetProperty("Text").GetString() + message.GetProperty("HTML").GetString());
        }

        said.Should().ContainSingle(m => m.Contains("Every week on Monday, 4 times")).Which.Split("Every week on Monday, 4 times").Should().HaveCount(3, "in the text and in the page");
    }

    [Fact]
    public async Task An_invitation_goes_out_once_when_several_servers_send_at_the_same_time()
    {
        // BUG-240: each server looks for mails due; two that found the same one both sent it.
        var org = await PersonAsync("meet-" + Guid.NewGuid().ToString("N")[..10], "Organiser");
        var guests = Enumerable.Range(0, 8).Select(n => $"once{n}-{Guid.NewGuid():N}@example.com").ToList();
        await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Once", DateTimeOffset.UtcNow.AddDays(3), [.. guests.Select(g => (object)new { email = g, required = true })])));
        var mails = stack.Api.Services.GetRequiredService<MeetingMails>();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => mails.RunAsync(CancellationToken.None)));
        foreach (var guest in guests)
        {
            (await CalendarsTo(guest, 1)).Should().ContainSingle();
        }
    }

    [Fact]
    public async Task One_occurrence_has_its_own_title_and_details_and_those_invited_to_it_are_told()
    {
        // T-960: "Specific occurrences of a recurring meeting can be edited to include additional individuals, or updated meeting agendas."
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var guest = $"own-{Guid.NewGuid():N}@example.com";
        var first = new DateTimeOffset(2027, 1, 4, 2, 0, 0, TimeSpan.Zero);
        const string weekly = "FREQ=WEEKLY;BYDAY=MO;COUNT=3";
        object[] invited = [new { userId = an.Id, required = true }, new { email = guest, required = true }];
        var id = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Weekly", first, invited, weekly))))
            .GetProperty("meeting").GetProperty("id").GetGuid();
        string At(DateTimeOffset t) => Uri.EscapeDataString(t.ToString("O"));
        Task<HttpResponseMessage> ChangeAsync(DateTimeOffset original, object body) =>
            org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/occurrences?occurrence={At(original)}", body);
        async Task<List<(DateTimeOffset, string?, string?)>> ListAsync() =>
            (await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings?from={At(first.AddDays(-1))}&to={At(first.AddDays(20))}"))).EnumerateArray()
                .Select(m => (m.GetProperty("startAt").GetDateTimeOffset(), m.GetProperty("title").GetString(), m.GetProperty("descriptionHtml").GetString())).ToList();
        var series = (await ListAsync())[0].Item3;

        var second = first.AddDays(7);
        var changed = await StackFixture.DataAsync(await ChangeAsync(second,
            new { startAt = second, endAt = second.AddMinutes(30), title = "Weekly: demo day", descriptionHtml = "<p>Bring your <b>demos</b></p><script>x</script>" }));
        changed.GetProperty("title").GetString().Should().Be("Weekly: demo day");
        (await ListAsync()).Should().Equal((first, "Weekly", series), (second, "Weekly: demo day", "<p>Bring your <b>demos</b></p>"), (first.AddDays(14), "Weekly", series));

        // T-1006: its own place, for that day alone; the title and details sent without it stay.
        async Task<List<string?>> PlacesAsync() => (await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings?from={At(first.AddDays(-1))}&to={At(first.AddDays(20))}")))
            .EnumerateArray().Select(m => m.TryGetProperty("location", out var place) ? place.GetString() : null).ToList();
        await StackFixture.DataAsync(await ChangeAsync(second, new { startAt = second, endAt = second.AddMinutes(30), location = " Demo hall " }));
        (await PlacesAsync()).Should().Equal(null, "Demo hall", null);
        (await ListAsync())[1].Item2.Should().Be("Weekly: demo day");
        (await CalendarsTo(guest, 3)).Select(Calendar).Should().Contain(c => c.Contains("LOCATION:Demo hall"));

        // An's activity names that occurrence, and the guest's mail carries its title and details for it alone.
        (await StackFixture.DataAsync(await an.Client.GetAsync("/api/v1/activity?limit=100"))).GetRawText().Should().Contain("Weekly: demo day");
        (await CalendarsTo(guest, 3)).Select(Calendar).Where(c => c.Contains("RECURRENCE-ID;TZID=Asia/Ho_Chi_Minh:20270111T090000")
            && c.Contains("SUMMARY:Weekly: demo day") && c.Contains("Bring your demos")).Should().HaveCount(2);

        // T-961: An's answer to that occurrence is on it for the organiser, the others keep An's answer to the series; and who organises it.
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = 1 }));
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = 3, occurrenceStart = second }));
        var seen = (await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings?from={At(first.AddDays(-1))}&to={At(first.AddDays(20))}"))).EnumerateArray().ToList();
        seen.Select(m => m.GetProperty("invitees").EnumerateArray().Single(i => i.GetProperty("displayName").GetString() == "An").GetProperty("response").GetInt32())
            .Should().Equal(1, 3, 1);
        seen.Should().OnlyContain(m => m.GetProperty("organizerName").GetString() == "Organiser");

        // Dragged to another time it keeps them; so it does when the whole series gets a new time.
        await StackFixture.DataAsync(await ChangeAsync(second, new { startAt = second.AddHours(1), endAt = second.AddMinutes(90) }));
        (await ListAsync())[1].Should().Be((second.AddHours(1), "Weekly: demo day", "<p>Bring your <b>demos</b></p>"));
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Weekly", first.AddHours(3), invited, weekly)));
        (await ListAsync())[1].Should().Be((second.AddHours(3), "Weekly: demo day", "<p>Bring your <b>demos</b></p>"));
        (await PlacesAsync()).Should().Equal(null, "Demo hall", null);
        await StackFixture.DataAsync(await ChangeAsync(second.AddHours(3), new { startAt = second.AddHours(3), endAt = second.AddHours(4), location = "" }));
        (await PlacesAsync()).Should().Equal(null, null, null);

        // Given the series' own title and no details: it follows the title again and has no details.
        await StackFixture.DataAsync(await ChangeAsync(second.AddHours(3), new { startAt = second.AddHours(3), endAt = second.AddHours(4), title = "Weekly", descriptionHtml = "" }));
        (await ListAsync())[1].Should().Be((second.AddHours(3), "Weekly", null));
        (await ChangeAsync(second.AddHours(3), new { startAt = second.AddHours(3), endAt = second.AddHours(4), title = " " })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("end", "endAt")]
    [InlineData("zone", "timeZone")]
    [InlineData("rrule", "recurrence")]
    [InlineData("twice", "invitees")]
    [InlineData("self", "meeting_invitees_invalid")]
    public async Task Bad_meetings_are_refused_with_their_reason(string what, string field)
    {
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var start = DateTimeOffset.UtcNow.AddDays(2);
        object body = what switch
        {
            "end" => new { title = "x", startAt = start, endAt = start.AddMinutes(-5), timeZone = "UTC", invitees = Array.Empty<object>() },
            "zone" => Body("x", start, [], zone: "Mars/Olympus"),
            "rrule" => Body("x", start, [], rrule: "FREQ=SECONDLY"),
            "twice" => Body("x", start, [new { userId = an.Id }, new { userId = an.Id }]),
            _ => Body("x", start, [new { userId = org.Id }]),
        };
        var response = await org.Client.PostAsJsonAsync("/api/v1/meetings", body);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (what == "self")
        {
            problem.GetProperty("code").GetString().Should().Be(field, "the organiser cannot invite themselves");
        }
        else
        {
            problem.GetProperty("errors").TryGetProperty(field, out _).Should().BeTrue(problem.ToString());
        }
    }

    [Theory]
    [InlineData("FREQ=DAILY;COUNT=5", true)]
    [InlineData("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,FR;UNTIL=20271231T000000Z", true)]
    [InlineData("FREQ=MONTHLY;BYDAY=2TU", true)]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=-1", true)]
    [InlineData("FREQ=YEARLY;INTERVAL=2;BYDAY=2TU;BYMONTH=3", true)]
    [InlineData("FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1", true)]
    // What RFC 5545 reads differently from how the calendar would lay it out (BUG-277).
    [InlineData("FREQ=WEEKLY;BYDAY=2TU", false)]
    [InlineData("FREQ=WEEKLY;BYMONTHDAY=3", false)]
    [InlineData("FREQ=MONTHLY;BYDAY=FR;BYMONTHDAY=13", false)]
    [InlineData("FREQ=MONTHLY;BYSETPOS=1", false)]
    [InlineData("FREQ=MONTHLY;BYMONTH=3", false)]
    [InlineData("FREQ=DAILY;UNTIL=20270230", false)] // no such day
    [InlineData("BYDAY=MO", false)]
    [InlineData("FREQ=DAILY;COUNT=5;UNTIL=20271231", false)]
    [InlineData("FREQ=DAILY;FREQ=WEEKLY", false)]
    [InlineData("FREQ=HOURLY", false)]
    public void Recurrence_rules_are_the_supported_rfc5545_subset(string rule, bool ok) => MeetingRules.IsRecurrence(rule).Should().Be(ok);

    [Fact]
    public async Task A_meeting_chat_is_muted_or_hidden_by_the_answer_until_its_invitee_takes_part()
    {
        // T-550: unanswered, tentative or follow mute the meeting chat; decline mutes and hides it; accept unmutes; a message of
        // one's own gives it back; a hidden one comes back for a direct @mention, not for anyone else's message.
        var tenant = "rsvpchat-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var start = DateTimeOffset.UtcNow.AddDays(2);
        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Design review", start, [new { userId = an.Id, required = true }, new { userId = binh.Id, required = true }])));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());

        async Task<JsonElement?> ChatOf(Person who) => (await StackFixture.DataAsync(await who.Client.GetAsync("/api/v1/chats")))
            .EnumerateArray().Where(c => c.GetProperty("id").GetGuid() == chat).Select(c => (JsonElement?)c).FirstOrDefault();
        bool Muted(JsonElement? c) => c is { } v && v.TryGetProperty("mutedUntil", out var m) && m.ValueKind == JsonValueKind.String;

        Muted(await ChatOf(an)).Should().BeTrue("not answered yet");
        Muted(await ChatOf(org)).Should().BeFalse("the organiser's own chat");

        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = (int)MeetingResponse.Accepted }));
        Muted(await ChatOf(an)).Should().BeFalse();
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = (int)MeetingResponse.Follow }));
        Muted(await ChatOf(an)).Should().BeTrue();
        // Her own message gives it back; then following again leaves it on, as she took part.
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Agenda?" }));
        Muted(await ChatOf(an)).Should().BeFalse();
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = (int)MeetingResponse.Tentative }));
        Muted(await ChatOf(an)).Should().BeFalse();

        // Binh declines: muted and hidden; An's message does not bring it back, a direct @mention does.
        await StackFixture.DataAsync(await binh.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = (int)MeetingResponse.Declined }));
        (await ChatOf(binh)).Should().BeNull("hidden from the chat list");
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Starting soon" }));
        (await ChatOf(binh)).Should().BeNull();
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new
        {
            clientMessageId = Guid.NewGuid(), text = "Binh, one question",
            html = $"<p><span data-type=\"mention\" data-id=\"{binh.Id}\">Binh</span>, one question</p>",
        }));
        var back = await ChatOf(binh);
        back.Should().NotBeNull();
        Muted(back).Should().BeFalse();
    }


    [Fact]
    public async Task An_invitee_answers_one_occurrence_of_a_series_on_its_own()
    {
        // T-552: declining one occurrence shows on that occurrence only and mutes the chat without hiding it; a new answer to the
        // series replaces it; a time the rule does not make is 404, a single meeting 400.
        var tenant = "occans-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var first = new DateTimeOffset(2027, 2, 1, 2, 0, 0, TimeSpan.Zero); // Mondays 09:00 in Hanoi
        var meeting = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Weekly sync", first, [new { userId = an.Id, required = true }], "FREQ=WEEKLY;BYDAY=MO;COUNT=3")))).GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        string At(DateTimeOffset t) => Uri.EscapeDataString(t.ToString("O"));
        async Task<List<int>> AnswersAsync() => (await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings?from={At(first.AddDays(-1))}&to={At(first.AddDays(20))}")))
            .EnumerateArray().Where(m => m.GetProperty("id").GetGuid() == id).Select(m => m.GetProperty("myResponse").GetInt32()).ToList();
        async Task<JsonElement?> ChatAsync() => (await StackFixture.DataAsync(await an.Client.GetAsync("/api/v1/chats")))
            .EnumerateArray().Where(c => c.GetProperty("id").GetGuid() == chat).Select(c => (JsonElement?)c).FirstOrDefault();

        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = (int)MeetingResponse.Accepted }));
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response",
            new { response = (int)MeetingResponse.Declined, occurrenceStart = first.AddDays(7) }));
        (await AnswersAsync()).Should().Equal(1, 3, 1);
        var listed = await ChatAsync();
        listed.Should().NotBeNull("one declined occurrence does not hide the chat");
        listed!.Value.GetProperty("mutedUntil").ValueKind.Should().Be(JsonValueKind.String);

        (await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = 3, occurrenceStart = first.AddDays(8) }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        var single = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("One-off", first, [new { userId = an.Id, required = true }])))).GetProperty("meeting").GetProperty("id").GetGuid();
        (await an.Client.PostAsJsonAsync($"/api/v1/meetings/{single}/response", new { response = 3, occurrenceStart = first }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = (int)MeetingResponse.Tentative }));
        (await AnswersAsync()).Should().Equal(2, 2, 2);
    }


    [Fact]
    public async Task Someone_a_meeting_was_forwarded_to_loses_its_chat_when_the_meeting_ends()
    {
        // T-553: the forwarded attendee is in the chat (muted, not answered) until the meeting ends, then out of it with what was said;
        // the invitees the organiser chose stay. A series without an end keeps them.
        var tenant = "fwdchat-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var start = DateTimeOffset.UtcNow.AddHours(1);
        var meeting = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Roadmap", start, [new { userId = an.Id, required = true }])))).GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/forward", new { userIds = new[] { binh.Id } }));
        var endless = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Daily", start, [new { userId = an.Id, required = true }], "FREQ=DAILY")))).GetProperty("meeting");
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{endless.GetProperty("id").GetGuid()}/forward", new { userIds = new[] { binh.Id } }));

        var (scope, db) = stack.Db();
        await using (scope)
        {
            var rows = await db.ConversationMembers.IgnoreQueryFilters().Where(m => m.ConversationId == chat).ToListAsync();
            rows.Single(m => m.UserId == binh.Id).AccessEndsAt.Should().BeCloseTo(start.AddMinutes(30), TimeSpan.FromMilliseconds(1));
            rows.Single(m => m.UserId == an.Id).AccessEndsAt.Should().BeNull();
            var sweep = scope.ServiceProvider.GetRequiredService<MeetingChatAccess>();
            await sweep.RunAsync(start.AddMinutes(29), CancellationToken.None);
            (await db.ConversationMembers.IgnoreQueryFilters().AsNoTracking().SingleAsync(m => m.ConversationId == chat && m.UserId == binh.Id)).LeftAt.Should().BeNull("not over yet");
            await sweep.RunAsync(start.AddMinutes(31), CancellationToken.None);
            var after = await db.ConversationMembers.IgnoreQueryFilters().AsNoTracking().Where(m => m.ConversationId == chat).ToListAsync();
            after.Single(m => m.UserId == binh.Id).LeftAt.Should().NotBeNull();
            after.Single(m => m.UserId == an.Id).LeftAt.Should().BeNull();
            (await db.ConversationMembers.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(m => m.ConversationId == endless.GetProperty("conversationId").GetGuid() && m.UserId == binh.Id)).AccessEndsAt.Should().BeNull();
        }

        (await binh.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Late" }))
            .IsSuccessStatusCode.Should().BeFalse("out of the chat after the meeting");
    }


    [Fact]
    public async Task Someone_brought_into_a_meeting_sees_its_chat_from_then_until_the_call_ends()
    {
        // T-554: invited into the meeting's call while it goes on, Binh reads the chat from that moment, not before; when the call ends
        // the sweep takes him out of it.
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-cc");
        var tenant = "callchat-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var meeting = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Incident review", DateTimeOffset.UtcNow, [new { userId = an.Id, required = true }])))).GetProperty("meeting");
        var chat = meeting.GetProperty("conversationId").GetGuid();
        await StackFixture.DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Before Binh" }));
        var call = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{call}/participants", new { userId = binh.Id }));
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Welcome Binh" }));

        var texts = (await StackFixture.DataAsync(await binh.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages").EnumerateArray()
            .Select(m => m.TryGetProperty("bodyText", out var t) ? t.GetString() : null).ToList();
        texts.Should().Contain("Welcome Binh").And.NotContain("Before Binh");

        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/calls/{call}/end", null));
        var (scope, db) = stack.Db();
        await using (scope)
        {
            var row = await db.ConversationMembers.IgnoreQueryFilters().AsNoTracking().SingleAsync(m => m.ConversationId == chat && m.UserId == binh.Id);
            row.UntilCallEnds.Should().BeFalse();
            row.AccessEndsAt.Should().NotBeNull();
            await scope.ServiceProvider.GetRequiredService<MeetingChatAccess>().RunAsync(DateTimeOffset.UtcNow.AddSeconds(1), CancellationToken.None);
            (await db.ConversationMembers.IgnoreQueryFilters().AsNoTracking().SingleAsync(m => m.ConversationId == chat && m.UserId == binh.Id))
                .LeftAt.Should().NotBeNull();
            (await db.ConversationMembers.IgnoreQueryFilters().AsNoTracking().SingleAsync(m => m.ConversationId == chat && m.UserId == an.Id))
                .LeftAt.Should().BeNull("an invitee keeps the chat");
        }
    }


    [Fact]
    public async Task A_calendar_shared_with_someone_shows_them_as_much_as_its_owner_chose()
    {
        // T-557: An shares her calendar with Binh (busy only) and Chi (all details); Dung sees nothing; declined meetings stay out.
        var tenant = "share-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var chi = await PersonAsync(tenant, "Chi");
        var dung = await PersonAsync(tenant, "Dung");
        var start = DateTimeOffset.UtcNow.AddDays(1);
        await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Budget review", start, [new { userId = an.Id, required = true }])));
        var skipped = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Skipped", start.AddHours(2), [new { userId = an.Id, required = true }])))).GetProperty("meeting").GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{skipped}/response", new { response = 3 }));

        var settings = (await StackFixture.DataAsync(await an.Client.GetAsync("/api/v1/me/settings"))).Deserialize<Dictionary<string, object?>>()!;
        settings["calendarShares"] = new Dictionary<string, string> { [binh.Id.ToString()] = "busy", [chi.Id.ToString()] = "details" };
        await StackFixture.DataAsync(await an.Client.PutAsJsonAsync("/api/v1/me/settings", settings));
        settings["calendarShares"] = new Dictionary<string, string> { [chi.Id.ToString()] = "everything" };
        (await an.Client.PutAsJsonAsync("/api/v1/me/settings", settings)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var shared = await StackFixture.DataAsync(await binh.Client.GetAsync("/api/v1/calendars/shared-with-me"));
        shared.EnumerateArray().Select(c => (c.GetProperty("displayName").GetString(), c.GetProperty("access").GetString())).Should().Equal(("An", "busy"));
        string Range() => $"from={Uri.EscapeDataString(start.AddHours(-1).ToString("O"))}&to={Uri.EscapeDataString(start.AddDays(1).ToString("O"))}";
        var busy = (await StackFixture.DataAsync(await binh.Client.GetAsync($"/api/v1/calendars/{an.Id}/events?{Range()}"))).EnumerateArray().ToList();
        busy.Should().ContainSingle("the declined meeting stays out");
        busy[0].GetProperty("title").ValueKind.Should().Be(JsonValueKind.Null);
        var full = (await StackFixture.DataAsync(await chi.Client.GetAsync($"/api/v1/calendars/{an.Id}/events?{Range()}"))).EnumerateArray().Single();
        full.GetProperty("title").GetString().Should().Be("Budget review");
        full.GetProperty("attendees").EnumerateArray().Select(a => a.GetString()).Should().Contain("An");
        (await dung.Client.GetAsync($"/api/v1/calendars/{an.Id}/events?{Range()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await dung.Client.GetAsync($"/api/v1/calendars/{an.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // T-558: everyone in the organisation may see titles; Binh, named, keeps his own level.
        settings["calendarShares"] = new Dictionary<string, string> { [binh.Id.ToString()] = "busy" };
        settings["calendarOrgAccess"] = "titles";
        await StackFixture.DataAsync(await an.Client.PutAsJsonAsync("/api/v1/me/settings", settings));
        (await StackFixture.DataAsync(await dung.Client.GetAsync($"/api/v1/calendars/{an.Id}"))).GetProperty("access").GetString().Should().Be("titles");
        var titled = (await StackFixture.DataAsync(await dung.Client.GetAsync($"/api/v1/calendars/{an.Id}/events?{Range()}"))).EnumerateArray().Single();
        titled.GetProperty("title").GetString().Should().Be("Budget review");
        titled.GetProperty("attendees").ValueKind.Should().Be(JsonValueKind.Null);
        (await StackFixture.DataAsync(await binh.Client.GetAsync($"/api/v1/calendars/{an.Id}"))).GetProperty("access").GetString().Should().Be("busy");
        (await an.Client.GetAsync($"/api/v1/calendars/{an.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound, "my own calendar is not a shared one");
    }


    [Fact]
    public async Task Someone_who_may_edit_or_act_for_a_calendar_schedules_cancels_and_answers_for_its_owner()
    {
        // T-560: Binh may edit An's calendar, Chi is her delegate. Binh schedules and cancels a meeting An organises, but may not answer
        // for her; Chi answers an invitation for her. Editing is never given to the whole organisation.
        var tenant = "caledit-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var chi = await PersonAsync(tenant, "Chi");
        var settings = (await StackFixture.DataAsync(await an.Client.GetAsync("/api/v1/me/settings"))).Deserialize<Dictionary<string, object?>>()!;
        settings["calendarOrgAccess"] = "edit";
        (await an.Client.PutAsJsonAsync("/api/v1/me/settings", settings)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        settings["calendarOrgAccess"] = "none";
        settings["calendarShares"] = new Dictionary<string, string> { [binh.Id.ToString()] = "edit", [chi.Id.ToString()] = "delegate" };
        await StackFixture.DataAsync(await an.Client.PutAsJsonAsync("/api/v1/me/settings", settings));

        var start = DateTimeOffset.UtcNow.AddDays(3);
        var made = (await StackFixture.DataAsync(await binh.Client.PostAsJsonAsync($"/api/v1/calendars/{an.Id}/meetings",
            Body("One-on-one", start, [new { userId = chi.Id, required = true }])))).GetProperty("meeting");
        made.GetProperty("organizerId").GetGuid().Should().Be(an.Id);
        var mine = (await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{made.GetProperty("id").GetGuid()}")));
        mine.GetProperty("title").GetString().Should().Be("One-on-one");
        // T-564: Binh moves it and renames it for An; Chi stays invited.
        var moved = await StackFixture.DataAsync(await binh.Client.PutAsJsonAsync($"/api/v1/calendars/{an.Id}/meetings/{made.GetProperty("id").GetGuid()}",
            new { title = "One-on-one (moved)", startAt = start.AddHours(2), endAt = start.AddHours(2).AddMinutes(30) }));
        moved.GetProperty("title").GetString().Should().Be("One-on-one (moved)");
        moved.GetProperty("startAt").GetDateTimeOffset().Should().BeCloseTo(start.AddHours(2), TimeSpan.FromMilliseconds(1));
        moved.GetProperty("invitees").EnumerateArray().Select(i => i.GetProperty("userId").GetGuid()).Should().Contain(chi.Id);
        (await chi.Client.PutAsJsonAsync($"/api/v1/calendars/{an.Id}/meetings/{made.GetProperty("id").GetGuid()}",
            new { title = "x", startAt = start, endAt = start.AddMinutes(30) })).StatusCode.Should().Be(HttpStatusCode.OK, "a delegate may edit too");
        // T-569: a new description and Binh himself added; Chi stays.
        var described = await StackFixture.DataAsync(await chi.Client.PutAsJsonAsync($"/api/v1/calendars/{an.Id}/meetings/{made.GetProperty("id").GetGuid()}",
            new { title = "x", startAt = start, endAt = start.AddMinutes(30), descriptionHtml = "<p>Agenda</p>", addUserIds = new[] { binh.Id, chi.Id } }));
        described.GetProperty("descriptionHtml").GetString().Should().Contain("Agenda");
        described.GetProperty("invitees").EnumerateArray().Select(i => i.GetProperty("userId").GetGuid()).Should().Contain([binh.Id, chi.Id]);
        // T-581: the editor sees who is invited and takes Binh off again.
        var listed = (await StackFixture.DataAsync(await chi.Client.GetAsync(
                $"/api/v1/calendars/{an.Id}/events?from={Uri.EscapeDataString(start.AddDays(-1).ToString("O"))}&to={Uri.EscapeDataString(start.AddDays(1).ToString("O"))}")))
            .EnumerateArray().Single(e => e.GetProperty("meetingId").GetGuid() == made.GetProperty("id").GetGuid());
        listed.GetProperty("invitees").EnumerateArray().Select(i => i.GetProperty("userId").GetGuid()).Should().Contain(binh.Id);
        var shorter = await StackFixture.DataAsync(await chi.Client.PutAsJsonAsync($"/api/v1/calendars/{an.Id}/meetings/{made.GetProperty("id").GetGuid()}",
            new { title = "x", startAt = start, endAt = start.AddMinutes(30), removeUserIds = new[] { binh.Id } }));
        shorter.GetProperty("invitees").EnumerateArray().Select(i => i.GetProperty("userId").GetGuid()).Should().NotContain(binh.Id).And.Contain(chi.Id);
        await StackFixture.DataAsync(await binh.Client.PostAsync($"/api/v1/calendars/{an.Id}/meetings/{made.GetProperty("id").GetGuid()}/cancel", null));
        (await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{made.GetProperty("id").GetGuid()}"))).GetProperty("cancelled").GetBoolean().Should().BeTrue();

        var invite = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Quarterly plan", start, [new { userId = an.Id, required = true }])))).GetProperty("meeting").GetProperty("id").GetGuid();
        (await binh.Client.PostAsJsonAsync($"/api/v1/calendars/{an.Id}/meetings/{invite}/response", new { response = 1 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await StackFixture.DataAsync(await chi.Client.PostAsJsonAsync($"/api/v1/calendars/{an.Id}/meetings/{invite}/response", new { response = 1 }));
        (await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{invite}"))).GetProperty("myResponse").GetInt32().Should().Be(1);
        var seen = (await StackFixture.DataAsync(await chi.Client.GetAsync(
            $"/api/v1/calendars/{an.Id}/events?from={Uri.EscapeDataString(start.AddHours(-1).ToString("O"))}&to={Uri.EscapeDataString(start.AddDays(1).ToString("O"))}")))
            .EnumerateArray().Single();
        seen.GetProperty("meetingId").GetGuid().Should().Be(invite);
        seen.GetProperty("ownerResponse").GetInt32().Should().Be(1);
        seen.GetProperty("ownerOrganizes").GetBoolean().Should().BeFalse();
        (await org.Client.PostAsJsonAsync($"/api/v1/calendars/{an.Id}/meetings", Body("Nope", start, []))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }


    [Fact]
    public async Task Meeting_chat_notifications_follow_each_invitees_own_choice()
    {
        // T-565: An keeps tentative and unanswered meetings' chats on; Binh mutes accepted ones until he joins or writes.
        var tenant = "mcn-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        async Task Choose(Person who, string accepted, string tentative)
        {
            var settings = (await StackFixture.DataAsync(await who.Client.GetAsync("/api/v1/me/settings"))).Deserialize<Dictionary<string, object?>>()!;
            settings["meetingChatAccepted"] = accepted;
            settings["meetingChatTentative"] = tentative;
            await StackFixture.DataAsync(await who.Client.PutAsJsonAsync("/api/v1/me/settings", settings));
        }

        await Choose(an, "on", "on");
        await Choose(binh, "muteUntilJoin", "muteUntilJoin");
        var meeting = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Design sync", DateTimeOffset.UtcNow.AddDays(1), [new { userId = an.Id, required = true }, new { userId = binh.Id, required = true }])))).GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        async Task<bool> Muted(Person who) => (await StackFixture.DataAsync(await who.Client.GetAsync("/api/v1/chats"))).EnumerateArray()
            .Single(c => c.GetProperty("id").GetGuid() == chat).GetProperty("mutedUntil").ValueKind == JsonValueKind.String;

        (await Muted(an)).Should().BeFalse("An keeps unanswered meetings' chats on");
        (await Muted(binh)).Should().BeTrue();
        await StackFixture.DataAsync(await binh.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = 1 }));
        (await Muted(binh)).Should().BeTrue("Binh mutes accepted meetings until he takes part");
        await StackFixture.DataAsync(await binh.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Here" }));
        (await Muted(binh)).Should().BeFalse();

        var settings = (await StackFixture.DataAsync(await an.Client.GetAsync("/api/v1/me/settings"))).Deserialize<Dictionary<string, object?>>()!;
        settings["meetingChatTentative"] = "sometimes";
        (await an.Client.PutAsJsonAsync("/api/v1/me/settings", settings)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }


    [Fact]
    public async Task Calendar_notifications_go_where_each_person_chose()
    {
        // T-567: An sees updates only in the feed and turned cancellations off; Binh keeps both.
        var tenant = "cn-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var settings = (await StackFixture.DataAsync(await an.Client.GetAsync("/api/v1/me/settings"))).Deserialize<Dictionary<string, object?>>()!;
        settings["calendarNotifications"] = new Dictionary<string, string> { ["updates"] = "feed", ["cancellations"] = "off" };
        await StackFixture.DataAsync(await an.Client.PutAsJsonAsync("/api/v1/me/settings", settings));
        var start = DateTimeOffset.UtcNow.AddDays(2);
        var invitees = new object[] { new { userId = an.Id, required = true }, new { userId = binh.Id, required = true } };
        var meeting = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Planning", start, invitees)))).GetProperty("meeting");
        var id = meeting.GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", new
        {
            title = "Planning (moved)", descriptionHtml = "", startAt = start.AddHours(1), endAt = start.AddHours(2), timeZone = "UTC", invitees,
        }));
        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/cancel", null));
        async Task<List<int>> Kinds(Person who) => (await StackFixture.DataAsync(await who.Client.GetAsync("/api/v1/activity?limit=100"))).EnumerateArray()
            .Select(e => e.GetProperty("kind").GetInt32()).ToList();
        (await Kinds(binh)).Should().Contain([(int)ActivityKind.MeetingInvite, (int)ActivityKind.MeetingUpdated, (int)ActivityKind.MeetingCancelled]);
        var anKinds = await Kinds(an);
        anKinds.Should().Contain([(int)ActivityKind.MeetingInvite, (int)ActivityKind.MeetingUpdated]);
        anKinds.Should().NotContain((int)ActivityKind.MeetingCancelled, "An turned cancellations off");

        settings["calendarNotifications"] = new Dictionary<string, string> { ["holidays"] = "off" };
        (await an.Client.PutAsJsonAsync("/api/v1/me/settings", settings)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }


    [Fact]
    public async Task A_meeting_policy_with_numeric_only_passcodes_gives_new_meetings_eight_digits()
    {
        // T-621: "Allow numeric-only meeting passcodes" — "Controls whether meetings use 8-digit numeric-only passcodes".
        var tenant = "pc-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var start = DateTimeOffset.UtcNow.AddDays(1);
        (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Before", start, [new { userId = an.Id, required = true }]))))
            .GetProperty("passcode").GetString().Should().HaveLength(6);
        var tenantId = (await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var numeric = new Policy { Type = PolicyType.Meeting, Name = "Numeric passcodes", Settings = """{"passcodeComplexity":"NumericOnly"}""" };
            db.Policies.Add(numeric);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = numeric.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("After", start, [new { userId = an.Id, required = true }])));
        created.GetProperty("passcode").GetString().Should().MatchRegex("^[0-9]{8}$");
    }

    [Fact]
    public async Task A_meeting_policy_without_private_meet_now_stops_meet_now_from_the_calendar_only()
    {
        // T-622: "Meet now in private meetings" — "Controls whether a user can start an instant private meeting".
        var tenant = "mn-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var tenantId = (await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var off = new Policy { Type = PolicyType.Meeting, Name = "No private meet now", Settings = """{"allowPrivateMeetNow":false}""" };
            db.Policies.Add(off);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = off.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        (await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("privateMeetNow").GetBoolean().Should().BeFalse();
        var now = DateTimeOffset.UtcNow;
        var instant = await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Quick sync", startAt = now, endAt = now.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(), instant = true,
        });
        instant.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await instant.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("meet_now_disabled");
        await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Scheduled", now.AddDays(1), [])));
    }

    [Fact]
    public async Task Meet_now_is_over_in_the_calendar_when_its_call_ends_but_a_scheduled_meeting_keeps_its_time()
    {
        // BUG-212: the hour "Meet now" is put in the calendar for is a guess.
        var tenant = "mnend-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-mnend");
        async Task<DateTimeOffset> EndAfterCallAsync(bool instant)
        {
            var now = DateTimeOffset.UtcNow.AddSeconds(-5);
            var meeting = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
            {
                title = "Sync", startAt = now, endAt = now.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(), instant,
            }))).GetProperty("meeting");
            var call = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{meeting.GetProperty("conversationId").GetGuid()}/calls",
                new { video = false }))).GetProperty("id").GetGuid();
            await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/calls/{call}/end", null));
            return (await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meeting.GetProperty("id").GetGuid()}")))
                .GetProperty("endAt").GetDateTimeOffset();
        }

        (await EndAfterCallAsync(instant: true)).Should().BeOnOrBefore(DateTimeOffset.UtcNow);
        (await EndAfterCallAsync(instant: false)).Should().BeAfter(DateTimeOffset.UtcNow.AddMinutes(50));
    }

    [Fact]
    public async Task A_meeting_of_whole_days_is_kept_as_dates_of_its_time_zone_through_changes_and_repeats()
    {
        // T-1008: Microsoft Graph's isAllDay — "regardless of whether it's a single-day or multi-day event, start, and endtime must be set to midnight and be in the same time zone".
        var tenant = "days-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        const string zone = "Europe/Berlin";
        object Days(string start, string end, bool? allDay, string? recurrence = null) => new
        {
            title = "Trade fair", startAt = start, endAt = end, timeZone = zone, recurrence, allDay, invitees = new object[] { new { userId = an.Id, required = true } },
        };
        static (DateTimeOffset, DateTimeOffset) Span(JsonElement m) => (m.GetProperty("startAt").GetDateTimeOffset(), m.GetProperty("endAt").GetDateTimeOffset());
        static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        // Two days, over the night the clocks go forward (28 March 2027): 47 hours.
        var created = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Days("2027-03-27T11:00:00Z", "2027-03-28T11:00:00Z", true)))).GetProperty("meeting");
        var id = created.GetProperty("id").GetGuid();
        created.GetProperty("allDay").GetBoolean().Should().BeTrue();
        Span(created).Should().Be((At("2027-03-26T23:00Z"), At("2027-03-28T22:00Z")));
        (await StackFixture.DataAsync(await an.Client.GetAsync("/api/v1/meetings?from=2027-03-28T00:00:00Z&to=2027-03-29T00:00:00Z"))).EnumerateArray()
            .Single(m => m.GetProperty("id").GetGuid() == id).GetProperty("allDay").GetBoolean().Should().BeTrue();

        // A client that does not know of whole days leaves them whole; one that does gives the meeting a time again, which is 30 hours at most (T-1019).
        Span(await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Days("2027-03-29T10:00:00Z", "2027-03-31T10:00:00Z", null))))
            .Should().Be((At("2027-03-28T22:00Z"), At("2027-03-31T22:00Z")));
        var tooLong = await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Days("2027-03-29T10:00:00Z", "2027-03-31T10:00:00Z", false));
        tooLong.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await tooLong.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("meeting_time_invalid");
        (await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Days("2027-03-29T10:00:00Z", "2027-03-30T16:01:00Z", false))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        Span(await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Days("2027-03-29T10:00:00Z", "2027-03-30T16:00:00Z", false))))
            .Should().Be((At("2027-03-29T10:00Z"), At("2027-03-30T16:00Z")));
        var timed = await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Days("2027-03-29T10:00:00Z", "2027-03-29T11:00:00Z", false)));
        timed.GetProperty("allDay").GetBoolean().Should().BeFalse();
        Span(timed).Should().Be((At("2027-03-29T10:00Z"), At("2027-03-29T11:00Z")));

        // Every week: each occurrence is its whole day, before and after the clocks change; one moved on its own is whole days too.
        var series = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Days("2027-03-21T11:00:00Z", "2027-03-21T12:00:00Z", true, "FREQ=WEEKLY;COUNT=3"))))
            .GetProperty("meeting").GetProperty("id").GetGuid();
        async Task<List<JsonElement>> OccurrencesAsync() => [.. (await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/meetings?from=2027-03-15T00:00:00Z&to=2027-04-15T00:00:00Z")))
            .EnumerateArray().Where(m => m.GetProperty("id").GetGuid() == series)];
        (await OccurrencesAsync()).Select(Span).Should().Equal((At("2027-03-20T23:00Z"), At("2027-03-21T23:00Z")), (At("2027-03-27T23:00Z"), At("2027-03-28T22:00Z")),
            (At("2027-04-03T22:00Z"), At("2027-04-04T22:00Z")));
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{series}/occurrences?occurrence={Uri.EscapeDataString("2027-04-03T22:00:00Z")}",
            new { startAt = "2027-04-05T10:00:00Z", endAt = "2027-04-06T10:00:00Z" }));
        Span((await OccurrencesAsync())[2]).Should().Be((At("2027-04-04T22:00Z"), At("2027-04-06T22:00Z")));
    }

    [Fact]
    public async Task This_and_all_following_occurrences_are_changed_as_a_series_of_their_own_or_cancelled()
    {
        // T-1009: "the event you've selected in the calendar and all subsequent events in the series".
        var tenant = "follow-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var first = new DateTimeOffset(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
        static string At(DateTimeOffset at) => Uri.EscapeDataString(at.ToString("O"));
        object Input(DateTimeOffset start, string title, string? recurrence, params Guid[] people) => new
        {
            title, startAt = start, endAt = start.AddHours(1), timeZone = "UTC", recurrence, invitees = people.Select(p => new { userId = p, required = true }),
        };
        async Task<List<(Guid Id, string Title, DateTimeOffset Start)>> SeenAsync(Person person) =>
            [.. (await StackFixture.DataAsync(await person.Client.GetAsync("/api/v1/meetings?from=2027-02-25T00:00:00Z&to=2027-04-20T00:00:00Z"))).EnumerateArray()
                .Where(m => !(m.TryGetProperty("occurrenceCancelled", out var gone) && gone.ValueKind == JsonValueKind.True))
                .Select(m => (m.GetProperty("id").GetGuid(), m.GetProperty("title").GetString()!, m.GetProperty("startAt").GetDateTimeOffset())).OrderBy(m => m.Item3)];

        // Six Mondays; the fifth is cancelled on its own.
        var id = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Input(first, "Weekly", "FREQ=WEEKLY;COUNT=6", an.Id))))
            .GetProperty("meeting").GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/occurrences/cancel?occurrence={At(first.AddDays(28))}", null));
        var third = first.AddDays(14);
        var form = await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/following?occurrence={At(third)}"));
        form.GetProperty("startAt").GetDateTimeOffset().Should().Be(third);
        form.GetProperty("recurrence").GetString().Should().Be("FREQ=WEEKLY;COUNT=4");

        // Only its organiser, only an occurrence it has.
        (await an.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/following?occurrence={At(third)}", Input(third, "Mine", null))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/following?occurrence={At(third.AddDays(1))}", Input(third, "None", null))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/following?occurrence={At(third)}", Input(third, "", null))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // From the third on an hour later, under another name and with one more person.
        var rest = (await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/following?occurrence={At(third)}",
            Input(third.AddHours(1), "Weekly, later", "FREQ=WEEKLY;COUNT=4", an.Id, binh.Id)))).GetProperty("id").GetGuid();
        rest.Should().NotBe(id);
        (await SeenAsync(an)).Should().Equal((id, "Weekly", first), (id, "Weekly", first.AddDays(7)), (rest, "Weekly, later", third.AddHours(1)),
            (rest, "Weekly, later", third.AddDays(7).AddHours(1)), (rest, "Weekly, later", third.AddDays(21).AddHours(1)));
        (await SeenAsync(binh)).Select(m => m.Id).Distinct().Should().Equal(rest);
        (await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}"))).GetProperty("recurrence").GetString().Should().Be("FREQ=WEEKLY;UNTIL=20270315T085959Z");

        // Cancelled from its second on, then from its first: the whole of it.
        await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{rest}/following/cancel?occurrence={At(third.AddDays(7).AddHours(1))}", null));
        (await SeenAsync(binh)).Should().Equal((rest, "Weekly, later", third.AddHours(1)));
        (await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{rest}/following/cancel?occurrence={At(third.AddHours(1))}", null)))
            .GetProperty("cancelled").GetBoolean().Should().BeTrue();
        (await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}"))).GetProperty("cancelled").GetBoolean().Should().BeFalse();

        // From the first one, it is the series itself that changes.
        (await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/following?occurrence={At(first)}",
            Input(first, "All of it", "FREQ=WEEKLY;COUNT=2", an.Id)))).GetProperty("id").GetGuid().Should().Be(id);
    }

    [Fact]
    public async Task A_meeting_policy_without_meeting_chat_lets_its_people_read_meeting_chats_but_not_write()
    {
        // T-623: MeetingChatEnabledType — "Specifies if users will be able to chat in meetings".
        var tenant = "mc-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var chat = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Sync", DateTimeOffset.UtcNow.AddHours(1), [new { userId = an.Id, required = true }])))).GetProperty("meeting").GetProperty("conversationId").GetGuid();
        await StackFixture.DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Agenda attached" }));
        var tenantId = (await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var off = new Policy { Type = PolicyType.Meeting, Name = "No meeting chat", Settings = """{"meetingChatEnabled":false}""" };
            db.Policies.Add(off);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = off.Id, UserId = an.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        (await StackFixture.DataAsync(await an.Client.GetAsync("/api/v1/me"))).GetProperty("meetingChat").GetBoolean().Should().BeFalse();
        var refused = await an.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Thanks" });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("meeting_chat_disabled");
        (await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/chats/{chat}/messages?limit=20"))).GetProperty("messages").EnumerateArray()
            .Select(m => m.GetProperty("bodyText").GetString()).Should().Contain("Agenda attached");
        // Other chats are not meetings': An writes there.
        var direct = (await StackFixture.DataAsync(await an.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = org.Id }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/chats/{direct}/messages", new { clientMessageId = Guid.NewGuid(), text = "Hi" }));
    }

    [Fact]
    public async Task A_meeting_policy_sets_who_records_and_may_take_away_automatic_recording()
    {
        // T-624 (AutoRecording) and T-625 (WhoCanRecordAndTranscribeDefaultOption, WhoCanRecordAndTranscribeAllowOverride).
        var tenant = "wr-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var tenantId = (await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var policy = new Policy
            {
                Type = PolicyType.Meeting, Name = "Organisers record",
                Settings = """{"autoRecording":false,"whoCanRecordAndTranscribeDefaultOption":"OrganizersAndCoOrganizersOnly","whoCanRecordAndTranscribeAllowOverride":false}""",
            };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        var me = await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/me"));
        (me.GetProperty("autoRecording").GetBoolean(), me.GetProperty("chooseRecorders").GetBoolean()).Should().Be((false, false));
        var id = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Review", DateTimeOffset.UtcNow.AddDays(1), []))))
            .GetProperty("meeting").GetProperty("id").GetGuid();
        var options = System.Text.Json.Nodes.JsonNode.Parse((await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["recorders"]!.GetValue<string>().Should().Be("Organizers");
        options["recorders"] = "OrganizersAndPresenters";
        options["recordAutomatically"] = true;
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        var saved = await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"));
        (saved.GetProperty("recorders").GetString(), saved.GetProperty("recordAutomatically").GetBoolean()).Should().Be(("Organizers", false));
    }

    [Fact]
    public async Task A_meeting_policy_without_identity_masking_keeps_attendee_names_shown()
    {
        // T-626: AttendeeIdentityMasking — "Disabled: Does not allow attendees' to hide identifying information in meetings".
        var tenant = "im-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var tenantId = (await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var policy = new Policy { Type = PolicyType.Meeting, Name = "Names shown", Settings = """{"attendeeIdentityMasking":false}""" };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        (await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("hideAttendeeNames").GetBoolean().Should().BeFalse();
        var id = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Webinar-like", DateTimeOffset.UtcNow.AddDays(1), []))))
            .GetProperty("meeting").GetProperty("id").GetGuid();
        var options = System.Text.Json.Nodes.JsonNode.Parse((await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["presenters"] = "Organizers";
        options["hideAttendeeNames"] = true;
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        (await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("hideAttendeeNames").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task A_meeting_policy_may_keep_organisers_from_scheduling_watermarks()
    {
        // T-627: AllowWatermarkForScreenSharing, AllowWatermarkForCameraVideo — "allows scheduling meetings with watermarking … enabled".
        var tenant = "wm-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var tenantId = (await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var policy = new Policy { Type = PolicyType.Meeting, Name = "No video watermark", Settings = """{"allowWatermarkForCameraVideo":false}""" };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        var me = await StackFixture.DataAsync(await org.Client.GetAsync("/api/v1/me"));
        (me.GetProperty("watermarkSharedContent").GetBoolean(), me.GetProperty("watermarkVideo").GetBoolean()).Should().Be((true, false));
        var id = (await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body("Board", DateTimeOffset.UtcNow.AddDays(1), []))))
            .GetProperty("meeting").GetProperty("id").GetGuid();
        var options = System.Text.Json.Nodes.JsonNode.Parse((await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["watermarkSharedContent"] = true;
        options["watermarkVideo"] = true;
        await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        var saved = await StackFixture.DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"));
        (saved.GetProperty("watermarkSharedContent").GetBoolean(), saved.GetProperty("watermarkVideo").GetBoolean()).Should().Be((true, false));
    }
}
