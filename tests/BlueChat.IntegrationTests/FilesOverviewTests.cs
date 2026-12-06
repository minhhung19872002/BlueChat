using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>The Files screen (spec 8.7, T-123): recent, shared by me, in teams — only files of messages one may read.</summary>
[Collection(StackCollection.Name)]
public sealed class FilesOverviewTests(StackFixture stack)
{
    [Fact]
    public async Task Each_view_lists_readable_files_newest_first()
    {
        var tenant = "fo-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var ben = await PersonAsync(tenant, "Ben");
        var outsider = await PersonAsync(tenant, "Out");
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var chatFile = await FileUploadTests.UploadAsync(ann.Client, chat, "hop-dong.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
        var carrying = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "hợp đồng", attachmentIds = new[] { chatFile } }))).GetProperty("id").GetGuid();
        var cursor = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("changeCursor").GetInt64();

        var team = await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Pháp chế", firstChannelName = "Chung", memberIds = new[] { ann.Id } }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var (channelFile, _) = await FileUploadTests.UploadToChannelAsync(ben.Client, teamId, channel, "quy-dinh.txt", Encoding.UTF8.GetBytes("quy định"));
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "quy định mới", attachmentIds = new[] { channelFile!.Value } }));

        (await ViewAsync(ann, "recent")).Select(Name).Should().Equal("quy-dinh.txt", "hop-dong.pdf");
        (await ViewAsync(ann, "sharedByMe")).Select(Name).Should().Equal("hop-dong.pdf");
        (await ViewAsync(ben, "sharedByMe")).Select(Name).Should().Equal("quy-dinh.txt");
        var inTeams = (await ViewAsync(ann, "inTeams")).Single();
        inTeams.GetProperty("place").GetString().Should().Be("Pháp chế · Chung");
        (await ViewAsync(outsider, "recent")).Should().BeEmpty();

        // T-122: only the uploader renames (never into a program) or deletes; the file then leaves its messages.
        (await ben.Client.PutAsJsonAsync($"/api/v1/files/{chatFile}/name", new { name = "cua-toi.pdf" })).StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
        (await ann.Client.PutAsJsonAsync($"/api/v1/files/{chatFile}/name", new { name = "hop-dong.exe" })).StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest);
        (await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/files/{chatFile}/name", new { name = "hop-dong-da-ky.pdf" })))
            .GetProperty("name").GetString().Should().Be("hop-dong-da-ky.pdf");
        (await ViewAsync(ben, "recent")).Select(Name).Should().Contain("hop-dong-da-ky.pdf");
        // A chat already open learns of it: the message comes back through the change feed with the new name, unedited.
        var renamed = await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/changes?after={cursor}"));
        var again = renamed.GetProperty("messages").EnumerateArray().Single();
        again.GetProperty("id").GetGuid().Should().Be(carrying);
        again.GetProperty("attachments")[0].GetProperty("name").GetString().Should().Be("hop-dong-da-ky.pdf");
        again.GetProperty("editedAt").ValueKind.Should().Be(JsonValueKind.Null);
        cursor = renamed.GetProperty("changeCursor").GetInt64();
        await StackFixture.DataAsync(await ann.Client.DeleteAsync($"/api/v1/files/{chatFile}"));
        (await ViewAsync(ben, "recent")).Select(Name).Should().Equal("quy-dinh.txt");
        var deleted = (await StackFixture.DataAsync(await ben.Client.GetAsync($"/api/v1/chats/{chat}/changes?after={cursor}"))).GetProperty("messages")
            .EnumerateArray().Single();
        deleted.GetProperty("attachments").GetArrayLength().Should().Be(0);
        (await ben.Client.GetAsync($"/api/v1/files/{chatFile}/content")).StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private static string? Name(JsonElement file) => file.GetProperty("name").GetString();

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        return new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<List<JsonElement>> ViewAsync(Person person, string view) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync($"/api/v1/files/overview?view={view}"))).EnumerateArray().ToList();
}
