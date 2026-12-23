using System.Net;
using System.Net.Http.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Admins see how each team was used and download it (T-905; Microsoft Learn "team usage" report, read 2026-12-22).</summary>
[Collection(StackCollection.Name)]
public sealed class TeamUsageReportTests(StackFixture stack)
{
    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return (client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task Each_team_is_listed_with_its_activity_private_channels_too_and_apps_left_out()
    {
        var tenant = "tuse-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var guest = await PersonAsync(tenant, "Gus");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "=Kho", firstChannelName = "Chung", memberIds = new[] { ben.Id, guest.Id } }));
        var teamId = team.GetProperty("id").GetGuid();
        var general = $"/api/v1/teams/{teamId}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}";
        var hidden = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Riêng", type = 1, memberIds = Array.Empty<Guid>() })))
            .GetProperty("id").GetGuid();
        await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Quiet", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() }));

        var post = (await DataAsync(await ann.Client.PostAsJsonAsync($"{general}/posts", new
        {
            clientMessageId = Guid.NewGuid(), text = "x", html = $"""<p><span data-type="mention" data-id="{ben.Id}">@Ben</span> stock</p>""",
        }))).GetProperty("postId").GetGuid();
        var reply = (await DataAsync(await guest.Client.PostAsJsonAsync($"{general}/posts/{post}/replies", new { clientMessageId = Guid.NewGuid(), text = "done" })))
            .GetProperty("id").GetGuid();
        await DataAsync(await ben.Client.PutAsJsonAsync($"{general}/posts/{post}/messages/{reply}/reactions", new { emoji = "👍", present = true }));
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{hidden}/posts", new { clientMessageId = Guid.NewGuid(), text = "private" }));
        var old = (await DataAsync(await ann.Client.PostAsJsonAsync($"{general}/posts", new { clientMessageId = Guid.NewGuid(), text = "long ago" }))).GetProperty("postId").GetGuid();
        var byApp = (await DataAsync(await ann.Client.PostAsJsonAsync($"{general}/posts", new { clientMessageId = Guid.NewGuid(), text = "robot" }))).GetProperty("postId").GetGuid();
        var tenantId = (await DataAsync(await admin.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var before = DateTimeOffset.UtcNow.AddDays(-100);
            await db.Messages.Where(m => m.ConversationId == old).ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, before));
            await db.Messages.Where(m => m.ConversationId == byApp).ExecuteUpdateAsync(s => s.SetProperty(m => m.Via, "Robot"));
            await db.Messages.Where(m => m.Id == reply).ExecuteUpdateAsync(s => s.SetProperty(m => m.Importance, MessageImportance.Urgent));
            await db.TeamMembers.Where(m => m.TeamId == teamId && m.UserId == guest.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, TeamMemberRole.Guest));
        }

        (await ann.Client.GetAsync("/api/v1/admin/reports/team-usage")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var report = await DataAsync(await admin.Client.GetAsync("/api/v1/admin/reports/team-usage?days=7"));
        report.GetProperty("activeTeams").GetInt32().Should().Be(1);
        var rows = report.GetProperty("teams").EnumerateArray().ToList();
        rows.Select(r => r.GetProperty("name").GetString()).Should().Equal("=Kho", "Quiet");
        int N(string name) => rows[0].GetProperty(name).GetInt32();
        (N("activeUsers"), N("activeGuests"), N("activeExternal"), N("activeChannels"), N("activeSharedChannels")).Should().Be((2, 1, 0, 2, 0));
        (N("posts"), N("replies"), N("mentions"), N("reactions"), N("urgentMessages")).Should().Be((2, 1, 1, 1, 1), "neither the old post nor the app's counts");
        rows[1].GetProperty("lastActivity").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);

        // The trend (T-929): every day of the period, today last.
        var trend = report.GetProperty("trend").EnumerateArray().ToList();
        trend.Should().HaveCount(7);
        trend.Sum(d => d.GetProperty("posts").GetInt32()).Should().Be(2);
        trend.Sum(d => d.GetProperty("replies").GetInt32()).Should().Be(1);
        trend.Sum(d => d.GetProperty("reactions").GetInt32()).Should().Be(1);
        trend.Max(d => d.GetProperty("activePeople").GetInt32()).Should().BeInRange(1, 3);
        trend.Max(d => d.GetProperty("activeTeams").GetInt32()).Should().Be(1);

        // One team's own days (T-933): the used team has them, the quiet one has none, another organisation's team is not found.
        async Task<List<System.Text.Json.JsonElement>> OwnAsync(int row) =>
            (await DataAsync(await admin.Client.GetAsync($"/api/v1/admin/reports/team-usage/{rows[row].GetProperty("teamId").GetGuid()}/trend?days=7"))).EnumerateArray().ToList();
        var own = await OwnAsync(0);
        own.Should().HaveCount(7);
        own.Sum(d => d.GetProperty("posts").GetInt32()).Should().Be(2);
        own.Sum(d => d.GetProperty("replies").GetInt32()).Should().Be(1);
        var quiet = await OwnAsync(1);
        quiet.Should().HaveCount(7).And.OnlyContain(d => d.GetProperty("posts").GetInt32() == 0 && d.GetProperty("activePeople").GetInt32() == 0);
        var stranger = await PersonAsync("tuse-" + Guid.NewGuid().ToString("N")[..10], "Other", ["Chat.Admin"]);
        (await stranger.Client.GetAsync($"/api/v1/admin/reports/team-usage/{teamId}/trend?days=7")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ann.Client.GetAsync($"/api/v1/admin/reports/team-usage/{teamId}/trend?days=7")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var longer = await DataAsync(await admin.Client.GetAsync("/api/v1/admin/reports/team-usage?days=180"));
        longer.GetProperty("teams")[0].GetProperty("posts").GetInt32().Should().Be(3);
        longer.GetProperty("trend").EnumerateArray().Should().HaveCount(180).And.Contain(d => d.GetProperty("posts").GetInt32() == 1 && d.GetProperty("activePeople").GetInt32() == 1);
        (await admin.Client.GetAsync("/api/v1/admin/reports/team-usage?days=14")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var csv = await (await admin.Client.GetAsync("/api/v1/admin/reports/team-usage/export?days=7")).Content.ReadAsStringAsync();
        csv.Should().Contain("Team ID,Team,Privacy,").And.Contain($"{teamId},'=Kho,Private,2,1,0,2,0,0,2,1,1,1,1,").And.Contain(",Quiet,");
    }
}
