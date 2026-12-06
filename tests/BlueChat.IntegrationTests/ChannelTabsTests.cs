using System.Net;
using System.Net.Http.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.IntegrationTests;

/// <summary>Website tabs of channels (T-085, docs/00 D31).</summary>
[Collection(StackCollection.Name)]
public sealed class ChannelTabsTests(StackFixture stack)
{
    [Fact]
    public async Task Tabs_take_https_sites_the_policy_allows_and_follow_the_teams_rights()
    {
        var tenant = "tb-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var outsider = await PersonAsync(tenant, "Out");
        var team = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Web", firstChannelName = "Chung", memberIds = new[] { ben.Id } }));
        var tabs = $"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}/tabs";

        (await ben.Client.PostAsJsonAsync(tabs, new { name = "Lạ", url = "http://example.com" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ben.Client.PostAsJsonAsync(tabs, new { name = "Lạ", url = "javascript:alert(1)" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ben.Client.PostAsJsonAsync(tabs, new { name = "Lạ", url = "https://user:pw@example.com" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var docs = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync(tabs, new { name = "Tài liệu", url = "https://docs.example.com/guide" }));
        (await StackFixture.DataAsync(await ann.Client.GetAsync(tabs))).EnumerateArray().Single().GetProperty("url").GetString().Should().Be("https://docs.example.com/guide");
        (await outsider.Client.GetAsync(tabs)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        // Renamed (T-085): the address stays; an empty name is refused, someone outside cannot.
        var docsTab = $"{tabs}/{docs.GetProperty("id").GetGuid()}";
        (await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync(docsTab, new { name = " Hướng dẫn " }))).GetProperty("name").GetString().Should().Be("Hướng dẫn");
        (await ben.Client.PutAsJsonAsync(docsTab, new { name = "  " })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await outsider.Client.PutAsJsonAsync(docsTab, new { name = "X" })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StackFixture.DataAsync(await ann.Client.GetAsync(tabs))).EnumerateArray().Single().GetProperty("url").GetString().Should().Be("https://docs.example.com/guide");

        // Owners can stop members changing tabs; the policy can limit the sites.
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/teams/{team.GetProperty("id").GetGuid()}/settings",
            new { membersCanCreateUpdateChannels = true, membersCanDeleteRestoreChannels = true, membersCanManageTabs = false }));
        (await ben.Client.DeleteAsync($"{tabs}/{docs.GetProperty("id").GetGuid()}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ben.Client.PutAsJsonAsync(docsTab, new { name = "Y" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await SetPolicyAsync(ann.Id, """{"websiteTabDomains":["bluechat.test"]}""");
        (await ann.Client.PostAsJsonAsync(tabs, new { name = "Ngoài", url = "https://example.org" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync(tabs, new { name = "Nội bộ", url = "https://wiki.bluechat.test/" }));
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"{tabs}/{docs.GetProperty("id").GetGuid()}"));
        (await StackFixture.DataAsync(await ben.Client.GetAsync(tabs))).EnumerateArray().Select(tab => tab.GetProperty("name").GetString()).Should().Equal("Nội bộ");
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        return new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private async Task SetPolicyAsync(Guid userId, string settings)
    {
        Guid tenantId;
        var (lookup, read) = stack.Db();
        await using (lookup)
        {
            tenantId = await read.Users.IgnoreQueryFilters().Where(user => user.Id == userId).Select(user => user.TenantId).SingleAsync();
        }

        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.Policies.Add(new Policy { Type = PolicyType.Teams, Name = "Global", IsDefault = true, Settings = settings });
            await db.SaveChangesAsync();
        }
    }
}
