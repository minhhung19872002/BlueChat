using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Media;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Breakout rooms (spec §9.3, T-168–T-170): create, assign, open with a timer, announce, move, close.</summary>
[Collection(StackCollection.Name)]
public sealed class BreakoutRoomTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string? email = null)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    [Fact]
    public async Task The_organisers_meeting_policy_may_turn_breakout_rooms_off()
    {
        // T-615: Set-CsTeamsMeetingPolicy AllowBreakoutRooms.
        var tenant = "bp-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var meeting = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Workshop", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new[] { new { userId = an.Id, required = true } },
        }))).GetProperty("meeting");
        var id = meeting.GetProperty("id").GetGuid();
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/breakouts"))).GetProperty("allowed").GetBoolean().Should().BeTrue();

        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var off = new Policy { Type = PolicyType.Meeting, Name = "No breakout rooms", Settings = """{"allowBreakoutRooms":false}""" };
            db.Policies.Add(off);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = off.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/breakouts"))).GetProperty("allowed").GetBoolean().Should().BeFalse();
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts", new { count = 2, automatic = false }), HttpStatusCode.Forbidden,
            "breakouts_disabled");
    }

    [Fact]
    public async Task Breakout_rooms_need_a_meeting_of_up_to_a_thousand_people_which_then_lets_no_more_in_and_never_a_town_hall()
    {
        var tenant = "bl-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var bo = await PersonAsync(tenant, "Bo");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-bl");

        var meeting = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Big workshop", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new[] { an, bo }.Select(p => new { userId = p.Id, required = true }).ToArray(),
        }))).GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var call = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{call}/ticket", null));
        await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{call}/ticket", null));

        // 999 more in the room (a crowd written straight to the database): 1,001 is too many for rooms (T-331).
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var crowd = Enumerable.Range(0, 999).Select(_ => new CallParticipant
        {
            TenantId = tenantId, CallId = call, UserId = Guid.NewGuid(), Response = CallResponse.Joined, JoinedAt = DateTimeOffset.UtcNow,
        }).ToList();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.CallParticipants.AddRange(crowd);
            await db.SaveChangesAsync();
        }

        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts", new { count = 2, automatic = false }), HttpStatusCode.BadRequest,
            "breakout_meeting_too_large");
        // At most 100 rooms (What's new, August-September 2026).
        (await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts", new { count = 101, automatic = false })).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // One leaves (1,000): rooms can be made, and then nobody new gets in.
        (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            await db.CallParticipants.Where(p => p.Id == crowd[0].Id).ExecuteUpdateAsync(p => p.SetProperty(x => x.Response, CallResponse.Declined));
        }

        (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts", new { count = 100, automatic = false })))
            .GetProperty("rooms").GetArrayLength().Should().Be(100);
        await RefusedAsync(await bo.Client.PostAsync($"/api/v1/calls/{call}/ticket", null), HttpStatusCode.Conflict, "meeting_full");
        await DataAsync(await an.Client.PostAsync($"/api/v1/calls/{call}/ticket", null));

        // A town hall has no breakout rooms.
        var townHall = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "All hands", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", presenterIds = Array.Empty<Guid>(),
            @public = false,
        }));
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{townHall.GetProperty("id").GetGuid()}/breakouts", new { count = 2, automatic = false }),
            HttpStatusCode.BadRequest, "breakout_in_town_hall");
    }

    [Fact]
    public async Task People_in_the_meeting_are_spread_over_rooms_that_open_close_by_timer_and_only_their_people_enter()
    {
        var tenant = "bo-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var people = new List<Person>();
        foreach (var name in new[] { "An", "Bo", "Chi" })
        {
            people.Add(await PersonAsync(tenant, name));
        }

        var (an, bo, chi) = (people[0], people[1], people[2]);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-bo");

        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Workshop", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = people.Select(p => new { userId = p.Id, required = true }).ToArray(),
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var main = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        foreach (var p in people.Prepend(org))
        {
            await DataAsync(await p.Client.PostAsync($"/api/v1/calls/{main}/ticket", null));
        }

        // Two rooms, filled automatically with the three people in the room (not the organiser): 2 + 1.
        await RefusedAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts", new { count = 2, automatic = true }), HttpStatusCode.Forbidden,
            "meeting_organizer_only");
        var state = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts", new { count = 2, automatic = true }));
        var rooms = state.GetProperty("rooms").EnumerateArray().ToList();
        rooms.Select(r => r.GetProperty("people").GetArrayLength()).Should().Equal(2, 1);
        var (room1, room2) = (rooms[0].GetProperty("id").GetGuid(), rooms[1].GetProperty("id").GetGuid());

        // Chi moves to room 2 by hand; each person sees only their own room.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/breakouts/assignments", new { userId = chi.Id, roomId = room2 }));
        var forChi = await DataAsync(await chi.Client.GetAsync($"/api/v1/meetings/{id}/breakouts"));
        forChi.GetProperty("myRoomId").GetGuid().Should().Be(room2);
        forChi.GetProperty("rooms").GetArrayLength().Should().Be(1);
        forChi.GetProperty("mainConversationId").GetGuid().Should().Be(chat);
        var roomChat = forChi.GetProperty("rooms")[0].GetProperty("conversationId").GetGuid();

        // The organiser names room 2; Chi sees the name, and so does the room's chat. Others may not rename.
        await RefusedAsync(await chi.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/breakouts/rooms/{room2}/name", new { name = "Mine" }), HttpStatusCode.Forbidden,
            "meeting_organizer_only");
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/breakouts/rooms/{room2}/name", new { name = "Budget" }));
        (await DataAsync(await chi.Client.GetAsync($"/api/v1/meetings/{id}/breakouts"))).GetProperty("rooms")[0].GetProperty("name").GetString().Should().Be("Budget");
        (await DataAsync(await chi.Client.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == roomChat)
            .GetProperty("title").GetString().Should().EndWith("· Budget");

        // Open with a 10-minute timer: Chi enters room 2's call; An (room 1) cannot see it at all.
        var opened = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts/open", new { minutes = 10 }));
        opened.GetProperty("rooms")[0].GetProperty("open").GetBoolean().Should().BeTrue();
        var roomCall = (await DataAsync(await chi.Client.PostAsJsonAsync($"/api/v1/chats/{roomChat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        var ticket = await DataAsync(await chi.Client.PostAsync($"/api/v1/calls/{roomCall}/ticket", null));
        ((CallRole)ticket.GetProperty("role").GetInt32()).Should().Be(CallRole.Presenter);
        (await an.Client.PostAsync($"/api/v1/calls/{roomCall}/ticket", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        // The organiser goes into any room.
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{roomCall}/ticket", null));

        // An announcement lands in every open room's chat.
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts/announce", new { text = "Five minutes left" }));
        var messages = await DataAsync(await chi.Client.GetAsync($"/api/v1/chats/{roomChat}/messages?limit=10"));
        messages.GetProperty("messages").EnumerateArray().Should().Contain(m => m.GetProperty("bodyText").GetString() == "Five minutes left");

        // Breakout rooms are not calendar entries.
        var calendar = await DataAsync(await org.Client.GetAsync(
            $"/api/v1/meetings?from={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(-1).ToString("O"))}&to={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(2).ToString("O"))}"));
        calendar.EnumerateArray().Should().ContainSingle(m => m.GetProperty("title").GetString()!.StartsWith("Workshop", StringComparison.Ordinal));

        // The timer runs out: the rooms close and their calls end.
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<BreakoutTimers>().RunAsync(DateTimeOffset.UtcNow.AddMinutes(11), CancellationToken.None);
        }

        var closed = await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/breakouts"));
        closed.GetProperty("rooms").EnumerateArray().Should().OnlyContain(r => !r.GetProperty("open").GetBoolean());
        ((CallState)(await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{roomCall}"))).GetProperty("state").GetInt32()).Should().Be(CallState.Ended);
        await RefusedAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts/announce", new { text = "Hello?" }), HttpStatusCode.Conflict,
            "breakouts_closed");
        // T-716: the attendance report says which room each person entered, when, and until when; the CSV too.
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var at = DateTimeOffset.UtcNow;
        var (reportScope, db) = stack.Db(tenantId);
        await using (reportScope)
        {
            db.CallAttendance.Add(new CallAttendance { CallId = main, UserId = chi.Id, JoinedAt = at.AddMinutes(-10), LeftAt = at.AddMinutes(-9) });
            db.CallAttendance.Add(new CallAttendance { CallId = roomCall, UserId = chi.Id, JoinedAt = at.AddMinutes(-8), LeftAt = at.AddMinutes(-2) });
            await db.SaveChangesAsync();
        }

        static IEnumerable<string?> RoomsOf(JsonElement report, Guid userId) => report.GetProperty("people").EnumerateArray()
            .Single(p => p.GetProperty("userId").GetGuid() == userId).GetProperty("rooms") is { ValueKind: JsonValueKind.Array } rooms
            ? rooms.EnumerateArray().Select(v => v.GetProperty("room").GetString()) : [];
        RoomsOf(await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{main}/attendance")), chi.Id).Should().Contain("Budget");
        var csv = await (await org.Client.GetAsync($"/api/v1/calls/{main}/attendance.csv")).Content.ReadAsStringAsync();
        csv.Should().Contain("Breakout rooms").And.Contain("Budget " + at.AddMinutes(-8).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));

        // New rooms replace the closed ones.
        var again = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts", new { count = 3, automatic = false }));
        again.GetProperty("rooms").GetArrayLength().Should().Be(3);
        again.GetProperty("rooms").EnumerateArray().Should().OnlyContain(r => r.GetProperty("people").GetArrayLength() == 0);
        // "Attendance reports don't include data from deleted breakout rooms."
        RoomsOf(await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{main}/attendance")), chi.Id).Should().BeEmpty();
    }

    private static Dictionary<string, List<string?>> Placed(JsonElement state) => state.GetProperty("rooms").EnumerateArray().ToDictionary(
        r => r.GetProperty("name").GetString()!, r => r.GetProperty("people").EnumerateArray().Select(p => p.GetProperty("displayName").GetString()).Order().ToList());

    [Fact]
    public async Task People_are_shuffled_all_or_only_those_without_a_room_and_a_csv_file_makes_rooms_and_fills_them()
    {
        // T-1022 (Microsoft Support "Assign people to breakout rooms in Microsoft Teams", read 2026-12-28).
        var tenant = "bs-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser", $"org@{tenant}.test");
        var people = new List<Person>();
        foreach (var name in new[] { "An", "Binh", "Chi", "Dung" })
        {
            people.Add(await PersonAsync(tenant, name, $"{name.ToLowerInvariant()}@{tenant}.test"));
        }

        var stranger = await PersonAsync(tenant, "Em", $"em@{tenant}.test");
        var id = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Workshop", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = people.Select(p => new { userId = p.Id, required = true }).ToArray(),
        }))).GetProperty("meeting").GetProperty("id").GetGuid();
        var path = $"/api/v1/meetings/{id}/breakouts";
        await RefusedAsync(await org.Client.PostAsJsonAsync($"{path}/shuffle", new { unassignedOnly = false }), HttpStatusCode.NotFound, "breakout_not_found");
        var first = (await DataAsync(await org.Client.PostAsJsonAsync(path, new { count = 2, automatic = false }))).GetProperty("rooms")[0].GetProperty("id").GetGuid();
        await RefusedAsync(await people[0].Client.PostAsJsonAsync($"{path}/shuffle", new { unassignedOnly = false }), HttpStatusCode.Forbidden, "meeting_organizer_only");

        // An and Binh are in room 1 and stay there: the other two fill room 2.
        foreach (var person in people.Take(2))
        {
            await DataAsync(await org.Client.PutAsJsonAsync($"{path}/assignments", new { userId = person.Id, roomId = first }));
        }

        var rest = Placed(await DataAsync(await org.Client.PostAsJsonAsync($"{path}/shuffle", new { unassignedOnly = true })));
        rest["1"].Should().Equal("An", "Binh");
        rest["2"].Should().Equal("Chi", "Dung");
        // Everyone: again two and two, whoever they are.
        Placed(await DataAsync(await org.Client.PostAsJsonAsync($"{path}/shuffle", new { unassignedOnly = false }))).Values.Should().OnlyContain(r => r.Count == 2);

        async Task<string> EmailAsync(Person who)
        {
            var tenantId = (await DataAsync(await who.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
            var (scope, db) = stack.Db(tenantId);
            await using (scope)
            {
                return (await db.Users.Where(u => u.Id == who.Id).Select(u => u.Email).SingleAsync())!;
            }
        }

        var import = $"{path}/import";
        await RefusedAsync(await org.Client.PostAsJsonAsync(import, new { csv = "Room;Email\r\nSales;nobody" }), HttpStatusCode.BadRequest, "breakout_csv_invalid");
        var csv = $"Room name,Email\r\n\"Sales, north\",{(await EmailAsync(people[0])).ToUpperInvariant()}\r\n\"Sales, north\",{await EmailAsync(people[1])}\r\n"
            + $"2,{await EmailAsync(people[2])}\r\nSupport,{await EmailAsync(stranger)}\r\nSupport,{await EmailAsync(org)}\r\n";
        await RefusedAsync(await people[0].Client.PostAsJsonAsync(import, new { csv }), HttpStatusCode.Forbidden, "meeting_organizer_only");
        var result = await DataAsync(await org.Client.PostAsJsonAsync(import, new { csv }));
        result.GetProperty("placed").GetInt32().Should().Be(3);
        result.GetProperty("notInMeeting").EnumerateArray().Select(e => e.GetString()).Should()
            .Equal((await EmailAsync(stranger)).ToLowerInvariant(), (await EmailAsync(org)).ToLowerInvariant());
        var rooms = Placed(result.GetProperty("state"));
        rooms.Keys.Should().Equal("1", "2", "Sales, north", "Support");
        rooms["Sales, north"].Should().Equal("An", "Binh");
        rooms["2"].Should().Contain("Chi");
        rooms["Support"].Should().BeEmpty();
        // An's own view: that room, whose chat they are in.
        (await DataAsync(await people[0].Client.GetAsync(path))).GetProperty("rooms")[0].GetProperty("name").GetString().Should().Be("Sales, north");
    }

    [Theory]
    [InlineData("a@x.test;Sales\nB@x.test;\"Sup;port\"", "Sales:a@x.test|Sup;port:b@x.test")]
    [InlineData("\uFEFFName\tEmail\tRoom\nAn\ta@x.test\t1", "An:a@x.test")]
    [InlineData("Room,Email\nOne,a@x.test\nTwo,a@x.test\n,b@x.test\nThree,", "Two:a@x.test")]
    [InlineData("just text", "")]
    public void Breakout_csv_files_are_read_whatever_the_separator_and_order(string csv, string expected) =>
        string.Join('|', BlueChat.Application.Features.Meetings.BreakoutCsv.Read(csv).Select(r => $"{r.Room}:{r.Email}")).Should().Be(expected);

    [Fact]
    public async Task Rooms_are_added_one_at_a_time_and_a_closed_room_is_deleted_with_its_assignments()
    {
        // T-712 (Microsoft Support "Manage breakout rooms in Microsoft Teams", read 2026-12-16: "Add room"; "the room must be closed first").
        var tenant = "bo-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Workshop", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new[] { new { userId = an.Id, required = true } },
        }));
        var id = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var rooms = $"/api/v1/meetings/{id}/breakouts/rooms";
        // T-715: made before the meeting (from the calendar), automatic rooms take the invitees, never the organiser.
        var early = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts", new { count = 2, automatic = true }));
        early.GetProperty("rooms").EnumerateArray().SelectMany(r => r.GetProperty("people").EnumerateArray()).Select(p => p.GetProperty("userId").GetGuid())
            .Should().Equal(an.Id);
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts", new { count = 2, automatic = false }));
        await RefusedAsync(await an.Client.PostAsync(rooms, null), HttpStatusCode.Forbidden, "meeting_organizer_only");

        var added = await DataAsync(await org.Client.PostAsync(rooms, null));
        added.GetProperty("rooms").EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Equal("1", "2", "3");
        var third = added.GetProperty("rooms")[2];
        third.GetProperty("open").GetBoolean().Should().BeFalse();
        var thirdId = third.GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/breakouts/assignments", new { userId = an.Id, roomId = thirdId }));

        // Open, it stays; closed, it goes and An is in no room.
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts/open", new { minutes = (int?)null }));
        await RefusedAsync(await org.Client.DeleteAsync($"{rooms}/{thirdId}"), HttpStatusCode.Conflict, "breakout_room_open");
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/breakouts/close", null));
        var left = await DataAsync(await org.Client.DeleteAsync($"{rooms}/{thirdId}"));
        left.GetProperty("rooms").EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Equal("1", "2");
        (await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/breakouts"))).GetProperty("myRoomId").ValueKind.Should().Be(JsonValueKind.Null);
        await RefusedAsync(await org.Client.DeleteAsync($"{rooms}/{thirdId}"), HttpStatusCode.NotFound, "breakout_room_not_found");
        // The next room added takes the next number after the last left.
        (await DataAsync(await org.Client.PostAsync(rooms, null))).GetProperty("rooms").EnumerateArray().Select(r => r.GetProperty("name").GetString())
            .Should().Equal("1", "2", "3");

        // T-713: "Automatically move people to rooms" is on until turned off, for every room, those added later too.
        var settings = $"/api/v1/meetings/{id}/breakouts/settings";
        (await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/breakouts"))).GetProperty("autoMove").GetBoolean().Should().BeTrue();
        await RefusedAsync(await an.Client.PutAsJsonAsync(settings, new { autoMove = false }), HttpStatusCode.Forbidden, "meeting_organizer_only");
        (await DataAsync(await org.Client.PutAsJsonAsync(settings, new { autoMove = false }))).GetProperty("autoMove").GetBoolean().Should().BeFalse();
        await DataAsync(await org.Client.PostAsync(rooms, null));
        (await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/breakouts"))).GetProperty("autoMove").GetBoolean().Should().BeFalse();
        (await DataAsync(await org.Client.PutAsJsonAsync(settings, new { autoMove = true }))).GetProperty("autoMove").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Presenters_made_room_managers_take_control_one_at_a_time()
    {
        // T-714 (Microsoft Support "Manage breakout rooms in Microsoft Teams", read 2026-12-16: breakout room managers).
        var tenant = "bo-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var pia = await PersonAsync(tenant, "Pia");
        var quy = await PersonAsync(tenant, "Quy");
        var an = await PersonAsync(tenant, "An");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Training", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new[] { new { userId = pia.Id, required = true }, new { userId = quy.Id, required = true }, new { userId = an.Id, required = true } },
        }));
        var id = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["presenters"] = "Specific";
        options["presenterIds"] = new System.Text.Json.Nodes.JsonArray(pia.Id.ToString(), quy.Id.ToString());
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        var managers = $"/api/v1/meetings/{id}/breakouts/managers";
        var control = $"/api/v1/meetings/{id}/breakouts/control";
        var rooms = $"/api/v1/meetings/{id}/breakouts/rooms";

        // Whom the organiser can choose, already before the meeting (T-976); nobody else is told.
        async Task<List<string?>> MayManageAsync(HttpClient client) => (await DataAsync(await client.GetAsync($"/api/v1/meetings/{id}/breakouts")))
            .GetProperty("presenters").EnumerateArray().Select(p => p.GetProperty("displayName").GetString()).ToList();
        (await MayManageAsync(org.Client)).Should().Equal("Pia", "Quy");
        (await MayManageAsync(pia.Client)).Should().BeEmpty();

        // Only presenters, appointed by the organisers.
        await RefusedAsync(await org.Client.PutAsJsonAsync(managers, new { userIds = new[] { an.Id } }), HttpStatusCode.BadRequest, "breakout_manager_not_presenter");
        await RefusedAsync(await pia.Client.PutAsJsonAsync(managers, new { userIds = new[] { pia.Id } }), HttpStatusCode.Forbidden, "meeting_organizer_only");
        await RefusedAsync(await pia.Client.PostAsync(control, null), HttpStatusCode.Forbidden, "meeting_organizer_only");
        var set = await DataAsync(await org.Client.PutAsJsonAsync(managers, new { userIds = new[] { pia.Id, quy.Id } }));
        set.GetProperty("managers").EnumerateArray().Select(m => m.GetProperty("displayName").GetString()).Should().BeEquivalentTo("Pia", "Quy");
        set.GetProperty("inControl").GetBoolean().Should().BeTrue("nobody took control: the organiser has it");

        // A manager runs the rooms once in control; the organiser then waits for control too.
        var seen = await DataAsync(await pia.Client.GetAsync($"/api/v1/meetings/{id}/breakouts"));
        (seen.GetProperty("manages").GetBoolean(), seen.GetProperty("inControl").GetBoolean()).Should().Be((true, false));
        await RefusedAsync(await pia.Client.PostAsync(rooms, null), HttpStatusCode.Conflict, "breakouts_other_in_control");
        var taken = await DataAsync(await pia.Client.PostAsync(control, null));
        taken.GetProperty("controller").GetProperty("displayName").GetString().Should().Be("Pia");
        (await DataAsync(await pia.Client.PostAsync(rooms, null))).GetProperty("rooms").GetArrayLength().Should().Be(1);
        await RefusedAsync(await org.Client.PostAsync(rooms, null), HttpStatusCode.Conflict, "breakouts_other_in_control");
        await RefusedAsync(await quy.Client.PostAsync(rooms, null), HttpStatusCode.Conflict, "breakouts_other_in_control");
        await DataAsync(await quy.Client.PostAsync(control, null));
        (await DataAsync(await quy.Client.PostAsync(rooms, null))).GetProperty("rooms").GetArrayLength().Should().Be(2);
        await RefusedAsync(await pia.Client.PostAsync(rooms, null), HttpStatusCode.Conflict, "breakouts_other_in_control");

        // An attendee sees none of this; a manager taken off loses control and the organiser has it again.
        var attendee = await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/breakouts"));
        (attendee.GetProperty("manages").GetBoolean(), attendee.GetProperty("managers").GetArrayLength()).Should().Be((false, 0));
        var after = await DataAsync(await org.Client.PutAsJsonAsync(managers, new { userIds = new[] { pia.Id } }));
        (after.GetProperty("inControl").GetBoolean(), after.GetProperty("controller").ValueKind).Should().Be((true, JsonValueKind.Null));
        await RefusedAsync(await quy.Client.PostAsync(control, null), HttpStatusCode.Forbidden, "meeting_organizer_only");
    }

    [Fact]
    public async Task When_people_choose_they_see_the_open_rooms_join_one_switch_and_go_back_to_the_main_meeting()
    {
        var tenant = "bo-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var outsider = await PersonAsync(tenant, "Outsider");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Fair", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new[] { new { userId = an.Id, required = true } },
        }));
        var id = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var mine = $"/api/v1/meetings/{id}/breakouts/mine";

        // Assigned rooms: nobody chooses.
        var assigned = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts", new { count = 2, automatic = false }));
        assigned.GetProperty("selfSelect").GetBoolean().Should().BeFalse();
        var someRoom = assigned.GetProperty("rooms")[0].GetProperty("id").GetGuid();
        await RefusedAsync(await an.Client.PutAsJsonAsync(mine, new { roomId = someRoom }), HttpStatusCode.Forbidden, "breakout_choose_denied");

        // Self-select: nobody is placed, closed rooms cannot be chosen nor are they listed to people.
        var state = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts", new { count = 2, automatic = true, selfSelect = true }));
        state.GetProperty("selfSelect").GetBoolean().Should().BeTrue();
        state.GetProperty("rooms").EnumerateArray().Should().OnlyContain(r => r.GetProperty("people").GetArrayLength() == 0);
        var (room1, room2) = (state.GetProperty("rooms")[0].GetProperty("id").GetGuid(), state.GetProperty("rooms")[1].GetProperty("id").GetGuid());
        (await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/breakouts"))).GetProperty("rooms").GetArrayLength().Should().Be(0);
        await RefusedAsync(await an.Client.PutAsJsonAsync(mine, new { roomId = room1 }), HttpStatusCode.Conflict, "breakout_closed");

        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/breakouts/open", new { minutes = (int?)null }));
        var seen = await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}/breakouts"));
        seen.GetProperty("rooms").GetArrayLength().Should().Be(2);
        var joined = await DataAsync(await an.Client.PutAsJsonAsync(mine, new { roomId = room1 }));
        joined.GetProperty("myRoomId").GetGuid().Should().Be(room1);
        var room1Chat = joined.GetProperty("rooms")[0].GetProperty("conversationId").GetGuid();

        // Switching: the earlier room's chat history stays, but An is no longer in it.
        var switched = await DataAsync(await an.Client.PutAsJsonAsync(mine, new { roomId = room2 }));
        switched.GetProperty("myRoomId").GetGuid().Should().Be(room2);
        switched.GetProperty("rooms")[1].GetProperty("people").EnumerateArray().Select(p => p.GetProperty("userId").GetGuid()).Should().Equal(an.Id);
        switched.GetProperty("rooms")[0].GetProperty("people").GetArrayLength().Should().Be(0);
        (await an.Client.PostAsJsonAsync($"/api/v1/chats/{room1Chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hi", importance = 0 }))
            .IsSuccessStatusCode.Should().BeFalse();

        // Back to the main meeting; those outside the meeting and those who run it do not choose.
        var back = await DataAsync(await an.Client.PutAsJsonAsync(mine, new { roomId = (Guid?)null }));
        back.ValueKind.Should().Be(JsonValueKind.Object);
        (back.TryGetProperty("myRoomId", out var none) ? none.ValueKind : JsonValueKind.Null).Should().Be(JsonValueKind.Null);
        (await outsider.Client.PutAsJsonAsync(mine, new { roomId = room1 })).IsSuccessStatusCode.Should().BeFalse();
        await RefusedAsync(await org.Client.PutAsJsonAsync(mine, new { roomId = room1 }), HttpStatusCode.Forbidden, "breakout_choose_denied");
    }
}
