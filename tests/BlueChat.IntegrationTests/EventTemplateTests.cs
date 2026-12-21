using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>One's own event templates (T-862): saved from a webinar one organises, everything but the date and time, nobody else's.</summary>
[Collection(StackCollection.Name)]
public sealed class EventTemplateTests(StackFixture stack)
{
    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return (client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task A_webinar_saved_as_a_template_keeps_its_details_and_settings_but_not_its_date()
    {
        var tenant = "evt-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        var other = await PersonAsync(tenant, "Other");
        var start = DateTimeOffset.UtcNow.AddDays(5);
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", new
        {
            title = "Monthly demo", descriptionHtml = "<p>What shipped</p>", startAt = start, endAt = start.AddMinutes(90), timeZone = "UTC",
            presenterIds = new[] { speaker.Id },
            settings = new { @public = false, capacity = 40, requireApproval = true, waitlist = true, registrationOpen = true,
                registrationEndsAt = start.AddHours(-1), questions = new[] { new { id = "team", label = "Team", required = true } } },
        }));
        var meetingId = meeting.GetProperty("id").GetGuid();

        (await other.Client.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/template", new { name = "Mine now" })).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "not their webinar");
        var saved = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/template",
            new { name = " Demo day ", description = "Monthly product demo" }));
        (saved.GetProperty("name").GetString(), saved.GetProperty("title").GetString(), saved.GetProperty("minutes").GetInt32())
            .Should().Be(("Demo day", "Monthly demo", 90));
        saved.GetProperty("presenters").EnumerateArray().Select(p => p.GetProperty("displayName").GetString()).Should().Equal("Speaker");
        var settings = saved.GetProperty("settings");
        (settings.GetProperty("public").GetBoolean(), settings.GetProperty("capacity").GetInt32(), settings.GetProperty("waitlist").GetBoolean(),
            settings.GetProperty("questions").GetArrayLength()).Should().Be((false, 40, true, 1));
        settings.GetProperty("registrationEndsAt").ValueKind.Should().Be(JsonValueKind.Null, "times stay with the webinar");

        // Listed for me only; deleting it takes it away.
        (await DataAsync(await org.Client.GetAsync("/api/v1/me/event-templates"))).GetArrayLength().Should().Be(1);
        (await DataAsync(await other.Client.GetAsync("/api/v1/me/event-templates"))).GetArrayLength().Should().Be(0);
        var id = saved.GetProperty("id").GetGuid();
        (await other.Client.DeleteAsync($"/api/v1/me/event-templates/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await DataAsync(await org.Client.DeleteAsync($"/api/v1/me/event-templates/{id}"));
        (await DataAsync(await org.Client.GetAsync("/api/v1/me/event-templates"))).GetArrayLength().Should().Be(0);
        (await org.Client.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/template", new { name = " " })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
