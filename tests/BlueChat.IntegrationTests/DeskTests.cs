using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Meetings;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Desks (T-1047): admins set them up, people reserve, move and cancel their own, a pool fills up and nobody takes a desk twice.</summary>
[Collection(StackCollection.Name)]
public sealed class DeskTests(StackFixture stack)
{
    [Fact]
    public async Task People_reserve_a_free_desk_move_it_and_cancel_it()
    {
        var tenant = "desk-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Client(tenant, "Admin", StackFixture.BootstrapAdmin);
        var ann = Client(tenant, "Ann");
        var bo = Client(tenant, "Bo");
        var stranger = Client("desk-" + Guid.NewGuid().ToString("N")[..10], "Stranger");
        await admin.GetAsync("/api/v1/me");
        var annId = (await StackFixture.DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();

        (await ann.PostAsJsonAsync("/api/v1/admin/desks", Desk("A1"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var one = await AddAsync(admin, Desk("A1"));
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/desks", Desk("A1")), HttpStatusCode.Conflict, "desk_name_taken");
        await AddAsync(admin, Desk("A1", floor: "Floor 2")); // desks are numbered anew on every floor
        var pool = await AddAsync(admin, Desk("Window pool", seats: 2));
        (await StackFixture.DataAsync(await stranger.GetAsync("/api/v1/desks"))).GetArrayLength().Should().Be(0, "desks stay in their organisation");

        var day = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3), TimeSpan.Zero);
        var mine = await StackFixture.DataAsync(await ReserveAsync(ann, one, day.AddHours(9), day.AddHours(12)));
        mine.GetProperty("deskName").GetString().Should().Be("A1");
        var reservation = mine.GetProperty("id").GetGuid();
        (await FreeAsync(bo, one, day.AddHours(11), day.AddHours(13))).Should().Be(0);
        (await FreeAsync(bo, one, day.AddHours(12), day.AddHours(13))).Should().Be(1);
        (await FreeAsync(ann, one, day.AddHours(9), day.AddHours(12), reservation)).Should().Be(1, "my own reservation is being moved");
        (await FreeAsync(bo, one, day.AddHours(9), day.AddHours(12), reservation)).Should().Be(0, "it is not Bo's");
        await Expect(await ReserveAsync(bo, one, day.AddHours(11), day.AddHours(13)), HttpStatusCode.Conflict, "desk_taken");
        await Expect(await ReserveAsync(ann, one, day.AddHours(11), day.AddHours(13)), HttpStatusCode.Conflict, "desk_already_mine");

        // A pool of two takes two people, not three; someone after one of them has left fits.
        await StackFixture.DataAsync(await ReserveAsync(ann, pool, day.AddHours(13), day.AddHours(15)));
        await StackFixture.DataAsync(await ReserveAsync(bo, pool, day.AddHours(13), day.AddHours(17)));
        var cat = Client(tenant, "Cat");
        await Expect(await ReserveAsync(cat, pool, day.AddHours(14), day.AddHours(16)), HttpStatusCode.Conflict, "desk_taken");
        await StackFixture.DataAsync(await ReserveAsync(cat, pool, day.AddHours(15), day.AddHours(16)));

        // Only the person moves or cancels it.
        var move = new { deskId = one, startAt = day.AddHours(10), endAt = day.AddHours(14) };
        await Expect(await bo.PutAsJsonAsync($"/api/v1/desk-reservations/{reservation}", move), HttpStatusCode.NotFound, "desk_reservation_not_found");
        await Expect(await bo.DeleteAsync($"/api/v1/desk-reservations/{reservation}"), HttpStatusCode.NotFound, "desk_reservation_not_found");
        await StackFixture.DataAsync(await ann.PutAsJsonAsync($"/api/v1/desk-reservations/{reservation}", move));
        (await FreeAsync(bo, one, day.AddHours(9), day.AddHours(10))).Should().Be(1);
        (await MineAsync(ann, day)).Should().Equal("A1", "Window pool");
        (await MineAsync(bo, day)).Should().Equal("Window pool");
        await StackFixture.DataAsync(await ann.DeleteAsync($"/api/v1/desk-reservations/{reservation}"));
        (await FreeAsync(bo, one, day.AddHours(10), day.AddHours(14))).Should().Be(1);

        // Assigned, drop-in and unavailable desks are not reserved; an assigned one says whose it is.
        await Expect(await admin.PutAsJsonAsync($"/api/v1/admin/desks/{one}", Desk("A1", mode: 2)), HttpStatusCode.BadRequest, "one seat and one person");
        var given = await StackFixture.DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/desks/{one}", Desk("A1", mode: 2, assignedTo: annId)));
        given.GetProperty("assignedName").GetString().Should().Be("Ann");
        await Expect(await ReserveAsync(bo, one, day.AddHours(9), day.AddHours(10)), HttpStatusCode.Conflict, "desk_not_reservable");

        // Not over, too long, too far ahead.
        await Expect(await ReserveAsync(bo, pool, day.AddDays(-5), day.AddDays(-5).AddHours(1)), HttpStatusCode.BadRequest, "at most 24 hours long");
        await Expect(await ReserveAsync(bo, pool, day, day.AddHours(25)), HttpStatusCode.BadRequest, "at most 24 hours long");
        await Expect(await ReserveAsync(bo, pool, day.AddDays(200), day.AddDays(200).AddHours(1)), HttpStatusCode.BadRequest, "at most 24 hours long");

        // A desk taken away takes its reservations along.
        await StackFixture.DataAsync(await admin.DeleteAsync($"/api/v1/admin/desks/{pool}"));
        (await MineAsync(bo, day)).Should().BeEmpty();
        await Expect(await ReserveAsync(bo, pool, day.AddHours(18), day.AddHours(19)), HttpStatusCode.NotFound, "desk_not_found");
    }

    [Fact]
    public async Task Two_people_at_once_do_not_get_the_same_last_seat()
    {
        var tenant = "desk-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Client(tenant, "Admin", StackFixture.BootstrapAdmin);
        await admin.GetAsync("/api/v1/me");
        var desk = await AddAsync(admin, Desk("Only one"));
        var people = Enumerable.Range(1, 6).Select(n => Client(tenant, "Person " + n)).ToList();
        foreach (var person in people)
        {
            await person.GetAsync("/api/v1/me");
        }

        var day = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(3), TimeSpan.Zero);
        var answers = await Task.WhenAll(people.Select(person => ReserveAsync(person, desk, day.AddHours(9), day.AddHours(10))));
        answers.Count(a => a.IsSuccessStatusCode).Should().Be(1);
        answers.Count(a => a.StatusCode == HttpStatusCode.Conflict).Should().Be(5);
    }

    [Fact]
    public void Seats_are_counted_at_the_busiest_moment()
    {
        static DateTimeOffset At(int hour) => new(2026, 12, 31, hour, 0, 0, TimeSpan.Zero);
        DeskRules.Peak([(At(8), At(10)), (At(10), At(12)), (At(9), At(11))], At(8), At(12)).Should().Be(2);
        DeskRules.Peak([(At(6), At(8)), (At(12), At(13))], At(8), At(12)).Should().Be(0);
        DeskRules.Peak([(At(6), At(20)), (At(7), At(9)), (At(8), At(9))], At(8), At(12)).Should().Be(3);
    }

    private HttpClient Client(string tenant, string name, string? email = null) => stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)), "en");

    private static object Desk(string name, string floor = "Floor 1", int mode = 0, Guid? assignedTo = null, int seats = 1) =>
        new { name, building = "Tower A", floor, section = "North", features = "Two screens", mode, assignedTo, seats };

    private static async Task<Guid> AddAsync(HttpClient admin, object desk) =>
        (await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/desks", desk))).GetProperty("id").GetGuid();

    private static Task<HttpResponseMessage> ReserveAsync(HttpClient person, Guid deskId, DateTimeOffset startAt, DateTimeOffset endAt) =>
        person.PostAsJsonAsync("/api/v1/desk-reservations", new { deskId, startAt, endAt });

    private static string Span(DateTimeOffset from, DateTimeOffset to) => $"from={Uri.EscapeDataString(from.ToString("O"))}&to={Uri.EscapeDataString(to.ToString("O"))}";

    private static async Task<int> FreeAsync(HttpClient person, Guid desk, DateTimeOffset from, DateTimeOffset to, Guid? reservation = null) =>
        (await StackFixture.DataAsync(await person.GetAsync($"/api/v1/desks?{Span(from, to)}{(reservation is { } id ? $"&reservationId={id}" : "")}")))
            .EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == desk).GetProperty("free").GetInt32();

    private static async Task<IReadOnlyList<string?>> MineAsync(HttpClient person, DateTimeOffset day) =>
        [.. (await StackFixture.DataAsync(await person.GetAsync($"/api/v1/desk-reservations?{Span(day, day.AddDays(1))}"))).EnumerateArray().Select(r => r.GetProperty("deskName").GetString())];

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadAsStringAsync()).Should().Contain(code);
    }
}
