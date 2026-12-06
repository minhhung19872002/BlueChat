using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Compliance;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Retention policies remove old messages; retention wins over deletion; legal holds stop removal (T-250, T-251, docs/00 D57).</summary>
[Collection(StackCollection.Name)]
public sealed class RetentionTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private async Task<int> SweepAsync()
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<RetentionSweep>().RunAsync(DateTimeOffset.UtcNow, CancellationToken.None);
    }

    [Fact]
    public async Task Old_chat_messages_go_after_the_longest_retain_period_held_peoples_chats_stay_and_channels_are_separate()
    {
        var tenant = "ret-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cy = await PersonAsync(tenant, "Cy");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        // Another organisation with a policy of its own: the sweep goes through both (BUG-070).
        var elsewhere = await PersonAsync("ret-" + Guid.NewGuid().ToString("N")[..10], "Officer", ["Chat.ComplianceReader"]);
        await DataAsync(await elsewhere.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention",
            new { name = "Their chats", locations = (int)RetentionLocations.Chats, action = (int)RetentionAction.Delete, days = 365 }));
        var annBob = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var annCy = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = cy.Id }))).GetProperty("id").GetGuid();
        async Task<Guid> SendAsync(Guid chat, string text) =>
            (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text, importance = 0 }))).GetProperty("id").GetGuid();
        var old = await SendAsync(annBob, "old secret");
        await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/chats/{annBob}/messages/{old}", new { text = "old secret, edited" }));
        await SendAsync(annCy, "held words");
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "T", firstChannelName = "General", memberIds = new[] { bob.Id } }));
        var channel = $"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}";
        await DataAsync(await ann.Client.PostAsJsonAsync($"{channel}/posts", new { clientMessageId = Guid.NewGuid(), text = "channel words" }));
        var recent = await SendAsync(annBob, "recent");

        // Everything but the recent message is 40 days old.
        var tenantId = (await DataAsync(await officer.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            await db.Messages.IgnoreQueryFilters().Where(m => m.TenantId == tenantId && m.Id != recent)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAt, DateTimeOffset.UtcNow.AddDays(-40)));
        }

        // Delete chats after 30 days, but another policy retains them 60: nothing goes yet (retention wins).
        var delete = await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention",
            new { name = "Chats 30 days", locations = (int)RetentionLocations.Chats, action = (int)RetentionAction.Delete, days = 30 }));
        var retain = await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/retention",
            new { name = "Keep 60", locations = (int)RetentionLocations.Chats, action = (int)RetentionAction.Retain, days = 60 }));
        var preview = await DataAsync(await officer.Client.GetAsync("/api/v1/admin/compliance/retention/preview"));
        (preview.GetProperty("chatsAfterDays").GetInt32(), preview.GetProperty("chatMessages").GetInt32()).Should().Be((60, 0));
        (await SweepAsync()).Should().Be(0);

        // The retain policy goes; Cy is on hold: Ann and Bob's old message goes, Ann and Cy's stays, the channel is not covered.
        await DataAsync(await officer.Client.DeleteAsync($"/api/v1/admin/compliance/retention/{retain.GetProperty("id").GetGuid()}"));
        var hold = await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/holds", new { name = "Case 7", userIds = new[] { cy.Id } }));
        // Teams to hold are found by name, private ones too, within the officer's organisation only.
        await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Secret deals", firstChannelName = "General", visibility = 1 }));
        await DataAsync(await elsewhere.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Secret elsewhere", firstChannelName = "General" }));
        (await DataAsync(await officer.Client.GetAsync("/api/v1/admin/compliance/teams?q=secret"))).EnumerateArray()
            .Select(t => t.GetProperty("name").GetString()).Should().Equal("Secret deals");
        (await ann.Client.GetAsync("/api/v1/admin/compliance/teams?q=secret")).StatusCode.Should().Be(System.Net.HttpStatusCode.Forbidden);
        (await DataAsync(await officer.Client.GetAsync("/api/v1/admin/compliance/retention/preview"))).GetProperty("chatMessages").GetInt32().Should().Be(1);
        (await SweepAsync()).Should().Be(1);

        var messages = (await DataAsync(await bob.Client.GetAsync($"/api/v1/chats/{annBob}/messages?beforeSequence=999999"))).GetProperty("messages").EnumerateArray().ToList();
        var gone = messages.Single(m => m.GetProperty("id").GetGuid() == old);
        (gone.GetProperty("purged").GetBoolean(), gone.GetProperty("isDeleted").GetBoolean(), gone.GetProperty("bodyText").GetString()).Should().Be((true, true, ""));
        messages.Single(m => m.GetProperty("id").GetGuid() == recent).GetProperty("bodyText").GetString().Should().Be("recent");
        var restore = await ann.Client.PostAsync($"/api/v1/chats/{annBob}/messages/{old}/restore", null);
        restore.IsSuccessStatusCode.Should().BeFalse("a message removed by retention cannot come back");
        var (scope2, db2) = stack.Db(tenantId);
        await using (scope2)
        {
            (await db2.Messages.IgnoreQueryFilters().SingleAsync(m => m.Id == old)).BodyText.Should().BeEmpty("the words are gone from the database too");
            (await db2.MessageVersions.IgnoreQueryFilters().CountAsync(v => v.MessageId == old)).Should().Be(0, "earlier versions go with it");
        }

        (await DataAsync(await cy.Client.GetAsync($"/api/v1/chats/{annCy}/messages?beforeSequence=999999"))).GetProperty("messages").EnumerateArray()
            .Should().Contain(m => m.GetProperty("bodyText").GetString() == "held words");
        (await DataAsync(await bob.Client.GetAsync($"{channel}/posts"))).EnumerateArray()
            .Should().Contain(p => p.GetProperty("post").GetProperty("bodyText").GetString() == "channel words");

        // Released, the hold no longer protects Ann and Cy's chat.
        await DataAsync(await officer.Client.PostAsync($"/api/v1/admin/compliance/holds/{hold.GetProperty("id").GetGuid()}/release", null));
        (await SweepAsync()).Should().Be(1);

        // Ordinary people cannot see or change any of it; every change is audited.
        (await ann.Client.GetAsync("/api/v1/admin/compliance/retention")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var (scope3, db3) = stack.Db(tenantId);
        await using (scope3)
        {
            db3.AuditLogs.Where(a => a.TenantId == tenantId).Select(a => a.Action).ToList().Should()
                .Contain(["retention.create", "retention.delete", "legal_hold.create", "legal_hold.release"]);
        }

        _ = delete;
    }
}
