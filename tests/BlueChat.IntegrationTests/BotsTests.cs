using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BlueChat.Infrastructure.Chat;
using BlueChat.Domain;
using BlueChat.TestSupport;
using BlueChat.Turn;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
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
    public async Task The_app_setup_policy_installs_bots_for_its_people_when_they_open_BlueChat()
    {
        var tid = "bp-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ann")), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        await DataAsync(await admin.GetAsync("/api/v1/me"));
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var endpoint = new Uri(_root, "/bot").ToString();
        var helper = (await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/bots", new { name = "Helper", blueIdClientId = "helper-" + tid, endpoint }))).GetProperty("id").GetGuid();
        var off = (await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/bots", new { name = "Off", blueIdClientId = "off-" + tid, endpoint }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.PutAsJsonAsync($"/api/v1/admin/bots/{off}", new { name = "Off", blueIdClientId = "off-" + tid, endpoint, enabled = false }));

        var refused = await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.AppSetup, name = "Twice", settings = new { installedBots = new[] { helper, helper } } });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.BadRequest, "policy_settings_invalid"));
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = (int)PolicyType.AppSetup, name = "Global", settings = new { } }));
        var policy = (await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.AppSetup, name = "Helpdesk", settings = new { installedBots = new[] { helper, off } } }))).GetProperty("id").GetGuid();
        await DataAsync(await admin.PostAsJsonAsync($"/api/v1/admin/policies/{policy}/assignments", new { userIds = new[] { annId } }));

        // Ann opens BlueChat (twice at once): Helper is installed once, in her personal chat with it, and hears it; the disabled bot is not.
        await Task.WhenAll(ann.GetAsync("/api/v1/me"), ann.GetAsync("/api/v1/me"));
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var added = await NextAsync(a => a.GetProperty("type").GetString() == "installationUpdate" && a.GetProperty("action").GetString() == "add");
        added.Activity.GetProperty("conversation").GetProperty("conversationType").GetString().Should().Be("personal");
        var (scope, db) = stack.Db();
        await using (scope)
        {
            var installed = await db.BotInstallations.IgnoreQueryFilters().Where(i => i.UserId == annId || i.UserId == benId).Where(i => i.DeletedAt == null).Select(i => new { i.BotId, i.UserId }).ToListAsync();
            installed.Select(i => (i.BotId, i.UserId)).Should().Equal([(helper, (Guid?)annId)]);
        }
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
        var heard = await NextAsync(a => a.GetProperty("type").GetString() == "message" && a.TryGetProperty("text", out var said) && said.GetString() == "hello bot");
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

        // A card with inputs and actions (T-212): Ann's choice goes back to the bot, merged with the action's data; a webhook card cannot hold them.
        var form = new
        {
            type = "AdaptiveCard", version = "1.5",
            body = new object[] { new { type = "TextBlock", text = "Rate us" }, new { type = "Input.ChoiceSet", id = "rating", choices = new[] { new { title = "Good", value = "5" } } },
                new { type = "Input.Text", id = "note", label = "Note" } },
            actions = new object[] { new { type = "Action.Execute", title = "Send", verb = "rate", data = new { survey = 7 } }, new { type = "Action.Submit", title = "Later", data = new { later = true } } },
        };
        var cardMessage = await DataAsync(await bot.PostAsJsonAsync($"/api/v1/bot/conversations/{chat}/activities", new { card = form }));
        var cardId = cardMessage.GetProperty("id").GetGuid();
        cardMessage.GetProperty("card").GetProperty("body")[1].GetProperty("type").GetString().Should().Be("Input.ChoiceSet");
        (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{cardId}/card-actions",
            new { type = "Action.Execute", verb = "rate", data = new { survey = 7 }, inputs = new Dictionary<string, string> { ["rating"] = "5", ["note"] = "fast" } }))).GetBoolean().Should().BeTrue();
        var invoke = await NextAsync(a => a.GetProperty("type").GetString() == "invoke");
        invoke.Activity.GetProperty("name").GetString().Should().Be("adaptiveCard/action");
        invoke.Activity.GetProperty("replyToId").GetString().Should().Be(cardId.ToString("N"));
        var action = invoke.Activity.GetProperty("value").GetProperty("action");
        (action.GetProperty("verb").GetString(), action.GetProperty("data").GetProperty("survey").GetInt32(), action.GetProperty("data").GetProperty("rating").GetString(),
            action.GetProperty("data").GetProperty("note").GetString()).Should().Be(("rate", 7, "5", "fast"));
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{cardId}/card-actions", new { type = "Action.Submit", data = new { later = true } }));
        var submit = await NextAsync(a => a.GetProperty("type").GetString() == "message" && a.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Object);
        submit.Activity.GetProperty("value").GetProperty("later").GetBoolean().Should().BeTrue();
        refused = await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{replyId}/card-actions", new { type = "Action.Execute" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.NotFound, "message_not_found"), "only a card takes an action");
        refused = await ben.PostAsJsonAsync($"/api/v1/chats/{chat}/messages/{cardId}/card-actions", new { type = "Action.Execute" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.NotFound, "conversation_not_found"), "only those in the chat");

        // Not installed elsewhere: Ann and Ben's chat; a proactive chat only with someone who installed it.
        var direct = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid();
        refused = await bot.PostAsJsonAsync($"/api/v1/bot/conversations/{direct}/activities", new { text = "lurking" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "bot_not_installed"));
        (await DataAsync(await bot.PostAsJsonAsync("/api/v1/bot/conversations", new { userId = annId }))).GetProperty("id").GetGuid().Should().Be(chat);
        refused = await bot.PostAsJsonAsync("/api/v1/bot/conversations", new { userId = benId });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "bot_not_installed"));

        // Activity feed notifications (T-090): to someone who installed it, about their chat with it; the preview cut to 150.
        await DataAsync(await bot.PostAsJsonAsync("/api/v1/bot/notifications", new { userId = annId, text = "Ticket assigned", preview = new string('p', 200) }));
        var notified = (await DataAsync(await ann.GetAsync("/api/v1/activity"))).EnumerateArray().First(a => a.GetProperty("kind").GetInt32() == (int)ActivityKind.AppNotification);
        (notified.GetProperty("actorName").GetString(), notified.GetProperty("detail").GetString(), notified.GetProperty("conversationId").GetGuid())
            .Should().Be(("HelpBot", "Ticket assigned", chat));
        notified.GetProperty("preview").GetString()!.Length.Should().Be(150);
        refused = await bot.PostAsJsonAsync("/api/v1/bot/notifications", new { userId = benId, text = "Ticket assigned" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "bot_not_installed"));
        refused = await bot.PostAsJsonAsync("/api/v1/bot/notifications", new { userId = annId, conversationId = direct, text = "Not here" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "bot_not_installed"));
        refused = await bot.PostAsJsonAsync("/api/v1/bot/notifications", new { userId = annId, text = new string('t', 65) });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.BadRequest, "validation_failed"));
        // Several at once (up to 100; those it cannot reach are left out), everyone in a chat, and a chain that replaces what it said.
        await DataAsync(await bot.PostAsJsonAsync("/api/v1/bot/notifications", new { userIds = new[] { annId, benId }, text = "Release out" }));
        await DataAsync(await bot.PostAsJsonAsync("/api/v1/bot/notifications", new { conversationId = chat, allMembers = true, text = "Everyone here" }));
        await DataAsync(await bot.PostAsJsonAsync("/api/v1/bot/notifications", new { userId = annId, text = "Build 1 running", chainId = 7 }));
        await DataAsync(await bot.PostAsJsonAsync("/api/v1/bot/notifications", new { userId = annId, text = "Build 1 passed", chainId = 7 }));
        var details = (await DataAsync(await ann.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Where(a => a.GetProperty("kind").GetInt32() == (int)ActivityKind.AppNotification).Select(a => a.GetProperty("detail").GetString()).ToList();
        details.Should().Contain(["Release out", "Everyone here", "Build 1 passed"]).And.NotContain("Build 1 running");
        (await DataAsync(await ben.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Should().NotContain(a => a.GetProperty("kind").GetInt32() == (int)ActivityKind.AppNotification, "Ben has not installed it");
        refused = await bot.PostAsJsonAsync("/api/v1/bot/notifications", new { userIds = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()), text = "Too many" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.BadRequest, "validation_failed"));
        refused = await bot.PostAsJsonAsync("/api/v1/bot/notifications", new { allMembers = true, text = "Where?" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.BadRequest, "validation_failed"));
        // Settings list the app once it notified; turned off, its notifications stay out of the feed (the bot still hears success).
        var apps = (await DataAsync(await ann.GetAsync("/api/v1/me/notifying-apps"))).EnumerateArray().ToList();
        (apps.Single().GetProperty("name").GetString(), apps.Single().GetProperty("muted").GetBoolean()).Should().Be(("HelpBot", false));
        var mine = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await ann.GetAsync("/api/v1/me/settings"))).GetRawText())!.AsObject();
        mine["mutedApps"] = new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonValue.Create(botId));
        await DataAsync(await ann.PutAsJsonAsync("/api/v1/me/settings", mine));
        await DataAsync(await bot.PostAsJsonAsync("/api/v1/bot/notifications", new { userId = annId, text = "Muted one" }));
        (await DataAsync(await ann.GetAsync("/api/v1/activity"))).EnumerateArray().Should().NotContain(a => a.GetProperty("detail").GetString() == "Muted one");
        (await DataAsync(await ann.GetAsync("/api/v1/me/notifying-apps"))).EnumerateArray().Single().GetProperty("muted").GetBoolean().Should().BeTrue();
        // T-575: only in Activity — in the feed, with no banner or push.
        mine["mutedApps"] = new System.Text.Json.Nodes.JsonArray();
        mine["feedOnlyApps"] = new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonValue.Create(botId));
        await DataAsync(await ann.PutAsJsonAsync("/api/v1/me/settings", mine));
        await DataAsync(await bot.PostAsJsonAsync("/api/v1/bot/notifications", new { userId = annId, text = "Feed only" }));
        var feedOnly = (await DataAsync(await ann.GetAsync("/api/v1/activity"))).EnumerateArray().Single(a => a.GetProperty("detail").GetString() == "Feed only")
            .GetProperty("id").GetGuid();
        var (pushScope, pushDb) = stack.Db();
        await using (pushScope)
        {
            (await pushDb.PushMessages.IgnoreQueryFilters().AnyAsync(m => m.ActivityId == feedOnly)).Should().BeFalse();
        }

        // A group chat (T-212): a member adds it; it hears only @mentions and answers as the app, written under who added it.
        var carl = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Carl")), "en");
        var carlId = (await DataAsync(await carl.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var group = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Ops", participantIds = new[] { benId, carlId } })))
            .GetProperty("id").GetGuid();
        refused = await bot.PostAsJsonAsync($"/api/v1/bot/conversations/{group}/activities", new { text = "not yet" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "bot_not_installed"));
        (await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{group}/bots", new { botId }))).GetArrayLength().Should().Be(1);
        await NextAsync(a => a.GetProperty("type").GetString() == "installationUpdate" && a.GetProperty("conversation").ValueKind == JsonValueKind.Object
            && a.GetProperty("conversation").GetProperty("conversationType").GetString() == "groupChat");
        await DataAsync(await carl.PostAsJsonAsync($"/api/v1/chats/{group}/messages", new { clientMessageId = Guid.NewGuid(), text = "quiet chat" }));
        await DataAsync(await carl.PostAsJsonAsync($"/api/v1/chats/{group}/messages", new { clientMessageId = Guid.NewGuid(), text = "@HelpBot any alerts?" }));
        var asked = await NextAsync(a => a.GetProperty("type").GetString() == "message" && a.TryGetProperty("text", out var said) && said.GetString() == "@HelpBot any alerts?");
        asked.Activity.GetProperty("conversation").GetProperty("conversationType").GetString().Should().Be("groupChat");
        _received.Select(a => a.Body).Should().NotContain(b => b.Contains("quiet chat"));
        var groupAnswer = await DataAsync(await bot.PostAsJsonAsync($"/api/v1/bot/conversations/{group}/activities", new { text = "No alerts" }));
        (groupAnswer.GetProperty("senderId").GetGuid(), groupAnswer.GetProperty("via").GetString(), groupAnswer.GetProperty("byApp").GetBoolean())
            .Should().Be((benId, "HelpBot", true));
        refused = await ben.PutAsJsonAsync($"/api/v1/chats/{group}/messages/{groupAnswer.GetProperty("id").GetGuid()}", new { text = "mine now" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "app_message"));
        (await DataAsync(await bot.PutAsJsonAsync($"/api/v1/bot/conversations/{group}/activities/{groupAnswer.GetProperty("id").GetGuid()}", new { text = "No alerts (checked)" })))
            .GetProperty("bodyText").GetString().Should().Be("No alerts (checked)");
        // T-631: "UsersCanDeleteBotMessages" (default False) lets a person delete a bot's message, never bring it back.
        var botMessage = $"/api/v1/chats/{group}/messages/{groupAnswer.GetProperty("id").GetGuid()}";
        refused = await carl.DeleteAsync(botMessage);
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "app_message"));
        var carlTenant = (await DataAsync(await carl.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (policyScope, policyDb) = stack.Db(carlTenant);
        await using (policyScope)
        {
            var policy = new Policy { Type = PolicyType.Messaging, Name = "Bots tidy", Settings = """{"usersCanDeleteBotMessages":true}""" };
            policyDb.Policies.Add(policy);
            policyDb.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = carlId, Type = PolicyType.Messaging });
            await policyDb.SaveChangesAsync();
        }

        (await DataAsync(await carl.GetAsync("/api/v1/me"))).GetProperty("deleteBotMessages").GetBoolean().Should().BeTrue();
        (await DataAsync(await carl.DeleteAsync(botMessage))).GetProperty("isDeleted").GetBoolean().Should().BeTrue();
        refused = await carl.PostAsync(botMessage + "/restore", null);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await carl.DeleteAsync($"/api/v1/chats/{group}/bots/{botId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        refused = await bot.PostAsJsonAsync($"/api/v1/bot/conversations/{group}/activities", new { text = "gone" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "bot_not_installed"));
        refused = await ann.PostAsJsonAsync($"/api/v1/chats/{direct}/bots", new { botId });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.BadRequest, "group_chat_only"));

        // A team: owners install it, members only while the team lets them add and remove apps; there it hears @mentions and
        // answers in the thread, "via" its name.
        var team = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Support", firstChannelName = "General", memberIds = new[] { benId } }));
        var teamId = team.GetProperty("id").GetGuid();
        var channelId = team.GetProperty("channels")[0].GetProperty("id").GetGuid();
        team.GetProperty("settings").GetProperty("membersCanAddRemoveApps").GetBoolean().Should().BeTrue();
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/teams/{teamId}/settings",
            new { membersCanCreateUpdateChannels = true, membersCanDeleteRestoreChannels = true, membersCanAddRemoveApps = false }));
        refused = await ben.PostAsJsonAsync($"/api/v1/teams/{teamId}/bots", new { botId });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "team_permission_denied"));
        (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/bots", new { botId }))).GetArrayLength().Should().Be(1);
        refused = await ben.DeleteAsync($"/api/v1/teams/{teamId}/bots/{botId}");
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "team_permission_denied"));
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/teams/{teamId}/settings",
            new { membersCanCreateUpdateChannels = true, membersCanDeleteRestoreChannels = true, membersCanAddRemoveApps = true }));
        (await DataAsync(await ben.PostAsJsonAsync($"/api/v1/teams/{teamId}/bots", new { botId }))).GetArrayLength().Should().Be(1);
        var posts = $"/api/v1/teams/{teamId}/channels/{channelId}/posts";
        await DataAsync(await ben.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text = "no mention here" }));
        var post = await DataAsync(await ben.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text = "@HelpBot status please" }));
        var postId = post.GetProperty("postId").GetGuid();
        // A notification about a channel post goes to people who read the channel, and opens that post.
        await DataAsync(await bot.PostAsJsonAsync("/api/v1/bot/notifications", new { userId = benId, conversationId = postId, text = "Status asked" }));
        var aboutPost = (await DataAsync(await ben.GetAsync("/api/v1/activity"))).EnumerateArray().First(a => a.GetProperty("kind").GetInt32() == (int)ActivityKind.AppNotification);
        (aboutPost.GetProperty("postId").GetGuid(), aboutPost.GetProperty("channelId").GetGuid()).Should().Be((postId, channelId));
        var mention = await NextAsync(a => a.GetProperty("type").GetString() == "message" && a.TryGetProperty("text", out var said) && said.GetString() == "@HelpBot status please");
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

        // T-987: where only the writer and moderators may reply, a bot may not, although it writes under Ann, who owns the team.
        var limited = (await DataAsync(await ben.PostAsJsonAsync(posts, new { clientMessageId = Guid.NewGuid(), text = "@HelpBot for reading only", repliesLimited = true })))
            .GetProperty("postId").GetGuid();
        refused = await bot.PostAsJsonAsync($"/api/v1/bot/conversations/{limited}/activities", new { text = "Noted" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "post_replies_limited"));

        // A moderated channel (T-081): bots post while its moderators allow them, even where only moderators start posts.
        var news = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "News" }))).GetProperty("id").GetGuid();
        var moderation = $"/api/v1/teams/{teamId}/channels/{news}/moderation";
        var rules = await DataAsync(await ann.PutAsJsonAsync(moderation, new { enabled = true, everyoneExceptGuestsCanPost = false, membersCanReply = false }));
        rules.GetProperty("botsCanPost").GetBoolean().Should().BeTrue();
        var botPost = await DataAsync(await bot.PostAsJsonAsync($"/api/v1/bot/teams/{teamId}/channels/{news}/posts", new { text = "Moderated report" }));
        await DataAsync(await ann.PutAsJsonAsync(moderation, new { enabled = true, everyoneExceptGuestsCanPost = false, membersCanReply = false, botsCanPost = false }));
        refused = await bot.PostAsJsonAsync($"/api/v1/bot/teams/{teamId}/channels/{news}/posts", new { text = "not now" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "channel_bots_moderated"));
        refused = await bot.PostAsJsonAsync($"/api/v1/bot/conversations/{botPost.GetProperty("postId").GetGuid()}/activities", new { text = "nor here" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "channel_bots_moderated"));
        (await DataAsync(await ann.GetAsync(moderation))).GetProperty("botsCanPost").GetBoolean().Should().BeFalse();

        // Uninstalled: the bot hears so and cannot write there any more.
        (await ann.DeleteAsync($"/api/v1/teams/{teamId}/bots/{botId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        await NextAsync(a => a.GetProperty("type").GetString() == "installationUpdate" && a.GetProperty("action").GetString() == "remove");
        refused = await bot.PostAsJsonAsync($"/api/v1/bot/conversations/{postId}/activities", new { text = "still here" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "bot_not_installed"));
    }
}
