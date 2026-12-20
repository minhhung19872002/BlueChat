using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using FluentAssertions;

namespace BlueChat.IntegrationTests;

[Collection(StackCollection.Name)]
public sealed class MessageReportTests(StackFixture stack)
{
    [Fact]
    public async Task A_reader_reports_a_message_and_a_compliance_officer_reviews_it()
    {
        var tenant = "report-" + Guid.NewGuid().ToString("N")[..10];
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Ann")));
        var bob = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Bob")));
        var officer = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Officer") with { Roles = ["Chat.ComplianceReader"] }));
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }));
        async Task<Guid> IdAsync(HttpClient client) => (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var annId = await IdAsync(ann);
        var bobId = await IdAsync(bob);
        await IdAsync(officer);
        var chat = (await StackFixture.DataAsync(await bob.PostAsJsonAsync("/api/v1/chats/direct", new { userId = annId }))).GetProperty("id").GetGuid();
        var message = (await StackFixture.DataAsync(await bob.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "Verify your password at evil.example" }))).GetProperty("id").GetGuid();
        var report = $"/api/v1/chats/{chat}/messages/{message}/report";

        (await bob.PostAsJsonAsync(report, new { reason = 1 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var outsider = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Cat")));
        (await outsider.PostAsJsonAsync(report, new { reason = 1 })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var made = await StackFixture.DataAsync(await ann.PostAsJsonAsync(report, new { reason = (int)MessageReportReason.Phishing, note = "asks for a password" }));
        made.GetProperty("senderId").GetGuid().Should().Be(bobId);
        made.GetProperty("text").GetString().Should().Be("Verify your password at evil.example");
        // Reporting again keeps one report.
        await StackFixture.DataAsync(await ann.PostAsJsonAsync(report, new { reason = (int)MessageReportReason.Spam }));

        (await ann.GetAsync("/api/v1/admin/message-reports")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var open = (await StackFixture.DataAsync(await admin.GetAsync($"/api/v1/admin/message-reports?status={(int)MessageReportStatus.Open}"))).EnumerateArray().ToList();
        open.Should().ContainSingle();
        open[0].GetProperty("reason").GetInt32().Should().Be((int)MessageReportReason.Spam);
        open[0].GetProperty("reporterName").GetString().Should().Be("Ann");
        var id = open[0].GetProperty("id").GetGuid();
        // Administrators see the queue; only compliance officers close reports (separation of duties).
        (await admin.PostAsJsonAsync($"/api/v1/admin/message-reports/{id}/review", new { status = 2 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await officer.PostAsJsonAsync($"/api/v1/admin/message-reports/{id}/review", new { status = 0 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var reviewed = await StackFixture.DataAsync(await officer.PostAsJsonAsync($"/api/v1/admin/message-reports/{id}/review",
            new { status = (int)MessageReportStatus.Actioned, note = "sender warned" }));
        reviewed.GetProperty("status").GetInt32().Should().Be((int)MessageReportStatus.Actioned);
        reviewed.GetProperty("reviewNote").GetString().Should().Be("sender warned");
        (await StackFixture.DataAsync(await officer.GetAsync($"/api/v1/admin/message-reports?status={(int)MessageReportStatus.Open}"))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task The_messaging_policy_decides_which_reasons_a_message_may_be_reported_for()
    {
        // T-641: AllowSecurityEndUserReporting (spam, phishing) and AllowCommunicationComplianceEndUserReporting (harmful, other).
        var tenant = "reppol-" + Guid.NewGuid().ToString("N")[..10];
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Ann")));
        var bob = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Bob")));
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }));
        var annId = (await StackFixture.DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await StackFixture.DataAsync(await admin.GetAsync("/api/v1/me"));
        var chat = (await StackFixture.DataAsync(await bob.PostAsJsonAsync("/api/v1/chats/direct", new { userId = annId }))).GetProperty("id").GetGuid();
        var message = (await StackFixture.DataAsync(await bob.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "Buy now" }))).GetProperty("id").GetGuid();
        var report = $"/api/v1/chats/{chat}/messages/{message}/report";

        var policy = (await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Messaging, name = "No security reports", settings = new { allowSecurityEndUserReporting = false } }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{policy}/assignments", new { userIds = new[] { annId } }));

        var me = await StackFixture.DataAsync(await ann.GetAsync("/api/v1/me"));
        (me.GetProperty("reportSecurity").GetBoolean(), me.GetProperty("reportCompliance").GetBoolean()).Should().Be((false, true));
        var refused = await ann.PostAsJsonAsync(report, new { reason = (int)MessageReportReason.Spam });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("report_disabled");
        (await StackFixture.DataAsync(await ann.PostAsJsonAsync(report, new { reason = (int)MessageReportReason.Harmful })))
            .GetProperty("reason").GetInt32().Should().Be((int)MessageReportReason.Harmful);
    }

    [Fact]
    public async Task A_meetings_report_a_concern_names_participants_and_the_organisation_can_turn_it_off()
    {
        // T-820: "Report a concern" with "Report participants (optional)"; Set-CsTeamsMeetingConfiguration -ReportMeeting.
        var tenant = "mrep-" + Guid.NewGuid().ToString("N")[..10];
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Ann")));
        var bob = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Bob")));
        var cat = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Cat")));
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }));
        async Task<Guid> IdAsync(HttpClient client) => (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var annId = await IdAsync(ann);
        var bobId = await IdAsync(bob);
        var catId = await IdAsync(cat);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-mrep");
        var meeting = (await StackFixture.DataAsync(await ann.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Vendor call", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new[] { new { userId = bobId, required = true } },
        }))).GetProperty("meeting");
        var chat = meeting.GetProperty("conversationId").GetGuid();
        var call = (await StackFixture.DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await bob.PostAsJsonAsync($"/api/v1/meetings/by-code/{meeting.GetProperty("joinCode").GetString()}/join", new { }));
        var report = $"/api/v1/calls/{call}/report";

        // The organiser reports Bob in her own meeting; someone not in it cannot be named.
        var wrong = await ann.PostAsJsonAsync(report, new { reason = (int)MessageReportReason.Phishing, participantIds = new[] { catId } });
        (wrong.StatusCode, (await wrong.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString())
            .Should().Be((HttpStatusCode.BadRequest, "report_participant_invalid"));
        var made = await StackFixture.DataAsync(await ann.PostAsJsonAsync(report,
            new { reason = (int)MessageReportReason.Phishing, note = "asked for passwords", participantIds = new[] { bobId } }));
        made.GetProperty("reported").EnumerateArray().Select(p => (p.GetProperty("userId").GetGuid(), p.GetProperty("displayName").GetString()))
            .Should().Equal((bobId, "Bob"));
        (await StackFixture.DataAsync(await admin.GetAsync("/api/v1/admin/message-reports?status=0"))).EnumerateArray().Single()
            .GetProperty("reported")[0].GetProperty("userId").GetGuid().Should().Be(bobId);

        // ReportMeeting Disabled: the option goes away for everyone.
        (await StackFixture.DataAsync(await bob.GetAsync("/api/v1/me"))).GetProperty("reportMeeting").GetBoolean().Should().BeTrue();
        var settings = await StackFixture.DataAsync(await admin.PutAsJsonAsync("/api/v1/admin/meeting-settings", new { feedbackSurveyForAnonymousUsers = true, reportMeeting = false }));
        settings.GetProperty("reportMeeting").GetBoolean().Should().BeFalse();
        (await StackFixture.DataAsync(await bob.GetAsync("/api/v1/me"))).GetProperty("reportMeeting").GetBoolean().Should().BeFalse();
        var refused = await bob.PostAsJsonAsync(report, new { reason = (int)MessageReportReason.Spam });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("meeting_report_off");
    }

    [Fact]
    public async Task Someone_in_a_call_reports_it_and_the_report_joins_the_same_queue()
    {
        var tenant = "callrep-" + Guid.NewGuid().ToString("N")[..10];
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Ann")));
        var bob = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Bob")));
        var cat = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Cat")));
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }));
        async Task<Guid> IdAsync(HttpClient client) => (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var annId = await IdAsync(ann);
        var bobId = await IdAsync(bob);
        await IdAsync(cat);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-callrep");
        var chat = (await StackFixture.DataAsync(await bob.PostAsJsonAsync("/api/v1/chats/direct", new { userId = annId }))).GetProperty("id").GetGuid();
        var call = (await StackFixture.DataAsync(await bob.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        var report = $"/api/v1/calls/{call}/report";

        // The caller cannot report their own call; someone not in it cannot see it.
        (await bob.PostAsJsonAsync(report, new { reason = 1 })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await cat.PostAsJsonAsync(report, new { reason = 1 })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var made = await StackFixture.DataAsync(await ann.PostAsJsonAsync(report, new { reason = (int)MessageReportReason.Phishing, note = "said he was IT" }));
        made.GetProperty("callId").GetGuid().Should().Be(call);
        made.GetProperty("senderId").GetGuid().Should().Be(bobId);
        made.GetProperty("messageId").ValueKind.Should().Be(JsonValueKind.Null);
        await StackFixture.DataAsync(await ann.PostAsJsonAsync(report, new { reason = (int)MessageReportReason.Harmful }));

        var open = (await StackFixture.DataAsync(await admin.GetAsync("/api/v1/admin/message-reports?status=0"))).EnumerateArray().ToList();
        open.Should().ContainSingle();
        open[0].GetProperty("callId").GetGuid().Should().Be(call);
        open[0].GetProperty("reason").GetInt32().Should().Be((int)MessageReportReason.Harmful);
    }
}
