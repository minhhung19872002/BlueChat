using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.TestSupport;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Admins see who used BlueChat and how, and download it (T-241, docs/00 D54).</summary>
[Collection(StackCollection.Name)]
public sealed class UsageReportTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task The_report_counts_chat_and_channel_messages_calls_meetings_and_minutes_per_person()
    {
        var tenant = "use-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "=Bob");
        var idle = await PersonAsync(tenant, "Idle");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo("node-use", "wss://node-use.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
                new Dictionary<Guid, int>());
        }

        var start = DateTimeOffset.UtcNow.AddMinutes(-1);
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        foreach (var text in new[] { "one", "two" })
        {
            await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text, importance = 0 }));
        }

        var team = await DataAsync(await bob.Client.PostAsJsonAsync("/api/v1/teams", new { name = "T", firstChannelName = "General", memberIds = new[] { ann.Id } }));
        var channel = $"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}";
        var post = await DataAsync(await bob.Client.PostAsJsonAsync($"{channel}/posts", new { clientMessageId = Guid.NewGuid(), text = "post" }));
        await DataAsync(await bob.Client.PostAsJsonAsync($"{channel}/posts/{post.GetProperty("postId").GetGuid()}/replies", new { clientMessageId = Guid.NewGuid(), text = "reply" }));

        // Ann organises a meeting; both join its room; the node saw Bob in it for 12 minutes.
        var meeting = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Sync", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = bob.Id, required = true } },
        }))).GetProperty("meeting");
        var callId = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{meeting.GetProperty("conversationId").GetGuid()}/calls", new { video = true })))
            .GetProperty("id").GetGuid();
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var tenantId = (await DataAsync(await admin.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.CallAttendance.Add(new CallAttendance { CallId = callId, UserId = bob.Id, JoinedAt = DateTimeOffset.UtcNow.AddMinutes(-0.5),
                LeftAt = DateTimeOffset.UtcNow.AddMinutes(11.5) });
            await db.SaveChangesAsync();
        }

        // Device usage: Ann in the Windows app and a phone browser, Bob in a browser; a heartbeat while idle does not count.
        await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/presence/heartbeat", new { deviceId = "desk", active = true, platform = "windows" }));
        await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/presence/heartbeat", new { deviceId = "desk", active = true, platform = "windows" }));
        await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/presence/heartbeat", new { deviceId = "phone", active = true, platform = "android" }));
        await DataAsync(await bob.Client.PostAsJsonAsync("/api/v1/presence/heartbeat", new { deviceId = "web", active = true, platform = "web" }));
        await DataAsync(await idle.Client.PostAsJsonAsync("/api/v1/presence/heartbeat", new { deviceId = "web", active = false, platform = "ios" }));
        (await bob.Client.PostAsJsonAsync("/api/v1/presence/heartbeat", new { deviceId = "web", active = true, platform = "amiga" })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

        var period = $"from={Uri.EscapeDataString(start.ToString("O"))}&to={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(30).ToString("O"))}";
        (await ann.Client.GetAsync($"/api/v1/admin/reports/usage?{period}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var report = await DataAsync(await admin.Client.GetAsync($"/api/v1/admin/reports/usage?{period}"));
        JsonElement Row(Guid id) => report.GetProperty("people").EnumerateArray().Single(r => r.GetProperty("userId").GetGuid() == id);
        var a = Row(ann.Id);
        (a.GetProperty("chatMessages").GetInt32(), a.GetProperty("channelMessages").GetInt32(), a.GetProperty("callsJoined").GetInt32(),
            a.GetProperty("meetingsOrganized").GetInt32(), a.GetProperty("meetingsAttended").GetInt32()).Should().Be((2, 0, 1, 1, 1));
        var b = Row(bob.Id);
        (b.GetProperty("chatMessages").GetInt32(), b.GetProperty("channelMessages").GetInt32(), b.GetProperty("meetingsAttended").GetInt32(),
            b.GetProperty("callMinutes").GetInt32()).Should().Be((0, 2, 1, 12));
        Row(idle.Id).GetProperty("lastActivity").ValueKind.Should().Be(JsonValueKind.Null, "people who did nothing are listed too");
        report.GetProperty("activeUsers").GetInt32().Should().Be(2);
        a.GetProperty("platforms").EnumerateArray().Select(p => p.GetString()).Should().Equal("windows", "android");
        b.GetProperty("platforms").EnumerateArray().Select(p => p.GetString()).Should().Equal("web");
        Row(idle.Id).GetProperty("platforms").GetArrayLength().Should().Be(0);
        var platforms = report.GetProperty("platformUsers");
        (platforms.GetProperty("windows").GetInt32(), platforms.GetProperty("web").GetInt32(), platforms.GetProperty("android").GetInt32(),
            platforms.GetProperty("ios").GetInt32()).Should().Be((1, 1, 1, 0));

        var bytes = await (await admin.Client.GetAsync($"/api/v1/admin/reports/usage/export?{period}")).Content.ReadAsByteArrayAsync();
        bytes.Take(3).Should().Equal(new byte[] { 0xEF, 0xBB, 0xBF }, "spreadsheets read UTF-8 with its BOM");
        var csv = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        csv.Should().StartWith("Name,Email,Last activity").And.Contain(",Call minutes,Windows,Web,Android,iOS\r\n").And.Contain(",Yes,,Yes,\r\n")
            .And.Contain("'=Bob", "a name starting with = stays text").And.Contain("Idle,");
        (await admin.Client.GetAsync("/api/v1/admin/reports/usage?from=2026-01-01T00:00:00Z&to=2026-12-01T00:00:00Z")).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "at most 93 days");
    }
}
