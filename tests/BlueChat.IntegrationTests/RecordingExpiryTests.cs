using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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

    [Fact]
    public async Task Whoever_recorded_a_call_shares_the_recording_with_someone_outside_the_chat()
    {
        var tenant = "rsh-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var cat = await PersonAsync(tenant, "Cat");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-rsh");
        var chatId = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var call = await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chatId}/calls", new { video = false }));
        var tenantId = (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var recording = new Recording
        {
            CallId = call.GetProperty("id").GetGuid(), ConversationId = chatId, StartedBy = ann.Id, RecorderId = "rec-0",
            Status = RecordingStatus.Ready, EndedAt = DateTimeOffset.UtcNow, DurationMs = 1000,
            Manifest = """{"version":1,"durationMs":1000,"streams":[]}""",
        };
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.Recordings.Add(recording);
            await db.SaveChangesAsync();
        }

        var path = $"/api/v1/recordings/{recording.Id}";
        (await cat.Client.GetAsync(path)).IsSuccessStatusCode.Should().BeFalse();
        (await CodeAsync(await ben.Client.PostAsJsonAsync($"{path}/shares", new { userIds = new[] { cat.Id } }))).Should().Be("recording_share_forbidden");
        (await DataAsync(await ann.Client.PostAsJsonAsync($"{path}/shares", new { userIds = new[] { cat.Id } }))).GetInt32().Should().Be(1);
        (await DataAsync(await ann.Client.PostAsJsonAsync($"{path}/shares", new { userIds = new[] { cat.Id } }))).GetInt32().Should().Be(0);
        (await DataAsync(await cat.Client.GetAsync(path))).GetProperty("id").GetGuid().Should().Be(recording.Id);
        (await cat.Client.GetAsync($"/api/v1/chats/{chatId}/messages")).IsSuccessStatusCode.Should().BeFalse("the recording, not the chat");
        var told = (await DataAsync(await cat.Client.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Where(e => e.GetProperty("kind").GetInt32() == (int)ActivityKind.RecordingShared).ToList();
        told.Should().ContainSingle();
        told[0].GetProperty("recordingId").GetGuid().Should().Be(recording.Id);
        (await CodeAsync(await ann.Client.PostAsJsonAsync($"{path}/shares", new { userIds = new[] { Guid.NewGuid() } }))).Should().Be("recording_share_people_invalid");

        // Who it is shared with, and taking it back (T-921): Cat no longer watches it, Ben still does through the chat.
        (await CodeAsync(await cat.Client.GetAsync($"{path}/shares"))).Should().Be("recording_share_forbidden");
        (await DataAsync(await ann.Client.GetAsync($"{path}/shares"))).EnumerateArray().Single().GetProperty("userId").GetGuid().Should().Be(cat.Id);
        (await CodeAsync(await ben.Client.DeleteAsync($"{path}/shares/{cat.Id}"))).Should().Be("recording_share_forbidden");
        (await DataAsync(await ann.Client.DeleteAsync($"{path}/shares/{cat.Id}"))).GetArrayLength().Should().Be(0);
        (await cat.Client.GetAsync(path)).IsSuccessStatusCode.Should().BeFalse();
        (await ben.Client.GetAsync(path)).IsSuccessStatusCode.Should().BeTrue();
        (await DataAsync(await ann.Client.PostAsJsonAsync($"{path}/shares", new { userIds = new[] { cat.Id, ben.Id } }))).GetInt32().Should().Be(2);
        (await DataAsync(await ann.Client.DeleteAsync($"{path}/shares"))).GetArrayLength().Should().Be(0);
        (await cat.Client.GetAsync(path)).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task A_guest_in_the_chat_watches_a_recording_only_once_it_is_shared_with_them()
    {
        var tenant = "rgs-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var gailClient = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Gail") with { Guest = true }), "en");
        var gail = (gailClient, (await DataAsync(await gailClient.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-rgs");
        var chatId = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = gail.Item2 }))).GetProperty("id").GetGuid();
        var call = await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chatId}/calls", new { video = false }));
        var tenantId = (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var recording = new Recording
        {
            CallId = call.GetProperty("id").GetGuid(), ConversationId = chatId, StartedBy = ann.Id, RecorderId = "rec-0",
            Status = RecordingStatus.Ready, EndedAt = DateTimeOffset.UtcNow, DurationMs = 1000,
            Manifest = """{"version":1,"durationMs":1000,"streams":[]}""",
        };
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.Recordings.Add(recording);
            await db.SaveChangesAsync();
        }

        var path = $"/api/v1/recordings/{recording.Id}";
        // In the call's chat, yet a guest: not until it is shared (T-888). A member of the chat watches it as before.
        var refused = await gailClient.GetAsync(path);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(refused)).Should().Be("recording_guest_not_shared");
        (await DataAsync(await ann.Client.GetAsync(path))).GetProperty("id").GetGuid().Should().Be(recording.Id);
        // The chat's Files tab lists the recordings each may watch (T-889).
        var listPath = $"/api/v1/chats/{chatId}/recordings";
        var listed = await DataAsync(await ann.Client.GetAsync(listPath));
        listed.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).Should().Equal(recording.Id);
        listed[0].GetProperty("startedByName").GetString().Should().Be("Ann");
        (await DataAsync(await gailClient.GetAsync(listPath))).GetArrayLength().Should().Be(0);
        (await DataAsync(await ann.Client.PostAsJsonAsync($"{path}/shares", new { userIds = new[] { gail.Item2 } }))).GetInt32().Should().Be(1);
        (await DataAsync(await gailClient.GetAsync(path))).GetProperty("id").GetGuid().Should().Be(recording.Id);
        (await DataAsync(await gailClient.GetAsync(listPath))).GetArrayLength().Should().Be(1);
        var stranger = await PersonAsync(tenant, "Sam");
        (await stranger.Client.GetAsync(listPath)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_deleted_recording_waits_in_the_recycle_bin_to_be_restored_then_goes()
    {
        var tenant = "rbin-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-rbin");
        var chatId = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var call = await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chatId}/calls", new { video = false }));
        var tenantId = (await DataAsync(await ann.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        Recording NewRecording() => new()
        {
            CallId = call.GetProperty("id").GetGuid(), ConversationId = chatId, StartedBy = ann.Id, RecorderId = "rec-0",
            Status = RecordingStatus.Ready, EndedAt = DateTimeOffset.UtcNow, DurationMs = 1000,
            Manifest = """{"version":1,"durationMs":1000,"streams":[{"file":"audio-a.webm","kind":"audio"}]}""",
        };
        var kept = NewRecording();
        var gone = NewRecording();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            db.Recordings.AddRange(kept, gone);
            await db.SaveChangesAsync();
        }

        RecordingStatus Status(JsonElement r) => (RecordingStatus)r.GetProperty("status").GetInt32();
        var path = $"/api/v1/recordings/{kept.Id}";
        (await CodeAsync(await ben.Client.DeleteAsync(path))).Should().Be("recording_delete_forbidden");
        var binned = await DataAsync(await ann.Client.DeleteAsync(path));
        Status(binned).Should().Be(RecordingStatus.Trashed);
        binned.GetProperty("trashedAt").ValueKind.Should().Be(JsonValueKind.String);
        Status(await DataAsync(await ben.Client.GetAsync(path))).Should().Be(RecordingStatus.Deleted, "for anyone else it is gone");
        (await ann.Client.GetAsync($"{path}/files/audio-a.webm")).StatusCode.Should().Be(HttpStatusCode.NotFound, "it plays for no one in the bin");
        (await CodeAsync(await ann.Client.DeleteAsync(path))).Should().Be("recording_not_ready");
        Status(await DataAsync(await ann.Client.PostAsync($"{path}/restore", null))).Should().Be(RecordingStatus.Ready);
        Status(await DataAsync(await ben.Client.GetAsync(path))).Should().Be(RecordingStatus.Ready);
        (await CodeAsync(await ann.Client.PostAsync($"{path}/restore", null))).Should().Be("recording_not_in_bin");

        // After 30 days in the bin the files go for good.
        await DataAsync(await ann.Client.DeleteAsync($"/api/v1/recordings/{gone.Id}"));
        var (expiryScope, _) = stack.Db();
        await using (expiryScope)
        {
            var expiry = expiryScope.ServiceProvider.GetRequiredService<RecordingExpiry>();
            await expiry.RunAsync(DateTimeOffset.UtcNow.AddDays(RecordingExpiry.TrashDays - 1), CancellationToken.None);
            Status(await DataAsync(await ann.Client.GetAsync($"/api/v1/recordings/{gone.Id}"))).Should().Be(RecordingStatus.Trashed, "not yet");
            await expiry.RunAsync(DateTimeOffset.UtcNow.AddDays(RecordingExpiry.TrashDays + 1), CancellationToken.None);
        }

        Status(await DataAsync(await ann.Client.GetAsync($"/api/v1/recordings/{gone.Id}"))).Should().Be(RecordingStatus.Deleted);
        (await CodeAsync(await ann.Client.PostAsync($"/api/v1/recordings/{gone.Id}/restore", null))).Should().Be("recording_not_in_bin");
        Status(await DataAsync(await ann.Client.GetAsync(path))).Should().Be(RecordingStatus.Ready, "the restored one stays");

        // Expired, it can be recovered for 90 days (T-886), its expiration removed.
        var (setScope, setDb) = stack.Db(tenantId);
        await using (setScope)
        {
            var tracked = await setDb.Recordings.FirstAsync(r => r.Id == kept.Id);
            tracked.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await setDb.SaveChangesAsync();
        }

        var (runScope, _) = stack.Db();
        await using (runScope)
        {
            await runScope.ServiceProvider.GetRequiredService<RecordingExpiry>().RunAsync(DateTimeOffset.UtcNow, CancellationToken.None);
        }

        var expired = await DataAsync(await ann.Client.GetAsync(path));
        Status(expired).Should().Be(RecordingStatus.Expired);
        expired.GetProperty("trashedAt").ValueKind.Should().Be(JsonValueKind.String, "recoverable");
        var recovered = await DataAsync(await ann.Client.PostAsync($"{path}/restore", null));
        Status(recovered).Should().Be(RecordingStatus.Ready);
        recovered.GetProperty("expiresAt").ValueKind.Should().Be(JsonValueKind.Null);
    }
}
