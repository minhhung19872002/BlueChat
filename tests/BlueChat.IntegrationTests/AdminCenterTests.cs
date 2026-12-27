using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Persistence;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>BlueAdmin's product admin contract 1.0 under /blueadmin/v1 (docs/00 D81).</summary>
[Collection(StackCollection.Name)]
public sealed class AdminCenterTests(StackFixture stack)
{
    private const string Contract = "BlueAdmin-Contract";

    private HttpClient Admin(TestUser user, string language = "en") => stack.Client(stack.BlueId.Token(user with { Scopes = "chat.admin" }), language);

    private static async Task<JsonElement> EnvelopeAsync(HttpResponseMessage r, HttpStatusCode status)
    {
        r.StatusCode.Should().Be(status, await r.Content.ReadAsStringAsync());
        r.Headers.GetValues(Contract).Should().Equal("1.0");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string FirstCode(JsonElement envelope) => envelope.GetProperty("errors")[0].GetProperty("code").GetString()!;

    [Fact]
    public async Task Only_BlueAdmins_tokens_open_the_contract_and_they_open_nothing_else()
    {
        var tenant = "ac-" + Guid.NewGuid().ToString("N")[..10];
        var person = TestUser.New(tenant, "Ann") with { Roles = ["Chat.Admin"] };
        var own = stack.Client(stack.BlueId.Token(person), "en");
        await DataAsync(await own.GetAsync("/api/v1/me"));

        // BlueChat's own token (chat.read chat.write) is refused here, in the contract's shape and with its header.
        var refused = await EnvelopeAsync(await own.GetAsync("/blueadmin/v1/summary"), HttpStatusCode.Forbidden);
        (refused.GetProperty("success").GetBoolean(), FirstCode(refused)).Should().Be((false, "insufficient_scope"));

        // BlueAdmin for an administrator: allowed here, nowhere else.
        var admin = Admin(person);
        var summary = await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/summary"), HttpStatusCode.OK);
        summary.GetProperty("success").GetBoolean().Should().BeTrue();
        summary.GetProperty("errors").GetArrayLength().Should().Be(0);
        (await admin.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // No token: 401 with the contract's code.
        FirstCode(await EnvelopeAsync(await stack.Client(null, "en").GetAsync("/blueadmin/v1/summary"), HttpStatusCode.Unauthorized)).Should().Be("unauthorized");

        // A person without BlueChat's admin role: forbidden, unless BlueID says they administer the whole tenant.
        var plain = TestUser.New(tenant, "Bob");
        FirstCode(await EnvelopeAsync(await Admin(plain).GetAsync("/blueadmin/v1/summary"), HttpStatusCode.Forbidden)).Should().Be("forbidden");
        await EnvelopeAsync(await Admin(plain with { BlueIdAdminRoles = ["GLOBAL_ADMIN"] }).GetAsync("/blueadmin/v1/summary"), HttpStatusCode.OK);
        (await stack.Client(stack.BlueId.Token(plain with { BlueIdAdminRoles = ["GLOBAL_ADMIN"] }), "en").GetAsync("/api/v1/admin/reports/building-data"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "the global administrator counts through BlueAdmin only");

        // BlueAdmin's own token for the tenant reads the summary and health, nothing else.
        var app = stack.Client(stack.BlueId.Token(new TestUser("blueadmin", tenant, "BlueAdmin") { TokenType = "app", Scopes = "", Roles = ["AdminCenter.Read"] }), "en");
        await EnvelopeAsync(await app.GetAsync("/blueadmin/v1/summary"), HttpStatusCode.OK);
        await EnvelopeAsync(await app.GetAsync("/blueadmin/v1/health"), HttpStatusCode.OK);
        FirstCode(await EnvelopeAsync(await app.GetAsync("/blueadmin/v1/links"), HttpStatusCode.Forbidden)).Should().Be("insufficient_scope");
        (await app.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_summary_counts_the_organisation_and_names_teams_without_an_owner_in_the_callers_language()
    {
        var tenant = "ac-" + Guid.NewGuid().ToString("N")[..10];
        var ann = TestUser.New(tenant, "Ann") with { Roles = ["Chat.Admin"] };
        var own = stack.Client(stack.BlueId.Token(ann), "en");
        var annId = (await DataAsync(await own.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var team = (await DataAsync(await own.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() })))
            .GetProperty("id").GetGuid();
        await DataAsync(await own.PostAsJsonAsync("/api/v1/teams", new { name = "Lonely", firstChannelName = "General", memberIds = Array.Empty<Guid>() }));

        var tenantId = (await DataAsync(await own.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            await db.TeamMembers.Where(m => m.TeamId == team && m.UserId == annId).ExecuteDeleteAsync();
        }

        var data = (await EnvelopeAsync(await Admin(ann, "vi").GetAsync("/blueadmin/v1/summary"), HttpStatusCode.OK)).GetProperty("data");
        data.GetProperty("product").GetString().Should().Be("CHAT");
        var metrics = data.GetProperty("metrics").EnumerateArray().ToDictionary(m => m.GetProperty("key").GetString()!, m => m);
        metrics.Keys.Should().Equal("activeUsers", "teams", "channels", "meetingsToday");
        (metrics["teams"].GetProperty("value").GetInt32(), metrics["channels"].GetProperty("value").GetInt32()).Should().Be((2, 2));
        metrics["activeUsers"].GetProperty("unit").GetString().Should().Be("count");
        metrics["teams"].GetProperty("label").GetString().Should().Be("Nhóm");
        var action = data.GetProperty("actions").EnumerateArray().Single();
        (action.GetProperty("code").GetString(), action.GetProperty("severity").GetString(), action.GetProperty("count").GetInt32())
            .Should().Be(("CHAT_TEAMS_OWNERLESS", "WARNING", 1));
        action.GetProperty("title").GetString().Should().Be("Nhóm không có chủ nhóm: 1");

        var health = (await EnvelopeAsync(await Admin(ann).GetAsync("/blueadmin/v1/health"), HttpStatusCode.OK)).GetProperty("data");
        health.GetProperty("components").EnumerateArray().Select(c => c.GetProperty("key").GetString()).Should().Equal("messaging", "calls", "recording");
        health.GetProperty("components")[0].GetProperty("status").GetString().Should().Be("OPERATIONAL");
        // P-CHAT-22: no recorder on purpose is no fault; one that answers shows all the same.
        await using var status = stack.Api.Services.CreateAsyncScope();
        var values = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().Where(e => ((string)e.Key).StartsWith("BC_", StringComparison.Ordinal))
            .ToDictionary(e => (string)e.Key, e => (string?)e.Value);
        values["BC_RECORDING_DEPLOYED"] = "false";
        var without = await Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<BlueChat.Application.Features.AdminCenter.GetAdminCenterHealthHandler>(
            status.ServiceProvider, BlueChat.Infrastructure.Configuration.BcSettings.Load(Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(
                new Microsoft.Extensions.Configuration.ConfigurationBuilder(), values).Build()))
            .Handle(new BlueChat.Application.Features.AdminCenter.GetAdminCenterHealth(), CancellationToken.None);
        without.Components.Where(c => c.Status == "INTERRUPTED").Should().NotContain(c => c.Key == "recording");
        var links = (await EnvelopeAsync(await Admin(ann).GetAsync("/blueadmin/v1/links"), HttpStatusCode.OK)).GetProperty("data").GetProperty("items");
        links[0].GetProperty("key").GetString().Should().Be("admin_center");
        links[0].GetProperty("url").GetString().Should().EndWith("/admin");
    }

    [Fact]
    public async Task A_persons_card_shows_their_policies_and_teams_and_changes_policies_all_or_none_with_if_match()
    {
        var tenant = "ac-" + Guid.NewGuid().ToString("N")[..10];
        var adminUser = TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] };
        var own = stack.Client(stack.BlueId.Token(adminUser), "en");
        await DataAsync(await own.GetAsync("/api/v1/me"));
        var lan = TestUser.New(tenant, "Lan");
        var lanClient = stack.Client(stack.BlueId.Token(lan), "en");
        var lanId = (await DataAsync(await lanClient.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await DataAsync(await lanClient.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() }));
        // The first policy of a type becomes the organisation's default.
        var standard = (await DataAsync(await own.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Meeting, name = "Standard", settings = new { } })))
            .GetProperty("id").GetGuid();
        var strict = (await DataAsync(await own.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "No recording", settings = new { allowCloudRecording = false, screenSharingMode = "Disabled" } })))
            .GetProperty("id").GetGuid();
        var admin = Admin(adminUser);

        // Someone BlueChat has not met yet: set up at first sign-in.
        var unknown = await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/users/{Guid.NewGuid():N}/card"), HttpStatusCode.OK);
        unknown.GetProperty("data").GetProperty("status").GetProperty("state").GetString().Should().Be("PENDING");
        (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/users/{lan.Subject}/provisioning"), HttpStatusCode.OK))
            .GetProperty("data").GetProperty("state").GetString().Should().Be("PROVISIONED");

        var response = await admin.GetAsync($"/blueadmin/v1/users/{lan.Subject}/card");
        var card = (await EnvelopeAsync(response, HttpStatusCode.OK)).GetProperty("data");
        var etag = card.GetProperty("etag").GetString()!;
        response.Headers.ETag!.Tag.Should().Be(etag);
        var fields = card.GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("key").GetString()!, f => f);
        fields.Keys.Should().Equal("messagingPolicy", "meetingPolicy", "meetingRecording", "meetingScreenSharing", "ownedTeams");
        (fields["meetingPolicy"].GetProperty("value").GetString(), fields["meetingPolicy"].GetProperty("editable").GetBoolean()).Should().Be(("default", true));
        fields["meetingPolicy"].GetProperty("constraints").GetProperty("options").EnumerateArray().Select(o => o.GetProperty("value").GetString())
            .Should().Equal("default", strict.ToString(), standard.ToString());
        fields["meetingPolicy"].GetProperty("constraints").GetProperty("options")[0].GetProperty("label").GetString().Should().Be("Organisation default (Standard)");
        (fields["meetingPolicy"].GetProperty("required").GetBoolean(), fields["ownedTeams"].GetProperty("required").GetBoolean()).Should().Be((true, false));
        fields["meetingRecording"].GetProperty("value").GetBoolean().Should().BeTrue();
        fields["ownedTeams"].GetProperty("value")[0].GetProperty("label").GetString().Should().Be("Kho");

        async Task<HttpResponseMessage> PatchAsync(object values, string? ifMatch)
        {
            using var message = new HttpRequestMessage(HttpMethod.Patch, $"/blueadmin/v1/users/{lan.Subject}/card") { Content = JsonContent.Create(new { values }) };
            if (ifMatch is not null)
            {
                message.Headers.TryAddWithoutValidation("If-Match", ifMatch);
            }

            return await admin.SendAsync(message);
        }

        FirstCode(await EnvelopeAsync(await PatchAsync(new { meetingPolicy = strict.ToString() }, null), HttpStatusCode.PreconditionFailed)).Should().Be("if_match_required");
        FirstCode(await EnvelopeAsync(await PatchAsync(new { meetingPolicy = strict.ToString() }, "\"stale\""), HttpStatusCode.PreconditionFailed))
            .Should().Be("etag_mismatch");
        var invalid = await EnvelopeAsync(await PatchAsync(new { meetingPolicy = strict.ToString(), meetingRecording = false, colour = "blue" }, etag), HttpStatusCode.BadRequest);
        invalid.GetProperty("errors").EnumerateArray().Select(e => (e.GetProperty("code").GetString(), e.GetProperty("field").GetString()))
            .Should().Equal(("validation_failed", null), ("field_read_only", "meetingRecording"), ("field_unknown", "colour"));
        (await DataAsync(await own.GetAsync($"/api/v1/admin/policies/users/{lanId}"))).EnumerateArray()
            .Single(p => p.GetProperty("type").GetInt32() == (int)PolicyType.Meeting).GetProperty("assigned").GetBoolean().Should().BeFalse("nothing changed");

        var changed = (await EnvelopeAsync(await PatchAsync(new { meetingPolicy = strict.ToString() }, etag), HttpStatusCode.OK)).GetProperty("data");
        changed.GetProperty("etag").GetString().Should().NotBe(etag);
        var after = changed.GetProperty("fields").EnumerateArray().ToDictionary(f => f.GetProperty("key").GetString()!, f => f);
        (after["meetingPolicy"].GetProperty("value").GetString(), after["meetingRecording"].GetProperty("value").GetBoolean(),
            after["meetingScreenSharing"].GetProperty("value").GetString()).Should().Be((strict.ToString(), false, "Disabled"));
        var back = await PatchAsync(new { meetingPolicy = "default" }, changed.GetProperty("etag").GetString());
        (await EnvelopeAsync(back, HttpStatusCode.OK)).GetProperty("data").GetProperty("fields")[1].GetProperty("value").GetString().Should().Be("default");

        // A support session reads but cannot change.
        var support = Admin(adminUser with { Act = "{\"sub\":\"op-1\",\"bid_support\":true}" });
        var supportCard = (await EnvelopeAsync(await support.GetAsync($"/blueadmin/v1/users/{lan.Subject}/card"), HttpStatusCode.OK)).GetProperty("data");
        supportCard.GetProperty("fields")[0].GetProperty("editable").GetBoolean().Should().BeFalse();
        using var supportPatch = new HttpRequestMessage(HttpMethod.Patch, $"/blueadmin/v1/users/{lan.Subject}/card")
            { Content = JsonContent.Create(new { values = new { meetingPolicy = "default" } }) };
        FirstCode(await EnvelopeAsync(await support.SendAsync(supportPatch), HttpStatusCode.Forbidden)).Should().Be("support_session_read_only");
    }

    [Fact]
    public async Task Offboarding_hands_the_teams_to_new_owners_then_removes_the_person_once_per_request()
    {
        var tenant = "ac-" + Guid.NewGuid().ToString("N")[..10];
        var adminUser = TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] };
        await DataAsync(await stack.Client(stack.BlueId.Token(adminUser), "en").GetAsync("/api/v1/me"));
        var lan = TestUser.New(tenant, "Lan");
        var minh = TestUser.New(tenant, "Minh");
        var lanClient = stack.Client(stack.BlueId.Token(lan), "en");
        await DataAsync(await lanClient.GetAsync("/api/v1/me"));
        var minhId = (await DataAsync(await stack.Client(stack.BlueId.Token(minh), "en").GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var team = (await DataAsync(await lanClient.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = new[] { minhId } })))
            .GetProperty("id").GetGuid();
        var admin = Admin(adminUser);
        var url = $"/blueadmin/v1/users/{lan.Subject}/offboarding";

        var steps = (await EnvelopeAsync(await admin.GetAsync(url), HttpStatusCode.OK)).GetProperty("data").GetProperty("steps");
        steps.EnumerateArray().Select(s => (s.GetProperty("id").GetString(), s.GetProperty("defaultSelected").GetBoolean()))
            .Should().Equal(("transferTeamOwnership", true), ("removeFromTeams", true));

        // P-CHAT-23: nothing to hand over for someone who never used BlueChat; running steps for them is refused.
        var unknown = $"/blueadmin/v1/users/{Guid.NewGuid()}/offboarding";
        (await EnvelopeAsync(await admin.GetAsync(unknown), HttpStatusCode.OK)).GetProperty("data").GetProperty("steps").GetArrayLength().Should().Be(0);
        FirstCode(await EnvelopeAsync(await admin.PostAsJsonAsync(unknown, new { steps = new[] { new { id = "removeFromTeams" } }, dryRun = true, requestId = Guid.NewGuid() }), HttpStatusCode.NotFound))
            .Should().Be("user_not_found");

        object Run(bool dryRun, Guid requestId) => new
        {
            steps = new object[] { new { id = "transferTeamOwnership", parameters = new { newOwners = new[] { minh.Subject } } }, new { id = "removeFromTeams" } },
            dryRun, requestId,
        };
        static IEnumerable<(string?, string?)> Statuses(JsonElement data) =>
            data.GetProperty("results").EnumerateArray().Select(r => (r.GetProperty("id").GetString(), r.GetProperty("status").GetString()));

        var preview = (await EnvelopeAsync(await admin.PostAsJsonAsync(url, Run(true, Guid.NewGuid())), HttpStatusCode.OK)).GetProperty("data");
        Statuses(preview).Should().Equal(("transferTeamOwnership", "WOULD_SUCCEED"), ("removeFromTeams", "WOULD_SUCCEED"));
        (await TeamRolesAsync(lanClient, team)).Should().Contain(("Lan", "Owner"), "a dry run changes nothing");

        FirstCode(await EnvelopeAsync(await admin.PostAsJsonAsync(url, new { steps = new[] { new { id = "deleteMailbox" } }, dryRun = false }), HttpStatusCode.NotFound))
            .Should().Be("step_not_found");

        var requestId = Guid.NewGuid();
        var done = (await EnvelopeAsync(await admin.PostAsJsonAsync(url, Run(false, requestId)), HttpStatusCode.OK)).GetProperty("data");
        Statuses(done).Should().Equal(("transferTeamOwnership", "SUCCEEDED"), ("removeFromTeams", "SUCCEEDED"));
        done.GetProperty("operation").ValueKind.Should().Be(JsonValueKind.Null);
        var minhClient = stack.Client(stack.BlueId.Token(minh), "en");
        (await TeamRolesAsync(minhClient, team)).Should().Equal(("Minh", "Owner"));

        // The same request again: the same answer; a new one finds nothing left to do.
        Statuses((await EnvelopeAsync(await admin.PostAsJsonAsync(url, Run(false, requestId)), HttpStatusCode.OK)).GetProperty("data"))
            .Should().Equal(("transferTeamOwnership", "SUCCEEDED"), ("removeFromTeams", "SUCCEEDED"));
        Statuses((await EnvelopeAsync(await admin.PostAsJsonAsync(url, Run(false, Guid.NewGuid())), HttpStatusCode.OK)).GetProperty("data"))
            .Should().Equal(("transferTeamOwnership", "SKIPPED"), ("removeFromTeams", "SKIPPED"));
        FirstCode(await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/operations/op_1"), HttpStatusCode.NotFound)).Should().Be("operation_not_found");
    }

[Fact]
    public async Task Reports_count_each_day_up_to_yesterday_and_each_person_paged_or_as_csv()
    {
        var tenant = "ac-" + Guid.NewGuid().ToString("N")[..10];
        var adminUser = TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] };
        await DataAsync(await stack.Client(stack.BlueId.Token(adminUser), "en").GetAsync("/api/v1/me"));
        var lan = TestUser.New(tenant, "Lan", "lan@acme.test");
        var lanClient = stack.Client(stack.BlueId.Token(lan), "en");
        var lanMe = await DataAsync(await lanClient.GetAsync("/api/v1/me"));
        var minhId = (await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Minh")), "en").GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var chat = (await DataAsync(await lanClient.PostAsJsonAsync("/api/v1/chats/direct", new { userId = minhId }))).GetProperty("id").GetGuid();
        await DataAsync(await lanClient.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hi", importance = 0 }));

        // Yesterday is the last full day a report covers.
        var yesterday = DateTimeOffset.UtcNow.UtcDateTime.Date.AddDays(-1).AddHours(10);
        var (scope, db) = stack.Db(lanMe.GetProperty("tenantId").GetGuid());
        await using (scope)
        {
            await db.Messages.Where(m => m.ConversationId == chat).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, new DateTimeOffset(yesterday, TimeSpan.Zero)));
        }

        var admin = Admin(adminUser);
        var list = (await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports"), HttpStatusCode.OK)).GetProperty("data").GetProperty("items");
        list.EnumerateArray().Select(r => r.GetProperty("name").GetString()).Should().Equal("activeUsers", "chatActivity", "meetingActivity", "userActivity", "adoption", "experience", "deviceUsage", "groupActivity");

        var active = (await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports/activeUsers?period=D7"), HttpStatusCode.OK)).GetProperty("data");
        var day = DateOnly.FromDateTime(yesterday).ToString("yyyy-MM-dd");
        (active.GetProperty("to").GetString(), active.GetProperty("rows").GetArrayLength()).Should().Be((day, 7));
        var last = active.GetProperty("rows")[6];
        (last.GetProperty("date").GetString(), last.GetProperty("activeUsers").GetInt32()).Should().Be((day, 1));
        var chatRow = (await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports/chatActivity?period=D7"), HttpStatusCode.OK))
            .GetProperty("data").GetProperty("rows")[6];
        (chatRow.GetProperty("chatMessages").GetInt32(), chatRow.GetProperty("channelMessages").GetInt32()).Should().Be((1, 0));

        var people = (await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports/userActivity?period=D7&top=1"), HttpStatusCode.OK)).GetProperty("data");
        var first = people.GetProperty("rows")[0];
        (first.GetProperty("user").GetProperty("id").GetString(), first.GetProperty("chatMessages").GetInt32()).Should().Be((lan.Subject, 1));
        var next = people.GetProperty("nextCursor").GetString();
        next.Should().NotBeNull();
        (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/reports/userActivity?period=D7&top=1&cursor={Uri.EscapeDataString(next!)}"), HttpStatusCode.OK))
            .GetProperty("data").GetProperty("rows").GetArrayLength().Should().Be(1);
        FirstCode(await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports/userActivity?cursor=%21%21"), HttpStatusCode.BadRequest)).Should().Be("cursor_invalid");
        FirstCode(await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports/userActivity?period=D180"), HttpStatusCode.BadRequest)).Should().Be("period_unsupported");
        FirstCode(await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports/mailActivity"), HttpStatusCode.NotFound)).Should().Be("report_not_found");

        using var csvRequest = new HttpRequestMessage(HttpMethod.Get, "/blueadmin/v1/reports/userActivity?period=D7");
        csvRequest.Headers.Accept.ParseAdd("text/csv");
        var csv = await admin.SendAsync(csvRequest);
        csv.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        var bytes = await csv.Content.ReadAsByteArrayAsync();
        bytes[..3].Should().Equal(0xEF, 0xBB, 0xBF);
        System.Text.Encoding.UTF8.GetString(bytes[3..]).Should().StartWith("Person,Last activity,Chat messages").And.Contain("lan@acme.test,");

        // BlueAdmin's own token reads reports too.
        var app = stack.Client(stack.BlueId.Token(new TestUser("blueadmin", tenant, "BlueAdmin") { TokenType = "app", Scopes = "", Roles = ["AdminCenter.Read"] }), "en");
        await EnvelopeAsync(await app.GetAsync("/blueadmin/v1/reports/meetingActivity?period=D30"), HttpStatusCode.OK);
    }

    [Fact]
    public async Task Adoption_counts_for_each_person_the_days_with_messages_meetings_channel_posts_and_the_phone_app()
    {
        var tenant = "ac-" + Guid.NewGuid().ToString("N")[..10];
        var adminUser = TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] };
        await DataAsync(await stack.Client(stack.BlueId.Token(adminUser), "en").GetAsync("/api/v1/me"));
        var lan = TestUser.New(tenant, "Lan", "lan@acme.test");
        var lanClient = stack.Client(stack.BlueId.Token(lan), "en");
        var lanMe = await DataAsync(await lanClient.GetAsync("/api/v1/me"));
        var lanId = lanMe.GetProperty("userId").GetGuid();
        var minh = TestUser.New(tenant, "Minh");
        var minhClient = stack.Client(stack.BlueId.Token(minh), "en");
        var minhId = (await DataAsync(await minhClient.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var catId = (await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Cat")), "en").GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();

        // Lan: two messages yesterday (one day), one three days ago, a channel post yesterday.
        var withMinh = (await DataAsync(await lanClient.PostAsJsonAsync("/api/v1/chats/direct", new { userId = minhId }))).GetProperty("id").GetGuid();
        var withCat = (await DataAsync(await lanClient.PostAsJsonAsync("/api/v1/chats/direct", new { userId = catId }))).GetProperty("id").GetGuid();
        foreach (var (chat, text) in new[] { (withMinh, "a"), (withMinh, "b"), (withCat, "c") })
        {
            await DataAsync(await lanClient.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text, importance = 0 }));
        }

        var team = await DataAsync(await lanClient.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = new[] { minhId } }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        await DataAsync(await lanClient.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts", new { clientMessageId = Guid.NewGuid(), text = "kiểm kê" }));

        // Minh: organises a meeting yesterday and used the phone app on two days (Android and iOS the same day count once).
        await DataAsync(await minhClient.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Budget", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = lanId, required = true } },
        }));

        var today = DateTimeOffset.UtcNow.UtcDateTime.Date;
        var yesterday = new DateTimeOffset(today.AddDays(-1).AddHours(10), TimeSpan.Zero);
        var (scope, db) = stack.Db(lanMe.GetProperty("tenantId").GetGuid());
        await using (scope)
        {
            await db.Messages.Where(m => m.SenderId == lanId).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, yesterday));
            await db.Messages.Where(m => m.ConversationId == withCat).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, yesterday.AddDays(-2)));
            await db.Meetings.Where(m => m.OrganizerId == minhId).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, yesterday));
            var tenantId = lanMe.GetProperty("tenantId").GetGuid();
            var day = DateOnly.FromDateTime(today);
            foreach (var (offset, platform) in new[] { (-1, ClientPlatform.Android), (-1, ClientPlatform.Ios), (-4, ClientPlatform.Android), (-2, ClientPlatform.Web) })
            {
                db.DeviceActivity.Add(new DeviceActivity { TenantId = tenantId, UserId = minhId, Day = day.AddDays(offset), Platform = platform });
            }

            await db.SaveChangesAsync();
        }

        var admin = Admin(adminUser);
        var info = (await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports"), HttpStatusCode.OK)).GetProperty("data").GetProperty("items")
            .EnumerateArray().Single(r => r.GetProperty("name").GetString() == "adoption");
        (info.GetProperty("kind").GetString(), string.Join(",", info.GetProperty("periods").EnumerateArray().Select(p => p.GetString())))
            .Should().Be(("PER_USER", "D7,D30"));
        info.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString())
            .Should().Equal("user", "communication", "meetings", "teamwork", "mobility", "lastActivityDate");

        var rows = (await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports/adoption?period=D7"), HttpStatusCode.OK)).GetProperty("data").GetProperty("rows");
        // Only people with something to count: not the administrator, not Cat.
        rows.EnumerateArray().Select(r => r.GetProperty("user").GetProperty("id").GetString()).Should().Equal(lan.Subject, minh.Subject);
        int Value(int row, string key) => rows[row].GetProperty(key).GetInt32();
        (Value(0, "communication"), Value(0, "meetings"), Value(0, "teamwork"), Value(0, "mobility")).Should().Be((2, 0, 1, 0));
        (Value(1, "communication"), Value(1, "meetings"), Value(1, "teamwork"), Value(1, "mobility")).Should().Be((0, 1, 0, 2));
        // The last day with any of them, also when only a phone was used.
        rows.EnumerateArray().Select(row => row.GetProperty("lastActivityDate").GetString()).Should().AllBe(today.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        FirstCode(await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports/adoption?period=D90"), HttpStatusCode.BadRequest)).Should().Be("period_unsupported");
    }

    [Fact]
    public async Task Experience_counts_each_day_the_measured_call_and_meeting_stays_and_those_with_poor_quality()
    {
        var tenant = "ax-" + Guid.NewGuid().ToString("N")[..10];
        var adminUser = TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] };
        var me = await DataAsync(await stack.Client(stack.BlueId.Token(adminUser), "en").GetAsync("/api/v1/me"));
        var (tenantId, adminId) = (me.GetProperty("tenantId").GetGuid(), me.GetProperty("userId").GetGuid());
        var lanId = (await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Lan")), "en").GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();

        // Yesterday: the admin's stay in call 1 is good (two minutes), Lan's in call 1 had one poor audio minute, Lan's in call 2 a
        // poor video minute; one stay was too short to classify (not counted). Three days ago: one good stay. Today: not reported yet.
        var today = DateTimeOffset.UtcNow.UtcDateTime.Date;
        var yesterday = new DateTimeOffset(today.AddDays(-1).AddHours(10), TimeSpan.Zero);
        var (call1, call2, call3, call4) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            void Report(Guid call, Guid user, DateTimeOffset at, StreamQuality audio, StreamQuality video = StreamQuality.Unclassified) =>
                db.CallQualityReports.Add(new CallQualityReport
                {
                    TenantId = tenantId, CallId = call, UserId = user, From = at, To = at.AddMinutes(1), AudioPackets = 3000, Quality = audio, VideoQuality = video,
                });
            Report(call1, adminId, yesterday, StreamQuality.Good);
            Report(call1, adminId, yesterday.AddMinutes(1), StreamQuality.Good);
            Report(call1, lanId, yesterday, StreamQuality.Good);
            Report(call1, lanId, yesterday.AddMinutes(1), StreamQuality.Poor);
            Report(call2, lanId, yesterday.AddHours(2), StreamQuality.Good, StreamQuality.Poor);
            Report(call3, adminId, yesterday.AddHours(3), StreamQuality.Unclassified);
            Report(call4, adminId, yesterday.AddDays(-2), StreamQuality.Good);
            Report(call4, lanId, new DateTimeOffset(today.AddHours(1), TimeSpan.Zero), StreamQuality.Poor);
            await db.SaveChangesAsync();
        }

        var admin = Admin(adminUser);
        var info = (await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports"), HttpStatusCode.OK)).GetProperty("data").GetProperty("items")
            .EnumerateArray().Single(r => r.GetProperty("name").GetString() == "experience");
        (info.GetProperty("kind").GetString(), string.Join(",", info.GetProperty("periods").EnumerateArray().Select(p => p.GetString())))
            .Should().Be(("DAILY", "D7,D30"));
        info.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()).Should().Equal("date", "sessions", "poorSessions");

        var rows = (await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports/experience?period=D7"), HttpStatusCode.OK)).GetProperty("data").GetProperty("rows")
            .EnumerateArray().ToDictionary(r => r.GetProperty("date").GetString()!, r => (r.GetProperty("sessions").GetInt32(), r.GetProperty("poorSessions").GetInt32()));
        rows.Should().HaveCount(7);
        string Day(int back) => DateOnly.FromDateTime(today.AddDays(-back)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        rows[Day(1)].Should().Be((3, 2));
        rows[Day(3)].Should().Be((1, 0));
        rows[Day(2)].Should().Be((0, 0));
        rows.Should().NotContainKey(Day(0));
        FirstCode(await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports/experience?period=D90"), HttpStatusCode.BadRequest)).Should().Be("period_unsupported");
    }

    [Fact]
    public async Task Experience_by_network_names_ranges_several_people_share_and_no_address()
    {
        var tenant = "an-" + Guid.NewGuid().ToString("N")[..10];
        var adminUser = TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] };
        var me = await DataAsync(await stack.Client(stack.BlueId.Token(adminUser), "en").GetAsync("/api/v1/me"));
        var (tenantId, adminId) = (me.GetProperty("tenantId").GetGuid(), me.GetProperty("userId").GetGuid());
        var lanId = (await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Lan")), "en").GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var at = new DateTimeOffset(DateTimeOffset.UtcNow.UtcDateTime.Date.AddDays(-1).AddHours(10), TimeSpan.Zero);
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            void Report(Guid user, int minute, StreamQuality audio, string? range, Guid? call = null) => db.CallQualityReports.Add(new CallQualityReport
            {
                TenantId = tenantId, CallId = call ?? Guid.NewGuid(), UserId = user, From = at.AddMinutes(minute), To = at.AddMinutes(minute + 1), AudioPackets = 3000,
                Quality = audio, NetworkRange = range,
            });
            // Both at the office; the administrator's stay moves to a phone network and stays counted where it began. Lan's home is hers alone.
            var moved = Guid.NewGuid();
            Report(adminId, 0, StreamQuality.Good, "203.0.113.0/24", moved);
            Report(adminId, 1, StreamQuality.Poor, "198.51.100.0/24", moved);
            Report(lanId, 5, StreamQuality.Good, "203.0.113.0/24");
            Report(lanId, 60, StreamQuality.Poor, "192.0.2.0/24");
            Report(lanId, 90, StreamQuality.Good, null);
            await db.SaveChangesAsync();
        }

        var admin = Admin(adminUser);
        var data = (await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports/experience?period=D7&groupBy=network"), HttpStatusCode.OK)).GetProperty("data");
        data.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("key").GetString()).Should().Equal("date", "network", "sessions", "poorSessions");
        data.GetProperty("rows").EnumerateArray().Select(r => (r.GetProperty("network").GetString(), r.GetProperty("sessions").GetInt32(), r.GetProperty("poorSessions").GetInt32()))
            .Should().Equal(("203.0.113.0/24", 2, 1), (null, 2, 1));
        FirstCode(await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports/experience?groupBy=user"), HttpStatusCode.BadRequest)).Should().Be("group_by_unsupported");
        FirstCode(await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/reports/activeUsers?groupBy=network"), HttpStatusCode.BadRequest)).Should().Be("group_by_unsupported");
    }

    [Fact]
    public async Task Device_usage_counts_people_by_kind_of_client_each_day()
    {
        var tenant = "ad-" + Guid.NewGuid().ToString("N")[..10];
        var adminUser = TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] };
        var me = await DataAsync(await stack.Client(stack.BlueId.Token(adminUser), "en").GetAsync("/api/v1/me"));
        var (tenantId, adminId) = (me.GetProperty("tenantId").GetGuid(), me.GetProperty("userId").GetGuid());
        var lanId = (await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Lan")), "en").GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var yesterday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            void Used(Guid user, ClientPlatform platform) => db.DeviceActivity.Add(new DeviceActivity { TenantId = tenantId, UserId = user, Day = yesterday, Platform = platform });
            Used(adminId, ClientPlatform.Windows);
            Used(adminId, ClientPlatform.Android);
            Used(adminId, ClientPlatform.Ios);
            Used(lanId, ClientPlatform.Windows);
            Used(lanId, ClientPlatform.Web);
            await db.SaveChangesAsync();
        }

        var rows = (await EnvelopeAsync(await Admin(adminUser).GetAsync("/blueadmin/v1/reports/deviceUsage?period=D7"), HttpStatusCode.OK)).GetProperty("data").GetProperty("rows");
        rows.GetArrayLength().Should().Be(7);
        string[] keys = ["users", "web", "desktop", "mobile"];
        keys.Select(key => rows[6].GetProperty(key).GetInt32()).Should().Equal(2, 1, 2, 1);
        keys.Select(key => rows[5].GetProperty(key).GetInt32()).Should().Equal(0, 0, 0, 0);
    }

    [Fact]
    public async Task Feedback_sent_from_the_app_reaches_the_administrators_naming_only_those_who_allowed_contact()
    {
        var tenant = "af-" + Guid.NewGuid().ToString("N")[..10];
        var adminUser = TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] };
        await DataAsync(await stack.Client(stack.BlueId.Token(adminUser), "en").GetAsync("/api/v1/me"));
        var lan = TestUser.New(tenant, "Lan", "lan@acme.test");
        var lanClient = stack.Client(stack.BlueId.Token(lan), "en");
        var lanMe = await DataAsync(await lanClient.GetAsync("/api/v1/me"));
        var minhClient = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Minh")), "en");
        var minhId = (await DataAsync(await minhClient.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();

        object Body(FeedbackKind kind, int? rating, string text, string area, bool contact, string platform = "web") =>
            new { kind = (int)kind, rating, text, area, platform, appVersion = "0.1.0", contactAllowed = contact };
        await DataAsync(await lanClient.PostAsJsonAsync("/api/v1/me/feedback", Body(FeedbackKind.Problem, 2, "  Không mở được tệp lớn ", "files", true)));
        var anonymous = (await DataAsync(await minhClient.PostAsJsonAsync("/api/v1/me/feedback", Body(FeedbackKind.Praise, 5, "Gọi rất rõ", "calls", false, "android"))))
            .GetProperty("id").GetGuid();
        await DataAsync(await minhClient.PostAsJsonAsync("/api/v1/me/feedback", Body(FeedbackKind.Suggestion, null, "Thêm chủ đề tối", "other", false)));
        (await minhClient.PostAsJsonAsync("/api/v1/me/feedback", Body(FeedbackKind.Problem, 2, "x", "nowhere", true))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await minhClient.PostAsJsonAsync("/api/v1/me/feedback", Body(FeedbackKind.Problem, 6, "x", "chat", true))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await minhClient.PostAsJsonAsync("/api/v1/me/feedback", Body(FeedbackKind.Problem, null, new string('x', 4001), "chat", true))).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

        // Without consent nothing in the stored row leads back to Minh, not even its creator.
        var (scope, db) = stack.Db(lanMe.GetProperty("tenantId").GetGuid());
        await using (scope)
        {
            var row = await db.ProductFeedback.SingleAsync(f => f.Id == anonymous);
            (row.UserId, row.CreatedBy, row.UpdatedBy).Should().Be(((Guid?)null, (Guid?)null, (Guid?)null));
        }

        var admin = Admin(adminUser);
        var range = $"from={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-1).ToString("O"))}&to={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(1).ToString("O"))}";
        var all = (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/feedback?{range}"), HttpStatusCode.OK)).GetProperty("data");
        var items = all.GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("kind").GetString()).Should().Equal("SUGGESTION", "PRAISE", "PROBLEM");
        var problem = items[2];
        (problem.GetProperty("text").GetString(), problem.GetProperty("rating").GetInt32(), problem.GetProperty("area").GetString(),
            problem.GetProperty("areaLabel").GetString(), problem.GetProperty("platform").GetString(), problem.GetProperty("appVersion").GetString())
            .Should().Be(("Không mở được tệp lớn", 2, "files", "Files", "web", "0.1.0"));
        problem.GetProperty("contactAllowed").GetBoolean().Should().BeTrue();
        (problem.GetProperty("user").GetProperty("id").GetString(), problem.GetProperty("user").GetProperty("userPrincipalName").GetString())
            .Should().Be((lan.Subject, "lan@acme.test"));
        items[1].GetProperty("user").ValueKind.Should().Be(JsonValueKind.Null);
        items[1].GetProperty("platform").GetString().Should().Be("android");
        items[0].GetProperty("rating").ValueKind.Should().Be(JsonValueKind.Null);
        _ = minhId;

        // Filtered by kind, and paged.
        (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/feedback?{range}&kind=PRAISE"), HttpStatusCode.OK)).GetProperty("data").GetProperty("items")
            .EnumerateArray().Select(i => i.GetProperty("text").GetString()).Should().Equal("Gọi rất rõ");
        var first = (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/feedback?{range}&top=2"), HttpStatusCode.OK)).GetProperty("data");
        first.GetProperty("items").GetArrayLength().Should().Be(2);
        var next = first.GetProperty("nextCursor").GetString();
        var second = (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/feedback?{range}&top=2&cursor={Uri.EscapeDataString(next!)}"), HttpStatusCode.OK))
            .GetProperty("data");
        second.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("kind").GetString()).Should().Equal("PROBLEM");
        second.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);
        var wide = $"from={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-100).ToString("O"))}&to={Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"))}";
        FirstCode(await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/feedback?{wide}"), HttpStatusCode.BadRequest)).Should().Be("range_too_large");
        FirstCode(await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/feedback?{range}&cursor=f_nope"), HttpStatusCode.BadRequest)).Should().Be("cursor_invalid");

        // A person sends at most ten an hour.
        for (var i = 0; i < 8; i++)
        {
            await DataAsync(await minhClient.PostAsJsonAsync("/api/v1/me/feedback", Body(FeedbackKind.Suggestion, null, $"ý {i}", "chat", false)));
        }

        (await minhClient.PostAsJsonAsync("/api/v1/me/feedback", Body(FeedbackKind.Suggestion, null, "thêm", "chat", false))).StatusCode
            .Should().Be(HttpStatusCode.TooManyRequests);

        // A policy turns feedback off (Learn feedback-manage: "Allow users to submit feedback", on when not configured): the app is
        // told, so it offers no "Feedback", and the server refuses.
        (await DataAsync(await lanClient.GetAsync("/api/v1/me"))).GetProperty("feedback").GetBoolean().Should().BeTrue();
        (await DataAsync(await lanClient.GetAsync("/api/v1/me"))).GetProperty("readingView").GetBoolean().Should().BeTrue();
        (await DataAsync(await lanClient.GetAsync("/api/v1/me"))).GetProperty("pasteInternetImage").GetBoolean().Should().BeTrue();
        // The same policy also turns off the reading view on messages (T-475, Learn messaging policies "Immersive reader for messages").
        await DataAsync(await stack.Client(stack.BlueId.Token(adminUser), "en").PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Messaging, name = "Global", settings = new { allowUserFeedback = false, allowReadingView = false, allowScheduleSendSuggestions = false, allowPasteInternetImage = false } }));
        (await DataAsync(await lanClient.GetAsync("/api/v1/me"))).GetProperty("feedback").GetBoolean().Should().BeFalse();
        (await DataAsync(await lanClient.GetAsync("/api/v1/me"))).GetProperty("readingView").GetBoolean().Should().BeFalse();
        // And the suggestions to schedule a message (T-488).
        (await DataAsync(await lanClient.GetAsync("/api/v1/me"))).GetProperty("scheduleSendSuggestions").GetBoolean().Should().BeFalse();
        // And pasting images copied from web pages (T-643).
        (await DataAsync(await lanClient.GetAsync("/api/v1/me"))).GetProperty("pasteInternetImage").GetBoolean().Should().BeFalse();
        var off = await lanClient.PostAsJsonAsync("/api/v1/me/feedback", Body(FeedbackKind.Problem, null, "vẫn gửi", "chat", true));
        (off.StatusCode, (await off.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString())
            .Should().Be((HttpStatusCode.Forbidden, "feedback_disabled"));
    }

    [Fact]
    public async Task Audit_lists_team_and_policy_changes_newest_first_with_names_filters_and_pages()
    {
        var tenant = "ac-" + Guid.NewGuid().ToString("N")[..10];
        var adminUser = TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] };
        await DataAsync(await stack.Client(stack.BlueId.Token(adminUser), "en").GetAsync("/api/v1/me"));
        var lan = TestUser.New(tenant, "Lan");
        var lanClient = stack.Client(stack.BlueId.Token(lan), "en");
        await DataAsync(await lanClient.GetAsync("/api/v1/me"));
        var minh = TestUser.New(tenant, "Minh");
        var minhId = (await DataAsync(await stack.Client(stack.BlueId.Token(minh), "en").GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var team = (await DataAsync(await lanClient.PostAsJsonAsync("/api/v1/teams", new { name = "Kho vận", firstChannelName = "Chung", memberIds = new[] { minhId } })))
            .GetProperty("id").GetGuid();
        await DataAsync(await lanClient.PutAsJsonAsync($"/api/v1/teams/{team}/members/{minhId}", new { role = TeamMemberRole.Owner }));

        var admin = Admin(adminUser);
        var from = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(-1).ToString("O"));
        var to = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddHours(1).ToString("O"));
        var items = (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/audit?from={from}&to={to}"), HttpStatusCode.OK))
            .GetProperty("data").GetProperty("items");
        items.EnumerateArray().Select(a => a.GetProperty("action").GetString()).Should().StartWith(["team.member.role", "team.create"]);
        var created = items[1];
        (created.GetProperty("actor").GetProperty("type").GetString(), created.GetProperty("actor").GetProperty("id").GetString(),
            created.GetProperty("actor").GetProperty("displayName").GetString()).Should().Be(("user", lan.Subject, "Lan"));
        (created.GetProperty("target").GetProperty("type").GetString(), created.GetProperty("target").GetProperty("displayName").GetString(),
            created.GetProperty("actionLabel").GetString(), created.GetProperty("result").GetString()).Should().Be(("team", "Kho vận", "Created a team", "SUCCESS"));
        items[0].GetProperty("details").GetProperty("role").GetString().Should().Be("Owner");

        (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/audit?from={from}&to={to}&q=kho"), HttpStatusCode.OK))
            .GetProperty("data").GetProperty("items").GetArrayLength().Should().Be(2, "both name the team");
        (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/audit?from={from}&to={to}&actor={minh.Subject}"), HttpStatusCode.OK))
            .GetProperty("data").GetProperty("items").GetArrayLength().Should().Be(0);
        (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/audit?from={from}&to={to}&action=team.create&target={team}"), HttpStatusCode.OK))
            .GetProperty("data").GetProperty("items").GetArrayLength().Should().Be(1);

        var first = (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/audit?from={from}&to={to}&top=1"), HttpStatusCode.OK)).GetProperty("data");
        var next = first.GetProperty("nextCursor").GetString()!;
        (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/audit?from={from}&to={to}&top=1&cursor={next}"), HttpStatusCode.OK))
            .GetProperty("data").GetProperty("items")[0].GetProperty("action").GetString().Should().Be("team.create");

        // P-CHAT-20: someone BlueChat has never seen has no entries, although the system has.
        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BlueChatDbContext>();
            var tenantId = await db.Tenants.IgnoreQueryFilters().Where(t => db.Teams.IgnoreQueryFilters().Any(x => x.Id == team && x.TenantId == t.Id)).Select(t => t.Id).SingleAsync();
            await scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Audit.AuditWriter>()
                .WriteAsync(new BlueChat.Infrastructure.Audit.AuditEntry("retention.sweep", AuditResult.Success, tenantId, null), CancellationToken.None);
        }

        var stranger = (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/audit?from={from}&to={to}&actor={Guid.NewGuid()}"), HttpStatusCode.OK)).GetProperty("data");
        (stranger.GetProperty("items").GetArrayLength(), stranger.GetProperty("nextCursor").ValueKind).Should().Be((0, JsonValueKind.Null));

        var far = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-100).ToString("O"));
        FirstCode(await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/audit?from={far}&to={to}"), HttpStatusCode.BadRequest)).Should().Be("range_too_large");
        (await EnvelopeAsync(await admin.GetAsync($"/blueadmin/v1/audit?to={to}"), HttpStatusCode.BadRequest)).GetProperty("errors").EnumerateArray()
            .Should().Contain(e => e.GetProperty("code").GetString() == "field_required" && e.GetProperty("field").GetString() == "from");
    }

    [Fact]
    public async Task Settings_change_the_organisation_default_policies_all_or_none_with_etag()
    {
        var tenant = "ac-" + Guid.NewGuid().ToString("N")[..10];
        var adminUser = TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] };
        var adminApi = stack.Client(stack.BlueId.Token(adminUser), "en");
        await DataAsync(await adminApi.GetAsync("/api/v1/me"));
        var admin = Admin(adminUser);

        var got = await admin.GetAsync("/blueadmin/v1/settings");
        var etag = got.Headers.ETag!.Tag;
        var data = (await EnvelopeAsync(got, HttpStatusCode.OK)).GetProperty("data");
        JsonElement Field(JsonElement doc, string key) => doc.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("key").GetString() == key);
        (Field(data, "guestAccess").GetProperty("value").GetBoolean(), Field(data, "guestAccess").GetProperty("editable").GetBoolean()).Should().Be((true, true));
        Field(data, "guestAccess").GetProperty("tags").EnumerateArray().Select(t => t.GetString()).Should().Equal("security");
        // P-CHAT-21: what a change to null is refused for says so.
        (Field(data, "guestAccess").GetProperty("required").GetBoolean(), Field(data, "messageRetentionDays").GetProperty("required").GetBoolean()).Should().Be((true, false));
        Field(data, "recordingExpirationDays").GetProperty("value").GetInt32().Should().Be(120);
        Field(data, "messageRetentionDays").GetProperty("value").ValueKind.Should().Be(JsonValueKind.Null);
        data.GetProperty("etag").GetString().Should().Be(etag);

        HttpRequestMessage Patch(object values, string? ifMatch)
        {
            var request = new HttpRequestMessage(HttpMethod.Patch, "/blueadmin/v1/settings") { Content = JsonContent.Create(new { values }) };
            if (ifMatch is not null)
            {
                request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
            }

            return request;
        }

        var bad = await EnvelopeAsync(await admin.SendAsync(Patch(new { guestAccess = false, recordingExpirationDays = 0, messageRetentionDays = 30, colour = "x" }, etag)),
            HttpStatusCode.BadRequest);
        bad.GetProperty("errors").EnumerateArray().Skip(1).Select(e => (e.GetProperty("field").GetString(), e.GetProperty("code").GetString())).Should().Equal(
            ("recordingExpirationDays", "field_invalid"), ("messageRetentionDays", "field_read_only"), ("colour", "field_unknown"));
        FirstCode(await EnvelopeAsync(await admin.SendAsync(Patch(new { guestAccess = false }, null)), HttpStatusCode.PreconditionFailed)).Should().Be("if_match_required");

        var changed = await admin.SendAsync(Patch(new { guestAccess = false, recordingExpirationDays = 30 }, etag));
        var after = (await EnvelopeAsync(changed, HttpStatusCode.OK)).GetProperty("data");
        (Field(after, "guestAccess").GetProperty("value").GetBoolean(), Field(after, "recordingExpirationDays").GetProperty("value").GetInt32()).Should().Be((false, 30));
        changed.Headers.ETag!.Tag.Should().NotBe(etag);
        FirstCode(await EnvelopeAsync(await admin.SendAsync(Patch(new { guestAccess = true }, etag)), HttpStatusCode.PreconditionFailed)).Should().Be("etag_mismatch");

        // The change is the organisation's default policies, which BlueChat applies.
        var policies = (await DataAsync(await adminApi.GetAsync("/api/v1/admin/policies"))).EnumerateArray().ToList();
        var guest = policies.Single(p => p.GetProperty("type").GetInt32() == (int)PolicyType.Guest);
        (guest.GetProperty("isDefault").GetBoolean(), guest.GetProperty("settings").GetProperty("allowGuestAccess").GetBoolean()).Should().Be((true, false));
        policies.Single(p => p.GetProperty("type").GetInt32() == (int)PolicyType.Meeting).GetProperty("settings").GetProperty("newMeetingRecordingExpirationDays")
            .GetInt32().Should().Be(30);

        (await EnvelopeAsync(await admin.GetAsync("/blueadmin/v1/domains/acme.vn/records"), HttpStatusCode.OK)).GetProperty("data").GetProperty("items")
            .GetArrayLength().Should().Be(0);
        var app = stack.Client(stack.BlueId.Token(new TestUser("blueadmin", tenant, "BlueAdmin") { TokenType = "app", Scopes = "", Roles = ["AdminCenter.Read"] }), "en");
        Field((await EnvelopeAsync(await app.GetAsync("/blueadmin/v1/settings"), HttpStatusCode.OK)).GetProperty("data"), "guestAccess")
            .GetProperty("editable").GetBoolean().Should().BeFalse();
    }

        private static async Task<List<(string, string)>> TeamRolesAsync(HttpClient member, Guid team) =>
        (await DataAsync(await member.GetAsync($"/api/v1/teams/{team}/members"))).EnumerateArray()
            .Select(m => (m.GetProperty("displayName").GetString()!, ((TeamMemberRole)m.GetProperty("role").GetInt32()).ToString())).ToList();
}
