using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Meeting rooms (T-511): admins add them, everyone sees whether one is free, a meeting books one and nobody double-books it.</summary>
[Collection(StackCollection.Name)]
public sealed class BookableRoomTests(StackFixture stack)
{
    [Fact]
    public async Task Organisers_book_a_free_room_and_a_meeting_at_the_same_time_cannot_take_it()
    {
        var tenant = "room-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Client(tenant, "Admin", StackFixture.BootstrapAdmin);
        var ann = Client(tenant, "Ann", null);
        var bo = Client(tenant, "Bo", null);
        var stranger = Client("room-" + Guid.NewGuid().ToString("N")[..10], "Stranger", null);
        await admin.GetAsync("/api/v1/me");

        (await ann.PostAsJsonAsync("/api/v1/admin/meeting-rooms", new { name = "Lotus" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var room = (await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/meeting-rooms", new { name = "Lotus", building = "Tower A", capacity = 8 })))
            .GetProperty("id").GetGuid();
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/meeting-rooms", new { name = "Lotus" }), HttpStatusCode.Conflict, "room_name_taken");
        (await StackFixture.DataAsync(await stranger.GetAsync("/api/v1/meeting-rooms"))).GetArrayLength().Should().Be(0, "rooms stay in their organisation");

        var day = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(2), TimeSpan.Zero);
        var annMeeting = await MeetingAsync(ann, "Planning", day.AddHours(10), day.AddHours(11));
        var booked = await StackFixture.DataAsync(await ann.PutAsJsonAsync($"/api/v1/meetings/{annMeeting}/room", new { roomId = room }));
        (booked.GetProperty("roomId").GetGuid(), booked.GetProperty("roomName").GetString()).Should().Be((room, "Lotus"));

        // Whether it is free: taken from 10:30, free from 11:00, and free for the meeting that holds it.
        async Task<bool> FreeAsync(DateTimeOffset from, DateTimeOffset to, Guid? meeting = null) =>
            (await StackFixture.DataAsync(await bo.GetAsync($"/api/v1/meeting-rooms?from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}"
                + (meeting is { } id ? $"&meetingId={id}" : "")))).EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == room).GetProperty("available").GetBoolean();
        (await FreeAsync(day.AddHours(10.5), day.AddHours(11.5))).Should().BeFalse();
        (await FreeAsync(day.AddHours(11), day.AddHours(12))).Should().BeTrue();
        (await FreeAsync(day.AddHours(10), day.AddHours(11), annMeeting)).Should().BeTrue();

        // Bo cannot double-book it, nor book Ann's meeting; at 11:00 it is his.
        var boMeeting = await MeetingAsync(bo, "Review", day.AddHours(10.5), day.AddHours(11.5));
        await Expect(await bo.PutAsJsonAsync($"/api/v1/meetings/{boMeeting}/room", new { roomId = room }), HttpStatusCode.Conflict, "meeting_room_busy");
        (await bo.PutAsJsonAsync($"/api/v1/meetings/{annMeeting}/room", new { roomId = (Guid?)null })).IsSuccessStatusCode.Should().BeFalse();
        var later = await MeetingAsync(bo, "Later", day.AddHours(11), day.AddHours(12));
        await StackFixture.DataAsync(await bo.PutAsJsonAsync($"/api/v1/meetings/{later}/room", new { roomId = room }));

        // A daily series holds it every day: moving Ann's meeting onto one of its occurrences is refused.
        var series = await MeetingAsync(bo, "Stand-up", day.AddHours(8), day.AddHours(9), "FREQ=DAILY;COUNT=5");
        await StackFixture.DataAsync(await bo.PutAsJsonAsync($"/api/v1/meetings/{series}/room", new { roomId = room }));
        await Expect(await ann.PutAsJsonAsync($"/api/v1/meetings/{annMeeting}", Body("Planning", day.AddDays(2).AddHours(8.5), day.AddDays(2).AddHours(9.5))),
            HttpStatusCode.Conflict, "meeting_room_busy");
        (await FreeAsync(day.AddDays(3).AddHours(8.5), day.AddDays(3).AddHours(8.75))).Should().BeFalse();
        (await FreeAsync(day.AddDays(6).AddHours(8.5), day.AddDays(6).AddHours(8.75))).Should().BeTrue("the series ended after five days");

        // Freed, the room is no longer on the meeting.
        var freed = await StackFixture.DataAsync(await ann.PutAsJsonAsync($"/api/v1/meetings/{annMeeting}/room", new { roomId = (Guid?)null }));
        freed.GetProperty("roomId").ValueKind.Should().Be(JsonValueKind.Null);
        await StackFixture.DataAsync(await ann.PutAsJsonAsync($"/api/v1/meetings/{annMeeting}", Body("Planning", day.AddDays(2).AddHours(8.5), day.AddDays(2).AddHours(9.5))));

        // A deleted room is gone from the list and from its meetings.
        await StackFixture.DataAsync(await admin.DeleteAsync($"/api/v1/admin/meeting-rooms/{room}"));
        (await StackFixture.DataAsync(await bo.GetAsync("/api/v1/meeting-rooms"))).GetArrayLength().Should().Be(0);
        (await StackFixture.DataAsync(await bo.GetAsync($"/api/v1/meetings/{later}"))).GetProperty("roomName").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private HttpClient Client(string tenant, string name, string? email) => stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)));

    private static object Body(string title, DateTimeOffset start, DateTimeOffset end, string? recurrence = null) => new
    {
        title, startAt = start, endAt = end, timeZone = "UTC", recurrence, invitees = Array.Empty<object>(),
    };

    private static async Task<Guid> MeetingAsync(HttpClient client, string title, DateTimeOffset start, DateTimeOffset end, string? recurrence = null) =>
        (await StackFixture.DataAsync(await client.PostAsJsonAsync("/api/v1/meetings", Body(title, start, end, recurrence))))
            .GetProperty("meeting").GetProperty("id").GetGuid();

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
