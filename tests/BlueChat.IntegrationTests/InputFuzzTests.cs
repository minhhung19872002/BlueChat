using System.Net;
using System.Net.Http.Json;
using System.Text;
using BlueChat.Application.Features.Chat;
using BlueChat.TestSupport;

namespace BlueChat.IntegrationTests;

/// <summary>Fuzz (spec §12) of the raw inputs of Phase 2 beyond HTML: search text, tus upload metadata and emoji. Whatever a
/// client sends, the answer is a result or a 4xx, never a server error; repeatable by the seed.</summary>
[Collection(StackCollection.Name)]
public sealed class InputFuzzTests(StackFixture stack)
{
    private static readonly string[] Pieces =
    [
        "%", "_", "\\", "'", "\"", ";", "--", "/*", "*/", "\u0000", "￿", "\uD83D", "\uDE00", "😀", "👍🏽", "🇻🇳", "‍", "́",
        "Đặng", "ǅ", "ß", "İ", "a", "Z", "0", " ", "\t", "\r\n", "<", ">", "&", "=", ",", "base64", "conversationId", "filename",
        "%%%%", "____", "\\\\\\", new string('x', 300),
    ];

    private static string RandomText(Random random, int maxPieces) =>
        string.Concat(Enumerable.Range(0, random.Next(0, maxPieces)).Select(_ => Pieces[random.Next(Pieces.Length)]));

    [Fact]
    public async Task Search_text_never_causes_a_server_error()
    {
        var (alice, chat) = await ChatAsync();
        await StackFixture.DataAsync(await alice.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "100% sure_about \\ that, Đặng" }));
        var random = new Random(20261129);
        var failures = new List<string>();
        for (var round = 0; round < 150; round++)
        {
            var query = RandomText(random, 6);
            foreach (var url in new[] { $"/api/v1/chats/{chat}/search?q={Uri.EscapeDataString(query)}", $"/api/v1/people?q={Uri.EscapeDataString(query)}" })
            {
                var response = await alice.GetAsync(url);
                if ((int)response.StatusCode >= 500 || (int)response.StatusCode == 429)
                {
                    failures.Add($"{(int)response.StatusCode} for {url.Split('?')[0]} {Escape(query)}");
                }
            }
        }

        failures.Should().BeEmpty();
        // Wildcards are literal: "%" finds the message that contains it, "_" alone does not match everything.
        (await StackFixture.DataAsync(await alice.GetAsync($"/api/v1/chats/{chat}/search?q={Uri.EscapeDataString("0% s")}"))).GetArrayLength().Should().Be(1);
        (await StackFixture.DataAsync(await alice.GetAsync($"/api/v1/chats/{chat}/search?q={Uri.EscapeDataString("e_a")}"))).GetArrayLength().Should().Be(1);
        (await StackFixture.DataAsync(await alice.GetAsync($"/api/v1/chats/{chat}/search?q={Uri.EscapeDataString("x%y")}"))).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Upload_metadata_never_causes_a_server_error()
    {
        var (alice, chat) = await ChatAsync();
        var random = new Random(20261129);
        var failures = new List<string>();
        for (var round = 0; round < 150; round++)
        {
            // Mixes of well-formed pairs, broken base64, missing values, odd separators and the real chat id.
            var pairs = Enumerable.Range(0, random.Next(0, 4)).Select(_ => random.Next(4) switch
            {
                0 => $"conversationId {B64(random.Next(2) == 0 ? chat.ToString() : RandomText(random, 3))}",
                1 => $"filename {(random.Next(2) == 0 ? B64(RandomText(random, 4)) : RandomText(random, 3))}",
                2 => RandomText(random, 3),
                _ => $"{RandomText(random, 2)} {RandomText(random, 2)}",
            });
            var metadata = string.Join(random.Next(3) == 0 ? ";" : ",", pairs);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/files");
            request.Headers.Add("Tus-Resumable", "1.0.0");
            request.Headers.TryAddWithoutValidation("Upload-Length", random.Next(5) == 0 ? RandomText(random, 2) : random.Next(0, 5000).ToString());
            request.Headers.TryAddWithoutValidation("Upload-Metadata", metadata);
            var response = await alice.SendAsync(request);
            if ((int)response.StatusCode >= 500 || (int)response.StatusCode == 429)
            {
                failures.Add($"{(int)response.StatusCode} for {Escape(metadata)}");
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task Paging_numbers_never_cause_a_server_error()
    {
        var (alice, chat) = await ChatAsync();
        string[] numbers = ["-1", "0", "1", "49", "100", "101", "-9223372036854775808", "9223372036854775807", "99999999999999999999",
            "1.5", "1e3", "abc", "", "%00", "0x10", " 7"];
        string[] dates = ["2026-11-29T00:00:00Z", "2026-11-29T07:00:00+07:00", "0001-01-01", "9999-12-31T23:59:59Z", "yesterday", "-1", ""];
        var urls = numbers.SelectMany(n => new[]
        {
            $"/api/v1/chats/{chat}/messages?limit={n}",
            $"/api/v1/chats/{chat}/messages?afterSequence={n}",
            $"/api/v1/chats/{chat}/messages?beforeSequence={n}",
            $"/api/v1/chats/{chat}/changes?after={n}",
            $"/api/v1/chats/{chat}/changes?limit={n}",
            $"/api/v1/chats/{chat}/search?q=ok&limit={n}",
            $"/api/v1/people?q=a&limit={n}",
        }).Concat(dates.Select(d => $"/api/v1/chats/saved?before={Uri.EscapeDataString(d)}"));
        var failures = new List<string>();
        foreach (var url in urls)
        {
            var response = await SendPacedAsync(alice, () => new HttpRequestMessage(HttpMethod.Get, url));
            if ((int)response.StatusCode >= 500 || (int)response.StatusCode == 429)
            {
                failures.Add($"{(int)response.StatusCode} {url}");
            }
        }

        failures.Should().BeEmpty();
    }

    /// <summary>Every POST and PUT of a chat, called by a member with random JSON bodies (wrong types, huge strings, nulls,
    /// nested arrays, extreme numbers): validation answers, the server does not fail.</summary>
    [Fact]
    public async Task Random_json_bodies_never_cause_a_server_error()
    {
        var (alice, chat) = await ChatAsync();
        var message = (await StackFixture.DataAsync(await alice.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "target" }))).GetProperty("id").GetGuid();
        string[] keys = ["text", "html", "clientMessageId", "sequence", "emoji", "title", "name", "userIds", "history", "historyDays", "sendAt",
            "importance", "until", "sectionId", "fileId", "conversationIds", "sectionIds", "forward", "attachmentIds", "replyToMessageId",
            "revision", "device", "draftRevision", "draftDevice", "present"];
        var failures = await FuzzBodiesAsync(alice, typeof(BlueChat.Api.Controllers.ChatsController), "/api/v1/chats/", keys, name => name switch
        {
            "conversationId" => chat.ToString(),
            "messageId" => message.ToString(),
            _ => null,
        });
        failures.Should().BeEmpty();
    }

    /// <summary>The same for every POST and PUT of a team, called by its owner.</summary>
    [Fact]
    public async Task Random_json_bodies_on_team_routes_never_cause_a_server_error()
    {
        var (alice, _) = await ChatAsync();
        // Meet now starts a call: a live media node, or the answer is a correct 503 rather than what is fuzzed. The node reports
        // every few seconds for as long as the fuzzing runs, as a real one does (its report lasts 15 s; the run takes longer).
        await using var valkey = await StackExchange.Redis.ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        using var stopReporting = new CancellationTokenSource();
        async Task ReportNodeAsync() => await BlueChat.Infrastructure.Calls.MediaNodes.ReportAsync(valkey.GetDatabase(),
            new BlueChat.Infrastructure.Calls.MediaNodeInfo("node-fuzz", "wss://node-fuzz.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
            new Dictionary<Guid, int>());
        await ReportNodeAsync();
        var reporting = Task.Run(async () =>
        {
            while (!stopReporting.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(4), stopReporting.Token); } catch (OperationCanceledException) { return; }
                await ReportNodeAsync();
            }
        });

        var team = await StackFixture.DataAsync(await alice.PostAsJsonAsync("/api/v1/teams", new { name = "Fuzz", firstChannelName = "General" }));
        var teamId = team.GetProperty("id").GetGuid();
        var channelId = (await StackFixture.DataAsync(await alice.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Target" }))).GetProperty("id").GetGuid();
        var me = (await StackFixture.DataAsync(await alice.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        string[] keys = ["name", "description", "visibility", "firstChannelName", "memberIds", "userIds", "role",
            "membersCanCreateUpdateChannels", "membersCanDeleteRestoreChannels", "q"];
        var failures = await FuzzBodiesAsync(alice, typeof(BlueChat.Api.Controllers.TeamsController), "/api/v1/teams/", keys, name => name switch
        {
            "teamId" => teamId.ToString(),
            "channelId" => channelId.ToString(),
            "userId" => me.ToString(),
            _ => null,
        });
        await stopReporting.CancelAsync();
        await reporting;
        failures.Should().BeEmpty();
    }

    /// <summary>Sends 15 random JSON bodies to each POST and PUT route of <paramref name="controller"/>; route values come
    /// from <paramref name="routeValue"/> (null: a random id). Returns every 5xx and lasting 429.</summary>
    private static async Task<List<string>> FuzzBodiesAsync(HttpClient client, Type controller, string basePath, string[] keys, Func<string, string?> routeValue)
    {
        var routes = controller.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
            .SelectMany(method => method.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute), false)
                .Cast<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>())
            .SelectMany(attribute => attribute.HttpMethods.Where(verb => verb is "POST" or "PUT").Select(verb => (verb, attribute.Template ?? "")))
            // Leaving would end the member's access for the rest of the run; it has no body to speak of.
            .Where(route => !route.Item2.EndsWith("/leave", StringComparison.Ordinal))
            .ToList();
        routes.Should().HaveCountGreaterThan(8);
        object?[] values = [null, true, -1, 0, 1, 2, 3, long.MaxValue, 1e308, "", "x", new string('x', 70_000), "😀", "2026-13-45", Guid.Empty,
            Guid.NewGuid(), Array.Empty<object>(), new[] { new[] { 1 } }, new { nested = new { deep = "x" } }, new[] { Guid.NewGuid() }];
        var random = new Random(20261129);
        var failures = new List<string>();
        foreach (var (verb, template) in routes)
        {
            var path = basePath + System.Text.RegularExpressions.Regex.Replace(template, @"\{(\w+)(:[^}]*)?\}",
                match => routeValue(match.Groups[1].Value) ?? Guid.NewGuid().ToString());
            for (var round = 0; round < 15; round++)
            {
                var body = new Dictionary<string, object?>();
                for (var count = random.Next(0, 6); count > 0; count--)
                {
                    body[keys[random.Next(keys.Length)]] = values[random.Next(values.Length)];
                }

                var response = await SendPacedAsync(client, () => new HttpRequestMessage(new HttpMethod(verb), path) { Content = JsonContent.Create(body) });
                if ((int)response.StatusCode >= 500 || (int)response.StatusCode == 429)
                {
                    var json = System.Text.Json.JsonSerializer.Serialize(body);
                    failures.Add($"{(int)response.StatusCode} {verb} {template} {json[..Math.Min(200, json.Length)]}");
                }
            }
        }

        return failures;
    }

    /// <summary>Pages of other sites are untrusted input: the preview parser never throws, keeps its length limits and
    /// only ever returns an http(s) image address.</summary>
    [Fact]
    public void The_link_preview_parser_survives_any_page()
    {
        string[] pieces = ["<html>", "<head>", "</head>", "<title>", "</title>", "<meta property=\"og:title\" content=\"", "<meta name=\"description\" content=\"",
            "<meta property=\"og:image\" content=\"", "<meta property=\"og:site_name\" content=\"", "\">", "\"", "'", "<", ">", "&amp;", "&#0;",
            "javascript:alert(1)", "data:image/png;base64,AAAA", "//cdn.example/x.png", "/img.png", "https://ok.example/a.png", "ftp://x/y",
            "\u0000", "😀", new string('x', 5000), "<script>", "</script>", "<!--", "-->", "<![CDATA[", "]]>", "\n", "   "];
        var page = new Uri("https://site.example/article");
        var random = new Random(20261129);
        for (var round = 0; round < 3000; round++)
        {
            var html = string.Concat(Enumerable.Range(0, random.Next(0, 25)).Select(_ => pieces[random.Next(pieces.Length)]));
            var preview = BlueChat.Infrastructure.Chat.LinkPreviewFetcher.Parse(html, page);
            (preview.Title?.Length ?? 0).Should().BeLessThanOrEqualTo(300);
            (preview.Description?.Length ?? 0).Should().BeLessThanOrEqualTo(1000);
            (preview.SiteName?.Length ?? 0).Should().BeLessThanOrEqualTo(200);
            // Stored in PostgreSQL text columns, which cannot hold NUL.
            new[] { preview.Title, preview.Description, preview.SiteName, preview.ImageUrl }.Should().NotContain(value => value != null && value.Contains('\0'));
            if (preview.ImageUrl is not null)
            {
                new Uri(preview.ImageUrl).Scheme.Should().BeOneOf("http", "https");
                preview.ImageUrl.Length.Should().BeLessThanOrEqualTo(2048);
            }
        }
    }

    [Fact]
    public void Emoji_check_never_throws_and_accepts_only_one_emoji()
    {
        var random = new Random(20261129);
        // Positive control: real emoji, skin tones, flags, keycaps and ZWJ sequences pass.
        foreach (var emoji in new[] { "👍", "👍🏽", "🇻🇳", "1️⃣", "👩‍💻", "❤️" })
        {
            Emoji.IsSingle(emoji).Should().BeTrue(emoji);
        }

        for (var round = 0; round < 20000; round++)
        {
            var text = RandomText(random, 4);
            var single = Emoji.IsSingle(text);
            if (single)
            {
                // Whatever it accepts is one text element that starts with a pictograph, a regional indicator or a keycap base.
                System.Globalization.StringInfo.ParseCombiningCharacters(text).Should().HaveCount(1, Escape(text));
            }
        }
    }

    private async Task<(HttpClient Alice, Guid Chat)> ChatAsync()
    {
        var tenant = "fz-" + Guid.NewGuid().ToString("N")[..10];
        var alice = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Alice")));
        var bob = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Bob")));
        await alice.GetAsync("/api/v1/me");
        var bobId = (await StackFixture.DataAsync(await bob.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var chat = (await StackFixture.DataAsync(await alice.PostAsJsonAsync("/api/v1/chats/direct", new { userId = bobId }))).GetProperty("id").GetGuid();
        return (alice, chat);
    }

    /// <summary>Sends a request again after a pause when the per-person rate limit (100 per second, bursts of 200) answers
    /// 429: a fuzz run sends hundreds of requests back to back, and a 429 would hide how the request itself is handled.
    /// A 429 that persists after the pauses is still returned and reported.</summary>
    private static async Task<HttpResponseMessage> SendPacedAsync(HttpClient client, Func<HttpRequestMessage> create)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var request = create();
            var response = await client.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.TooManyRequests || attempt == 4)
            {
                return response;
            }

            response.Dispose();
            await Task.Delay(TimeSpan.FromSeconds(1.1));
        }
    }

    private static string B64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));

    private static string Escape(string value) =>
        string.Concat(value.Select(c => char.IsControl(c) || char.IsSurrogate(c) ? $"\\u{(int)c:X4}" : c.ToString()));
}
