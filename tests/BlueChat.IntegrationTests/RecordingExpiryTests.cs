using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Changing when a recording expires (T-871): extend it, pick a date, remove the expiration; whoever recorded it only.</summary>
[Collection(StackCollection.Name)]
public sealed class RecordingExpiryTests(StackFixture stack)
{
    private async Task<(HttpClient Client, Guid Id)> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return (client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    [Fact]
    public async Task Whoever_recorded_a_call_extends_its_expiry_picks_a_date_or_removes_it()
    {
        var tenant = "rex-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-rex");
        var chat = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }));
        var chatId = chat.GetProperty("id").GetGuid();
        var call = await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chatId}/calls", new { video = false }));
        var tenantId = (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var recording = new Recording
        {
            CallId = call.GetProperty("id").GetGuid(), ConversationId = chatId, StartedBy = ann.Id, RecorderId = "rec-0",
            Status = RecordingStatus.Ready, EndedAt = DateTimeOffset.UtcNow, DurationMs = 1000, ExpiresAt = DateTimeOffset.UtcNow.AddDays(10),
            Manifest = """{"version":1,"durationMs":1000,"streams":[]}""",
        };
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.Recordings.Add(recording);
            await db.SaveChangesAsync();
        }

        var path = $"/api/v1/recordings/{recording.Id}";
        (await DataAsync(await ann.Client.GetAsync(path))).GetProperty("managesExpiry").GetBoolean().Should().BeTrue();
        (await DataAsync(await ben.Client.GetAsync(path))).GetProperty("managesExpiry").GetBoolean().Should().BeFalse();
        (await CodeAsync(await ben.Client.PutAsJsonAsync($"{path}/expiry", new { expiresAt = DateTimeOffset.UtcNow.AddDays(60) })))
            .Should().Be("recording_expiry_forbidden");

        var later = DateTimeOffset.UtcNow.AddDays(60);
        var saved = await DataAsync(await ann.Client.PutAsJsonAsync($"{path}/expiry", new { expiresAt = later }));
        saved.GetProperty("expiresAt").GetDateTimeOffset().Should().BeCloseTo(later, TimeSpan.FromSeconds(1));
        (await CodeAsync(await ann.Client.PutAsJsonAsync($"{path}/expiry", new { expiresAt = DateTimeOffset.UtcNow.AddHours(1) })))
            .Should().Be("recording_expiry_invalid");
        // "Remove expiration".
        (await DataAsync(await ann.Client.PutAsJsonAsync($"{path}/expiry", new { expiresAt = (DateTimeOffset?)null }))).GetProperty("expiresAt").ValueKind
            .Should().Be(JsonValueKind.Null);
    }
}
