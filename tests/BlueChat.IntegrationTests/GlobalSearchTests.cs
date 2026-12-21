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
        var found = (await SearchAsync(ben, "bao-cao")).GetProperty("files").EnumerateArray().Single();
        found.GetProperty("fileId").GetGuid().Should().Be(file);
        // Its type and whether it shows inline, for the grid's picture (T-847).
        found.GetProperty("contentType").GetString().Should().Be("application/pdf");
        found.GetProperty("inline").GetBoolean().Should().BeTrue(); // PDFs open in the browser; only images get a picture
        var outsider = await PersonAsync("gs-" + Guid.NewGuid().ToString("N")[..10], "Out");
        (await SearchAsync(outsider, "bao-cao")).GetProperty("files").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Messages_narrow_to_a_team_or_channel_and_page_past_the_first_results()
    {
        var (ann, ben, cat) = await PeopleAsync();
        var team = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = new[] { ben.Id } })))
            .GetProperty("id").GetGuid();
        async Task<Guid> ChannelAsync(string name) => (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels",
            new { name, type = (int)ChannelType.Standard }))).GetProperty("id").GetGuid();
        var (inbound, outbound) = (await ChannelAsync("Nhập"), await ChannelAsync("Xuất"));
        async Task PostAsync(Guid channel, string text) => await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{channel}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text }));
        for (var i = 1; i <= 3; i++)
        {
            await PostAsync(inbound, $"phiếu kho số {i}");
        }

        await PostAsync(outbound, "phiếu kho xuất 1");
        await PostAsync(outbound, "phiếu kho xuất 2");
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Kho", participantIds = new[] { ben.Id, cat.Id } })))
            .GetProperty("id").GetGuid();
        await SendAsync(ann, chat, "phiếu kho trong chat");

        // In one team, in one of its channels; a channel needs its team; the team alone needs no words.
        (await SearchAsync(ben, "phieu kho", $"&scope=messages&teamId={team}")).GetProperty("messages").GetArrayLength().Should().Be(5);
        (await SearchAsync(ben, "phieu kho", $"&scope=messages&teamId={team}&channelId={outbound}")).GetProperty("messages").EnumerateArray()
            .Select(hit => hit.GetProperty("text").GetString()).Should().Equal("phiếu kho xuất 2", "phiếu kho xuất 1");
        (await SearchAsync(ben, "", $"&scope=messages&teamId={team}&channelId={inbound}")).GetProperty("messages").GetArrayLength().Should().Be(3);
        (await ben.Client.GetAsync($"/api/v1/search?q=phieu&scope=messages&channelId={outbound}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        // T-364: posts with a file of one kind, words not needed; an unknown kind is refused.
        var (sheet, _) = await FileUploadTests.UploadToChannelAsync(ann.Client, team, outbound, "ton-kho.xlsx", Encoding.ASCII.GetBytes("PK\u0003\u0004"));
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{outbound}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "bảng tồn kho", attachmentIds = new[] { sheet!.Value } }));
        (await SearchAsync(ben, "", $"&scope=messages&teamId={team}&channelId={outbound}&fileType=spreadsheet")).GetProperty("messages").EnumerateArray()
            .Select(hit => hit.GetProperty("text").GetString()).Should().Equal("bảng tồn kho");
        (await SearchAsync(ben, "", $"&scope=messages&teamId={team}&channelId={outbound}&fileType=pdf")).GetProperty("messages").GetArrayLength().Should().Be(0);
        (await ben.Client.GetAsync($"/api/v1/search?q=&scope=messages&teamId={team}&fileType=movie")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var outsider = await PersonAsync(ann.Tenant, "Dan");
        (await SearchAsync(outsider, "phieu kho", $"&scope=messages&teamId={team}")).GetProperty("messages").GetArrayLength().Should().Be(0, "not in the team");

        // Two at a time, newest first, each once, until nothing is left.
        var seen = new List<string>();
        string? cursor = null;
        for (var page = 0; page < 5; page++)
        {
            var found = await SearchAsync(ben, "phieu kho", "&scope=messages&limit=2" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
            seen.AddRange(found.GetProperty("messages").EnumerateArray().Select(hit => hit.GetProperty("text").GetString()!));
            cursor = found.GetProperty("next").GetString();
            if (cursor is null)
            {
                break;
            }
        }

        seen.Should().Equal("phiếu kho trong chat", "phiếu kho xuất 2", "phiếu kho xuất 1", "phiếu kho số 3", "phiếu kho số 2", "phiếu kho số 1");
        cursor.Should().BeNull();
        (await ben.Client.GetAsync("/api/v1/search?q=phieu&scope=messages&cursor=nonsense")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ben.Client.GetAsync($"/api/v1/search?q=phieu&scope=all&cursor={DateTimeOffset.UtcNow.UtcTicks}_{Guid.Empty:N}_{Guid.Empty:N}"))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "a cursor goes with one list");

        // Files page the same way.
        for (var i = 0; i < 3; i++)
        {
            var file = await FileUploadTests.UploadAsync(ann.Client, chat, $"phieu-{i}.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
            await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = new[] { file } }));
        }

        var first = await SearchAsync(ben, "phieu-", "&scope=files&limit=2");
        var second = await SearchAsync(ben, "phieu-", "&scope=files&limit=2&cursor=" + Uri.EscapeDataString(first.GetProperty("next").GetString()!));
        first.GetProperty("files").EnumerateArray().Concat(second.GetProperty("files").EnumerateArray()).Select(hit => hit.GetProperty("name").GetString())
            .Should().Equal("phieu-2.pdf", "phieu-1.pdf", "phieu-0.pdf");
        second.GetProperty("next").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private sealed record Person(HttpClient Client, Guid Id, string Tenant);

    [Fact]
    public async Task Subject_finds_channel_posts_by_their_subject_and_a_chat_narrows_to_one_group_chat()
    {
        // T-709: "Subject:" on post subjects, "In:" a group chat.
        var (ann, ben, cat) = await PeopleAsync();
        var created = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "General", memberIds = new[] { ben.Id } }));
        var (team, channel) = (created.GetProperty("id").GetGuid(), created.GetProperty("channels")[0].GetProperty("id").GetGuid());
        async Task<Guid> PostAsync(string? subject, string text) => (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync(
            $"/api/v1/teams/{team}/channels/{channel}/posts", new { clientMessageId = Guid.CreateVersion7(), subject, text }))).GetProperty("postId").GetGuid();
        await PostAsync("Kế hoạch quý I", "bản nháp");
        await PostAsync(null, "kế hoạch không có tiêu đề");
        await PostAsync("Ngân sách", "kế hoạch chi");

        var bySubject = (await SearchAsync(ben, "", "&scope=messages&subject=ke%20hoach")).GetProperty("messages").EnumerateArray().ToList();
        bySubject.Select(hit => hit.GetProperty("text").GetString()).Should().Equal("bản nháp");
        (await SearchAsync(ben, "ban", "&scope=messages&subject=ngan%20sach")).GetProperty("messages").GetArrayLength().Should().Be(0, "words and subject both");
        (await SearchAsync(cat, "", "&scope=messages&subject=ke%20hoach")).GetProperty("messages").GetArrayLength().Should().Be(0, "Cat reads no such channel");

        var group = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Kho", participantIds = new[] { ben.Id, cat.Id } })))
            .GetProperty("id").GetGuid();
        var dan = await PersonAsync(ann.Tenant, "Dan");
        var other = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Khác", participantIds = new[] { ben.Id, dan.Id } })))
            .GetProperty("id").GetGuid();
        await SendAsync(ann, group, "kiểm kê tháng 12");
        await SendAsync(ann, other, "kiểm kê nơi khác");
        (await SearchAsync(ben, "kiem ke", $"&scope=messages&chatId={group}")).GetProperty("messages").EnumerateArray()
            .Select(hit => hit.GetProperty("text").GetString()).Should().Equal("kiểm kê tháng 12");
        (await SearchAsync(cat, "kiem ke", $"&scope=messages&chatId={other}")).GetProperty("messages").GetArrayLength().Should().Be(0, "not Cat's chat");
        (await ben.Client.GetAsync($"/api/v1/search?q=kiem&chatId={group}&teamId={team}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Messages_about_apps_and_bots_can_be_left_out()
    {
        // T-710: "hide messages about apps and bots".
        var (ann, ben, cat) = await PeopleAsync();
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Builds", participantIds = new[] { ben.Id, cat.Id } })))
            .GetProperty("id").GetGuid();
        var hook = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/webhooks", new { name = "CI", conversationId = chat }));
        (await stack.Client(language: "en").PostAsync(new Uri(hook.GetProperty("url").GetString()!).PathAndQuery,
            new StringContent("""{"text":"build report green"}""", Encoding.UTF8, "application/json"))).StatusCode.Should().Be(HttpStatusCode.OK);
        await SendAsync(ann, chat, "build report looks fine");

        (await SearchAsync(ben, "build report", "&scope=messages")).GetProperty("messages").GetArrayLength().Should().Be(2);
        (await SearchAsync(ben, "build report", "&scope=messages&hideApps=true")).GetProperty("messages").EnumerateArray()
            .Select(hit => hit.GetProperty("text").GetString()).Should().Equal("build report looks fine");
    }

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
