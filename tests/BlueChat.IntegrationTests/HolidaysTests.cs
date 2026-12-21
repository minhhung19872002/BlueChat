using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>The organisation's holidays (T-857): admins keep the list, everyone in the organisation reads it, nobody else does.</summary>
[Collection(StackCollection.Name)]
public sealed class HolidaysTests(StackFixture stack)
{
    [Fact]
    public async Task Admins_keep_the_organisations_holidays_that_everyone_in_it_sees()
    {
        var tenant = "hd-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Client(tenant, "Admin", StackFixture.BootstrapAdmin);
        var ann = Client(tenant, "Ann", null);
        var stranger = Client("hd-" + Guid.NewGuid().ToString("N")[..10], "Stranger", null);
        await admin.GetAsync("/api/v1/me");

        (await ann.PostAsJsonAsync("/api/v1/admin/holidays", new { name = "New Year", date = "2027-01-01", yearly = true }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "only admins keep the list");
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/holidays", new { name = "  ", date = "2027-01-01", yearly = true }),
            HttpStatusCode.BadRequest, "validation_failed");
        var newYear = await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/holidays",
            new { name = " New Year ", date = "2027-01-01", yearly = true }));
        newYear.GetProperty("name").GetString().Should().Be("New Year");
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/holidays", new { name = "New Year", date = "2027-01-01", yearly = false }),
            HttpStatusCode.Conflict, "holiday_exists");
        await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/holidays", new { name = "Company day", date = "2026-12-24", yearly = false }));

        // Everyone in the organisation sees them by date; another organisation does not.
        var list = await StackFixture.DataAsync(await ann.GetAsync("/api/v1/holidays"));
        list.EnumerateArray().Select(item => (item.GetProperty("name").GetString(), item.GetProperty("date").GetString(), item.GetProperty("yearly").GetBoolean()))
            .Should().Equal(("Company day", "2026-12-24", false), ("New Year", "2027-01-01", true));
        (await StackFixture.DataAsync(await stranger.GetAsync("/api/v1/holidays"))).GetArrayLength().Should().Be(0);

        var id = newYear.GetProperty("id").GetGuid();
        (await ann.DeleteAsync($"/api/v1/admin/holidays/{id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await StackFixture.DataAsync(await admin.DeleteAsync($"/api/v1/admin/holidays/{id}"));
        await Expect(await admin.DeleteAsync($"/api/v1/admin/holidays/{id}"), HttpStatusCode.NotFound, "holiday_not_found");
        (await StackFixture.DataAsync(await ann.GetAsync("/api/v1/holidays"))).GetArrayLength().Should().Be(1);
    }

    private HttpClient Client(string tenant, string name, string? email) => stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)));

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
