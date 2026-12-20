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
    public async Task A_label_enforces_end_to_end_encryption_even_where_the_organisers_policy_does_not_allow_it()
    {
        // T-792 (learn.microsoft.com "Manage end-to-end encryption for Microsoft Teams meetings and one-to-one calls", updated 2026-10-06):
        // "Sensitivity labels can enforce end-to-end encryption even if the policy isn't enabled for the meeting organizer."
        var tenant = "ml-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Client(tenant, "Admin", StackFixture.BootstrapAdmin);
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var (_, boId) = await PersonAsync(tenant, "Bo");
        await admin.GetAsync("/api/v1/me");
        await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Global",
            settings = new { meetingEndToEndEncryption = "Disabled" } }));
        var label = await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/meeting-labels",
            new { name = "Highly confidential", @default = false, settings = new { endToEndEncryption = true } }));

        var (id, chat) = await MeetingAsync(ann, boId, "Merger");
        var options = JsonNode.Parse((await StackFixture.DataAsync(await ann.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["endToEndEncryption"] = true;
        (await StackFixture.DataAsync(await ann.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options))).GetProperty("endToEndEncryption").GetBoolean()
            .Should().BeFalse("the organiser's policy says Not enabled");
        options["labelId"] = label.GetProperty("id").GetGuid();
        options["endToEndEncryption"] = false;
        (await StackFixture.DataAsync(await ann.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options))).GetProperty("endToEndEncryption").GetBoolean()
            .Should().BeTrue("the label enforces it");

        await using var valkey = await StackExchange.Redis.ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await BlueChat.Infrastructure.Calls.MediaNodes.ReportAsync(valkey.GetDatabase(),
            new BlueChat.Infrastructure.Calls.MediaNodeInfo("node-label-e2ee", "wss://node-label-e2ee.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow), new Dictionary<Guid, int>());
        (await StackFixture.DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("endToEnd").GetBoolean()
            .Should().BeTrue();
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

    [Fact]
    public async Task The_invitation_names_the_label_for_people_of_the_organisation_only()
    {
        // T-611: "Recipients in your organization see the sensitivity label".
        var tenant = "ml-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Client(tenant, "Admin", StackFixture.BootstrapAdmin);
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var inside = $"bo-{tenant}@example.test";
        var outside = $"partner-{tenant}@elsewhere.test";
        var bo = Client(tenant, "Bo", inside);
        var boId = (await StackFixture.DataAsync(await bo.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await admin.GetAsync("/api/v1/me");
        await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/meeting-labels",
            new { name = "Confidential", @default = true, settings = new { lobbyBypass = "Organizers" } }));
        await StackFixture.DataAsync(await ann.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Roadmap", startAt = DateTimeOffset.UtcNow.AddHours(1), endAt = DateTimeOffset.UtcNow.AddHours(2), timeZone = "UTC",
            invitees = new object[] { new { userId = boId, required = true }, new { email = outside, required = true } },
        }));

        (await MailTextAsync(inside)).Should().Contain("Sensitivity: Confidential");
        (await MailTextAsync(outside)).Should().Contain("Roadmap").And.NotContain("Confidential");
    }

    [Fact]
    public async Task The_invitation_gives_the_join_information_in_the_languages_of_the_organisers_policy()
    {
        // T-628: MeetingInviteLanguages — "enforcing a common language or enabling up to two languages to be displayed".
        var tenant = "il-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Client(tenant, "Admin", StackFixture.BootstrapAdmin);
        var (ann, annId) = await PersonAsync(tenant, "Ann");
        var inside = $"bo-{tenant}@example.test";
        var bo = Client(tenant, "Bo", inside);
        var boId = (await StackFixture.DataAsync(await bo.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await admin.GetAsync("/api/v1/me");
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "Three languages", settings = new { meetingInviteLanguages = new[] { "en", "vi", "fr" } } }),
            HttpStatusCode.BadRequest, "policy_settings_invalid");
        var policy = await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "Two languages", settings = new { meetingInviteLanguages = new[] { "en", "vi" } } }));
        await StackFixture.DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{policy.GetProperty("id").GetGuid()}/assignments",
            new { userIds = new[] { annId } }));
        await StackFixture.DataAsync(await ann.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Planning", startAt = DateTimeOffset.UtcNow.AddHours(1), endAt = DateTimeOffset.UtcNow.AddHours(2), timeZone = "UTC",
            invitees = new object[] { new { userId = boId, required = true } },
        }));

        (await MailTextAsync(inside)).Should().Contain("Meeting ID: ").And.Contain("Mã cuộc họp: ").And.Contain("Tham gia: ");
    }

    [Fact]
    public async Task Invitations_carry_the_organisations_logo_help_and_privacy_links_and_footer()
    {
        // T-819, "Email invitation": Logo URL, Privacy and security URL, Help URL, Footer — "Displayed in meeting invites".
        var tenant = "iv-" + Guid.NewGuid().ToString("N")[..10];
        var admin = Client(tenant, "Admin", StackFixture.BootstrapAdmin);
        var (ann, _) = await PersonAsync(tenant, "Ann");
        var outside = $"partner-{tenant}@elsewhere.test";
        await admin.GetAsync("/api/v1/me");
        await Expect(await admin.PutAsJsonAsync("/api/v1/admin/meeting-settings", new { feedbackSurveyForAnonymousUsers = true, logoUrl = "http://acme.test/logo.png" }),
            HttpStatusCode.BadRequest, "validation_failed");
        var saved = await StackFixture.DataAsync(await admin.PutAsJsonAsync("/api/v1/admin/meeting-settings", new
        {
            feedbackSurveyForAnonymousUsers = true, logoUrl = " https://acme.test/logo.png ", legalUrl = "https://acme.test/privacy",
            helpUrl = "https://acme.test/help", footerText = "Acme Ltd — confidential <b>",
        }));
        (saved.GetProperty("logoUrl").GetString(), saved.GetProperty("footerText").GetString()).Should().Be(("https://acme.test/logo.png", "Acme Ltd — confidential <b>"));
        (await StackFixture.DataAsync(await admin.GetAsync("/api/v1/admin/meeting-settings"))).GetProperty("helpUrl").GetString().Should().Be("https://acme.test/help");
        await StackFixture.DataAsync(await ann.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Kick-off", startAt = DateTimeOffset.UtcNow.AddHours(1), endAt = DateTimeOffset.UtcNow.AddHours(2), timeZone = "UTC",
            invitees = new object[] { new { email = outside, required = true } },
        }));

        var mail = await MailTextAsync(outside);
        mail.Should().Contain("<img src=\"https://acme.test/logo.png\"").And.Contain("<a href=\"https://acme.test/help\">Help</a>")
            .And.Contain("<a href=\"https://acme.test/privacy\">Privacy and security</a>").And.Contain("Acme Ltd — confidential &lt;b&gt;")
            .And.Contain("Help: https://acme.test/help");
    }

    /// <summary>The subject, text and HTML of the mail sent to an address, once the meeting mails have gone out.</summary>
    private async Task<string> MailTextAsync(string address)
    {
        using var http = new HttpClient { BaseAddress = stack.MailApi };
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
                .GetRequiredService<BlueChat.Infrastructure.Meetings.MeetingMails>(stack.Api.Services).RunAsync(CancellationToken.None);
            var search = await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + address)}");
            var ids = search.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("ID").GetString()!).ToList();
            if (ids.Count > 0)
            {
                var message = await http.GetFromJsonAsync<JsonElement>($"/api/v1/message/{ids[0]}");
                return message.GetProperty("Subject").GetString() + "\n" + message.GetProperty("Text").GetString() + "\n" + message.GetProperty("HTML").GetString();
            }

            DateTime.UtcNow.Should().BeBefore(deadline, "the invitation should arrive");
            await Task.Delay(200);
        }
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
