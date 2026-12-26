using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BlueChat.Domain;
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

/// <summary>Outgoing webhooks: an @mention in a standard channel calls the team's service, signed; its answer is posted in the thread (T-211, docs/00 D50).</summary>
[Collection(StackCollection.Name)]
public sealed class OutgoingWebhookTests(StackFixture stack) : IAsyncLifetime
{
    private WebApplication _service = null!;
    private Uri _root = null!;
    private OutgoingWebhookOptions _options = null!;
    private (PeerAddressPolicy Addresses, bool Http, TimeSpan Timeout) _saved;
    private readonly ConcurrentQueue<(string Body, string? Authorization)> _received = new();

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _service = builder.Build();
        _service.MapPost("/echo", async (HttpContext ctx) =>
        {
            var body = await new StreamReader(ctx.Request.Body).ReadToEndAsync();
            _received.Enqueue((body, ctx.Request.Headers.Authorization.FirstOrDefault()));
            var text = JsonDocument.Parse(body).RootElement.GetProperty("text").GetString();
            return Results.Json(new { type = "message", text = $"pong: {text}" });
        });
        _service.MapPost("/card", () => Results.Text("""
            {"type":"message","attachments":[{"contentType":"application/vnd.microsoft.card.adaptive","content":{"type":"AdaptiveCard","version":"1.4",
              "body":[{"type":"TextBlock","text":"Status: green"}]}}]}
            """, "application/json"));
        _service.MapPost("/slow", async (HttpContext ctx) => { await Task.Delay(3000, ctx.RequestAborted); return Results.Json(new { type = "message", text = "late" }); });
        await _service.StartAsync();
        _root = new Uri(_service.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First());
        _options = stack.Api.Services.GetRequiredService<OutgoingWebhookOptions>();
        _saved = (_options.Addresses, _options.AllowHttp, _options.Timeout);
        _options.Addresses = PeerAddressPolicy.AllowList(IPNetwork.Parse("127.0.0.1/32"));
        _options.AllowHttp = true;
        _options.Timeout = TimeSpan.FromSeconds(1);
    }

    public async Task DisposeAsync()
    {
        (_options.Addresses, _options.AllowHttp, _options.Timeout) = _saved;
        await _service.DisposeAsync();
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<List<JsonElement>> RepliesAsync(Person who, string channel, Guid postId, int atLeast)
    {
        for (var i = 0; ; i++)
        {
            var post = await DataAsync(await who.Client.GetAsync($"{channel}/posts/{postId}"));
            var replies = post.GetProperty("replies").EnumerateArray().ToList();
            if (replies.Count >= atLeast || i == 60)
            {
                return replies;
            }

            await Task.Delay(200);
        }
    }

    [Fact]
    public async Task A_mention_calls_the_teams_service_signed_and_its_answer_is_posted_in_the_thread()
    {
        var tenant = "outhook-" + Guid.NewGuid().ToString("N")[..10];
        var owner = await PersonAsync(tenant, "Owner");
        var member = await PersonAsync(tenant, "Member");
        var team = await DataAsync(await owner.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "General", memberIds = new[] { member.Id } }));
        var (teamId, channelId) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var channel = $"/api/v1/teams/{teamId}/channels/{channelId}";

        // Only owners add one; its key is shown once; members see the list.
        (await member.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/outgoing-webhooks", new { name = "Echo", callbackUrl = new Uri(_root, "/echo").ToString() }))
            .IsSuccessStatusCode.Should().BeFalse();
        var created = await DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/outgoing-webhooks",
            new { name = "Echo", description = "Says pong", callbackUrl = new Uri(_root, "/echo").ToString() }));
        var key = Convert.FromBase64String(created.GetProperty("key").GetString()!);
        await DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/outgoing-webhooks", new { name = "Card", callbackUrl = new Uri(_root, "/card").ToString() }));
        (await member.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/outgoing-webhooks", new { name = "echo", callbackUrl = "https://example.test/" }))
            .StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await DataAsync(await member.Client.GetAsync($"/api/v1/teams/{teamId}/outgoing-webhooks"))).EnumerateArray()
            .Select(w => (w.GetProperty("name").GetString(), w.GetProperty("key").ValueKind)).Should().Equal(("Card", JsonValueKind.Null), ("Echo", JsonValueKind.Null));

        // A post mentioning it: the service gets the signed activity; its answer comes back in the thread, via its name.
        var post = await DataAsync(await member.Client.PostAsJsonAsync($"{channel}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "@Echo hello there" }));
        var postId = post.GetProperty("postId").GetGuid();
        var replies = await RepliesAsync(member, channel, postId, 1);
        replies.Should().ContainSingle();
        (replies[0].GetProperty("bodyText").GetString(), replies[0].GetProperty("via").GetString(), replies[0].GetProperty("senderId").GetGuid())
            .Should().Be(("pong: @Echo hello there", "Echo", owner.Id));
        // The answer is the webhook's: the owner it is stored under cannot edit or delete it as theirs (T-211).
        replies[0].GetProperty("byApp").GetBoolean().Should().BeTrue();
        var answerId = replies[0].GetProperty("id").GetGuid();
        var edited = await owner.Client.PutAsJsonAsync($"{channel}/posts/{postId}/messages/{answerId}", new { text = "forged" });
        (edited.StatusCode, (await edited.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()).Should().Be((HttpStatusCode.Forbidden, "app_message"));
        (await owner.Client.PutAsJsonAsync($"/api/v1/chats/{postId}/messages/{answerId}", new { text = "forged" })).IsSuccessStatusCode.Should().BeFalse();
        (await owner.Client.DeleteAsync($"{channel}/posts/{postId}/messages/{answerId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _received.TryDequeue(out var call).Should().BeTrue();
        call.Authorization.Should().Be("HMAC " + Convert.ToBase64String(HMACSHA256.HashData(key, System.Text.Encoding.UTF8.GetBytes(call.Body))));
        var activity = JsonDocument.Parse(call.Body).RootElement;
        (activity.GetProperty("type").GetString(), activity.GetProperty("from").GetProperty("name").GetString(),
            activity.GetProperty("conversation").GetProperty("id").GetString(), activity.GetProperty("channelData").GetProperty("team").GetProperty("name").GetString())
            .Should().Be(("message", "Member", postId.ToString("N"), "Ops"));

        // T-987: where only the writer and moderators may reply, its answer is not posted, although a team owner made the webhook.
        var limited = (await DataAsync(await member.Client.PostAsJsonAsync($"{channel}/posts",
            new { clientMessageId = Guid.CreateVersion7(), text = "@Echo only read this", repliesLimited = true }))).GetProperty("postId").GetGuid();
        for (var i = 0; i < 60 && _received.IsEmpty; i++)
        {
            await Task.Delay(200);
        }

        _received.TryDequeue(out _).Should().BeTrue("the service heard the mention");
        await Task.Delay(1000);
        (await RepliesAsync(member, channel, limited, 0)).Should().BeEmpty();

        // In a reply, mentioning the card one: a card answer. A message without a mention, or the answer itself, calls nothing.
        await DataAsync(await member.Client.PostAsJsonAsync($"{channel}/posts/{postId}/replies", new { clientMessageId = Guid.CreateVersion7(), text = "@card status?" }));
        replies = await RepliesAsync(member, channel, postId, 3);
        replies.Should().HaveCount(3);
        replies[2].GetProperty("card").GetProperty("body")[0].GetProperty("text").GetString().Should().Be("Status: green");
        await DataAsync(await member.Client.PostAsJsonAsync($"{channel}/posts/{postId}/replies", new { clientMessageId = Guid.CreateVersion7(), text = "email@Echo.test is not a mention" }));
        await Task.Delay(1500);
        (await RepliesAsync(member, channel, postId, 4)).Should().HaveCount(4, "no answer came");
        _received.Should().BeEmpty();
    }

    [Fact]
    public async Task Private_channels_do_not_call_and_a_slow_or_internal_service_fails_without_answering()
    {
        var tenant = "outhook-" + Guid.NewGuid().ToString("N")[..10];
        var owner = await PersonAsync(tenant, "Owner");
        var team = await DataAsync(await owner.Client.PostAsJsonAsync("/api/v1/teams", new { name = "Ops", firstChannelName = "General", memberIds = Array.Empty<Guid>() }));
        var (teamId, channelId) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        await DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/outgoing-webhooks", new { name = "Slow", callbackUrl = new Uri(_root, "/slow").ToString() }));
        await DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/outgoing-webhooks", new { name = "Echo", callbackUrl = new Uri(_root, "/echo").ToString() }));

        var priv = (await DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Secret", type = (int)ChannelType.Private })))
            .GetProperty("id").GetGuid();
        var hidden = await DataAsync(await owner.Client.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{priv}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "@Echo in private" }));

        var channel = $"/api/v1/teams/{teamId}/channels/{channelId}";
        var slow = await DataAsync(await owner.Client.PostAsJsonAsync($"{channel}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "@Slow are you there" }));
        // Its call finishes (timed out) before the address policy changes for the next one.
        var tenantId = (await DataAsync(await owner.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var slowPost = slow.GetProperty("postId").GetGuid();
        for (var i = 0; i < 50; i++)
        {
            var (s1, d1) = stack.Db(tenantId);
            await using (s1)
            {
                if (d1.OutgoingWebhookCalls.Any(c => c.PostId == slowPost && c.Status != OutgoingWebhookCallStatus.Pending && c.Error != "interrupted"))
                {
                    break;
                }
            }

            await Task.Delay(200);
        }

        // The production address policy refuses the loopback service.
        _options.Addresses = PeerAddressPolicy.DenyPrivate();
        var refused = await DataAsync(await owner.Client.PostAsJsonAsync($"{channel}/posts", new { clientMessageId = Guid.CreateVersion7(), text = "@Echo hi" }));
        await Task.Delay(1500);
        (await RepliesAsync(owner, channel, slow.GetProperty("postId").GetGuid(), 0)).Should().BeEmpty("it did not answer within the time");
        (await RepliesAsync(owner, channel, refused.GetProperty("postId").GetGuid(), 0)).Should().BeEmpty();
        (await RepliesAsync(owner, $"/api/v1/teams/{teamId}/channels/{priv}", hidden.GetProperty("postId").GetGuid(), 0)).Should().BeEmpty();
        _received.Should().BeEmpty("neither the private post nor the refused address reached the service");

        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var calls = db.OutgoingWebhookCalls.Where(c => c.PostId == slow.GetProperty("postId").GetGuid() || c.PostId == refused.GetProperty("postId").GetGuid())
                .Select(c => c.Error).ToList();
            calls.Should().BeEquivalentTo(["callback_timeout", "callback_address_refused"]);
        }
    }
}
