using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.TestSupport;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Browsers report their call quality each minute; admins see it classified (T-242, docs/00 D53).</summary>
[Collection(StackCollection.Name)]
public sealed class CallQualityTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static object Minute(DateTimeOffset at, int packets, double rtt, double loss, double jitter, string connection, string? network = null) => new
    {
        from = at, to = at.AddMinutes(1), audioPackets = packets, rttMsAvg = rtt, rttMsMax = rtt * 1.5, lossUpAvg = loss / 2, lossDownAvg = loss,
        jitterMsAvg = jitter, connection, network,
    };

    [Fact]
    public async Task People_who_were_in_a_call_rate_it_and_admins_read_the_ratings_unless_the_policy_turns_surveys_off()
    {
        // T-803: "Rate My Call" (Microsoft Learn "Use CQD to manage call and meeting quality in Microsoft Teams"); ReceiveSurveysMode.
        var tenant = "rmc-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cat = await PersonAsync(tenant, "Cat");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-rmc");
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var callId = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        (await cat.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/rating", new { rating = 5 })).StatusCode.Should().Be(HttpStatusCode.NotFound, "Cat was not in it");
        (await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/rating", new { rating = 3 })).StatusCode.Should().Be(HttpStatusCode.BadRequest, "thumbs up or down");
        (await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/rating", new { rating = 5 })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/rating", new { rating = 5 })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/rating", new { rating = 1, comment = "  Ann kept cutting out.  " }))
            .StatusCode.Should().Be(HttpStatusCode.OK, "a second answer replaces the first");

        var now = DateTimeOffset.UtcNow;
        var period = $"from={Uri.EscapeDataString(now.AddHours(-1).ToString("O"))}&to={Uri.EscapeDataString(now.AddHours(1).ToString("O"))}";
        var ratings = (await DataAsync(await admin.Client.GetAsync($"/api/v1/admin/reports/call-quality?{period}"))).GetProperty("ratings");
        (ratings.GetProperty("rated").GetInt32(), ratings.GetProperty("poor").GetInt32(), ratings.GetProperty("poorShare").GetDouble()).Should().Be((2, 1, 0.5));
        var comment = ratings.GetProperty("comments").EnumerateArray().Single();
        (comment.GetProperty("displayName").GetString(), comment.GetProperty("rating").GetInt32(), comment.GetProperty("comment").GetString())
            .Should().Be(("Bob", 1, "Ann kept cutting out."));

        // ReceiveSurveysMode: EnabledUserOverride lets Bob opt out in Settings; Disabled turns the survey off for everyone with the policy.
        var before = await DataAsync(await bob.Client.GetAsync("/api/v1/me"));
        before.GetProperty("callSurveys").GetString().Should().Be("Enabled");
        before.GetProperty("recordingAudioNotification").GetBoolean().Should().BeFalse("RecordingAndTranscriptionAudioNotification is Disabled by default (T-806)");
        var policy = (await DataAsync(await admin.Client.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Calling, name = "Global", settings = new { receiveSurveysMode = "EnabledUserOverride" } }))).GetProperty("id").GetGuid();
        (await DataAsync(await bob.Client.GetAsync("/api/v1/me"))).GetProperty("callSurveys").GetString().Should().Be("EnabledUserOverride");
        await DataAsync(await bob.Client.PutAsJsonAsync("/api/v1/me/settings", new { callSurveys = false }));
        (await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/rating", new { rating = 5 })).StatusCode.Should().Be(HttpStatusCode.Forbidden, "opted out");
        (await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/rating", new { rating = 1 })).StatusCode.Should().Be(HttpStatusCode.OK);
        await DataAsync(await admin.Client.PutAsJsonAsync($"/api/v1/admin/policies/{policy}",
            new { type = (int)PolicyType.Calling, name = "Global", settings = new { receiveSurveysMode = "Disabled", recordingAndTranscriptionAudioNotification = "Enabled" } }));
        (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("recordingAudioNotification").GetBoolean().Should().BeTrue();
        var off = await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/rating", new { rating = 5 });
        off.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await off.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("call_survey_off");
    }

    [Fact]
    public async Task People_in_a_call_report_minutes_that_admins_see_classified_by_Microsofts_thresholds()
    {
        var tenant = "cq-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-cq");

        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var callId = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();

        // Bob has not joined: no report from him.
        var now = DateTimeOffset.UtcNow.AddMinutes(-5);
        (await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/quality", Minute(now, 3000, 40, 0, 5, "udp"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        await DataAsync(await bob.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        // Good, poor by round trip, poor by loss, poor by jitter, and a quiet minute (too few packets to judge).
        foreach (var minute in new[]
                 {
                     Minute(now, 3000, 40, 0.01, 5, "udp", "wifi"), Minute(now.AddMinutes(1), 3000, 650, 0.01, 5, "relay", "wifi"),
                     Minute(now.AddMinutes(2), 3000, 40, 0.2, 5, "tcp", "wired"),
                     Minute(now.AddMinutes(3), 3000, 40, 0.01, 45, "udp"), Minute(now.AddMinutes(4), 200, 900, 0.5, 90, "udp"),
                 })
        {
            (await bob.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/quality", minute)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/quality", new { from = now, to = now.AddMinutes(1), audioPackets = 3000, lossUpAvg = 1.5 }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "a loss above 100 % is not a measurement");
        (await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/quality", Minute(now, 3000, 40, 0, 5, "udp", "carrier-pigeon")))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Admins see it; others do not.
        var period = $"from={Uri.EscapeDataString(now.AddHours(-1).ToString("O"))}&to={Uri.EscapeDataString(now.AddHours(1).ToString("O"))}";
        (await ann.Client.GetAsync($"/api/v1/admin/reports/call-quality?{period}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var summary = await DataAsync(await admin.Client.GetAsync($"/api/v1/admin/reports/call-quality?{period}"));
        var totals = summary.GetProperty("totals");
        (totals.GetProperty("reports").GetInt32(), totals.GetProperty("poor").GetInt32(), totals.GetProperty("unclassified").GetInt32()).Should().Be((5, 3, 1));
        totals.GetProperty("poorShare").GetDouble().Should().Be(0.75);
        summary.GetProperty("byConnection").EnumerateArray().Single(c => c.GetProperty("connection").GetString() == "relay")
            .GetProperty("poor").GetInt32().Should().Be(1);
        // By kind of network (spec 10.2 "dây/Wi-Fi/di động"): judged minutes; the browser did not tell for the last ones.
        summary.GetProperty("byNetwork").EnumerateArray()
            .Select(n => (n.GetProperty("network").GetString(), n.GetProperty("reports").GetInt32(), n.GetProperty("poor").GetInt32()))
            .Should().Equal(("wifi", 2, 1), ("wired", 1, 1), ("unknown", 1, 1));
        var worst = summary.GetProperty("worstCalls").EnumerateArray().Single();
        (worst.GetProperty("callId").GetGuid(), worst.GetProperty("poor").GetInt32()).Should().Be((callId, 3));

        var detail = (await DataAsync(await admin.Client.GetAsync($"/api/v1/admin/reports/call-quality/calls/{callId}"))).EnumerateArray().ToList();
        detail.Should().HaveCount(5).And.OnlyContain(r => r.GetProperty("displayName").GetString() == "Bob");
        detail.Select(r => (StreamQuality)r.GetProperty("quality").GetInt32()).Should()
            .Equal(StreamQuality.Good, StreamQuality.Poor, StreamQuality.Poor, StreamQuality.Poor, StreamQuality.Unclassified);

        // By week (spec 10.2), weeks from Monday 00:00 UTC: a poor minute two weeks earlier lands in its own week.
        var tenantId = (await DataAsync(await admin.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var earlier = now.AddDays(-14);
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.CallQualityReports.Add(new CallQualityReport { CallId = callId, UserId = bob.Id, From = earlier, To = earlier.AddMinutes(1), AudioPackets = 3000,
                RttMsAvg = 700, Quality = StreamQuality.Poor });
            await db.SaveChangesAsync();
        }

        var wide = $"from={Uri.EscapeDataString(now.AddDays(-20).ToString("O"))}&to={Uri.EscapeDataString(now.AddHours(1).ToString("O"))}";
        var weeks = (await DataAsync(await admin.Client.GetAsync($"/api/v1/admin/reports/call-quality?{wide}"))).GetProperty("byWeek").EnumerateArray().ToList();
        static DateTimeOffset Monday(DateTimeOffset at) => new DateTimeOffset(at.UtcDateTime.Date, TimeSpan.Zero).AddDays(-(((int)at.UtcDateTime.DayOfWeek + 6) % 7));
        weeks.Select(w => (w.GetProperty("weekStart").GetDateTimeOffset(), w.GetProperty("reports").GetInt32(), w.GetProperty("poor").GetInt32()))
            .Should().Equal((Monday(earlier), 1, 1), (Monday(now), 5, 3));
        weeks[1].GetProperty("poorShare").GetDouble().Should().Be(0.75);
    }

    [Fact]
    public async Task Received_video_is_judged_apart_by_frames_lost_then_packets_lost()
    {
        var tenant = "cq-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-cq");

        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var callId = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await ann.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var now = DateTimeOffset.UtcNow.AddMinutes(-5);
        object Video(int minute, int packets, double? frameLoss, double? loss, int? freezes = null, double? freezeMs = null) => new
        {
            from = now.AddMinutes(minute), to = now.AddMinutes(minute + 1), audioPackets = 3000, rttMsAvg = 40.0, lossDownAvg = 0.0, jitterMsAvg = 5.0,
            connection = "udp", videoPackets = packets, videoFrameLossAvg = frameLoss, videoLossAvg = loss, videoFreezes = freezes, videoFreezeMs = freezeMs,
        };

        // The node's view of Ann's audio goes with her minutes (T-242).
        await node.ReportUplinkAsync(callId, ann.Id, 0.031, 12.4, 60);

        // Frames lost decides when known (a lossy minute with frames shown is good); packets lost only without it; few packets: not judged.
        foreach (var minute in new[] { Video(0, 4000, 0.1, 0.3, 2, 1500), Video(1, 4000, 0.6, 0.0, 1, 800), Video(2, 4000, null, 0.2), Video(3, 300, 0.9, 0.9), Video(4, 0, null, null) })
        {
            (await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/quality", minute)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/quality", Video(5, 4000, 1.5, null))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ann.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/quality", Video(5, 4000, null, null, -1))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var detail = (await DataAsync(await admin.Client.GetAsync($"/api/v1/admin/reports/call-quality/calls/{callId}"))).EnumerateArray().ToList();
        detail.Select(r => (StreamQuality)r.GetProperty("videoQuality").GetInt32()).Should()
            .Equal(StreamQuality.Good, StreamQuality.Poor, StreamQuality.Poor, StreamQuality.Unclassified, StreamQuality.Unclassified);
        detail.Should().OnlyContain(r => (StreamQuality)r.GetProperty("quality").GetInt32() == StreamQuality.Good, "the audio was fine all along");
        // Frozen video per person and minute (spec 10.2 "đóng băng khung hình theo người"), apart from the classification.
        (detail[0].GetProperty("videoFreezes").GetInt32(), detail[0].GetProperty("videoFreezeMs").GetDouble()).Should().Be((2, 1500));
        detail[2].GetProperty("videoFreezes").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null, "the browser did not count");
        (detail[0].GetProperty("nodeLossUpAvg").GetDouble(), detail[0].GetProperty("nodeJitterUpMsAvg").GetDouble()).Should().Be((0.031, 12.4));
        var period = $"from={Uri.EscapeDataString(now.AddHours(-1).ToString("O"))}&to={Uri.EscapeDataString(now.AddHours(1).ToString("O"))}";
        var summary = await DataAsync(await admin.Client.GetAsync($"/api/v1/admin/reports/call-quality?{period}"));
        var totals = summary.GetProperty("totals");
        (totals.GetProperty("poor").GetInt32(), totals.GetProperty("videoClassified").GetInt32(), totals.GetProperty("videoPoor").GetInt32()).Should().Be((0, 3, 2));
        var worst = summary.GetProperty("worstCalls").EnumerateArray().Single();
        (worst.GetProperty("callId").GetGuid(), worst.GetProperty("poor").GetInt32(), worst.GetProperty("videoPoor").GetInt32()).Should().Be((callId, 0, 2));
        (worst.GetProperty("videoFreezes").GetInt32(), worst.GetProperty("videoFreezeMs").GetDouble()).Should().Be((3, 2300));
    }
}
