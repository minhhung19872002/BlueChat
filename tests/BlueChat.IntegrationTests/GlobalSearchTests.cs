using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>One search across BlueChat (spec 8.6, docs/00 D29): only what the searcher may read, filters, every kind.</summary>
[Collection(StackCollection.Name)]
public sealed class GlobalSearchTests(StackFixture stack)
{
    [Fact]
    public async Task Results_are_what_the_searcher_may_read_without_accents_or_case()
    {
        var (ann, ben, cat) = await PeopleAsync();
        var dan = await PersonAsync(ann.Tenant, "Dan");
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Kế toán", participantIds = new[] { ben.Id, dan.Id } })))
            .GetProperty("id").GetGuid();
        await SendAsync(ann, chat, "Kế hoạch quý một");
        await SendAsync(ben, chat, "x", $"""<p><span data-type="mention" data-id="{ann.Id}">@Ann</span> duyệt kế hoạch giúp</p>""");

        var benHits = await SearchAsync(ben, "ke hoach");
        benHits.GetProperty("messages").EnumerateArray().Select(item => item.GetProperty("text").GetString()).Should().HaveCount(2);
        benHits.GetProperty("messages")[0].GetProperty("place").GetString().Should().Be("Kế toán");
        (await SearchAsync(cat, "ke hoach")).GetProperty("messages").GetArrayLength().Should().Be(0);

        // Filters: mentions of me (with no words), from someone.
        var mine = await SearchAsync(ann, "", "&mentionsMe=true&scope=messages");
        mine.GetProperty("messages").EnumerateArray().Single().GetProperty("senderName").GetString().Should().Be("Ben");
        (await SearchAsync(ann, "hoach", $"&from={ann.Id}&scope=messages")).GetProperty("messages").EnumerateArray().Single()
            .GetProperty("text").GetString().Should().Be("Kế hoạch quý một");
        (await ann.Client.GetAsync("/api/v1/search?q=k")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        // A period alone (no words): the recent messages the searcher may read; one before them is not found.
        var lastWeek = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-7).ToString("O"));
        (await SearchAsync(ben, "", $"&after={lastWeek}&scope=messages")).GetProperty("messages").GetArrayLength().Should().Be(2);
        var later = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddMinutes(5).ToString("O"));
        (await SearchAsync(ben, "", $"&after={later}&scope=messages")).GetProperty("messages").GetArrayLength().Should().Be(0);

        // Someone added later without the history sees only what comes after.
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/members", new { userIds = new[] { cat.Id }, history = 0 }));
        await SendAsync(ann, chat, "kế hoạch mới cho Cat");
        (await SearchAsync(cat, "ke hoach")).GetProperty("messages").EnumerateArray().Select(item => item.GetProperty("text").GetString())
            .Should().Equal("kế hoạch mới cho Cat");

        // Channels: a private channel's posts stay with its people; teams and channels and people are found by name.
        var team = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Tài chính", firstChannelName = "Chung", memberIds = new[] { ben.Id } }));
        var teamId = team.GetProperty("id").GetGuid();
        var secret = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels",
            new { name = "Ngân sách kín", type = (int)ChannelType.Private }))).GetProperty("id").GetGuid();
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{secret}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "ngân sách năm sau" }));
        var annBudget = (await SearchAsync(ann, "ngan sach")).GetProperty("messages").EnumerateArray().Single();
        annBudget.GetProperty("place").GetString().Should().Be("Tài chính · Ngân sách kín");
        annBudget.GetProperty("channelId").GetGuid().Should().Be(secret);
        (await SearchAsync(ben, "ngan sach")).GetProperty("messages").GetArrayLength().Should().Be(0);
        (await SearchAsync(ben, "ngan sach")).GetProperty("teams").GetArrayLength().Should().Be(0);
        (await SearchAsync(ann, "ngan sach")).GetProperty("teams").EnumerateArray().Single().GetProperty("channelId").GetGuid().Should().Be(secret);
        (await SearchAsync(ben, "tai chinh")).GetProperty("teams").EnumerateArray().Single().GetProperty("teamId").GetGuid().Should().Be(teamId);
        (await SearchAsync(cat, "tai chinh")).GetProperty("teams").GetArrayLength().Should().Be(0);
        (await SearchAsync(cat, "ben")).GetProperty("people").EnumerateArray().Select(item => item.GetProperty("displayName").GetString()).Should().Equal("Ben");

        // Files by name, with the same reading rights.
        var file = await FileUploadTests.UploadAsync(ann.Client, chat, "bao-cao-quy.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = new[] { file } }));
        (await SearchAsync(ben, "bao-cao")).GetProperty("files").EnumerateArray().Single().GetProperty("fileId").GetGuid().Should().Be(file);
        var outsider = await PersonAsync("gs-" + Guid.NewGuid().ToString("N")[..10], "Out");
        (await SearchAsync(outsider, "bao-cao")).GetProperty("files").GetArrayLength().Should().Be(0);
    }

    private sealed record Person(HttpClient Client, Guid Id, string Tenant);

    private async Task<(Person Ann, Person Ben, Person Cat)> PeopleAsync()
    {
        var tenant = "gs-" + Guid.NewGuid().ToString("N")[..10];
        return (await PersonAsync(tenant, "Ann"), await PersonAsync(tenant, "Ben"), await PersonAsync(tenant, "Cat"));
    }

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        return new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid(), tenant);
    }

    private static async Task SendAsync(Person author, Guid chat, string text, string? html = null) =>
        await StackFixture.DataAsync(await author.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text, html }));

    private static async Task<JsonElement> SearchAsync(Person person, string query, string extra = "") =>
        await StackFixture.DataAsync(await person.Client.GetAsync($"/api/v1/search?q={Uri.EscapeDataString(query)}{extra}"));
}
