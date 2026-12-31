using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>Checking in to a booked room, and rooms released when nobody does (T-1049).</summary>
[Collection(StackCollection.Name)]
public sealed class RoomCheckInTests(StackFixture stack)
{
    // Meetings start in 15 minutes: open for check-in by the clock, not yet the worker's own turn to ask.
    [Fact]
    public async Task A_room_nobody_checked_in_to_is_released_and_its_organiser_told()
    {
        var (admin, ann, bo, boId) = await PeopleAsync();
        var room = await RoomAsync(admin, "Lotus");
        var start = Minute(DateTimeOffset.UtcNow.AddMinutes(15));
        var meeting = await MeetingAsync(ann, "Planning", start, start.AddHours(1), room, invitee: boId);

        // Asked for once, ten minutes before the start at the earliest.
        await RunAsync(start.AddMinutes(-11));
        (await EventsAsync(bo, meeting)).Should().BeEmpty();
        await RunAsync(start.AddMinutes(-9));
        await RunAsync(start.AddMinutes(-8));
        var asked = (await EventsAsync(bo, meeting)).Should().ContainSingle().Subject;
        asked.GetProperty("type").GetString().Should().Be(RoomCheckInRules.AskEvent);
        asked.GetProperty("title").GetString().Should().StartWith($"{meeting.Id}|{start.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss'Z'}|").And.EndWith("|Lotus");

        await RunAsync(start.AddMinutes(9));
        (await FreeAsync(bo, room, start.AddMinutes(15), start.AddMinutes(45))).Should().BeFalse();
        await RunAsync(start.AddMinutes(11));
        (await EventsAsync(bo, meeting)).Select(e => e.GetProperty("type").GetString()).Should().Equal(RoomCheckInRules.AskEvent, RoomCheckInRules.ReleasedEvent);
        (await FreeAsync(bo, room, start.AddMinutes(15), start.AddMinutes(45))).Should().BeTrue();
        (await StackFixture.DataAsync(await ann.GetAsync($"/api/v1/meetings/{meeting.Id}"))).GetProperty("roomName").ValueKind.Should().Be(JsonValueKind.Null);
        async Task<List<int>> KindsAsync(HttpClient client) => [.. (await StackFixture.DataAsync(await client.GetAsync("/api/v1/activity?limit=50"))).EnumerateArray()
            .Select(i => i.GetProperty("kind").GetInt32())];
        (await KindsAsync(ann)).Should().Contain((int)ActivityKind.RoomReleased);
        (await KindsAsync(bo)).Should().NotContain((int)ActivityKind.RoomReleased);
        await Expect(await bo.PostAsJsonAsync($"/api/v1/meetings/{meeting.Id}/room/check-in", new { startAt = start }), HttpStatusCode.Conflict, "room_released");
    }

    [Fact]
    public async Task Anyone_of_the_meeting_checks_in_and_keeps_the_room()
    {
        var (admin, ann, bo, boId) = await PeopleAsync();
        var room = await RoomAsync(admin, "Orchid");
        var start = Minute(DateTimeOffset.UtcNow.AddMinutes(15));
        var meeting = await MeetingAsync(ann, "Review", start, start.AddHours(1), room, invitee: boId);
        await RunAsync(start.AddMinutes(-9));

        (await admin.PostAsJsonAsync($"/api/v1/meetings/{meeting.Id}/room/check-in", new { startAt = start })).StatusCode.Should().Be(HttpStatusCode.NotFound, "not invited");
        await Expect(await bo.PostAsJsonAsync($"/api/v1/meetings/{meeting.Id}/room/check-in", new { startAt = start.AddMinutes(1) }), HttpStatusCode.Conflict, "room_check_in_closed");
        var done = await StackFixture.DataAsync(await bo.PostAsJsonAsync($"/api/v1/meetings/{meeting.Id}/room/check-in", new { startAt = start }));
        (done.GetProperty("roomCheckIn").GetInt32(), done.GetProperty("roomReleaseMinutes").GetInt32()).Should().Be(((int)RoomCheckInState.CheckedIn, 10));
        await StackFixture.DataAsync(await ann.PostAsJsonAsync($"/api/v1/meetings/{meeting.Id}/room/check-in", new { startAt = start }));
        await RunAsync(start.AddMinutes(30));
        (await EventsAsync(ann, meeting)).Select(e => e.GetProperty("type").GetString()).Should().Equal(RoomCheckInRules.AskEvent, RoomCheckInRules.DoneEvent);
        (await FreeAsync(bo, room, start.AddMinutes(35), start.AddMinutes(45))).Should().BeFalse();

        // Too early for a meeting that is hours away, and never for a room that keeps its bookings.
        var later = await MeetingAsync(ann, "Later", start.AddHours(3), start.AddHours(4), room);
        await Expect(await ann.PostAsJsonAsync($"/api/v1/meetings/{later.Id}/room/check-in", new { startAt = start.AddHours(3) }), HttpStatusCode.Conflict, "room_check_in_closed");
        await StackFixture.DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/meeting-rooms/{room}/release", new { afterMinutes = (int?)null }));
        await RunAsync(start.AddHours(3).AddMinutes(-5));
        (await EventsAsync(ann, later)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_series_loses_its_room_for_that_day_only_and_can_take_it_back()
    {
        var (admin, ann, bo, _) = await PeopleAsync();
        var room = await RoomAsync(admin, "Bamboo");
        var start = Minute(DateTimeOffset.UtcNow.AddMinutes(15));
        var series = await MeetingAsync(ann, "Stand-up", start, start.AddMinutes(30), room, "FREQ=DAILY;COUNT=3");
        await RunAsync(start);
        await RunAsync(start.AddMinutes(12));

        var shown = (await StackFixture.DataAsync(await ann.GetAsync($"/api/v1/meetings?from={At(start.AddHours(-1))}&to={At(start.AddDays(4))}"))).EnumerateArray()
            .Where(m => m.GetProperty("id").GetGuid() == series.Id).ToList();
        shown.Select(m => m.GetProperty("roomName").GetString()).Should().Equal(null, "Bamboo", "Bamboo");
        shown[0].GetProperty("roomCheckIn").GetInt32().Should().Be((int)RoomCheckInState.Released);
        (await FreeAsync(bo, room, start.AddMinutes(15), start.AddMinutes(25))).Should().BeTrue();
        (await FreeAsync(bo, room, start.AddDays(1), start.AddDays(1).AddMinutes(10))).Should().BeFalse();

        // Changing the series does not trip over the time it no longer holds.
        var other = await MeetingAsync(bo, "Quick one", start.AddMinutes(15), start.AddMinutes(25), room);
        (await ann.PutAsJsonAsync($"/api/v1/meetings/{series.Id}", Body("Stand-up, short", start, start.AddMinutes(30), "FREQ=DAILY;COUNT=3"))).StatusCode.Should().Be(HttpStatusCode.OK);
        other.Id.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Only_admins_set_it_within_an_hour()
    {
        var (admin, ann, _, _) = await PeopleAsync();
        var room = await RoomAsync(admin, "Pine");
        (await ann.PutAsJsonAsync($"/api/v1/admin/meeting-rooms/{room}/release", new { afterMinutes = 15 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.PutAsJsonAsync($"/api/v1/admin/meeting-rooms/{room}/release", new { afterMinutes = 61 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StackFixture.DataAsync(await ann.GetAsync("/api/v1/meeting-rooms")))[0].GetProperty("releaseAfterMinutes").GetInt32().Should().Be(10);
    }

    [Fact]
    public void A_room_asked_for_late_still_waits_five_minutes()
    {
        var start = new DateTimeOffset(2027, 1, 4, 9, 0, 0, TimeSpan.Zero);
        RoomCheckInRules.ReleaseAt(start, 10, start.AddMinutes(-10)).Should().Be(start.AddMinutes(10));
        RoomCheckInRules.ReleaseAt(start, 10, start.AddMinutes(9)).Should().Be(start.AddMinutes(14));
    }

    private sealed record Made(Guid Id, Guid ConversationId);

    private async Task<(HttpClient Admin, HttpClient Ann, HttpClient Bo, Guid BoId)> PeopleAsync()
    {
        var tenant = "checkin-" + Guid.NewGuid().ToString("N")[..10];
        HttpClient Client(string name, string? email) => stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)));
        var (admin, ann, bo) = (Client("Admin", StackFixture.BootstrapAdmin), Client("Ann", null), Client("Bo", null));
        await admin.GetAsync("/api/v1/me");
        await ann.GetAsync("/api/v1/me");
        return (admin, ann, bo, (await StackFixture.DataAsync(await bo.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<Guid> RoomAsync(HttpClient admin, string name)
    {
        var room = (await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/meeting-rooms", new { name }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/meeting-rooms/{room}/release", new { afterMinutes = 10 }));
        return room;
    }

    private static object Body(string title, DateTimeOffset start, DateTimeOffset end, string? recurrence = null, Guid? invitee = null) => new
    {
        title, startAt = start, endAt = end, timeZone = "UTC", recurrence, invitees = invitee is { } id ? new object[] { new { userId = id, required = true } } : [],
    };

    private static async Task<Made> MeetingAsync(HttpClient client, string title, DateTimeOffset start, DateTimeOffset end, Guid room, string? recurrence = null, Guid? invitee = null)
    {
        var made = (await StackFixture.DataAsync(await client.PostAsJsonAsync("/api/v1/meetings", Body(title, start, end, recurrence, invitee)))).GetProperty("meeting");
        var id = made.GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await client.PutAsJsonAsync($"/api/v1/meetings/{id}/room", new { roomId = room }));
        return new Made(id, made.GetProperty("conversationId").GetGuid());
    }

    private async Task RunAsync(DateTimeOffset now)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RoomReleases>().RunAsync(now, CancellationToken.None);
    }

    private static async Task<List<JsonElement>> EventsAsync(HttpClient client, Made meeting)
    {
        var data = await StackFixture.DataAsync(await client.GetAsync($"/api/v1/chats/{meeting.ConversationId}/messages"));
        var messages = data.ValueKind == JsonValueKind.Array ? data : data.GetProperty("messages");
        return [.. messages.EnumerateArray().OrderBy(m => m.GetProperty("sequence").GetInt64()).Select(m => m.GetProperty("event")).Where(e => e.ValueKind == JsonValueKind.Object)];
    }

    private static async Task<bool> FreeAsync(HttpClient client, Guid room, DateTimeOffset from, DateTimeOffset to) =>
        (await StackFixture.DataAsync(await client.GetAsync($"/api/v1/meeting-rooms?from={At(from)}&to={At(to)}"))).EnumerateArray()
            .Single(r => r.GetProperty("id").GetGuid() == room).GetProperty("available").GetBoolean();

    private static string At(DateTimeOffset at) => Uri.EscapeDataString(at.ToString("O"));

    private static DateTimeOffset Minute(DateTimeOffset at) => new(at.Year, at.Month, at.Day, at.Hour, at.Minute, 0, TimeSpan.Zero);

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
