using System.Net.Http.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>The events policy's AllowEngagementReport (T-646) decides attendance reports of webinars and town halls.</summary>
[Collection(StackCollection.Name)]
public sealed class EventReportPolicyTests(StackFixture stack)
{
    [Fact]
    public async Task The_events_policy_sets_a_webinars_attendance_report_default_or_fixes_it_and_the_meeting_policy_does_not()
    {
        var tenant = "evr-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var org = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Organiser")), "en");
        (await DataAsync(await org.GetAsync("/api/v1/me"))).GetProperty("eventEngagementReport").GetString().Should().Be("Enabled");

        // The meeting policy turning reports off leaves events alone.
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "No reports", settings = new { allowEngagementReport = "Disabled" } }));
        // Events: Disabled is only the default — "Off, but organizers can turn it on."
        var events = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.LiveEvents, name = "Events", settings = new { allowEngagementReport = "Disabled" } }));
        (await DataAsync(await org.GetAsync("/api/v1/me"))).GetProperty("eventEngagementReport").GetString().Should().Be("Disabled");

        var webinar = await DataAsync(await org.PostAsJsonAsync("/api/v1/webinars", new
        {
            title = "Talk", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC",
            presenterIds = Array.Empty<Guid>(),
            settings = new { @public = false, capacity = (int?)null, requireApproval = false, waitlist = false, questions = Array.Empty<object>(), registrationOpen = true },
        }));
        var id = webinar.GetProperty("id").GetGuid();
        (await DataAsync(await org.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("attendanceReport").GetBoolean().Should().BeFalse();
        await DataAsync(await org.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { attendanceReport = true }));
        (await DataAsync(await org.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("attendanceReport").GetBoolean().Should().BeTrue();

        // ForceDisabled: "Organizers cannot view or download attendance and engagement reports."
        await DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/policies/{events.GetProperty("id").GetGuid()}",
            new { type = (int)PolicyType.LiveEvents, name = "Events", settings = new { allowEngagementReport = "ForceDisabled" } }));
        await DataAsync(await org.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { attendanceReport = true }));
        (await DataAsync(await org.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("attendanceReport").GetBoolean().Should().BeFalse();

        // ForceEnabled keeps it on; a new town hall starts with it on.
        await DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/policies/{events.GetProperty("id").GetGuid()}",
            new { type = (int)PolicyType.LiveEvents, name = "Events", settings = new { allowEngagementReport = "ForceEnabled" } }));
        await DataAsync(await org.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { attendanceReport = false }));
        (await DataAsync(await org.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("attendanceReport").GetBoolean().Should().BeTrue();
        var townHall = await DataAsync(await org.PostAsJsonAsync("/api/v1/townhalls", new
        {
            title = "All hands", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC",
            presenterIds = Array.Empty<Guid>(), @public = false,
        }));
        (await DataAsync(await org.GetAsync($"/api/v1/meetings/{townHall.GetProperty("id").GetGuid()}/options"))).GetProperty("attendanceReport").GetBoolean().Should().BeTrue();
    }
}
