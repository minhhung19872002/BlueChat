using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Media;
using BlueChat.TestSupport;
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
        object Options(string bypass, bool locked = false) => new
        {
            lobbyBypass = bypass, presenters = "Specific", presenterIds = new[] { an.Id }, attendeeMic = false, attendeeCamera = true,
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
        Permissions(forOrg).Should().HaveFlag(CallPermissions.Moderate).And.HaveFlag(CallPermissions.ScreenShare);
        var forAn = await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        Role(forAn).Should().Be(CallRole.Presenter);
        Permissions(forAn).Should().Be(CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare);
        var forDan = await DataAsync(await dan.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        Role(forDan).Should().Be(CallRole.Attendee);
        Permissions(forDan).Should().Be(CallPermissions.Camera);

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

        // Locked: nobody new gets in, those already in come back.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("Organization", locked: true)));
        await DataAsync(await eve.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { passcode }));
        await RefusedAsync(await eve.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Forbidden, "meeting_locked");
        await DataAsync(await dan.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        // Only the organiser goes straight in: Eve waits, everyone waiting is let in or turned away.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", Options("Organizers")));
        await RefusedAsync(await eve.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Conflict, "call_in_lobby");
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = Array.Empty<Guid>(), admit = false }),
            HttpStatusCode.BadRequest, "validation_failed");
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = new[] { eve.Id }, admit = false }));
        await RefusedAsync(await eve.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Forbidden, "call_denied");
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
