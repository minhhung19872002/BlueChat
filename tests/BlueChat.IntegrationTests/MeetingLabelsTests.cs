using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using BlueChat.Domain;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Sensitivity labels for meetings (T-607): admins make them; a label's settings win over the organiser's and its name shows to people in the meeting.</summary>
[Collection(StackCollection.Name)]
public sealed class MeetingLabelsTests(StackFixture stack)
{
    [Fact]
    public async Task A_label_sets_the_options_it_names_and_new_meetings_get_the_default_one()
    {
        var tenant = "ml-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Client(tenant, "Admin", StackFixture.BootstrapAdmin);
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var (bo, boId) = await PersonAsync(tenant, "Bo");
        var (outsider, _) = await PersonAsync(tenant, "Cy");
        await admin.GetAsync("/api/v1/me");

        var confidential = new
        {
            name = "Confidential", description = "Inside the company only", @default = false,
            settings = new { lobbyBypass = "Organizers", presenters = "Organizers", recorders = "NoOne", preventCopying = true, watermark = true },
        };
        (await ann.PostAsJsonAsync("/api/v1/admin/meeting-labels", confidential)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/meeting-labels", new { name = "Odd", @default = false, settings = new { presenters = "Specific" } }),
            HttpStatusCode.BadRequest, "validation_failed");
        var label = await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/meeting-labels", confidential));
        var labelId = label.GetProperty("id").GetGuid();
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/meeting-labels", confidential), HttpStatusCode.Conflict, "meeting_label_name_taken");

        var (id, chat) = await MeetingAsync(ann, boId, "Board");
        (await AppliedAsync(bo, chat)).ValueKind.Should().Be(JsonValueKind.Null, "no default label yet");

        // The organiser applies the label: what it sets wins over what was sent.
        var options = JsonNode.Parse((await StackFixture.DataAsync(await ann.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["labelId"] = Guid.NewGuid();
        await Expect(await ann.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options), HttpStatusCode.BadRequest, "meeting_label_not_found");
        options["labelId"] = labelId;
        options["lobbyBypass"] = "Everyone";
        options["recorders"] = "OrganizersAndPresenters";
        options["chat"] = "Off";
        var saved = await StackFixture.DataAsync(await ann.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        (saved.GetProperty("lobbyBypass").GetString(), saved.GetProperty("presenters").GetString(), saved.GetProperty("recorders").GetString())
            .Should().Be(("Organizers", "Organizers", "NoOne"));
        (saved.GetProperty("preventCopying").GetBoolean(), saved.GetProperty("allowForwarding").GetBoolean(), saved.GetProperty("watermarkVideo").GetBoolean(),
            saved.GetProperty("watermarkSharedContent").GetBoolean()).Should().Be((true, false, true, true));
        saved.GetProperty("chat").GetString().Should().Be("Off", "what the label leaves alone is the organiser's");

        // People in the meeting see its label; others do not.
        (await AppliedAsync(bo, chat)).GetProperty("name").GetString().Should().Be("Confidential");
        (await AppliedAsync(outsider, chat)).ValueKind.Should().Be(JsonValueKind.Null);

        // A default label goes on new meetings, with its settings.
        var general = await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/meeting-labels",
            new { name = "General", @default = true, settings = new { recordAutomatically = false, recorders = "Organizers" } }));
        var (second, secondChat) = await MeetingAsync(ann, boId, "Weekly");
        (await AppliedAsync(bo, secondChat)).GetProperty("id").GetGuid().Should().Be(general.GetProperty("id").GetGuid());
        (await StackFixture.DataAsync(await ann.GetAsync($"/api/v1/meetings/{second}/options"))).GetProperty("recorders").GetString().Should().Be("Organizers");
        var labels = await StackFixture.DataAsync(await bo.GetAsync("/api/v1/meeting-labels"));
        labels.EnumerateArray().Select(l => (l.GetProperty("name").GetString(), l.GetProperty("default").GetBoolean()))
            .Should().Equal(("Confidential", false), ("General", true));

        // A deleted label leaves its meetings' options as they are, without a label.
        await StackFixture.DataAsync(await admin.DeleteAsync($"/api/v1/admin/meeting-labels/{labelId}"));
        (await AppliedAsync(bo, chat)).ValueKind.Should().Be(JsonValueKind.Null);
        (await StackFixture.DataAsync(await ann.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("recorders").GetString().Should().Be("NoOne");
    }

    [Fact]
    public async Task A_meeting_policy_that_requires_a_label_wants_one_on_every_meeting_once_there_are_labels()
    {
        var tenant = "ml-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Client(tenant, "Admin", StackFixture.BootstrapAdmin);
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var (bo, boId) = await PersonAsync(tenant, "Bo");
        await admin.GetAsync("/api/v1/me");
        await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "Global", settings = new { requireMeetingLabel = true } }));
        (await StackFixture.DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("requireMeetingLabel").GetBoolean().Should().BeTrue();

        // Without labels nothing can be required.
        await MeetingAsync(ann, boId, "Before labels");
        var label = await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/meeting-labels",
            new { name = "Internal", @default = false, settings = new { lobbyBypass = "Organization" } }));
        var labelId = label.GetProperty("id").GetGuid();

        await Expect(await ann.PostAsJsonAsync("/api/v1/meetings", NewMeeting(boId, null)), HttpStatusCode.BadRequest, "meeting_label_required");
        var meeting = (await StackFixture.DataAsync(await ann.PostAsJsonAsync("/api/v1/meetings", NewMeeting(boId, labelId)))).GetProperty("meeting");
        var id = meeting.GetProperty("id").GetGuid();
        var options = JsonNode.Parse((await StackFixture.DataAsync(await ann.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        (options["labelId"]!.GetValue<Guid>(), options["lobbyBypass"]!.GetValue<string>()).Should().Be((labelId, "Organization"));
        options["labelId"] = null;
        await Expect(await ann.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options), HttpStatusCode.BadRequest, "meeting_label_required");
        (await StackFixture.DataAsync(await bo.GetAsync($"/api/v1/chats/{meeting.GetProperty("conversationId").GetGuid()}/meeting-label")))
            .GetProperty("name").GetString().Should().Be("Internal");
    }

    private static object NewMeeting(Guid invitee, Guid? labelId) => new
    {
        title = "Sync", startAt = DateTimeOffset.UtcNow.AddHours(1), endAt = DateTimeOffset.UtcNow.AddHours(2), timeZone = "UTC",
        invitees = new[] { new { userId = invitee, required = true } }, labelId,
    };

    private HttpClient Client(string tenant, string name, string? email) => stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)));

    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = Client(tenant, name, null);
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return (client, me.GetProperty("userId").GetGuid());
    }

    private static async Task<(Guid Id, Guid Chat)> MeetingAsync(HttpClient organiser, Guid invitee, string title)
    {
        var meeting = (await StackFixture.DataAsync(await organiser.PostAsJsonAsync("/api/v1/meetings", new
        {
            title, startAt = DateTimeOffset.UtcNow.AddHours(1), endAt = DateTimeOffset.UtcNow.AddHours(2), timeZone = "UTC",
            invitees = new[] { new { userId = invitee, required = true } },
        }))).GetProperty("meeting");
        return (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
    }

    private static async Task<JsonElement> AppliedAsync(HttpClient client, Guid chat) =>
        await StackFixture.DataAsync(await client.GetAsync($"/api/v1/chats/{chat}/meeting-label"));

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }
}
