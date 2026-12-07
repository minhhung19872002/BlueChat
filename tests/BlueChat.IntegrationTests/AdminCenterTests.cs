using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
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
        action.GetProperty("title").GetString().Should().Be("1 nhóm không có chủ sở hữu");

        var health = (await EnvelopeAsync(await Admin(ann).GetAsync("/blueadmin/v1/health"), HttpStatusCode.OK)).GetProperty("data");
        health.GetProperty("components").EnumerateArray().Select(c => c.GetProperty("key").GetString()).Should().Equal("messaging", "calls", "recording");
        health.GetProperty("components")[0].GetProperty("status").GetString().Should().Be("OPERATIONAL");
        var links = (await EnvelopeAsync(await Admin(ann).GetAsync("/blueadmin/v1/links"), HttpStatusCode.OK)).GetProperty("data").GetProperty("items");
        links[0].GetProperty("key").GetString().Should().Be("admin_center");
        links[0].GetProperty("url").GetString().Should().EndWith("/admin");
    }
}
