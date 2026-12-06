using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>eDiscovery finds words even after edits and deletes, and exports them with SHA-256 digests (T-252, docs/00 D58).</summary>
[Collection(StackCollection.Name)]
public sealed class EDiscoveryTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    [Fact]
    public async Task A_search_finds_edited_and_deleted_messages_and_the_export_carries_their_versions_with_a_digest()
    {
        var tenant = "edisc-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var admin = await PersonAsync(tenant, "Admin", ["Chat.Admin"]);
        var other = await PersonAsync("edisc-" + Guid.NewGuid().ToString("N")[..10], "Elsewhere");
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        async Task<Guid> SendAsync(Person who, Guid c, string text) =>
            (await DataAsync(await who.Client.PostAsJsonAsync($"/api/v1/chats/{c}/messages", new { clientMessageId = Guid.NewGuid(), text, importance = 0 })))
            .GetProperty("id").GetGuid();
        var edited = await SendAsync(ann, chat, "the merger is on, 100% sure");
        await DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{edited}", new { text = "lunch at noon" }));
        var deleted = await SendAsync(bob, chat, "keep the merger quiet");
        await DataAsync(await bob.Client.DeleteAsync($"/api/v1/chats/{chat}/messages/{deleted}"));
        await SendAsync(ann, chat, "nothing to see");
        // A message about the merger with a file attached: the export carries the file and its digest (T-252).
        var fileBytes = System.Text.Encoding.UTF8.GetBytes("term sheet v3");
        var fileId = await FileUploadTests.UploadAsync(ann.Client, chat, "terms/../sheet.txt", fileBytes);
        var withFile = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.NewGuid(), text = "merger terms attached", importance = 0, attachmentIds = new[] { fileId } }))).GetProperty("id").GetGuid();
        var otherChat = (await DataAsync(await other.Client.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
        await SendAsync(other, otherChat, "merger elsewhere");

        // Only those with the eDiscovery permission.
        var query = new { text = "MERGER", locations = (int)(RetentionLocations.Chats | RetentionLocations.ChannelMessages) };
        (await ann.Client.PostAsJsonAsync("/api/v1/admin/compliance/ediscovery/search", query)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.Client.PostAsJsonAsync("/api/v1/admin/compliance/ediscovery/search", query)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "reading people's messages is the compliance role's, not every admin's");
        var found = await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/ediscovery/search", query));
        found.GetProperty("total").GetInt32().Should().Be(3, "the edited-away words, the deleted message and the one with a file, not the other organisation's");
        var hits = found.GetProperty("first").EnumerateArray().ToList();
        hits.Single(h => h.GetProperty("messageId").GetGuid() == deleted).GetProperty("deleted").GetBoolean().Should().BeTrue();
        hits.Single(h => h.GetProperty("messageId").GetGuid() == edited).GetProperty("versions").GetInt32().Should().Be(1);
        (await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/ediscovery/search", new { text = "100%", locations = 1 })).StatusCode
            .Should().Be(HttpStatusCode.OK);
        (await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/ediscovery/search", new { text = "0%", locations = 1 })))
            .GetProperty("total").GetInt32().Should().Be(1, "% is matched as written, not as a wildcard");

        // The export: messages.jsonl with versions, and its SHA-256 in the manifest.
        var zipBytes = await (await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/ediscovery/export", query)).Content.ReadAsByteArrayAsync();
        using var zip = new ZipArchive(new MemoryStream(zipBytes));
        byte[] Read(string name)
        {
            using var stream = zip.GetEntry(name)!.Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return copy.ToArray();
        }

        var messages = Read("messages.jsonl");
        var manifest = JsonDocument.Parse(Read("manifest.json")).RootElement;
        manifest.GetProperty("messages").GetInt32().Should().Be(3);
        manifest.GetProperty("files")[0].GetProperty("sha256").GetString().Should().Be(Convert.ToHexStringLower(SHA256.HashData(messages)));
        var lines = System.Text.Encoding.UTF8.GetString(messages).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        var first = lines.Single(l => l.GetProperty("id").GetGuid() == edited);
        first.GetProperty("text").GetString().Should().Be("lunch at noon");
        first.GetProperty("versions")[0].GetProperty("text").GetString().Should().Be("the merger is on, 100% sure");
        lines.Single(l => l.GetProperty("id").GetGuid() == deleted).GetProperty("deletedAt").ValueKind.Should().NotBe(JsonValueKind.Null);
        var attachment = lines.Single(l => l.GetProperty("id").GetGuid() == withFile).GetProperty("attachments").EnumerateArray().Single();
        var path = attachment.GetProperty("path").GetString()!;
        path.Should().StartWith($"files/{fileId:N}/").And.NotContain("..").And.Contain("sheet.txt");
        Read(path).Should().Equal(fileBytes);
        manifest.GetProperty("files").EnumerateArray().Single(f => f.GetProperty("name").GetString() == path).GetProperty("sha256").GetString()
            .Should().Be(Convert.ToHexStringLower(SHA256.HashData(fileBytes)));
    }
}
