using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BlueChat.IntegrationTests;

/// <summary>T-344: a profile card's person with their department, job title, managers up the chain and direct reports.</summary>
[Collection(StackCollection.Name)]
public sealed class PersonProfileTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task A_profile_shows_the_organisation_chart_around_a_person()
    {
        var tenant = "org-" + Guid.NewGuid().ToString("N")[..10];
        var ceo = await PersonAsync(tenant, "Chi CEO");
        var head = await PersonAsync(tenant, "Hoa Head");
        var lan = await PersonAsync(tenant, "Lan Dev");
        var minh = await PersonAsync(tenant, "Minh Dev");
        var viewer = await PersonAsync(tenant, "Viewer");
        Guid tenantId;
        var (lookup, lookupDb) = stack.Db();
        await using (lookup)
        {
            tenantId = (await lookupDb.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == ceo.Id)).TenantId;
        }

        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var users = await db.Users.Where(u => new[] { ceo.Id, head.Id, lan.Id, minh.Id }.Contains(u.Id)).ToDictionaryAsync(u => u.Id);
            users[head.Id].ManagerId = ceo.Id;
            users[head.Id].JobTitle = "Head of engineering";
            users[lan.Id].ManagerId = head.Id;
            users[lan.Id].JobTitle = "Developer";
            users[lan.Id].Department = "Engineering";
            users[minh.Id].ManagerId = head.Id;
            // A loop in the directory does not hang the chain.
            users[ceo.Id].ManagerId = lan.Id;
            await db.SaveChangesAsync();
        }

        var profile = await StackFixture.DataAsync(await viewer.Client.GetAsync($"/api/v1/people/{lan.Id}"));
        profile.GetProperty("jobTitle").GetString().Should().Be("Developer");
        profile.GetProperty("department").GetString().Should().Be("Engineering");
        profile.GetProperty("managers").EnumerateArray().Select(m => m.GetProperty("userId").GetGuid()).Should().Equal(head.Id, ceo.Id);
        profile.GetProperty("managers")[0].GetProperty("jobTitle").GetString().Should().Be("Head of engineering");
        profile.GetProperty("directReports").EnumerateArray().Select(r => r.GetProperty("userId").GetGuid()).Should().Equal([ceo.Id], "the loop made the CEO report to Lan");

        var headProfile = await StackFixture.DataAsync(await viewer.Client.GetAsync($"/api/v1/people/{head.Id}"));
        headProfile.GetProperty("directReports").EnumerateArray().Select(r => r.GetProperty("displayName").GetString()).Should().Equal("Lan Dev", "Minh Dev");
        (await viewer.Client.GetAsync($"/api/v1/people/{Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_profile_gives_the_persons_time_zone_or_else_their_organisations()
    {
        // T-480: the card shows the person's local time from their own time zone setting.
        var tenant = "tz-" + Guid.NewGuid().ToString("N")[..10];
        var lan = await PersonAsync(tenant, "Lan");
        var viewer = await PersonAsync(tenant, "Viewer");
        (await StackFixture.DataAsync(await viewer.Client.GetAsync($"/api/v1/people/{lan.Id}"))).GetProperty("timeZone").GetString().Should().Be("UTC");

        var settings = await StackFixture.DataAsync(await lan.Client.GetAsync("/api/v1/me/settings"));
        var mine = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(settings.GetRawText())!;
        mine["timeZone"] = JsonSerializer.SerializeToElement("Asia/Ho_Chi_Minh");
        await StackFixture.DataAsync(await lan.Client.PutAsJsonAsync("/api/v1/me/settings", mine));
        (await StackFixture.DataAsync(await viewer.Client.GetAsync($"/api/v1/people/{lan.Id}"))).GetProperty("timeZone").GetString().Should().Be("Asia/Ho_Chi_Minh");
    }

    [Fact]
    public async Task A_profile_gives_the_persons_work_hours()
    {
        // T-484: the card shows the work hours the person set (T-482), in the time zone they set them in.
        var tenant = "wh-" + Guid.NewGuid().ToString("N")[..10];
        var lan = await PersonAsync(tenant, "Lan");
        var viewer = await PersonAsync(tenant, "Viewer");
        (await StackFixture.DataAsync(await viewer.Client.GetAsync($"/api/v1/people/{lan.Id}"))).GetProperty("workHours").ValueKind
            .Should().Be(JsonValueKind.Null);

        await StackFixture.DataAsync(await lan.Client.PutAsJsonAsync("/api/v1/presence/work-hours",
            new { startMinute = 540, endMinute = 1020, days = 0b0111110, timeZone = "Asia/Ho_Chi_Minh" }));
        var hours = (await StackFixture.DataAsync(await viewer.Client.GetAsync($"/api/v1/people/{lan.Id}"))).GetProperty("workHours");
        hours.GetProperty("startMinute").GetInt32().Should().Be(540);
        hours.GetProperty("endMinute").GetInt32().Should().Be(1020);
        hours.GetProperty("days").GetInt32().Should().Be(0b0111110);
        hours.GetProperty("timeZone").GetString().Should().Be("Asia/Ho_Chi_Minh");
    }
}
