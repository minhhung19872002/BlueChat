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
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "hợp đồng", attachmentIds = new[] { chatFile } }));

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
