using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Compliance;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Files;
using BlueChat.Infrastructure.Storage;
using BlueChat.Media.Recording;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>BUG-341: a file under a legal hold (T-251) leaves people's sight when it is deleted, but its bytes and its earlier versions stay until
/// the hold and its delay (T-964) are over.</summary>
[Collection(StackCollection.Name)]
public sealed class HeldFilesTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id, Guid Tenant);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        var me = await DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(client, me.GetProperty("userId").GetGuid(), me.GetProperty("tenantId").GetGuid());
    }

    private static async Task<(Guid Team, Guid Channel)> TeamAsync(Person owner, string name)
    {
        var team = await DataAsync(await owner.Client.PostAsJsonAsync("/api/v1/teams", new { name, firstChannelName = "General" }));
        return (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
    }

    private static async Task<Guid> UploadAsync(Person person, (Guid Team, Guid Channel) place, string name, string text) =>
        (await FileUploadTests.UploadToChannelAsync(person.Client, place.Team, place.Channel, name, Encoding.UTF8.GetBytes(text))).Item1!.Value;

    private static async Task<Guid> LibraryAsync(Person person, (Guid Team, Guid Channel) place, string name, string text)
    {
        var file = await UploadAsync(person, place, name, text);
        await DataAsync(await person.Client.PostAsJsonAsync($"/api/v1/teams/{place.Team}/channels/{place.Channel}/files", new { fileId = file }));
        return file;
    }

    private async Task CleanAsync(DateTimeOffset now)
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        var cleanup = scope.ServiceProvider.GetRequiredService<FileCleanup>();
        while (await cleanup.RunAsync(now, CancellationToken.None) == FileCleanup.BatchSize)
        {
        }
    }

    /// <summary>What the store still has of a file and its earlier versions, oldest first.</summary>
    private async Task<List<string>> StoredAsync(Guid tenant, Guid file)
    {
        var (scope, db) = stack.Db(tenant);
        await using (scope)
        {
            var keys = await db.Files.IgnoreQueryFilters().Where(row => row.TenantId == tenant && (row.Id == file || row.VersionOf == file)).OrderBy(row => row.Version)
                .Select(row => row.ObjectKey).ToListAsync();
            var store = scope.ServiceProvider.GetRequiredService<IObjectStore>();
            var bucket = scope.ServiceProvider.GetRequiredService<BcSettings>().FilesBucket;
            var texts = new List<string>();
            foreach (var key in keys)
            {
                await using var stored = await store.GetAsync(bucket, key, CancellationToken.None);
                if (stored is not null)
                {
                    texts.Add(await new StreamReader(stored.Content).ReadToEndAsync());
                }
            }

            return texts;
        }
    }

    private async Task PassHoldAsync(Person officer, Guid hold)
    {
        await DataAsync(await officer.Client.PostAsync($"/api/v1/admin/compliance/holds/{hold}/release", null));
        await PassDelayAsync(officer.Tenant, hold);
    }

    private static async Task<Guid> HoldAsync(Person officer, Guid[] users, Guid[] teams) =>
        (await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/holds", new { name = "Case", userIds = users, teamIds = teams }))).GetProperty("id").GetGuid();

    [Fact]
    public async Task Files_deleted_in_a_held_team_keep_their_bytes_and_versions_until_the_hold_is_over()
    {
        var tenant = "held-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var held = await TeamAsync(ann, "Held");
        var free = await TeamAsync(ann, "Free");
        var library = await LibraryAsync(ann, held, "plan.txt", "first plan");
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/files/{library}/versions", new { fileId = await UploadAsync(ann, held, "plan.txt", "second plan") }));
        var posted = await UploadAsync(ann, held, "posted.txt", "first post");
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{held.Team}/channels/{held.Channel}/posts",
            new { clientMessageId = Guid.NewGuid(), text = "the merger", attachmentIds = new[] { posted } }));
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/files/{posted}/versions", new { fileId = await UploadAsync(ann, held, "posted.txt", "second post") }));
        // Uploaded and never sent: the cleanup would take it after a week.
        var unsent = await UploadAsync(ann, held, "unsent.txt", "unsent");
        var elsewhere = await LibraryAsync(ann, free, "free.txt", "free");
        var hold = await HoldAsync(officer, [], [held.Team]);

        foreach (var file in new[] { library, posted, elsewhere })
        {
            await DataAsync(await ann.Client.DeleteAsync($"/api/v1/files/{file}"));
        }

        await CleanAsync(DateTimeOffset.UtcNow.AddDays(8));
        // Gone for people, as ever.
        foreach (var file in new[] { library, posted, unsent, elsewhere })
        {
            (await ann.Client.GetAsync($"/api/v1/files/{file}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        (await DataAsync(await ann.Client.GetAsync($"/api/v1/teams/{held.Team}/channels/{held.Channel}/files"))).GetArrayLength().Should().Be(0);
        (await StoredAsync(ann.Tenant, library)).Should().Equal("first plan", "second plan");
        (await StoredAsync(ann.Tenant, posted)).Should().Equal("first post", "second post");
        (await StoredAsync(ann.Tenant, unsent)).Should().Equal("unsent");
        (await StoredAsync(ann.Tenant, elsewhere)).Should().BeEmpty("no hold covers that team");

        // The compliance officer's export carries the deleted file and what it held before.
        var export = await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/ediscovery/export", new { text = "merger", locations = (int)RetentionLocations.ChannelMessages });
        using (var zip = new ZipArchive(new MemoryStream(await export.Content.ReadAsByteArrayAsync())))
        {
            var exported = new List<string>();
            foreach (var entry in zip.Entries.Where(entry => entry.FullName.StartsWith("files/", StringComparison.Ordinal)))
            {
                entry.Name.Should().Be("posted.txt");
                exported.Add(await new StreamReader(entry.Open()).ReadToEndAsync());
            }

            exported.Should().BeEquivalentTo("first post", "second post");
            var line = JsonDocument.Parse(await new StreamReader(zip.GetEntry("messages.jsonl")!.Open()).ReadToEndAsync()).RootElement;
            var attachment = line.GetProperty("attachments")[0];
            attachment.GetProperty("deletedAt").ValueKind.Should().Be(JsonValueKind.String);
            attachment.GetProperty("versions").EnumerateArray().Select(version => version.GetProperty("version").GetInt32()).Should().Equal(1);
        }

        // Released, the delay hold still keeps them; after it the ordinary cleanup takes them.
        await DataAsync(await officer.Client.PostAsync($"/api/v1/admin/compliance/holds/{hold}/release", null));
        await CleanAsync(DateTimeOffset.UtcNow);
        (await StoredAsync(ann.Tenant, library)).Should().HaveCount(2);
        await PassDelayAsync(ann.Tenant, hold);
        await CleanAsync(DateTimeOffset.UtcNow);
        foreach (var file in new[] { library, posted, unsent })
        {
            (await StoredAsync(ann.Tenant, file)).Should().BeEmpty();
        }
    }

    private async Task PassDelayAsync(Guid tenant, Guid hold)
    {
        var (scope, db) = stack.Db(tenant);
        await using (scope)
        {
            await db.LegalHolds.Where(row => row.Id == hold)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.ReleasedAt, DateTimeOffset.UtcNow - RetentionRules.DelayHold - TimeSpan.FromDays(1)));
        }
    }

    [Fact]
    public async Task A_file_deleted_from_a_chat_a_held_person_was_in_keeps_its_bytes()
    {
        var tenant = "held-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cy = await PersonAsync(tenant, "Cy");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        async Task<Guid> ShareAsync(Guid chat, string name)
        {
            var file = await FileUploadTests.UploadAsync(ann.Client, chat, name, Encoding.UTF8.GetBytes(name));
            await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "see", attachmentIds = new[] { file } }));
            return file;
        }

        var group = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Deal", participantIds = new[] { bob.Id, cy.Id } }))).GetProperty("id").GetGuid();
        var direct = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        var held = await ShareAsync(group, "held.txt");
        var free = await ShareAsync(direct, "free.txt");
        var hold = await HoldAsync(officer, [cy.Id], []);
        // Someone who left the chat still counts (T-251: "is or was in").
        await DataAsync(await cy.Client.PostAsync($"/api/v1/chats/{group}/leave", null));

        await DataAsync(await ann.Client.DeleteAsync($"/api/v1/files/{held}"));
        await DataAsync(await ann.Client.DeleteAsync($"/api/v1/files/{free}"));
        await CleanAsync(DateTimeOffset.UtcNow);
        (await bob.Client.GetAsync($"/api/v1/files/{held}/content")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StoredAsync(ann.Tenant, held)).Should().Equal("held.txt");
        (await StoredAsync(ann.Tenant, free)).Should().BeEmpty();

        await PassHoldAsync(officer, hold);
        await CleanAsync(DateTimeOffset.UtcNow);
        (await StoredAsync(ann.Tenant, held)).Should().BeEmpty();
    }

    [Fact]
    public async Task Recordings_gone_from_a_held_persons_chat_keep_their_files_until_the_hold_is_over()
    {
        // BUG-355: deleted from the recycle bin, or past the days to recover an expired one.
        var tenant = "held-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var cy = await PersonAsync(tenant, "Cy");
        var officer = await PersonAsync(tenant, "Olga", ["Chat.ComplianceReader"]);
        var held = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var free = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = cy.Id }))).GetProperty("id").GetGuid();
        var hold = await HoldAsync(officer, [ben.Id], []);
        var now = DateTimeOffset.UtcNow;

        Recording New(Guid chat, RecordingStatus status, int daysGone) => new()
        {
            CallId = Guid.NewGuid(), ConversationId = chat, StartedBy = ann.Id, RecorderId = "rec-0", Status = status, EndedAt = now, DurationMs = 1000,
            TrashedAt = now.AddDays(-daysGone), Manifest = """{"version":1,"durationMs":1000,"streams":[{"file":"audio-a.webm","kind":"audio"}]}""",
        };
        var binned = New(held, RecordingStatus.Trashed, RecordingExpiry.TrashDays + 1);
        var expired = New(held, RecordingStatus.Expired, RecordingExpiry.ExpiredRecoveryDays + 1);
        var other = New(free, RecordingStatus.Trashed, RecordingExpiry.TrashDays + 1);
        Recording[] all = [binned, expired, other];
        var (scope, db) = stack.Db(ann.Tenant);
        await using var _ = scope;
        var store = scope.ServiceProvider.GetRequiredService<IObjectStore>();
        var bucket = scope.ServiceProvider.GetRequiredService<BcSettings>().RecordingsBucket;
        string Key(Recording r) => RecorderProtocol.ObjectKey(ann.Tenant, r.Id, "audio-a.webm");
        db.Calls.AddRange(all.Select(r => new Call { Id = r.CallId, ConversationId = r.ConversationId, StartedBy = ann.Id, NodeId = "node-held", State = CallState.Ended, EndedAt = now }));
        db.Recordings.AddRange(all);
        await db.SaveChangesAsync();
        foreach (var recording in all)
        {
            await store.PutAsync(bucket, Key(recording), "sound"u8.ToArray(), "audio/webm", CancellationToken.None);
        }

        async Task<bool> StoredFileAsync(Recording r)
        {
            await using var stored = await store.GetAsync(bucket, Key(r), CancellationToken.None);
            return stored is not null;
        }

        async Task ExpireAsync()
        {
            await using var run = stack.Api.Services.CreateAsyncScope();
            await run.ServiceProvider.GetRequiredService<RecordingExpiry>().RunAsync(DateTimeOffset.UtcNow, CancellationToken.None);
        }

        await ExpireAsync();
        (await StoredFileAsync(other)).Should().BeFalse("no hold covers that chat");
        (await StoredFileAsync(binned)).Should().BeTrue();
        (await StoredFileAsync(expired)).Should().BeTrue();
        // For its people it is as gone as any other, and does not say what is kept.
        foreach (var (recording, status) in new[] { (binned, RecordingStatus.Deleted), (expired, RecordingStatus.Expired) })
        {
            var seen = await DataAsync(await ann.Client.GetAsync($"/api/v1/recordings/{recording.Id}"));
            ((RecordingStatus)seen.GetProperty("status").GetInt32()).Should().Be(status);
            seen.GetProperty("manifest").TryGetProperty("streams", out var _).Should().BeFalse();
            (await ann.Client.GetAsync($"/api/v1/recordings/{recording.Id}/files/audio-a.webm")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await ann.Client.PostAsync($"/api/v1/recordings/{recording.Id}/restore", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        }

        await DataAsync(await officer.Client.PostAsync($"/api/v1/admin/compliance/holds/{hold}/release", null));
        await ExpireAsync();
        (await StoredFileAsync(binned)).Should().BeTrue("a released hold still keeps for its delay");
        await PassDelayAsync(ann.Tenant, hold);
        await ExpireAsync();
        (await StoredFileAsync(binned)).Should().BeFalse();
        (await StoredFileAsync(expired)).Should().BeFalse();
    }

    [Fact]
    public async Task A_search_finds_files_put_straight_into_a_channels_files_tab_and_the_export_carries_them()
    {
        // BUG-356: such a file has no message, so a search of messages never met it.
        var tenant = "held-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var officer = await PersonAsync(tenant, "Olga", ["Chat.ComplianceReader"]);
        var place = await TeamAsync(ann, "Legal");
        var file = await LibraryAsync(ann, place, "Merger terms.txt", "first");
        await LibraryAsync(ann, place, "Lunch.txt", "soup");
        const RetentionLocations Where = RetentionLocations.Chats | RetentionLocations.ChannelMessages;
        async Task<JsonElement> SearchAsync(object query) =>
            await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/ediscovery/search", query));

        var found = await SearchAsync(new { text = "MERGER", locations = (int)Where });
        found.GetProperty("total").GetInt32().Should().Be(0);
        found.GetProperty("filesTotal").GetInt32().Should().Be(1);
        var hit = found.GetProperty("files").EnumerateArray().Single();
        hit.GetProperty("fileId").GetGuid().Should().Be(file);
        hit.GetProperty("teamName").GetString().Should().Be("Legal");
        hit.GetProperty("channelName").GetString().Should().Be("General");
        hit.GetProperty("authorName").GetString().Should().Be("Ann");
        (await SearchAsync(new { text = "merger", locations = (int)RetentionLocations.Chats })).GetProperty("filesTotal").GetInt32().Should().Be(0, "only chats were asked for");
        (await SearchAsync(new { senderIds = new[] { ann.Id }, locations = (int)Where })).GetProperty("filesTotal").GetInt32().Should().Be(2);
        (await SearchAsync(new { senderIds = new[] { officer.Id }, locations = (int)Where })).GetProperty("filesTotal").GetInt32().Should().Be(0);
        (await SearchAsync(new { text = "merger", to = DateTimeOffset.UtcNow.AddDays(-1), locations = (int)Where })).GetProperty("filesTotal").GetInt32().Should().Be(0);

        // Deleted: gone for a search too, unless a hold keeps it.
        await HoldAsync(officer, [], [place.Team]);
        await DataAsync(await ann.Client.DeleteAsync($"/api/v1/files/{file}"));
        await CleanAsync(DateTimeOffset.UtcNow.AddDays(1));
        (await SearchAsync(new { text = "merger", locations = (int)Where })).GetProperty("files").EnumerateArray().Single().GetProperty("deleted").GetBoolean().Should().BeTrue();

        var bytes = await (await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/ediscovery/export", new { text = "merger", locations = (int)Where })).Content.ReadAsByteArrayAsync();
        using var zip = new ZipArchive(new MemoryStream(bytes));
        async Task<string> ReadAsync(string name)
        {
            await using var stream = zip.GetEntry(name)!.Open();
            return await new StreamReader(stream).ReadToEndAsync();
        }

        var line = JsonDocument.Parse((await ReadAsync("files.jsonl")).Trim()).RootElement;
        line.GetProperty("name").GetString().Should().Be("Merger terms.txt");
        line.GetProperty("deletedAt").ValueKind.Should().Be(JsonValueKind.String);
        (await ReadAsync(line.GetProperty("path").GetString()!)).Should().Be("first");
        var manifest = JsonDocument.Parse(await ReadAsync("manifest.json")).RootElement;
        manifest.GetProperty("libraryFiles").GetInt32().Should().Be(1);
        manifest.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("name").GetString()).Should().Contain("files.jsonl");
    }
}
