using System.Net.Http.Json;
using System.Text.Json;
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

    [Fact]
    public async Task The_events_policy_shows_only_who_came_in_a_webinars_attendance_report()
    {
        // T-667: "InfoShownInReportMode": "FullInformation" by default; "IdentityOnly: Only attendee identity is shown in the report."
        var tenant = "evi-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var org = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Organiser")), "en");
        var me = await DataAsync(await org.GetAsync("/api/v1/me"));
        var (orgId, tenantId) = (me.GetProperty("userId").GetGuid(), me.GetProperty("tenantId").GetGuid());
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-evi");
        var webinar = await DataAsync(await org.PostAsJsonAsync("/api/v1/webinars", new
        {
            title = "Talk", startAt = DateTimeOffset.UtcNow.AddMinutes(-5), endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            presenterIds = Array.Empty<Guid>(),
            settings = new { @public = false, capacity = (int?)null, requireApproval = false, waitlist = false, questions = Array.Empty<object>(), registrationOpen = true },
        }));
        var chat = (await DataAsync(await org.GetAsync($"/api/v1/meetings/{webinar.GetProperty("id").GetGuid()}"))).GetProperty("conversationId").GetGuid();
        var callId = (await DataAsync(await org.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await org.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.CallAttendance.Add(new CallAttendance { CallId = callId, UserId = orgId, JoinedAt = DateTimeOffset.UtcNow.AddMinutes(-3), LeftAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }

        var full = await DataAsync(await org.GetAsync($"/api/v1/calls/{callId}/attendance"));
        full.GetProperty("identityOnly").GetBoolean().Should().BeFalse();
        var person = full.GetProperty("people").EnumerateArray().Single();
        person.GetProperty("firstJoin").ValueKind.Should().Be(JsonValueKind.String);
        person.GetProperty("seconds").GetInt32().Should().BeGreaterThan(0);

        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.LiveEvents, name = "Events", settings = new { infoShownInReportMode = "IdentityOnly" } }));
        var identities = await DataAsync(await org.GetAsync($"/api/v1/calls/{callId}/attendance"));
        identities.GetProperty("identityOnly").GetBoolean().Should().BeTrue();
        person = identities.GetProperty("people").EnumerateArray().Single();
        person.GetProperty("displayName").GetString().Should().Be("Organiser");
        (person.GetProperty("firstJoin").ValueKind, person.GetProperty("lastLeave").ValueKind, person.GetProperty("role").ValueKind)
            .Should().Be((JsonValueKind.Null, JsonValueKind.Null, JsonValueKind.Null));
        (person.GetProperty("seconds").GetInt32(), person.GetProperty("stretches").GetArrayLength()).Should().Be((0, 0));
        var csv = (await (await org.GetAsync($"/api/v1/calls/{callId}/attendance.csv")).Content.ReadAsStringAsync()).TrimStart('\ufeff');
        csv.Split("\r\n")[0].Should().Be("Name,Email");
    }
}
