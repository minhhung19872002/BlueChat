using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Searches look inside what a message carries beside its own words: forwarded copies, a poll's answers, a card, a post's
/// subject, file names (BUG-301 for eDiscovery, BUG-302 for people's own searches).</summary>
[Collection(StackCollection.Name)]
public sealed class CarriedContentSearchTests(StackFixture stack)
{
    private const int Everywhere = (int)(RetentionLocations.Chats | RetentionLocations.ChannelMessages);

    private sealed record Person(HttpClient Client, Guid Id);

    private static string NewTenant() => "carry-" + Guid.NewGuid().ToString("N")[..10];

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<Guid> ChatAsync(Person from, Person to) =>
        (await DataAsync(await from.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = to.Id }))).GetProperty("id").GetGuid();

    private static async Task<Guid> SendAsync(Person who, Guid chat, object body) =>
        (await DataAsync(await who.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", body))).GetProperty("id").GetGuid();

    private static Task<Guid> SayAsync(Person who, Guid chat, string text) =>
        SendAsync(who, chat, new { clientMessageId = Guid.CreateVersion7(), text, importance = 0 });

    private static Task<Guid> ForwardAsync(Person who, Guid chat, Guid sourceChat, Guid sourceMessage, string text = "") =>
        SendAsync(who, chat, new { clientMessageId = Guid.CreateVersion7(), text, importance = 0, forward = new[] { new { conversationId = sourceChat, messageId = sourceMessage } } });

    /// <summary>Changes one stored message, for what no request here can make: copies as another version stores them, an app's card.</summary>
    private async Task ChangeAsync(Guid messageId, Action<UpdateSettersBuilder<ChatMessage>> change)
    {
        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.Messages.IgnoreQueryFilters().Where(m => m.Id == messageId).ExecuteUpdateAsync(change)).Should().Be(1);
        }
    }

    private static async Task<JsonElement> DiscoverAsync(Person officer, string text, int locations = Everywhere) =>
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/ediscovery/search", new { text, locations }));

    private static Guid[] Found(JsonElement result)
    {
        var ids = result.GetProperty("first").EnumerateArray().Select(h => h.GetProperty("messageId").GetGuid()).ToArray();
        result.GetProperty("total").GetInt32().Should().Be(ids.Length);
        return ids;
    }

    private static async Task<List<JsonElement>> SearchAsync(Person who, string text, string more = "") =>
        [.. (await DataAsync(await who.Client.GetAsync($"/api/v1/search?scope=messages&q={Uri.EscapeDataString(text)}{more}"))).GetProperty("messages").EnumerateArray()];

    private static async Task<Guid[]> SearchChatAsync(Person who, Guid chat, string text) =>
        [.. (await DataAsync(await who.Client.GetAsync($"/api/v1/chats/{chat}/search?q={Uri.EscapeDataString(text)}"))).EnumerateArray()
            .Select(m => m.GetProperty("id").GetGuid())];

    private static Guid Id(JsonElement hit) => hit.GetProperty("messageId").GetGuid();

    [Fact]
    public async Task EDiscovery_finds_words_a_writer_and_a_subject_inside_forwarded_copies_and_exports_them()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bôb Đặng");
        var cat = await PersonAsync(tenant, "Cat");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var source = await ChatAsync(ann, bob);
        var target = await ChatAsync(ann, cat);
        var original = await SayAsync(bob, source, "Hồ sơ \"sáp nhập\" 100%");
        var copy = await ForwardAsync(ann, target, source, original);

        Found(await DiscoverAsync(officer, "ho so \"SAP nhap\" 100%")).Should().BeEquivalentTo([original, copy]);
        Found(await DiscoverAsync(officer, "bob dang")).Should().Equal([copy], "the writer's name is part of the copy");
        // Only what people wrote counts, not how the copy is stored.
        foreach (var stored in new[] { "senderId", "bodyHtml", "sentAt", "<p>" })
        {
            Found(await DiscoverAsync(officer, stored)).Should().BeEmpty();
        }

        // What the officer sees of it: the copy, whose own text is empty.
        var hit = (await DiscoverAsync(officer, "sap nhap")).GetProperty("first").EnumerateArray().Single(h => Id(h) == copy);
        hit.GetProperty("text").GetString().Should().BeEmpty();
        var part = hit.GetProperty("parts").EnumerateArray().Single();
        part.GetProperty("kind").GetString().Should().Be("forwarded");
        part.GetProperty("text").GetString().Should().Be("Hồ sơ \"sáp nhập\" 100%");
        part.GetProperty("writerName").GetString().Should().Be("Bôb Đặng");

        // A copy of a channel post keeps its subject; one made before copies kept the writer's name goes by who they are.
        await ChangeAsync(copy, set => set.SetProperty(m => m.ForwardedFrom, $$"""
            [{"conversationId":"{{source}}","messageId":"{{original}}","senderId":"{{bob.Id}}","sentAt":"2026-12-01T00:00:00+00:00","bodyHtml":"<p>x</p>","bodyText":"xyz","subject":"Kế hoạch mật"}]
            """));
        hit = (await DiscoverAsync(officer, "ke hoach mat")).GetProperty("first").EnumerateArray().Single();
        Id(hit).Should().Be(copy);
        hit.GetProperty("parts")[0].GetProperty("subject").GetString().Should().Be("Kế hoạch mật");
        hit.GetProperty("parts")[0].GetProperty("writerName").GetString().Should().Be("Bôb Đặng");
        Found(await DiscoverAsync(officer, "bob dang")).Should().Equal(copy);

        // Deleted by its sender: still found, as any message.
        await DataAsync(await ann.Client.DeleteAsync($"/api/v1/chats/{target}/messages/{copy}"));
        Found(await DiscoverAsync(officer, "ke hoach mat")).Should().Equal(copy);
        Found(await DiscoverAsync(officer, "ke hoach mat", (int)RetentionLocations.ChannelMessages)).Should().BeEmpty("the copy is in a chat");

        var line = (await ExportAsync(officer, "ke hoach mat")).Single();
        var forwarded = line.GetProperty("forwarded").EnumerateArray().Single();
        forwarded.GetProperty("bodyText").GetString().Should().Be("xyz");
        forwarded.GetProperty("subject").GetString().Should().Be("Kế hoạch mật");
        forwarded.GetProperty("senderName").GetString().Should().Be("Bôb Đặng");

        // Not for others: another organisation's officer, or someone without the permission.
        var elsewhere = await PersonAsync(NewTenant(), "Elsewhere", ["Chat.ComplianceReader"]);
        Found(await DiscoverAsync(elsewhere, "ke hoach mat")).Should().BeEmpty();
        Found(await DiscoverAsync(elsewhere, "bob dang")).Should().BeEmpty();
        (await ann.Client.PostAsJsonAsync("/api/v1/admin/compliance/ediscovery/search", new { text = "ke hoach mat", locations = Everywhere })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);

        // Removed by retention: gone from the copy too.
        await ChangeAsync(copy, set => set.SetProperty(m => m.PurgedAt, DateTimeOffset.UtcNow));
        Found(await DiscoverAsync(officer, "ke hoach mat")).Should().BeEmpty();
    }

    [Fact]
    public async Task EDiscovery_finds_poll_answers_cards_subjects_and_file_names()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var chat = await ChatAsync(ann, bob);
        var poll = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/polls",
            new { clientMessageId = Guid.CreateVersion7(), question = "Đi đâu?", options = new[] { "Đà Nẵng", "Huế" } }))).GetProperty("id").GetGuid();
        var card = await SayAsync(ann, chat, "Build finished");
        await ChangeAsync(card, set => set.SetProperty(m => m.Card, """
            {"type":"AdaptiveCard","version":"1.5","body":[{"type":"Container","items":[{"type":"TextBlock","text":"Ngân sách quý"}]},
            {"type":"FactSet","facts":[{"title":"Người duyệt","value":"Thúy Hạnh"}]}],"actions":[{"type":"Action.Submit","title":"Phê duyệt","data":{"text":"internal-token"}}]}
            """));
        var fileId = await FileUploadTests.UploadAsync(ann.Client, chat, "Lương tháng.txt", Encoding.UTF8.GetBytes("1"));
        var file = await SendAsync(ann, chat, new { clientMessageId = Guid.CreateVersion7(), text = "", importance = 0, attachmentIds = new[] { fileId } });
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "T", firstChannelName = "Chung", memberIds = new[] { bob.Id } }));
        var (teamId, channelId) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var created = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channelId}/posts",
            new { clientMessageId = Guid.CreateVersion7(), subject = "Tái cấu trúc", text = "Đọc nhé" })));
        var post = created.GetProperty("post").GetProperty("id").GetGuid();
        await DataAsync(await bob.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channelId}/posts/{created.GetProperty("postId").GetGuid()}/replies",
            new { clientMessageId = Guid.CreateVersion7(), text = "ok" }));

        foreach (var (words, message, kind, shown) in new[] { ("da nang", poll, "poll", "Đà Nẵng"), ("ngan sach", card, "card", "Ngân sách quý"), ("thuy hanh", card, "card", "Thúy Hạnh"),
            ("phe duyet", card, "card", "Phê duyệt"), ("luong thang", file, "file", "Lương tháng.txt"), ("tai cau truc", post, "subject", "Tái cấu trúc") })
        {
            var result = await DiscoverAsync(officer, words);
            Found(result).Should().Equal([message], words);
            var part = result.GetProperty("first")[0].GetProperty("parts").EnumerateArray().Single();
            part.GetProperty("kind").GetString().Should().Be(kind);
            part.GetProperty("text").GetString().Should().Contain(shown);
        }

        Found(await DiscoverAsync(officer, "TextBlock")).Should().BeEmpty();
        Found(await DiscoverAsync(officer, "internal-token")).Should().BeEmpty("what a button sends back is not shown to anyone");
        var line = (await ExportAsync(officer, "da nang")).Single();
        line.GetProperty("poll").GetProperty("question").GetString().Should().Be("Đi đâu?");
        line.GetProperty("poll").GetProperty("options")[0].GetProperty("text").GetString().Should().Be("Đà Nẵng");

        var elsewhere = await PersonAsync(NewTenant(), "Elsewhere", ["Chat.ComplianceReader"]);
        foreach (var words in new[] { "da nang", "ngan sach", "luong thang", "tai cau truc" })
        {
            Found(await DiscoverAsync(elsewhere, words)).Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Quotes_backslashes_and_line_breaks_in_a_copy_are_found_as_written()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cat = await PersonAsync(tenant, "Cat");
        var source = await ChatAsync(ann, bob);
        var target = await ChatAsync(ann, cat);
        var copy = await ForwardAsync(ann, target, source, await SayAsync(bob, source, "C:\\new \"x\"\now 50%"));

        foreach (var words in new[] { "c:\\new \"X\"", "\" ow", "50%", "\\new" })
        {
            (await SearchAsync(cat, words)).Select(Id).Should().Equal([copy], words);
        }

        // Nothing is made up from how the copy is stored: "\n" is no letter n, and words do not run from one part into the next.
        foreach (var words in new[] { "now", "\", \"", "5_%", "%\"" })
        {
            (await SearchAsync(cat, words)).Should().BeEmpty(words);
        }
    }

    [Fact]
    public async Task People_find_forwarded_copies_they_may_read_and_no_others()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bôb Đặng");
        var cat = await PersonAsync(tenant, "Cat");
        var dan = await PersonAsync(tenant, "Dan");
        var eve = await PersonAsync(tenant, "Eve");
        var source = await ChatAsync(ann, bob);
        var original = await SayAsync(bob, source, "Hồ sơ sáp nhập");
        var group = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Nhóm", participantIds = new[] { cat.Id, eve.Id } }))).GetProperty("id").GetGuid();
        var copy = await ForwardAsync(ann, group, source, original, "xem nhé");

        var hit = (await SearchAsync(cat, "SAP nhap")).Single();
        Id(hit).Should().Be(copy);
        hit.GetProperty("text").GetString().Should().Contain("xem nhé").And.Contain("Hồ sơ sáp nhập", "the reader sees why it was found");
        Id((await SearchAsync(cat, "bob dang")).Single()).Should().Be(copy);
        (await SearchAsync(cat, "senderId")).Should().BeEmpty();
        (await SearchChatAsync(cat, group, "sap nhap")).Should().Equal(copy);
        (await SearchChatAsync(cat, group, "bob dang")).Should().Equal(copy);
        // Ann reads both, newest first, and pages through them.
        (await SearchAsync(ann, "sap nhap")).Select(Id).Should().Equal(copy, original);
        (await SearchAsync(ann, "sap nhap", $"&from={bob.Id}")).Select(Id).Should().Equal([original], "Ann sent the copy, not Bob");
        // The writer is not in the group: only the message he wrote.
        (await SearchAsync(bob, "sap nhap")).Select(Id).Should().Equal(original);
        // Added later without the history: not what came before.
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{group}/members", new { userIds = new[] { dan.Id }, history = 0 }));
        (await SearchAsync(dan, "sap nhap")).Should().BeEmpty();
        (await SearchChatAsync(dan, group, "sap nhap")).Should().BeEmpty();
        (await SearchAsync(await PersonAsync(NewTenant(), "Out"), "sap nhap")).Should().BeEmpty();
        // A subject kept with the copy.
        await ChangeAsync(copy, set => set.SetProperty(m => m.ForwardedFrom, $$"""
            [{"conversationId":"{{source}}","messageId":"{{original}}","senderId":"{{bob.Id}}","sentAt":"2026-12-01T00:00:00+00:00","bodyHtml":"<p>x</p>","bodyText":"xyz","subject":"Kế hoạch mật"}]
            """));
        Id((await SearchAsync(cat, "ke hoach mat")).Single()).Should().Be(copy);

        // Deleted: nobody finds it.
        await DataAsync(await ann.Client.DeleteAsync($"/api/v1/chats/{group}/messages/{copy}"));
        (await SearchAsync(cat, "sap nhap")).Should().BeEmpty();
        (await SearchChatAsync(cat, group, "sap nhap")).Should().BeEmpty();
    }

    [Fact]
    public async Task People_find_poll_answers_cards_and_post_subjects_where_they_read()
    {
        var tenant = NewTenant();
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var cat = await PersonAsync(tenant, "Cat");
        var chat = await ChatAsync(ann, bob);
        var poll = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/polls",
            new { clientMessageId = Guid.CreateVersion7(), question = "Đi đâu?", options = new[] { "Đà Nẵng", "Huế" } }))).GetProperty("id").GetGuid();
        var card = await SayAsync(ann, chat, "Build finished");
        await ChangeAsync(card, set => set.SetProperty(m => m.Card, """{"type":"AdaptiveCard","version":"1.5","body":[{"type":"TextBlock","text":"Ngân sách quý"}]}"""));
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "T", firstChannelName = "Chung", memberIds = new[] { bob.Id } }));
        var teamId = team.GetProperty("id").GetGuid();
        var secret = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Kín", type = (int)ChannelType.Private }))).GetProperty("id").GetGuid();
        async Task<Guid> PostAsync(Guid channel, string subject) => (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts",
            new { clientMessageId = Guid.CreateVersion7(), subject, text = "Đọc nhé" }))).GetProperty("post").GetProperty("id").GetGuid();
        var open = await PostAsync(team.GetProperty("channels")[0].GetProperty("id").GetGuid(), "Tái cấu trúc");
        var closed = await PostAsync(secret, "Tái cấu trúc kín");

        Id((await SearchAsync(bob, "da nang")).Single()).Should().Be(poll);
        Id((await SearchAsync(bob, "ngan sach")).Single()).Should().Be(card);
        (await SearchChatAsync(bob, chat, "da nang")).Should().Equal(poll);
        (await SearchChatAsync(bob, chat, "ngan sach")).Should().Equal(card);
        (await SearchAsync(bob, "tai cau truc")).Select(Id).Should().Equal([open], "the private channel is not his to read");
        (await SearchAsync(ann, "tai cau truc")).Select(Id).Should().Equal(closed, open);
        foreach (var words in new[] { "da nang", "ngan sach", "tai cau truc" })
        {
            (await SearchAsync(cat, words)).Should().BeEmpty();
        }
    }

    private static async Task<List<JsonElement>> ExportAsync(Person officer, string text)
    {
        var bytes = await (await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/ediscovery/export", new { text, locations = Everywhere })).Content.ReadAsByteArrayAsync();
        using var zip = new ZipArchive(new MemoryStream(bytes));
        using var reader = new StreamReader(zip.GetEntry("messages.jsonl")!.Open());
        return [.. (await reader.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement)];
    }
}
