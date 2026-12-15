using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlueChat.Domain;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Meeting templates (T-608): a meeting scheduled with one gets its values; the options it locks stay as it set them.</summary>
[Collection(StackCollection.Name)]
public sealed class MeetingTemplatesTests(StackFixture stack)
{
    [Fact]
    public async Task A_meeting_scheduled_with_a_template_gets_its_values_and_keeps_the_locked_ones()
    {
        var tenant = "mtp-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Client(tenant, "Admin", StackFixture.BootstrapAdmin);
        var ann = Client(tenant, "Ann", null);
        await admin.GetAsync("/api/v1/me");
        await ann.GetAsync("/api/v1/me");

        var body = new
        {
            name = "Client call", description = "Outside guests wait in the lobby",
            values = new { lobbyBypass = "Invited", chat = "InMeetingOnly", reactions = false, recordAutomatically = true },
            locked = new[] { "lobbyBypass", "recordAutomatically" }, hidden = new[] { "reactions" },
        };
        (await ann.PostAsJsonAsync("/api/v1/admin/meeting-templates", body)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/meeting-templates", new { name = "Bad", values = new { passcode = "x" } }),
            HttpStatusCode.BadRequest, "validation_failed");
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/meeting-templates", new { name = "Bad", values = new { chat = "Sometimes" } }),
            HttpStatusCode.BadRequest, "meeting_template_values_invalid");
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/meeting-templates", new { name = "Bad", values = new { chat = "Off" }, locked = new[] { "reactions" } }),
            HttpStatusCode.BadRequest, "validation_failed");
        var template = await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/meeting-templates", body));
        var templateId = template.GetProperty("id").GetGuid();
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/meeting-templates", body), HttpStatusCode.Conflict, "meeting_template_name_taken");
        var listed = (await StackFixture.DataAsync(await ann.GetAsync("/api/v1/meeting-templates"))).EnumerateArray().Single();
        listed.GetProperty("hidden").EnumerateArray().Select(k => k.GetString()).Should().Equal("reactions");

        await Expect(await ann.PostAsJsonAsync("/api/v1/meetings", Meeting(Guid.NewGuid())), HttpStatusCode.BadRequest, "meeting_template_not_found");
        var id = (await StackFixture.DataAsync(await ann.PostAsJsonAsync("/api/v1/meetings", Meeting(templateId)))).GetProperty("meeting").GetProperty("id").GetGuid();
        var options = JsonNode.Parse((await StackFixture.DataAsync(await ann.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        (options["templateId"]!.GetValue<Guid>(), options["lobbyBypass"]!.GetValue<string>(), options["chat"]!.GetValue<string>(),
            options["reactions"]!.GetValue<bool>(), options["recordAutomatically"]!.GetValue<bool>())
            .Should().Be((templateId, "Invited", "InMeetingOnly", false, true));

        // What the template locks stays; what it leaves open the organiser changes; the template cannot be swapped.
        options["lobbyBypass"] = "Everyone";
        options["recordAutomatically"] = false;
        options["chat"] = "On";
        options["templateId"] = null;
        var saved = await StackFixture.DataAsync(await ann.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        (saved.GetProperty("lobbyBypass").GetString(), saved.GetProperty("recordAutomatically").GetBoolean(), saved.GetProperty("chat").GetString(),
            saved.GetProperty("templateId").GetGuid()).Should().Be(("Invited", true, "On", templateId));

        // The meeting's own template, for its options dialog.
        (await StackFixture.DataAsync(await ann.GetAsync($"/api/v1/meetings/{id}/template"))).GetProperty("id").GetGuid().Should().Be(templateId);

        // A meeting policy hides it from some people (T-609): they neither see nor schedule with it; admins see every template.
        var annId = (await StackFixture.DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Global", settings = new { } }));
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "Twice", settings = new { hiddenMeetingTemplates = new[] { templateId, templateId } } }),
            HttpStatusCode.BadRequest, "policy_settings_invalid");
        var policy = (await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "No client calls", settings = new { hiddenMeetingTemplates = new[] { templateId } } }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{policy}/assignments", new { userIds = new[] { annId } }));
        (await StackFixture.DataAsync(await ann.GetAsync("/api/v1/meeting-templates"))).GetArrayLength().Should().Be(0);
        await Expect(await ann.PostAsJsonAsync("/api/v1/meetings", Meeting(templateId)), HttpStatusCode.Forbidden, "meeting_template_hidden");
        (await StackFixture.DataAsync(await admin.GetAsync("/api/v1/meeting-templates?all=true"))).GetArrayLength().Should().Be(1);
        await Expect(await ann.GetAsync("/api/v1/meeting-templates?all=true"), HttpStatusCode.Forbidden, "forbidden");
        // The meeting already scheduled with it stays locked by it.
        (await StackFixture.DataAsync(await ann.GetAsync($"/api/v1/meetings/{id}/template"))).GetProperty("id").GetGuid().Should().Be(templateId);

        // Deleted, it no longer locks its meetings, which keep their options.
        await StackFixture.DataAsync(await admin.DeleteAsync($"/api/v1/admin/meeting-templates/{templateId}"));
        options = JsonNode.Parse(saved.GetRawText())!.AsObject();
        options["lobbyBypass"] = "Everyone";
        (await StackFixture.DataAsync(await ann.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options))).GetProperty("lobbyBypass").GetString().Should().Be("Everyone");
    }

    private static object Meeting(Guid templateId) => new
    {
        title = "Client call", startAt = DateTimeOffset.UtcNow.AddHours(1), endAt = DateTimeOffset.UtcNow.AddHours(2), timeZone = "UTC",
        invitees = Array.Empty<object>(), templateId,
    };

    private HttpClient Client(string tenant, string name, string? email) => stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)));

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
