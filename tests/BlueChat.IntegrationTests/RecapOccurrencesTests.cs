using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>A recap lists the latest times the meeting met, and more on asking ("Load more meetings", T-880); sharing it (T-881).</summary>
[Collection(StackCollection.Name)]
public sealed class RecapOccurrencesTests(StackFixture stack)
{
    [Fact]
    public async Task The_recap_lists_the_latest_fifty_times_it_met_and_more_on_asking()
    {
        var tenant = "rocc-" + Guid.NewGuid().ToString("N")[..10];
        var org = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Org")), "en");
        var me = await DataAsync(await org.GetAsync("/api/v1/me"));
        var created = await DataAsync(await org.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Daily", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddMinutes(15), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meetingId = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var conversationId = created.GetProperty("meeting").GetProperty("conversationId").GetGuid();
        var (scope, db) = stack.Db(me.GetProperty("tenantId").GetGuid());
        await using (scope)
        {
            for (var i = 0; i < 52; i++)
            {
                db.Calls.Add(new Call { ConversationId = conversationId, StartedBy = me.GetProperty("userId").GetGuid(), NodeId = "node-0", State = CallState.Ended });
            }

            await db.SaveChangesAsync();
        }

        var recap = await DataAsync(await org.GetAsync($"/api/v1/meetings/{meetingId}/recap"));
        recap.GetProperty("rooms").GetArrayLength().Should().Be(50);
        recap.GetProperty("moreRooms").GetBoolean().Should().BeTrue();
        var all = await DataAsync(await org.GetAsync($"/api/v1/meetings/{meetingId}/recap?rooms=100"));
        all.GetProperty("rooms").GetArrayLength().Should().Be(52);
        all.GetProperty("moreRooms").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Sharing_a_recap_lets_the_people_open_it_and_tells_them_but_not_the_meeting()
    {
        var tenant = "rshr-" + Guid.NewGuid().ToString("N")[..10];
        async Task<(HttpClient Client, Guid Id)> PersonAsync(string name)
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
            return (client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
        }

        var org = await PersonAsync("Org");
        var an = await PersonAsync("An");
        var cat = await PersonAsync("Cat");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Planning", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddMinutes(30), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meetingId = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var recap = $"/api/v1/meetings/{meetingId}/recap";
        (await cat.Client.GetAsync(recap)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // An invitee shares it; a second share of the same person adds no one.
        (await DataAsync(await an.Client.PostAsJsonAsync($"{recap}/shares", new { userIds = new[] { cat.Id } }))).GetInt32().Should().Be(1);
        (await DataAsync(await an.Client.PostAsJsonAsync($"{recap}/shares", new { userIds = new[] { cat.Id } }))).GetInt32().Should().Be(0);
        (await DataAsync(await cat.Client.GetAsync(recap))).GetProperty("title").GetString().Should().Be("Planning");
        (await cat.Client.GetAsync($"/api/v1/meetings/{meetingId}")).StatusCode.Should().Be(HttpStatusCode.NotFound, "the recap, not the meeting");
        var told = (await DataAsync(await cat.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Where(e => e.GetProperty("kind").GetInt32() == (int)ActivityKind.RecapShared).ToList();
        told.Should().ContainSingle();
        told[0].GetProperty("meetingId").GetGuid().Should().Be(meetingId);
        told[0].GetProperty("detail").GetString().Should().Be("Planning");
        told[0].GetProperty("actorName").GetString().Should().Be("An");

        // Only those who may see the meeting share it, and only with people of the organisation.
        (await cat.Client.PostAsJsonAsync($"{recap}/shares", new { userIds = new[] { org.Id } })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var stranger = await org.Client.PostAsJsonAsync($"{recap}/shares", new { userIds = new[] { Guid.NewGuid() } });
        stranger.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await stranger.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("recap_share_people_invalid");

        // The organiser sees who has it and takes it back (T-921); an invitee does neither, and keeps the recap.
        (await an.Client.GetAsync($"{recap}/shares")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await an.Client.DeleteAsync($"{recap}/shares/{cat.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await DataAsync(await org.Client.GetAsync($"{recap}/shares"))).EnumerateArray().Single().GetProperty("displayName").GetString().Should().Be("Cat");
        (await DataAsync(await org.Client.DeleteAsync($"{recap}/shares/{cat.Id}"))).GetArrayLength().Should().Be(0);
        (await cat.Client.GetAsync(recap)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await DataAsync(await org.Client.PostAsJsonAsync($"{recap}/shares", new { userIds = new[] { cat.Id, an.Id } }))).GetInt32().Should().Be(2);
        (await DataAsync(await org.Client.DeleteAsync($"{recap}/shares"))).GetArrayLength().Should().Be(0);
        (await cat.Client.GetAsync(recap)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await an.Client.GetAsync(recap)).IsSuccessStatusCode.Should().BeTrue("they were invited");
    }

    [Fact]
    public async Task Someone_without_the_recap_asks_for_it_and_the_organiser_answers()
    {
        var tenant = "rreq-" + Guid.NewGuid().ToString("N")[..10];
        async Task<(HttpClient Client, Guid Id)> PersonAsync(string name)
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
            return (client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
        }

        var org = await PersonAsync("Org");
        var dan = await PersonAsync("Dan");
        var eve = await PersonAsync("Eve");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Review", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddMinutes(30), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meetingId = created.GetProperty("meeting").GetProperty("id").GetGuid();
        var recap = $"/api/v1/meetings/{meetingId}/recap";
        await DataAsync(await dan.Client.PostAsync($"{recap}/access-requests", null));
        await DataAsync(await dan.Client.PostAsync($"{recap}/access-requests", null));
        await DataAsync(await eve.Client.PostAsync($"{recap}/access-requests", null));
        var conflict = await org.Client.PostAsync($"{recap}/access-requests", null);
        conflict.StatusCode.Should().Be(HttpStatusCode.Conflict, "the organiser already has it");
        (await dan.Client.GetAsync($"{recap}/access-requests")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var asked = (await DataAsync(await org.Client.GetAsync($"{recap}/access-requests"))).EnumerateArray().Select(r => r.GetProperty("displayName").GetString()).ToList();
        asked.Should().Equal("Dan", "Eve");
        List<JsonElement> Told(JsonElement feed) => feed.EnumerateArray().Where(e => e.GetProperty("kind").GetInt32() == (int)ActivityKind.RecapAccessRequested).ToList();
        var told = Told(await DataAsync(await org.Client.GetAsync("/api/v1/activity")));
        told.Should().HaveCount(2, "one entry for each person asking, not for asking twice");
        told.Should().OnlyContain(e => e.GetProperty("meetingId").GetGuid() == meetingId);

        var approved = await org.Client.PostAsJsonAsync($"{recap}/access-requests/{dan.Id}", new { approve = true });
        approved.IsSuccessStatusCode.Should().BeTrue(await approved.Content.ReadAsStringAsync());
        await DataAsync(await org.Client.PostAsJsonAsync($"{recap}/access-requests/{eve.Id}", new { approve = false }));
        (await DataAsync(await dan.Client.GetAsync(recap))).GetProperty("title").GetString().Should().Be("Review");
        (await eve.Client.GetAsync(recap)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await DataAsync(await org.Client.GetAsync($"{recap}/access-requests"))).GetArrayLength().Should().Be(0);
        Told(await DataAsync(await org.Client.GetAsync("/api/v1/activity"))).Should().BeEmpty("answered requests leave the feed");
        (await DataAsync(await dan.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Should().Contain(e => e.GetProperty("kind").GetInt32() == (int)ActivityKind.RecapShared);
    }
}
