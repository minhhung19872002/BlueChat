using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Newest-first paging, and search in a chat (T-044) that ignores case and Vietnamese accents.</summary>
[Collection(StackCollection.Name)]
public sealed class ChatPagingAndSearchTests(StackFixture stack)
{
    [Fact]
    public async Task Paging_backwards_from_the_newest_message_walks_the_whole_history()
    {
        var (alice, _, chat) = await DirectChatAsync();
        for (var i = 1; i <= 120; i++)
        {
            await SendAsync(alice, chat, $"m{i}");
        }

        var newest = await PageAsync(alice, chat, $"beforeSequence={long.MaxValue}&limit=50");
        Sequences(newest).Should().Equal(Enumerable.Range(71, 50).Select(n => (long)n));
        newest.GetProperty("hasMore").GetBoolean().Should().BeTrue();
        newest.GetProperty("newestSequence").GetInt64().Should().Be(120);

        var middle = await PageAsync(alice, chat, "beforeSequence=71&limit=50");
        Sequences(middle).Should().Equal(Enumerable.Range(21, 50).Select(n => (long)n));
        var oldest = await PageAsync(alice, chat, "beforeSequence=21&limit=50");
        Sequences(oldest).Should().Equal(Enumerable.Range(1, 20).Select(n => (long)n));
        oldest.GetProperty("hasMore").GetBoolean().Should().BeFalse();

        // Jumping to an old message: a page around it, then newer pages forward.
        var around = await PageAsync(alice, chat, "beforeSequence=36&limit=10");
        Sequences(around).Should().Equal(Enumerable.Range(26, 10).Select(n => (long)n));
        Sequences(await PageAsync(alice, chat, "afterSequence=35&limit=5")).Should().Equal(36L, 37, 38, 39, 40);
    }

    [Fact]
    public async Task Search_ignores_case_and_accents_treats_wildcards_literally_and_respects_what_the_reader_may_see()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var meeting = await SendAsync(alice, chat, "Họp với anh Đặng lúc 9 giờ");
        var percent = await SendAsync(bob, chat, "dang chạy thử 100% xong");
        await SendAsync(bob, chat, "không liên quan");
        var deleted = await SendAsync(alice, chat, "Đặng đã xoá");
        await StackFixture.DataAsync(await alice.Client.DeleteAsync($"/api/v1/chats/{chat}/messages/{deleted}"));

        (await SearchAsync(bob, chat, "dang")).Should().Equal(percent, meeting);
        (await SearchAsync(bob, chat, "ĐẶNG")).Should().Equal(percent, meeting);
        (await SearchAsync(bob, chat, "hop voi")).Should().Equal(meeting);
        (await SearchAsync(bob, chat, "100%")).Should().Equal(percent);
        (await SearchAsync(bob, chat, "1_0")).Should().BeEmpty();
        (await bob.Client.GetAsync($"/api/v1/chats/{chat}/search?q=a")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var (outsider, _, _) = await DirectChatAsync();
        (await outsider.Client.GetAsync($"/api/v1/chats/{chat}/search?q=dang")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Search_finds_attached_file_names_and_can_keep_only_messages_with_files()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        var report = await FileUploadTests.UploadAsync(alice.Client, chat, "Báo cáo quý.txt", "plain text"u8.ToArray());
        var withReport = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "", attachmentIds = new[] { report } }))).GetProperty("id").GetGuid();
        var mentionsReport = await SendAsync(bob, chat, "đã đọc bao cao");
        var notes = await FileUploadTests.UploadAsync(bob.Client, chat, "notes.txt", "x"u8.ToArray());
        var withNotes = (await StackFixture.DataAsync(await bob.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "ghi chép", attachmentIds = new[] { notes } }))).GetProperty("id").GetGuid();

        (await SearchAsync(bob, chat, "bao cao")).Should().Equal(mentionsReport, withReport);
        (await SearchAsync(bob, chat, "bao cao", hasAttachment: true)).Should().Equal(withReport);
        (await SearchAsync(alice, chat, "", hasAttachment: true)).Should().Equal(withNotes, withReport);
        (await bob.Client.GetAsync($"/api/v1/chats/{chat}/search?q=")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await bob.Client.GetAsync($"/api/v1/chats/{chat}/search?q=a&hasAttachment=true")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Search_keeps_messages_of_one_sender_a_day_range_or_a_kind_of_file()
    {
        var (alice, bob, chat) = await DirectChatAsync();
        async Task<Guid> WithFileAsync(Person person, string name, string text, byte[] bytes)
        {
            var file = await FileUploadTests.UploadAsync(person.Client, chat, name, bytes);
            return (await StackFixture.DataAsync(await person.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
                new { clientMessageId = Guid.CreateVersion7(), text, attachmentIds = new[] { file } }))).GetProperty("id").GetGuid();
        }

        var sheet = await WithFileAsync(alice, "budget.xlsx", "budget plan", "a,b"u8.ToArray());
        var pdf = await WithFileAsync(bob, "contract.pdf", "budget contract", "%PDF-1.4 x"u8.ToArray());
        var note = await SendAsync(bob, chat, "budget is fine");
        async Task<List<Guid>> FindAsync(string filters) => (await StackFixture.DataAsync(await alice.Client.GetAsync($"/api/v1/chats/{chat}/search?{filters}")))
            .EnumerateArray().Select(message => message.GetProperty("id").GetGuid()).ToList();

        (await FindAsync($"q=budget&senderId={bob.Id}")).Should().Equal(note, pdf);
        (await FindAsync($"q=&senderId={alice.Id}")).Should().Equal(sheet);
        (await FindAsync("q=&fileType=spreadsheet")).Should().Equal(sheet);
        (await FindAsync("q=budget&fileType=pdf")).Should().Equal(pdf);
        (await FindAsync("q=&fileType=presentation")).Should().BeEmpty();
        var today = DateTimeOffset.UtcNow.Date;
        (await FindAsync($"q=budget&from={Uri.EscapeDataString(new DateTimeOffset(today, TimeSpan.Zero).ToString("O"))}")).Should().Equal(note, pdf, sheet);
        (await FindAsync($"q=budget&to={Uri.EscapeDataString(new DateTimeOffset(today, TimeSpan.Zero).ToString("O"))}")).Should().BeEmpty();
        (await alice.Client.GetAsync($"/api/v1/chats/{chat}/search?q=&fileType=archive")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var day = Uri.EscapeDataString(new DateTimeOffset(today, TimeSpan.Zero).ToString("O"));
        (await alice.Client.GetAsync($"/api/v1/chats/{chat}/search?q=&from={day}&to={day}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<(Person Alice, Person Bob, Guid Chat)> DirectChatAsync()
    {
        var tenant = "chat-" + Guid.NewGuid().ToString("N")[..10];
        var alice = await PersonAsync(tenant, "Alice");
        var bob = await PersonAsync(tenant, "Bob");
        var chat = (await StackFixture.DataAsync(await alice.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();
        return (alice, bob, chat);
    }

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)));
        var me = await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"));
        return new Person(client, me.GetProperty("userId").GetGuid());
    }

    private static async Task<Guid> SendAsync(Person person, Guid chat, string text) =>
        (await StackFixture.DataAsync(await person.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text }))).GetProperty("id").GetGuid();

    private static async Task<JsonElement> PageAsync(Person person, Guid chat, string query) =>
        await StackFixture.DataAsync(await person.Client.GetAsync($"/api/v1/chats/{chat}/messages?{query}"));

    private static IEnumerable<long> Sequences(JsonElement page) =>
        page.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("sequence").GetInt64()).ToList();

    private static async Task<List<Guid>> SearchAsync(Person person, Guid chat, string query, bool hasAttachment = false) =>
        (await StackFixture.DataAsync(await person.Client.GetAsync(
            $"/api/v1/chats/{chat}/search?q={Uri.EscapeDataString(query)}" + (hasAttachment ? "&hasAttachment=true" : ""))))
            .EnumerateArray().Select(message => message.GetProperty("id").GetGuid()).ToList();
}
