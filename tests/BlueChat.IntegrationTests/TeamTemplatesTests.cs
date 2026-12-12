using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.IntegrationTests;

/// <summary>Team templates (T-051): BlueChat's own templates, the tenant's templates kept by admins, and teams made from them.</summary>
[Collection(StackCollection.Name)]
public sealed class TeamTemplatesTests(StackFixture stack)
{
    [Fact]
    public async Task Built_in_templates_speak_the_callers_language_and_make_their_channels()
    {
        var tenant = "tt-" + Guid.NewGuid().ToString("N")[..10];
        var person = TestUser.New(tenant, "Lan");
        using var vi = stack.Client(stack.BlueId.Token(person), "vi");
        using var en = stack.Client(stack.BlueId.Token(person), "en");
        var viTemplates = (await StackFixture.DataAsync(await vi.GetAsync("/api/v1/teams/templates"))).EnumerateArray().ToList();
        var enTemplates = (await StackFixture.DataAsync(await en.GetAsync("/api/v1/teams/templates"))).EnumerateArray().ToList();
        viTemplates.Should().HaveCount(4).And.OnlyContain(item => item.GetProperty("builtIn").GetBoolean());
        viTemplates[0].GetProperty("name").GetString().Should().Be("Dự án");
        enTemplates[0].GetProperty("name").GetString().Should().Be("Project");

        // Every built-in channel name passes the channel rules, in every language.
        foreach (var template in viTemplates.Concat(enTemplates))
        {
            template.GetProperty("channels").EnumerateArray().Select(channel => channel.GetProperty("name").GetString())
                .Should().OnlyContain(name => BlueChat.Application.Features.Teams.ChannelNames.IsValid(name));
        }

        var team = await StackFixture.DataAsync(await vi.PostAsJsonAsync("/api/v1/teams", new
        {
            name = "Ra mắt", firstChannelName = "Chung", templateId = viTemplates[0].GetProperty("id").GetGuid(),
        }));
        team.GetProperty("channels").EnumerateArray().Select(channel => channel.GetProperty("name").GetString())
            .Should().Equal("Chung", "Kế hoạch", "Quyết định", "Rủi ro");
        team.GetProperty("channels")[1].GetProperty("description").GetString().Should().Be("Mốc thời gian và phân công.");
        await Expect(await vi.PostAsJsonAsync("/api/v1/teams", new { name = "Sai", firstChannelName = "Chung", templateId = Guid.NewGuid() }),
            HttpStatusCode.NotFound, "team_template_not_found");
    }

    [Fact]
    public async Task Admins_keep_the_tenants_templates_and_everyone_makes_teams_from_them()
    {
        var tenant = "tt-" + Guid.NewGuid().ToString("N")[..10];
        var admin = await ClientAsync(tenant, "Admin", StackFixture.BootstrapAdmin);
        var member = await ClientAsync(tenant, "Member", null);
        var body = new
        {
            name = "Phòng khám", description = "Cho từng cơ sở", visibility = (int)TeamVisibility.Public,
            settings = new { membersCanCreateUpdateChannels = false, membersCanDeleteRestoreChannels = false, membersCanCreatePrivateChannels = true, membersCanManageTags = true },
            channels = new[] { new { name = "Lịch hẹn", description = (string?)"Đặt và đổi lịch" }, new { name = "Vật tư", description = (string?)null } },
        };
        await Expect(await member.PostAsJsonAsync("/api/v1/admin/team-templates", body), HttpStatusCode.Forbidden, "forbidden");
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/team-templates", body with { }), HttpStatusCode.OK, null);
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/team-templates", new
        {
            name = "Quá nhiều", visibility = 1, channels = Enumerable.Range(1, 16).Select(index => new { name = $"Kênh {index}" }).ToArray(),
        }), HttpStatusCode.BadRequest, "validation_failed");
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/team-templates", new
        {
            name = "Trùng", visibility = 1, channels = new[] { new { name = "Kho" }, new { name = "KHO" } },
        }), HttpStatusCode.BadRequest, "validation_failed");
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/team-templates", new { name = "Toàn bộ", visibility = 2, channels = Array.Empty<object>() }),
            HttpStatusCode.BadRequest, "validation_failed");

        // A member sees the tenant's template after BlueChat's own and makes a team from it: its settings and channels.
        var own = (await StackFixture.DataAsync(await member.GetAsync("/api/v1/teams/templates"))).EnumerateArray().Single(item => !item.GetProperty("builtIn").GetBoolean());
        var id = own.GetProperty("id").GetGuid();
        var team = await StackFixture.DataAsync(await member.PostAsJsonAsync("/api/v1/teams", new
        {
            name = "Cơ sở 2", visibility = (int)TeamVisibility.Public, firstChannelName = "lịch hẹn", templateId = id,
        }));
        team.GetProperty("channels").EnumerateArray().Select(channel => channel.GetProperty("name").GetString()).Should().Equal("lịch hẹn", "Vật tư");
        team.GetProperty("settings").GetProperty("membersCanCreateUpdateChannels").GetBoolean().Should().BeFalse();

        // From an existing team: its standard channels (not the first, not private ones) and settings.
        var source = team.GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await member.PostAsJsonAsync($"/api/v1/teams/{source}/channels", new { name = "Riêng", type = (int)ChannelType.Private }));
        var copied = await StackFixture.DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/team-templates/from-team/{source}", new { name = "Bản sao" }));
        copied.GetProperty("channels").EnumerateArray().Select(channel => channel.GetProperty("name").GetString()).Should().Equal("Vật tư");
        copied.GetProperty("visibility").GetInt32().Should().Be((int)TeamVisibility.Public);
        copied.GetProperty("settings").GetProperty("membersCanCreateUpdateChannels").GetBoolean().Should().BeFalse();

        // Changing and deleting; other tenants never see them; every change is audited.
        (await StackFixture.DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/team-templates/{id}", body with { name = "Phòng khám mới" })))
            .GetProperty("name").GetString().Should().Be("Phòng khám mới");
        var stranger = await ClientAsync("tt-" + Guid.NewGuid().ToString("N")[..10], "Stranger", null);
        (await StackFixture.DataAsync(await stranger.GetAsync("/api/v1/teams/templates"))).EnumerateArray().Should().OnlyContain(item => item.GetProperty("builtIn").GetBoolean());
        await Expect(await stranger.PostAsJsonAsync("/api/v1/teams", new { name = "Lén", firstChannelName = "Chung", templateId = id }),
            HttpStatusCode.NotFound, "team_template_not_found");
        await StackFixture.DataAsync(await admin.DeleteAsync($"/api/v1/admin/team-templates/{id}"));
        await Expect(await member.PostAsJsonAsync("/api/v1/teams", new { name = "Muộn", firstChannelName = "Chung", templateId = id }),
            HttpStatusCode.NotFound, "team_template_not_found");
        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.AuditLogs.AsNoTracking().Where(row => row.EntityId == id.ToString()).OrderBy(row => row.Id).Select(row => row.Action).ToListAsync())
                .Should().Equal("team_template.create", "team_template.update", "team_template.delete");
        }
    }

    [Fact]
    public async Task A_teams_policy_hides_templates_from_its_people()
    {
        var tenant = "tt-" + Guid.NewGuid().ToString("N")[..10];
        var admin = await ClientAsync(tenant, "Admin", StackFixture.BootstrapAdmin);
        var member = await ClientAsync(tenant, "Member", null);
        var other = await ClientAsync(tenant, "Other", null);
        var memberId = (await StackFixture.DataAsync(await member.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var own = (await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/team-templates",
            new { name = "Cửa hàng", visibility = 1, channels = new[] { new { name = "Đơn hàng" } } }))).GetProperty("id").GetGuid();
        var builtIn = (await StackFixture.DataAsync(await member.GetAsync("/api/v1/teams/templates")))[0].GetProperty("id").GetGuid();

        // Each id at most once; the default policy says nothing, so a new template shows.
        await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.Teams, name = "Global", settings = new { } }));
        await Expect(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Teams, name = "Twice", settings = new { hiddenTeamTemplates = new[] { own, own } } }), HttpStatusCode.BadRequest, "policy_settings_invalid");
        var policy = (await StackFixture.DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Teams, name = "Shops", settings = new { hiddenTeamTemplates = new[] { builtIn } } }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{policy}/assignments", new { userIds = new[] { memberId } }));

        var seen = (await StackFixture.DataAsync(await member.GetAsync("/api/v1/teams/templates"))).EnumerateArray().Select(item => item.GetProperty("id").GetGuid()).ToList();
        seen.Should().Contain(own).And.NotContain(builtIn);
        (await StackFixture.DataAsync(await other.GetAsync("/api/v1/teams/templates"))).EnumerateArray().Select(item => item.GetProperty("id").GetGuid())
            .Should().Contain(builtIn);
        await Expect(await member.PostAsJsonAsync("/api/v1/teams", new { name = "Lén", firstChannelName = "Chung", templateId = builtIn }),
            HttpStatusCode.Forbidden, "team_template_hidden");
        await Expect(await member.PostAsJsonAsync("/api/v1/teams", new { name = "Được", firstChannelName = "Chung", templateId = own }), HttpStatusCode.OK, null);

        // Every template for those who keep them or their policies; nobody else.
        (await StackFixture.DataAsync(await admin.GetAsync("/api/v1/teams/templates?all=true"))).EnumerateArray().Select(item => item.GetProperty("id").GetGuid())
            .Should().Contain([own, builtIn]);
        await Expect(await member.GetAsync("/api/v1/teams/templates?all=true"), HttpStatusCode.Forbidden, "forbidden");
    }

    private async Task<HttpClient> ClientAsync(string tenant, string name, string? email)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)), "vi");
        await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return client;
    }

    private static async Task Expect(HttpResponseMessage response, HttpStatusCode status, string? code)
    {
        response.StatusCode.Should().Be(status, await response.Content.ReadAsStringAsync());
        if (code is not null)
        {
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
        }
    }
}
