using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Realtime;
using BlueChat.TestSupport;
using StackExchange.Redis;

namespace BlueChat.IntegrationTests;

/// <summary>Presence (spec 8.5, docs/00 D25).</summary>
[Collection(StackCollection.Name)]
public sealed class PresenceTests(StackFixture stack)
{
    [Fact]
    public async Task The_most_recently_active_device_decides_and_a_set_status_only_lowers_it()
    {
        var (ann, ben) = await PeopleAsync();
        (await AvailabilityAsync(ben, ann)).Should().Be(PresenceAvailability.Offline);
        await BeatAsync(ann, "laptop", true);
        (await AvailabilityAsync(ben, ann)).Should().Be(PresenceAvailability.Available);
        await BeatAsync(ann, "laptop", false);
        (await AvailabilityAsync(ben, ann)).Should().Be(PresenceAvailability.Away);
        await BeatAsync(ann, "phone", true);
        (await AvailabilityAsync(ben, ann)).Should().Be(PresenceAvailability.Available);

        // A status lowers what was worked out; it never raises it. "Appear offline" always shows Offline.
        var busy = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/status", new { status = (int)PresenceAvailability.DoNotDisturb }));
        busy.GetProperty("setStatusUntil").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow.AddDays(1), TimeSpan.FromMinutes(1));

        // An application may give its times in its own time zone (BUG-168); without one they are UTC.
        var until = DateTimeOffset.UtcNow.AddHours(3);
        foreach (var given in new[] { until.ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-ddTHH:mm:sszzz"), until.ToString("yyyy-MM-ddTHH:mm:ss") })
        {
            foreach (var (path, body) in new (string, object)[] { ("status", new { status = (int)PresenceAvailability.DoNotDisturb, until = given }),
                ("out-of-office", new { start = given, end = until.AddDays(2), message = "Away" }) })
            {
                (await ann.Client.PutAsJsonAsync($"/api/v1/presence/{path}", body)).StatusCode.Should().Be(HttpStatusCode.OK, $"{path} until {given}");
            }

            (await StackFixture.DataAsync(await ann.Client.GetAsync("/api/v1/presence/me"))).GetProperty("setStatusUntil").GetDateTimeOffset().Should().BeCloseTo(until, TimeSpan.FromSeconds(1));
        }

        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/out-of-office", new { start = (DateTimeOffset?)null, end = (DateTimeOffset?)null, message = (string?)null }));
        (await AvailabilityAsync(ben, ann)).Should().Be(PresenceAvailability.DoNotDisturb);
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/status", new { status = (int)PresenceAvailability.Available }));
        await BeatAsync(ann, "phone", false);
        await BeatAsync(ann, "laptop", false);
        (await AvailabilityAsync(ben, ann)).Should().Be(PresenceAvailability.Away);
        var hidden = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/status", new { status = (int)PresenceAvailability.Offline }));
        hidden.GetProperty("setStatusUntil").ValueKind.Should().Be(JsonValueKind.Null);
        await BeatAsync(ann, "laptop", true);
        (await AvailabilityAsync(ben, ann)).Should().Be(PresenceAvailability.Offline);
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/status", new { status = (int?)null }));
        (await AvailabilityAsync(ben, ann)).Should().Be(PresenceAvailability.Available);
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/status", new { status = (int)PresenceAvailability.Busy, until = DateTimeOffset.UtcNow.AddMinutes(-1) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Messages_out_of_office_and_priority_access_and_watchers_are_told()
    {
        var (ann, ben) = await PeopleAsync();
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/message",
            new { message = "Đang ở công trường", until = DateTimeOffset.UtcNow.AddHours(3), showWhenMessaging = true }));
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/out-of-office",
            new { start = DateTimeOffset.UtcNow.AddMinutes(-1), end = DateTimeOffset.UtcNow.AddDays(2), message = "Nghỉ phép" }));
        var seen = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/presence?ids={ann.Id}"))).EnumerateArray().Single();
        seen.GetProperty("message").GetString().Should().Be("Đang ở công trường");
        seen.GetProperty("showMessageWhenMessaging").GetBoolean().Should().BeTrue();
        seen.GetProperty("outOfOffice").GetBoolean().Should().BeTrue();
        seen.GetProperty("outOfOfficeMessage").GetString().Should().Be("Nghỉ phép");
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/message", new { message = new string('x', 281), showWhenMessaging = false }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/out-of-office", new { start = DateTimeOffset.UtcNow, end = DateTimeOffset.UtcNow.AddDays(-1) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await ann.Client.PutAsJsonAsync("/api/v1/presence/priority", new { userIds = new[] { Guid.NewGuid() } })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/priority", new { userIds = new[] { ben.Id } })))
            .GetProperty("priorityAccess").EnumerateArray().Select(item => item.GetGuid()).Should().Equal(ben.Id);

        // Ben asked for Ann's presence a moment ago, so he is told when it changes.
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        var told = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(ben.Id), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId != ben.Id) return; // shard channel: other users' events too (BUG-060)
            if (userEvent.Type == "presence.changed")
            {
                told.TrySetResult(userEvent.Payload);
            }
        });
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/status", new { status = (int)PresenceAvailability.Busy }));
        await BeatAsync(ann, "laptop", true);
        var changed = await told.Task.WaitAsync(TimeSpan.FromSeconds(10));
        changed.GetProperty("userId").GetGuid().Should().Be(ann.Id);

        // Someone of another organisation is not found.
        var stranger = await PersonAsync("pr-" + Guid.NewGuid().ToString("N")[..10], "Stranger");
        (await StackFixture.DataAsync(await stranger.Client.GetAsync($"/api/v1/presence?ids={ann.Id}"))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Work_location_shows_to_others_for_the_rest_of_the_day_and_clears()
    {
        // T-476: Microsoft "Set your work location in Microsoft Teams" (read 2026-12-14): for the day, Office or Remote.
        var (ann, ben) = await PeopleAsync();
        var endOfDay = DateTimeOffset.UtcNow.AddHours(6);
        var mine = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-location",
            new { location = (int)WorkLocation.Office, until = endOfDay }));
        mine.GetProperty("presence").GetProperty("workLocation").GetInt32().Should().Be((int)WorkLocation.Office);
        mine.GetProperty("workLocationUntil").GetDateTimeOffset().Should().BeCloseTo(endOfDay, TimeSpan.FromSeconds(1));
        var seen = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/presence?ids={ann.Id}"))).EnumerateArray().Single();
        seen.GetProperty("workLocation").GetInt32().Should().Be((int)WorkLocation.Office);

        // Without an end, an end in the past, more than a day ahead, or a place that is not one: refused.
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/work-location", new { location = (int)WorkLocation.Remote }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/work-location", new { location = (int)WorkLocation.Remote, until = DateTimeOffset.UtcNow.AddMinutes(-1) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/work-location", new { location = (int)WorkLocation.Remote, until = DateTimeOffset.UtcNow.AddDays(2) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/work-location", new { location = 9, until = endOfDay }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var cleared = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-location", new { location = (int?)null }));
        cleared.GetProperty("workLocationUntil").ValueKind.Should().Be(JsonValueKind.Null);
        seen = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/presence?ids={ann.Id}"))).EnumerateArray().Single();
        seen.GetProperty("workLocation").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task A_usual_week_gives_todays_work_location_unless_one_is_set_for_today()
    {
        // T-479: "Work hours and location", a location for each workday; the location set for the day wins.
        var (ann, ben) = await PeopleAsync();
        async Task<JsonElement> SeenAsync() => (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/presence?ids={ann.Id}"))).EnumerateArray().Single();
        var remote = (int)WorkLocation.Remote;
        var mine = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-plan",
            new { days = new int?[] { remote, remote, remote, remote, remote, remote, remote }, timeZone = "Asia/Ho_Chi_Minh" }));
        mine.GetProperty("workPlan").GetArrayLength().Should().Be(7);
        mine.GetProperty("workPlanTimeZone").GetString().Should().Be("Asia/Ho_Chi_Minh");
        (await SeenAsync()).GetProperty("workLocation").GetInt32().Should().Be(remote);

        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-location",
            new { location = (int)WorkLocation.Office, until = DateTimeOffset.UtcNow.AddHours(3) }));
        (await SeenAsync()).GetProperty("workLocation").GetInt32().Should().Be((int)WorkLocation.Office);
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-location", new { location = (int?)null }));
        (await SeenAsync()).GetProperty("workLocation").GetInt32().Should().Be(remote);

        // T-776: "Share your location > People in my organization": not shared, Ben no longer sees it; Ann still does.
        var hidden = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-plan",
            new { days = new int?[] { remote, remote, remote, remote, remote, remote, remote }, timeZone = "Asia/Ho_Chi_Minh", shareLocation = false }));
        hidden.GetProperty("hideWorkLocation").GetBoolean().Should().BeTrue();
        hidden.GetProperty("presence").GetProperty("workLocation").GetInt32().Should().Be(remote);
        (await SeenAsync()).GetProperty("workLocation").ValueKind.Should().Be(JsonValueKind.Null);
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-plan",
            new { days = new int?[] { remote, remote, remote, remote, remote, remote, remote }, timeZone = "Asia/Ho_Chi_Minh", shareLocation = true }));
        (await SeenAsync()).GetProperty("workLocation").GetInt32().Should().Be(remote);

        // Not seven days, a place that is not one, or a time zone that is not known: refused.
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/work-plan", new { days = new int?[] { remote }, timeZone = "UTC" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/work-plan", new { days = new int?[] { 9, null, null, null, null, null, null }, timeZone = "UTC" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/work-plan", new { days = new int?[] { remote, null, null, null, null, null, null }, timeZone = "Mars/Base" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var cleared = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-plan", new { days = (int?[]?)null }));
        cleared.GetProperty("workPlan").ValueKind.Should().Be(JsonValueKind.Null);
        (await SeenAsync()).GetProperty("workLocation").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Work_hours_tell_others_when_it_is_outside_them()
    {
        // T-482: work hours on the profile card ("Show your hybrid-work location, availability to meet, work hours").
        var (ann, ben) = await PeopleAsync();
        async Task<bool> OutsideAsync() => (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/presence?ids={ann.Id}"))).EnumerateArray().Single()
            .GetProperty("outsideWorkHours").GetBoolean();
        (await OutsideAsync()).Should().BeFalse("no work hours set");

        var all = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-hours",
            new { startMinute = 0, endMinute = 1440, days = 127, timeZone = "UTC" }));
        all.GetProperty("workDays").GetInt32().Should().Be(127);
        (await OutsideAsync()).Should().BeFalse();

        // An hour that is not now (an hour away at least), every day.
        var minute = DateTime.UtcNow.Hour * 60 + DateTime.UtcNow.Minute;
        var (start, end) = minute < 720 ? (780, 840) : (60, 120);
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-hours", new { startMinute = start, endMinute = end, days = 127, timeZone = "UTC" }));
        (await OutsideAsync()).Should().BeTrue();
        // T-486: when they are back, for the suggestion to schedule a message.
        var resumes = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/presence?ids={ann.Id}"))).EnumerateArray().Single()
            .GetProperty("workResumesAt").GetDateTimeOffset();
        resumes.Should().BeAfter(DateTimeOffset.UtcNow).And.BeBefore(DateTimeOffset.UtcNow.AddDays(1));
        (resumes.Hour * 60 + resumes.Minute).Should().Be(start);

        (await ann.Client.PutAsJsonAsync("/api/v1/presence/work-hours", new { startMinute = 600, endMinute = 540, days = 127, timeZone = "UTC" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/work-hours", new { startMinute = 540, endMinute = 600, days = 0, timeZone = "UTC" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        // T-490: different hours each day. All day long, except today, which has hours away from now.
        var byDay = Enumerable.Repeat(new[] { 0, 1440 }, 7).SelectMany(span => span).ToArray();
        var today = (int)DateTime.UtcNow.DayOfWeek;
        (byDay[today * 2], byDay[today * 2 + 1]) = (start, end);
        var mine = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-hours",
            new { startMinute = 0, endMinute = 1440, days = 127, timeZone = "UTC", byDay }));
        mine.GetProperty("workHoursByDay").EnumerateArray().Select(x => x.GetInt32()).Should().Equal(byDay);
        (await OutsideAsync()).Should().BeTrue("today's own hours count");
        byDay[today * 2] = 0;
        byDay[today * 2 + 1] = 1440;
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-hours", new { startMinute = start, endMinute = end, days = 127, timeZone = "UTC", byDay }));
        (await OutsideAsync()).Should().BeFalse("the day's own hours win over the common ones");
        (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/people/{ann.Id}"))).GetProperty("workHours").GetProperty("byDay").GetArrayLength().Should().Be(14);
        byDay[today * 2] = 600;
        byDay[today * 2 + 1] = 540;
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/work-hours", new { startMinute = 0, endMinute = 1440, days = 127, timeZone = "UTC", byDay }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/work-hours", new { startMinute = 0, endMinute = 1440, days = 127, timeZone = "UTC", byDay = new[] { 1, 2 } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // T-777: a second range on a day ("Add work hours"): today 00:00–00:01, then 00:02–24:00.
        var nowMinute = DateTime.UtcNow.Hour * 60 + DateTime.UtcNow.Minute;
        var two = Enumerable.Repeat(new[] { 0, 1440 }, 7).SelectMany(span => span).Concat(new int[14]).ToArray();
        (two[today * 2], two[today * 2 + 1], two[14 + today * 2], two[15 + today * 2]) = (0, 1, 2, 1440);
        mine = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-hours",
            new { startMinute = 0, endMinute = 1440, days = 127, timeZone = "UTC", byDay = two }));
        mine.GetProperty("workHoursByDay").GetArrayLength().Should().Be(28);
        if (nowMinute >= 2)
        {
            (await OutsideAsync()).Should().BeFalse("the second range counts");
        }

        (two[14 + today * 2], two[15 + today * 2]) = (0, 0);
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-hours", new { startMinute = 0, endMinute = 1440, days = 127, timeZone = "UTC", byDay = two }));
        if (nowMinute >= 1)
        {
            (await OutsideAsync()).Should().BeTrue("without it, today ends at 00:01");
        }

        (two[14 + today * 2], two[15 + today * 2]) = (0, 600);
        (await ann.Client.PutAsJsonAsync("/api/v1/presence/work-hours", new { startMinute = 0, endMinute = 1440, days = 127, timeZone = "UTC", byDay = two }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "the second range starts before the first ends");

        var cleared = await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync("/api/v1/presence/work-hours", new { days = (int?)null }));
        cleared.GetProperty("workDays").ValueKind.Should().Be(JsonValueKind.Null);
        (await OutsideAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task A_meeting_on_the_calendar_makes_its_people_in_a_meeting_unless_they_declined()
    {
        var tenant = "pr-" + Guid.NewGuid().ToString("N")[..10];
        var (ann, ben, cat) = (await PersonAsync(tenant, "Ann"), await PersonAsync(tenant, "Ben"), await PersonAsync(tenant, "Cat"));
        await BeatAsync(ann, "a", true);
        await BeatAsync(ben, "b", true);
        await BeatAsync(cat, "c", true);
        var meeting = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Standup", startAt = DateTimeOffset.UtcNow.AddMinutes(-5), endAt = DateTimeOffset.UtcNow.AddMinutes(25), timeZone = "UTC",
            invitees = new object[] { new { userId = ben.Id, required = true }, new { userId = cat.Id, required = false } },
        }))).GetProperty("meeting").GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await cat.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting}/response", new { response = (int)MeetingResponse.Declined }));

        (await ActivityAsync(ben, ann)).Should().Be((PresenceAvailability.Busy, "InAMeeting"));
        (await ActivityAsync(ann, ben)).Should().Be((PresenceAvailability.Busy, "InAMeeting"));
        (await ActivityAsync(ann, cat)).Should().Be((PresenceAvailability.Available, null));

        // In a meeting a person may pick any status, and it is what others see for the meeting (Microsoft Learn presence-admins,
        // updated 2026-07-28: "Users in a call or in a meeting can select any status, and it lasts during the call or the meeting").
        async Task SetAsync(PresenceAvailability? status) =>
            await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/presence/status", new { status = (int?)status }));
        await SetAsync(PresenceAvailability.Busy);
        (await ActivityAsync(ann, ben)).Should().Be((PresenceAvailability.Busy, (string?)null), "a status set by hand is not the meeting (BUG-149)");
        await SetAsync(PresenceAvailability.Available);
        (await ActivityAsync(ann, ben)).Should().Be((PresenceAvailability.Available, (string?)null));
        await SetAsync(null);
        (await ActivityAsync(ann, ben)).Should().Be((PresenceAvailability.Busy, "InAMeeting"));

        // "Show as" decides (T-893): Free leaves Ben available, Out of office shows him so, without touching Ann.
        async Task ShowAsAsync(MeetingShowAs showAs) =>
            await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/show-as", new { showAs = (int)showAs }));
        async Task<bool> AwayAsync(Person target) => (await StackFixture.DataAsync(await cat.Client.GetAsync($"/api/v1/presence?ids={target.Id}")))
            .EnumerateArray().Single().GetProperty("outOfOffice").GetBoolean();
        await ShowAsAsync(MeetingShowAs.Free);
        (await ActivityAsync(ann, ben)).Should().Be((PresenceAvailability.Available, (string?)null));
        await ShowAsAsync(MeetingShowAs.OutOfOffice);
        (await ActivityAsync(ann, ben)).Should().Be((PresenceAvailability.Available, (string?)null));
        ((await AwayAsync(ben)), (await AwayAsync(ann))).Should().Be((true, false));
        await ShowAsAsync(MeetingShowAs.Busy);
        (await ActivityAsync(ann, ben)).Should().Be((PresenceAvailability.Busy, "InAMeeting"));
        (await AwayAsync(ben)).Should().BeFalse();

        // Cancelled, it no longer counts.
        await StackFixture.DataAsync(await ann.Client.PostAsync($"/api/v1/meetings/{meeting}/cancel", null));
        (await ActivityAsync(ann, ben)).Should().Be((PresenceAvailability.Available, null));
    }

    private static async Task<(PresenceAvailability, string?)> ActivityAsync(Person viewer, Person target)
    {
        var seen = (await StackFixture.DataAsync(await viewer.Client.GetAsync($"/api/v1/presence?ids={target.Id}"))).EnumerateArray().Single();
        return ((PresenceAvailability)seen.GetProperty("availability").GetInt32(), seen.GetProperty("activity").GetString());
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<(Person Ann, Person Ben)> PeopleAsync()
    {
        var tenant = "pr-" + Guid.NewGuid().ToString("N")[..10];
        return (await PersonAsync(tenant, "Ann"), await PersonAsync(tenant, "Ben"));
    }

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        return new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task BeatAsync(Person person, string device, bool active) =>
        await StackFixture.DataAsync(await person.Client.PostAsJsonAsync("/api/v1/presence/heartbeat", new { deviceId = device, active }));

    private static async Task<PresenceAvailability> AvailabilityAsync(Person viewer, Person target) =>
        (PresenceAvailability)(await StackFixture.DataAsync(await viewer.Client.GetAsync($"/api/v1/presence?ids={target.Id}"))).EnumerateArray().Single()
            .GetProperty("availability").GetInt32();
}
