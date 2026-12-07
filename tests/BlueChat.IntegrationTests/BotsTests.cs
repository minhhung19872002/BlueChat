using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BlueChat.Infrastructure.Chat;
using BlueChat.TestSupport;
using BlueChat.Turn;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Bots (T-212, docs/00 D91): activities to the bot, signed; the bot writes back with its BlueID application token.</summary>
[Collection(StackCollection.Name)]
public sealed class BotsTests(StackFixture stack) : IAsyncLifetime
{
    private WebApplication _service = null!;
    private Uri _root = null!;
    private OutgoingWebhookOptions _options = null!;
    private (PeerAddressPolicy Addresses, bool Http, TimeSpan Timeout) _saved;
    private readonly ConcurrentQueue<(JsonElement Activity, string Body, string? Authorization)> _received = new();

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _service = builder.Build();
        _service.MapPost("/bot", async (HttpContext ctx) =>
        {
            var body = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            _received.Enqueue((JsonDocument.Parse(body).RootElement.Clone(), body, ctx.Request.Headers.Authorization.FirstOrDefault()));
            return Results.Ok();
        });
        await _service.StartAsync();
        _root = new Uri(_service.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
        _options = stack.Api.Services.GetRequiredService<OutgoingWebhookOptions>();
        _saved = (_options.Addresses, _options.AllowHttp, _options.Timeout);
        _options.Addresses = PeerAddressPolicy.AllowList(IPNetwork.Parse("127.0.0.1/32"));
        _options.AllowHttp = true;
    }

    public async Task DisposeAsync()
    {
        (_options.Addresses, _options.AllowHttp, _options.Timeout) = _saved;
        await _service.DisposeAsync();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var c) ? c.GetString() : null;

    private async Task<(JsonElement Activity, string Body, string? Authorization)> NextAsync(Func<JsonElement, bool> match)
    {
        for (var i = 0; i < 100; i++)
        {
            foreach (var item in _received)
            {
                if (match(item.Activity))
                {
                    return item;
                }
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("the bot heard nothing");
    }

    [Fact]
    public async Task A_bot_hears_its_chats_and_mentions_and_answers_where_it_is_installed()
    {
        var tid = "bt-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ann")), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        await DataAsync(await admin.GetAsync("/api/v1/me"));
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var clientId = "helpbot-" + Guid.NewGuid().ToString("N")[..6];

        var made = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/bots", new { name = "HelpBot", blueIdClientId = clientId, endpoint = new Uri(_root, "/bot").ToString() }));
        var key = Convert.FromBase64String(made.GetProperty("key").GetString()!);
        var botId = made.GetProperty("id").GetGuid();
        (await DataAsync(await admin.GetAsync("/api/v1/admin/bots"))).EnumerateArray().Single().GetProperty("key").ValueKind.Should().Be(JsonValueKind.Null);
        (await DataAsync(await ann.GetAsync("/api/v1/people?q=HelpBot"))).GetArrayLength().Should().Be(0);

        // Ann chats with it: it hears the installation, then her message, signed with its key.
        var chat = (await DataAsync(await ann.PostAsync($"/api/v1/bots/{botId}/chat", null))).GetProperty("id").GetGuid();
        await NextAsync(a => a.GetProperty("type").GetString() == "installationUpdate" && a.GetProperty("action").GetString() == "add");
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hello bot" }));
        var heard = await NextAsync(a => a.GetProperty("type").GetString() == "message" && a.GetProperty("text").GetString() == "hello bot");
        heard.Authorization.Should().Be("HMAC " + Convert.ToBase64String(HMACSHA256.HashData(key, System.Text.Encoding.UTF8.GetBytes(heard.Body))));
        heard.Activity.GetProperty("conversation").GetProperty("id").GetString().Should().Be(chat.ToString("N"));
        heard.Activity.GetProperty("channelData").GetProperty("tenant").GetProperty("id").GetString().Should().Be(tid);

        // The bot answers with its application token (role Chat.Bot); people's tokens and tokens without the role do not open the Bot API.
        var botUser = new TestUser("app-" + clientId, tid, "HelpBot") { TokenType = "app", Client = clientId, Roles = ["Chat.Bot"] };
        var bot = stack.Client(stack.BlueId.Token(botUser), "en");
        var refused = await ann.PostAsJsonAsync($"/api/v1/bot/conversations/{chat}/activities", new { text = "spoof" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "insufficient_scope"));
        refused = await stack.Client(stack.BlueId.Token(botUser with { Roles = [] }), "en").PostAsJsonAsync($"/api/v1/bot/conversations/{chat}/activities", new { text = "x" });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var reply = await DataAsync(await bot.PostAsJsonAsync($"/api/v1/bot/conversations/{chat}/activities", new { text = "Hi Ann" }));
        var replyId = reply.GetProperty("id").GetGuid();
        await DataAsync(await bot.PutAsJsonAsync($"/api/v1/bot/conversations/{chat}/activities/{replyId}", new { text = "Hi Ann, how can I help?" }));
        var messages = (await DataAsync(await ann.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages").EnumerateArray().ToList();
        messages.Should().Contain(m => m.GetProperty("bodyText").GetString() == "Hi Ann, how can I help?" && m.GetProperty("senderId").GetGuid() != annId);
        _received.Should().NotContain(a => a.Activity.GetProperty("type").GetString() == "message" && a.Activity.GetProperty("text").GetString() == "Hi Ann",
            "a bot does not hear itself");

        // Not installed elsewhere: Ann and Ben's chat; a proactive chat only with someone who installed it.
        var direct = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid();
        refused = await bot.PostAsJsonAsync($"/api/v1/bot/conversations/{direct}/activities", new { text = "lurking" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "bot_not_installed"));
        (await DataAsync(await bot.PostAsJsonAsync("/api/v1/bot/conversations", new { userId = annId }))).GetProperty("id").GetGuid().Should().Be(chat);
        refused = await bot.PostAsJsonAsync("/api/v1/bot/conversations", new { userId = benId });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "bot_not_installed"));

        // A team: only owners install it; there it hears @mentions and answers in the thread, "via" its name.
        var team = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Support", firstChannelName = "General", memberIds = new[] { benId } }));
        var teamId = team.GetProperty("id").GetGuid();
        var channelId = team.GetProperty("channels")[0].GetProperty("id").GetGuid();
        refused = await ben.PostAsJsonAsync($"/api/v1/teams/{teamId}/bots", new { botId });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "team_owner_required"));
        (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/bots", new { botId }))).GetArrayLength().Should().Be(1);
        var posts = $"/api/v1/teams/{teamId}/channels/{channelId}/posts";
        await DataAsync(await ben.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text = "no mention here" }));
        var post = await DataAsync(await ben.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text = "@HelpBot status please" }));
        var postId = post.GetProperty("postId").GetGuid();
        var mention = await NextAsync(a => a.GetProperty("type").GetString() == "message" && a.GetProperty("text").GetString() == "@HelpBot status please");
        mention.Activity.GetProperty("conversation").GetProperty("conversationType").GetString().Should().Be("channel");
        _received.Select(a => a.Body).Should().NotContain(b => b.Contains("no mention here"));
        var answer = await DataAsync(await bot.PostAsJsonAsync($"/api/v1/bot/conversations/{postId}/activities", new { text = "All green" }));
        (answer.GetProperty("via").GetString(), answer.GetProperty("byApp").GetBoolean()).Should().Be(("HelpBot", true));
        // It changes its own answer, never Ann's (the installer it writes as) own messages; Ann does not change the bot's.
        var annsOwn = await DataAsync(await ann.PostAsJsonAsync($"{posts}/{postId}/replies", new { clientMessageId = Guid.NewGuid(), text = "Ann here" }));
        refused = await bot.PutAsJsonAsync($"/api/v1/bot/conversations/{postId}/activities/{annsOwn.GetProperty("id").GetGuid()}", new { text = "Ann agrees" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "app_message"));
        var answerId = answer.GetProperty("id").GetGuid();
        (await DataAsync(await bot.PutAsJsonAsync($"/api/v1/bot/conversations/{postId}/activities/{answerId}", new { text = "All green now" })))
            .GetProperty("bodyText").GetString().Should().Be("All green now");
        refused = await ann.PutAsJsonAsync($"{posts}/{postId}/messages/{answerId}", new { text = "All red" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "app_message"));
        var newPost = await DataAsync(await bot.PostAsJsonAsync($"/api/v1/bot/teams/{teamId}/channels/{channelId}/posts", new { text = "Daily report" }));
        newPost.GetProperty("post").GetProperty("via").GetString().Should().Be("HelpBot");

        // Uninstalled: the bot hears so and cannot write there any more.
        (await ann.DeleteAsync($"/api/v1/teams/{teamId}/bots/{botId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        await NextAsync(a => a.GetProperty("type").GetString() == "installationUpdate" && a.GetProperty("action").GetString() == "remove");
        refused = await bot.PostAsJsonAsync($"/api/v1/bot/conversations/{postId}/activities", new { text = "still here" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "bot_not_installed"));
    }
}
