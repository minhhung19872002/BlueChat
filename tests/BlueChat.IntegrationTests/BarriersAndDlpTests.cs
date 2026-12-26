using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Compliance;
using BlueChat.TestSupport;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Information barriers and data loss prevention at the basic level (T-253, T-254, docs/00 D59).</summary>
[Collection(StackCollection.Name)]
public sealed class BarriersAndDlpTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string[]? roles = null)
    {
        var user = TestUser.New(tenant, name);
        var client = stack.Client(stack.BlueId.Token(roles is null ? user : user with { Roles = roles }), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<(HttpStatusCode, string?)> RefusedAsync(HttpResponseMessage r) =>
        (r.StatusCode, (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

    private static object Text(string text) => new { clientMessageId = Guid.NewGuid(), text, importance = 0 };

    [Fact]
    public async Task A_barrier_hides_people_stops_new_chats_and_calls_and_makes_old_chats_read_only()
    {
        var tenant = "ib-" + Guid.NewGuid().ToString("N")[..10];
        var trader = await PersonAsync(tenant, "Trader Tom");
        var analyst = await PersonAsync(tenant, "Analyst Ann");
        var neutral = await PersonAsync(tenant, "Neutral Ned");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var old = (await DataAsync(await trader.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = analyst.Id }))).GetProperty("id").GetGuid();
        await DataAsync(await trader.Client.PostAsJsonAsync($"/api/v1/chats/{old}/messages", Text("before the wall")));

        var a = (await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/segments", new { name = "Trading", userIds = new[] { trader.Id } })))
            .GetProperty("id").GetGuid();
        var b = (await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/segments", new { name = "Research", userIds = new[] { analyst.Id } })))
            .GetProperty("id").GetGuid();
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/barriers", new { segmentA = a, segmentB = b }));

        // Each side no longer finds the other; the neutral person finds both.
        (await DataAsync(await trader.Client.GetAsync("/api/v1/people?q=Analyst"))).GetArrayLength().Should().Be(0);
        (await DataAsync(await analyst.Client.GetAsync("/api/v1/people?q=Trader"))).GetArrayLength().Should().Be(0, "both ways");
        (await DataAsync(await neutral.Client.GetAsync("/api/v1/people?q=Analyst"))).GetArrayLength().Should().Be(1);
        // Nor through a profile card (T-344).
        (await trader.Client.GetAsync($"/api/v1/people/{analyst.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await DataAsync(await neutral.Client.GetAsync($"/api/v1/people/{analyst.Id}"))).GetProperty("userId").GetGuid().Should().Be(analyst.Id);

        // Nor when scheduling a meeting: neither their time nor their time zone (T-347, T-983).
        var asked = new { userIds = new[] { analyst.Id }, from = DateTimeOffset.UtcNow, to = DateTimeOffset.UtcNow.AddDays(1) };
        (await DataAsync(await trader.Client.PostAsJsonAsync("/api/v1/meetings/availability", asked))).GetArrayLength().Should().Be(0);
        (await DataAsync(await neutral.Client.PostAsJsonAsync("/api/v1/meetings/availability", asked))).GetArrayLength().Should().Be(1);

        // The old chat stays readable but takes nothing new, not even a call; no new group puts them together.
        (await DataAsync(await analyst.Client.GetAsync($"/api/v1/chats/{old}/messages?beforeSequence=999999"))).GetProperty("messages").GetArrayLength().Should().BeGreaterThan(0);
        (await RefusedAsync(await analyst.Client.PostAsJsonAsync($"/api/v1/chats/{old}/messages", Text("hello?")))).Should().Be((HttpStatusCode.Forbidden, "barrier_blocked"));
        (await RefusedAsync(await trader.Client.PostAsJsonAsync($"/api/v1/chats/{old}/calls", new { video = false }))).Should().Be((HttpStatusCode.Forbidden, "barrier_blocked"));
        (await RefusedAsync(await neutral.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Mix", participantIds = new[] { trader.Id, analyst.Id } })))
            .Should().Be((HttpStatusCode.Forbidden, "barrier_blocked"));
        var group = (await DataAsync(await neutral.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Desk", participantIds = new[] { trader.Id, officer.Id } })))
            .GetProperty("id").GetGuid();
        (await RefusedAsync(await neutral.Client.PostAsJsonAsync($"/api/v1/chats/{group}/members", new { userIds = new[] { analyst.Id }, history = 0 })))
            .Should().Be((HttpStatusCode.Forbidden, "barrier_blocked"));

        // A meeting both are invited to: whoever comes second is kept out of the room while the other is in it (T-253).
        await using (var valkey = await StackExchange.Redis.ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await BlueChat.Infrastructure.Calls.MediaNodes.ReportAsync(valkey.GetDatabase(), new BlueChat.Infrastructure.Calls.MediaNodeInfo("node-ib",
                "wss://node-ib.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow), new Dictionary<Guid, int>());
        }

        var meeting = (await DataAsync(await neutral.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "All hands", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = trader.Id, required = true }, new { userId = analyst.Id, required = true } },
        }))).GetProperty("meeting");
        var room = (await DataAsync(await neutral.Client.PostAsJsonAsync($"/api/v1/chats/{meeting.GetProperty("conversationId").GetGuid()}/calls", new { video = false })))
            .GetProperty("id").GetGuid();
        await DataAsync(await trader.Client.PostAsync($"/api/v1/calls/{room}/ticket", null));
        (await RefusedAsync(await analyst.Client.PostAsync($"/api/v1/calls/{room}/ticket", null))).Should().Be((HttpStatusCode.Forbidden, "barrier_blocked"));

        // A new 1:1 between them is not started (the old one is still found and returned, read-only).
        var newcomer = await PersonAsync(tenant, "Analyst Two");
        await DataAsync(await officer.Client.PutAsJsonAsync($"/api/v1/admin/compliance/segments/{b}", new { name = "Research", userIds = new[] { analyst.Id, newcomer.Id } }));
        (await RefusedAsync(await trader.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = newcomer.Id }))).Should().Be((HttpStatusCode.Forbidden, "barrier_blocked"));
    }

    [Fact]
    public async Task A_new_barrier_removes_people_from_group_chats_and_teams_they_share()
    {
        var tenant = "ib-" + Guid.NewGuid().ToString("N")[..10];
        var trader = await PersonAsync(tenant, "Trader Tom");
        var analyst = await PersonAsync(tenant, "Analyst Ann");
        var neutral = await PersonAsync(tenant, "Neutral Ned");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var group = (await DataAsync(await trader.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Desk", participantIds = new[] { neutral.Id, analyst.Id } })))
            .GetProperty("id").GetGuid();
        await DataAsync(await trader.Client.PostAsJsonAsync($"/api/v1/chats/{group}/messages", Text("before the wall")));
        var team = (await DataAsync(await analyst.Client.PostAsJsonAsync("/api/v1/teams",
            new { name = "Research", firstChannelName = "General", memberIds = new[] { trader.Id, neutral.Id } }))).GetProperty("id").GetGuid();

        var a = (await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/segments", new { name = "Trading", userIds = new[] { trader.Id } })))
            .GetProperty("id").GetGuid();
        var b = (await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/segments", new { name = "Research", userIds = new[] { analyst.Id } })))
            .GetProperty("id").GetGuid();
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/barriers", new { segmentA = a, segmentB = b }));

        // The group keeps whoever joined first (the trader made it); the analyst is out but still reads what came before.
        var members = (await DataAsync(await trader.Client.GetAsync($"/api/v1/chats/{group}/members"))).EnumerateArray().Select(m => m.GetProperty("userId").GetGuid()).ToList();
        members.Should().BeEquivalentTo([trader.Id, neutral.Id]);
        (await DataAsync(await analyst.Client.GetAsync($"/api/v1/chats/{group}/messages?beforeSequence=999999"))).GetRawText().Should().Contain("before the wall");
        (await analyst.Client.PostAsJsonAsync($"/api/v1/chats/{group}/messages", Text("still here?"))).IsSuccessStatusCode.Should().BeFalse();

        // The team keeps its owner (the analyst); the trader is no longer a member.
        (await analyst.Client.GetAsync($"/api/v1/teams/{team}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await trader.Client.GetAsync($"/api/v1/teams/{team}")).IsSuccessStatusCode.Should().BeFalse();
        (await neutral.Client.GetAsync($"/api/v1/teams/{team}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Dlp_blocks_card_numbers_citizen_ids_and_keywords_where_the_policy_applies_when_sending_and_editing()
    {
        var tenant = "dlp-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/dlp", new
        {
            name = "Card and ID data", types = (int)(SensitiveInfoTypes.CreditCard | SensitiveInfoTypes.VnCitizenId | SensitiveInfoTypes.Iban), keywords = new[] { "dự án Bình Minh" },
            locations = (int)RetentionLocations.Chats,
        }));
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();

        foreach (var text in new[] { "card 4111 1111 1111 1111 exp 12/29", "CCCD 001095012345", "about du an binh minh tomorrow" })
        {
            (await RefusedAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", Text(text)))).Should()
                .Be(((HttpStatusCode)422, "dlp_blocked"), text);
        }

        // A plain-text file sent with the message is read too (T-254); a file of another kind is not opened.
        var sheet = await FileUploadTests.UploadAsync(ann.Client, chat, "khách-hàng.csv", "tên,iban\nAn,DE89370400440532013000\n"u8.ToArray());
        (await RefusedAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.NewGuid(), text = "danh sách", importance = 0, attachmentIds = new[] { sheet } }))).Should()
            .Be(((HttpStatusCode)422, "dlp_blocked"));
        // Word and Excel files are opened too: a card number split over runs, and a number cell.
        foreach (var (name, content) in new[] { ("thẻ.docx", OfficeTextTests.Docx("4111 1111 ", "1111 1111")), ("bảng.xlsx", OfficeTextTests.Xlsx("thẻ", "4111111111111111")) })
        {
            var office = await FileUploadTests.UploadAsync(ann.Client, chat, name, content);
            (await RefusedAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
                new { clientMessageId = Guid.NewGuid(), text = "tệp", importance = 0, attachmentIds = new[] { office } }))).Should()
                .Be(((HttpStatusCode)422, "dlp_blocked"), name);
        }

        var clean = await FileUploadTests.UploadAsync(ann.Client, chat, "ghi-chú.txt", "không có gì nhạy cảm"u8.ToArray());
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.NewGuid(), text = "ghi chú", importance = 0, attachmentIds = new[] { clean } }));

        // Each block is a match the compliance officers see: who, where, which policy — not the sensitive text.
        var matches = await DataAsync(await officer.Client.GetAsync("/api/v1/admin/audit?action=dlp.blocked"));
        var rows = (matches.ValueKind == JsonValueKind.Array ? matches : matches.GetProperty("items")).EnumerateArray().ToList();
        rows.Should().HaveCount(6, "three texts and three files");
        rows.Should().OnlyContain(row => row.GetProperty("userId").GetGuid() == ann.Id && row.GetProperty("entityId").GetString() == chat.ToString());
        string.Join(" ", rows.Select(row => row.GetRawText())).Should().Contain("Card and ID data").And.NotContain("4111").And.NotContain("001095012345");

        // Look-alikes pass: a number failing Luhn, twelve digits without a province code, the words apart.
        foreach (var text in new[] { "order 4111 1111 1111 1112", "ticket 999912345678", "binh and minh went to the du an" })
        {
            (await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", Text(text))).StatusCode.Should().Be(HttpStatusCode.OK, text);
        }

        // An edit cannot slip it in; the channel location is not in this policy.
        var id = (await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", Text("fine")))).GetProperty("id").GetGuid();
        (await RefusedAsync(await ann.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{id}", new { text = "4111-1111-1111-1111" }))).Should()
            .Be(((HttpStatusCode)422, "dlp_blocked"));
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "T", firstChannelName = "General", memberIds = Array.Empty<Guid>() }));
        (await ann.Client.PostAsJsonAsync($"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}/posts",
            new { clientMessageId = Guid.NewGuid(), text = "4111 1111 1111 1111" })).StatusCode.Should().Be(HttpStatusCode.OK, "channels are not covered by this policy");
    }

    [Fact]
    public async Task In_channels_posts_replies_and_edits_take_a_reason_too()
    {
        var tenant = "dlp-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/dlp", new
        {
            name = "Codenames", types = 0, keywords = new[] { "Bình Minh" }, locations = (int)RetentionLocations.ChannelMessages, allowOverride = true,
        }));
        var team = await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/teams", new { name = "T", firstChannelName = "General", memberIds = Array.Empty<Guid>() }));
        var posts = $"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}/posts";

        (await RefusedAsync(await ann.Client.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text = "Bình Minh plan" }))).Should()
            .Be(((HttpStatusCode)422, "dlp_override_needed"));
        var post = await DataAsync(await ann.Client.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text = "Bình Minh plan", dlpOverrideReason = "team only" }));
        var postId = post.GetProperty("postId").GetGuid();
        (await RefusedAsync(await ann.Client.PostAsJsonAsync($"{posts}/{postId}/replies", new { clientMessageId = Guid.NewGuid(), text = "Bình Minh again" }))).Should()
            .Be(((HttpStatusCode)422, "dlp_override_needed"));
        var reply = await DataAsync(await ann.Client.PostAsJsonAsync($"{posts}/{postId}/replies",
            new { clientMessageId = Guid.NewGuid(), text = "Bình Minh again", dlpOverrideReason = "still the team" }));
        var edit = $"{posts}/{postId}/messages/{reply.GetProperty("id").GetGuid()}";
        (await RefusedAsync(await ann.Client.PutAsJsonAsync(edit, new { text = "Bình Minh, edited" }))).Should().Be(((HttpStatusCode)422, "dlp_override_needed"));
        (await DataAsync(await ann.Client.PutAsJsonAsync(edit, new { text = "Bình Minh, edited", dlpOverrideReason = "fixing a typo" })))
            .GetProperty("bodyText").GetString().Should().Be("Bình Minh, edited");
        var audit = await DataAsync(await officer.Client.GetAsync("/api/v1/admin/audit?action=dlp.override"));
        (audit.ValueKind == JsonValueKind.Array ? audit : audit.GetProperty("items")).GetRawText().Should()
            .Contain("team only").And.Contain("still the team").And.Contain("fixing a typo");
    }

    [Fact]
    public async Task A_policy_that_allows_it_lets_people_send_with_a_reason_and_the_override_is_audited()
    {
        var tenant = "dlp-" + Guid.NewGuid().ToString("N")[..10];
        var ann = await PersonAsync(tenant, "Ann");
        var bob = await PersonAsync(tenant, "Bob");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var policy = await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/dlp", new
        {
            name = "Project names", types = 0, keywords = new[] { "Bình Minh" }, locations = (int)RetentionLocations.Chats, allowOverride = true,
        }));
        policy.GetProperty("allowOverride").GetBoolean().Should().BeTrue();
        var chat = (await DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bob.Id }))).GetProperty("id").GetGuid();

        (await RefusedAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", Text("Bình Minh starts Monday")))).Should()
            .Be(((HttpStatusCode)422, "dlp_override_needed"));
        await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.NewGuid(), text = "Bình Minh starts Monday", importance = 0, dlpOverrideReason = "Bob is on the project" }));

        var audit = await DataAsync(await officer.Client.GetAsync("/api/v1/admin/audit?action=dlp.override"));
        var row = (audit.ValueKind == JsonValueKind.Array ? audit : audit.GetProperty("items")).EnumerateArray()
            .First(r => r.GetProperty("action").GetString() == "dlp.override");
        row.GetRawText().Should().Contain("Bob is on the project").And.Contain("Project names");

        // Editing into covered data asks the same, and takes a reason the same way.
        var plain = await DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", Text("starts Monday")));
        var edit = $"/api/v1/chats/{chat}/messages/{plain.GetProperty("id").GetGuid()}";
        (await RefusedAsync(await ann.Client.PutAsJsonAsync(edit, new { text = "Bình Minh: starts Monday" }))).Should()
            .Be(((HttpStatusCode)422, "dlp_override_needed"));
        (await DataAsync(await ann.Client.PutAsJsonAsync(edit, new { text = "Bình Minh: starts Monday", dlpOverrideReason = "named on purpose" })))
            .GetProperty("bodyText").GetString().Should().Be("Bình Minh: starts Monday");
        var edited = await DataAsync(await officer.Client.GetAsync("/api/v1/admin/audit?action=dlp.override"));
        (edited.ValueKind == JsonValueKind.Array ? edited : edited.GetProperty("items")).GetRawText().Should().Contain("named on purpose");

        // A policy that does not allow it still blocks, reason or not.
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/dlp", new
        {
            name = "Strict", types = 0, keywords = new[] { "Hoàng Hôn" }, locations = (int)RetentionLocations.Chats,
        }));
        (await RefusedAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.NewGuid(), text = "Hoàng Hôn too", importance = 0, dlpOverrideReason = "please" }))).Should()
            .Be(((HttpStatusCode)422, "dlp_blocked"));
    }

    [Theory]
    [InlineData("5500 0000 0000 0004", true)]
    [InlineData("4012888888881881", true)]
    [InlineData("4012888888881882", false)]
    [InlineData("12345", false)]
    public void Card_numbers_are_found_by_the_luhn_check(string text, bool found) => DataLossPrevention.HasCardNumber(text).Should().Be(found);

    [Theory]
    [InlineData("chuyển vào GB82 WEST 1234 5698 7654 32 nhé", true)]
    [InlineData("DE89370400440532013000", true)]
    [InlineData("fr1420041010050500013m02606", true)]
    [InlineData("GB82 WEST 1234 5698 7654 33", false)]
    [InlineData("AB12 hello world 123456789", false)]
    public void Ibans_are_found_by_their_check_digits(string text, bool found) => DataLossPrevention.HasIban(text).Should().Be(found);

    [Fact]
    public async Task A_channel_post_is_not_forwarded_across_a_barrier_nor_past_dlp()
    {
        // T-980: what is forwarded from a channel meets the rules of the place it goes to, its headline too.
        var tenant = "ib-" + Guid.NewGuid().ToString("N")[..10];
        var trader = await PersonAsync(tenant, "Trader Tom");
        var analyst = await PersonAsync(tenant, "Analyst Ann");
        var officer = await PersonAsync(tenant, "Officer", ["Chat.ComplianceReader"]);
        var old = (await DataAsync(await trader.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = analyst.Id }))).GetProperty("id").GetGuid();
        var self = (await DataAsync(await trader.Client.PostAsync("/api/v1/chats/self", null))).GetProperty("id").GetGuid();
        var team = await DataAsync(await trader.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Desk", firstChannelName = "General", memberIds = Array.Empty<Guid>() }));
        var posts = $"/api/v1/teams/{team.GetProperty("id").GetGuid()}/channels/{team.GetProperty("channels")[0].GetProperty("id").GetGuid()}/posts";
        async Task<object> SourceAsync(string? subject, string text)
        {
            var post = await DataAsync(await trader.Client.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), subject, text }));
            return new { conversationId = post.GetProperty("postId").GetGuid(), messageId = post.GetProperty("post").GetProperty("id").GetGuid() };
        }

        async Task<HttpResponseMessage> ForwardAsync(Guid chat, object source) => await trader.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.NewGuid(), text = "", forward = new[] { source } });

        var plain = await SourceAsync(null, "the position");
        await DataAsync(await ForwardAsync(old, plain));
        async Task<Guid> SegmentAsync(string name, Guid person) =>
            (await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/segments", new { name, userIds = new[] { person } }))).GetProperty("id").GetGuid();
        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/barriers",
            new { segmentA = await SegmentAsync("Trading", trader.Id), segmentB = await SegmentAsync("Research", analyst.Id) }));
        (await RefusedAsync(await ForwardAsync(old, plain))).Should().Be((HttpStatusCode.Forbidden, "barrier_blocked"));

        await DataAsync(await officer.Client.PostAsJsonAsync("/api/v1/admin/compliance/dlp", new
        {
            name = "Codenames", types = 0, keywords = new[] { "Bình Minh" }, locations = (int)RetentionLocations.Chats,
        }));
        (await RefusedAsync(await ForwardAsync(self, await SourceAsync(null, "Bình Minh plan")))).Should().Be(((HttpStatusCode)422, "dlp_blocked"));
        (await RefusedAsync(await ForwardAsync(self, await SourceAsync("Bình Minh", "the plan")))).Should().Be(((HttpStatusCode)422, "dlp_blocked"));
        await DataAsync(await ForwardAsync(self, plain));
    }
}
