using System.Net;
using System.Net.Http.Json;
using BlueChat.Application.Features.Admin;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.TestSupport;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Building data: admins upload their networks and buildings, call quality reads by building (T-242, docs/00 D53).</summary>
[Collection(StackCollection.Name)]
public sealed class BuildingDataTests(StackFixture stack)
{
    // Microsoft Learn's sample row (cqd-upload-tenant-building-data), then a TAB separated one and one with no PublicIP or VPN column.
    private const string File = "192.168.1.0,USA/Seattle/SEATTLE-SEA-1,26,SEATTLE-SEA-1,Contoso,IT Termination,Engineering,Seattle,98001,US,WA,MSUS,1,0,0,203.0.113.1\r\n"
        + "10.20.0.0\tHN/HQ/Floor-3\t25\tHanoi HQ\t\t\t\tHanoi\t\tVN\t\tAPAC\t1\t0\t0\t\n"
        + "10.20.0.128,HN/HQ/Lab,25,Hanoi Lab,,,,Hanoi,,VN,,APAC,1,0\n";

    [Theory]
    [InlineData("203.0.113.77", "203.0.113.0/24")]
    [InlineData("::ffff:203.0.113.77", "203.0.113.0/24")]
    [InlineData("2001:db8:12:3456::9", "2001:db8:12::/48")]
    public void A_report_keeps_the_range_of_its_address_and_not_the_address(string address, string range) =>
        BlueChat.Application.Features.Calls.NetworkRanges.Of(IPAddress.Parse(address)).Should().Be(range);

    [Fact]
    public void A_file_is_read_without_a_header_and_overlaps_or_bad_lines_are_named_by_line()
    {
        var (networks, problems) = BuildingData.Parse(File);
        problems.Should().BeEmpty();
        networks.Select(n => (n.Site.NetworkIp, n.Site.NetworkRange, n.Site.BuildingName, n.Site.InsideCorp, n.Site.PublicIp)).Should().Equal(
            ("192.168.1.0", 26, "SEATTLE-SEA-1", true, "203.0.113.1"), ("10.20.0.0", 25, "Hanoi HQ", true, null), ("10.20.0.128", 25, "Hanoi Lab", true, null));

        var sites = networks.Select(n => n.Site).ToList();
        BuildingData.Match(sites, IPAddress.Parse("10.20.0.200")).Should().Be("Hanoi Lab");
        BuildingData.Match(sites, IPAddress.Parse("10.20.0.5")).Should().Be("Hanoi HQ");
        BuildingData.Match(sites, IPAddress.Parse("::ffff:192.168.1.63")).Should().Be("SEATTLE-SEA-1");
        BuildingData.Match(sites, IPAddress.Parse("192.168.1.64")).Should().BeNull("a /26 ends at .63");
        BuildingData.Match(sites, IPAddress.Parse("203.0.113.1")).Should().Be("SEATTLE-SEA-1", "the egress address names its building");

        var bad = "10.1.0.0,a,22,A,,,,,,,,,1,0\n"
            + "10.1.2.0,b,24,B,,,,,,,,,1,0\n" // inside 10.1.0.0/22
            + "10.9.0.1,c,24,C,,,,,,,,,1,0\n" // not the network's first address
            + "not-an-ip,d,24,D,,,,,,,,,1,0\n"
            + "10.8.0.0,e,24,E,,,,,,,,,yes,0\n"
            + "10.7.0.0,f,24\n";
        BuildingData.Parse(bad).Problems.Select(p => (p.Line, p.Problem, p.OtherLine)).Should().Equal(
            (2, "overlap", (int?)1), (3, "range", null), (4, "address", null), (5, "flag", null), (6, "columns", null));
    }

    [Fact]
    public async Task Admins_upload_building_data_and_call_quality_reads_by_building()
    {
        var tenant = "bd-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tenant, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var bobUser = TestUser.New(tenant, "Bob");
        var bob = stack.Client(stack.BlueId.Token(bobUser), "en");
        var bobId = (await DataAsync(await bob.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        await DataAsync(await admin.GetAsync("/api/v1/me"));

        (await ann.PutAsJsonAsync("/api/v1/admin/reports/building-data", new { content = File })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var rejected = await DataAsync(await admin.PutAsJsonAsync("/api/v1/admin/reports/building-data",
            new { content = File + "10.20.0.0,dup,26,Dup,,,,,,,,,1,0\n" }));
        (rejected.GetProperty("networks").GetInt32(), rejected.GetProperty("problems")[0].GetProperty("problem").GetString()).Should().Be((0, "overlap"));
        (await DataAsync(await admin.GetAsync("/api/v1/admin/reports/building-data"))).GetArrayLength().Should().Be(0, "a file with problems stores nothing");

        var stored = await DataAsync(await admin.PutAsJsonAsync("/api/v1/admin/reports/building-data", new { content = File }));
        stored.GetProperty("networks").GetInt32().Should().Be(3);
        (await DataAsync(await admin.GetAsync("/api/v1/admin/reports/building-data"))).EnumerateArray().Select(s => s.GetProperty("buildingName").GetString())
            .Should().Equal("Hanoi HQ", "Hanoi Lab", "SEATTLE-SEA-1");

        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-bd");

        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bobId }))).GetProperty("id").GetGuid();
        var callId = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await ann.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await bob.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        // Ann in the lab (poor), Bob at home (good). The address is the one the API sees (here from a forwarding proxy's header).
        var now = DateTimeOffset.UtcNow.AddMinutes(-3);
        async Task ReportAsync(HttpClient client, string address, double rtt)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/calls/{callId}/quality")
            {
                Content = JsonContent.Create(new { from = now, to = now.AddMinutes(1), audioPackets = 3000, rttMsAvg = rtt, lossUpAvg = 0.0, lossDownAvg = 0.0, jitterMsAvg = 5.0 }),
            };
            message.Headers.Add("X-Forwarded-For", address);
            (await client.SendAsync(message)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        await ReportAsync(ann, "10.20.0.130", 700);
        await ReportAsync(bob, "198.51.100.7", 40);

        var period = $"from={Uri.EscapeDataString(now.AddHours(-1).ToString("O"))}&to={Uri.EscapeDataString(now.AddHours(1).ToString("O"))}";
        var summary = await DataAsync(await admin.GetAsync($"/api/v1/admin/reports/call-quality?{period}"));
        summary.GetProperty("byBuilding").EnumerateArray()
            .Select(b => (b.GetProperty("building").GetString(), b.GetProperty("reports").GetInt32(), b.GetProperty("poor").GetInt32()))
            .Should().Equal(("Hanoi Lab", 1, 1), (null, 1, 0));
    }
}
