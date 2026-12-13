using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using BlueChat.Application.Features.Apps;
using BlueChat.Application.Features.Chat;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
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

/// <summary>Change notifications for applications (T-215, docs/00 D90), with Graph's validation handshake and payload.</summary>
[Collection(StackCollection.Name)]
public sealed class ChangeSubscriptionsTests(StackFixture stack) : IAsyncLifetime
{
    private WebApplication _service = null!;
    private Uri _root = null!;
    private OutgoingWebhookOptions _options = null!;
    private (PeerAddressPolicy Addresses, bool Http, TimeSpan Timeout) _saved;
    private readonly ConcurrentQueue<JsonElement> _received = new();
    private readonly ConcurrentQueue<JsonElement> _lifecycle = new();
    private int _validations;
    private int _failures;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _service = builder.Build();
        _service.MapPost("/hook", async (HttpContext ctx) =>
        {
            // Graph's handshake: the decoded token back, as plain text.
            if (ctx.Request.Query["validationToken"].FirstOrDefault() is { } token)
            {
                Interlocked.Increment(ref _validations);
                return Results.Text(token, "text/plain");
            }

            _received.Enqueue(JsonDocument.Parse(await new StreamReader(ctx.Request.Body).ReadToEndAsync()).RootElement.Clone());
            return Results.Accepted();
        });
        _service.MapPost("/mute", () => Results.Text("nope", "text/plain"));
        // A separate lifecycle address (Graph: "can be the same as the notificationUrl").
        _service.MapPost("/life", async (HttpContext ctx) =>
        {
            if (ctx.Request.Query["validationToken"].FirstOrDefault() is { } token)
            {
                return Results.Text(token, "text/plain");
            }

            _lifecycle.Enqueue(JsonDocument.Parse(await new StreamReader(ctx.Request.Body).ReadToEndAsync()).RootElement.Clone());
            return Results.Accepted();
        });
        // Answers the handshake, then fails as often as _failures says (a service that is down for a while).
        _service.MapPost("/flaky", async (HttpContext ctx) =>
        {
            if (ctx.Request.Query["validationToken"].FirstOrDefault() is { } token)
            {
                return Results.Text(token, "text/plain");
            }

            if (Interlocked.Decrement(ref _failures) >= 0)
            {
                return Results.StatusCode(503);
            }

            _received.Enqueue(JsonDocument.Parse(await new StreamReader(ctx.Request.Body).ReadToEndAsync()).RootElement.Clone());
            return Results.Accepted();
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

    private async Task<JsonElement> NextAsync(Func<JsonElement, bool> match)
    {
        for (var i = 0; i < 100; i++)
        {
            var found = _received.Select(n => n.GetProperty("value")[0]).FirstOrDefault(match);
            if (found.ValueKind != JsonValueKind.Undefined)
            {
                return found;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("no notification");
    }

    [Fact]
    public async Task A_channel_subscription_is_tried_again_after_a_failure_and_dropped_after_four_hours()
    {
        var tid = "cs-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var tenant = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var team = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var app = stack.Client(stack.BlueId.Token(annUser with { Client = "tasks-app", Scopes = "channel.messages.read" }), "en");
        var id = (await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", new
        {
            resource = $"/teams/{teamId}/channels/{channel}/messages", changeType = "created", notificationUrl = new Uri(_root, "/flaky").ToString(),
            clientState = "secret-2", expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30),
        }))).GetProperty("id").GetGuid();

        async Task<BlueChat.Domain.ChangeNotification> StateAsync(Func<BlueChat.Domain.ChangeNotification, bool> until)
        {
            for (var i = 0; i < 100; i++)
            {
                var (scope, db) = stack.Db(tenant);
                await using (scope)
                {
                    var item = (await db.ChangeNotifications.IgnoreQueryFilters().AsNoTracking().Where(n => n.SubscriptionId == id).ToListAsync())
                        .FirstOrDefault(until);
                    if (item is not null)
                    {
                        return item;
                    }
                }

                await Task.Delay(100);
            }

            throw new TimeoutException("the notification did not get there");
        }

        async Task DueNowAsync(Guid notification, Action<BlueChat.Domain.ChangeNotification>? also = null)
        {
            var (scope, db) = stack.Db(tenant);
            await using (scope)
            {
                var item = await db.ChangeNotifications.IgnoreQueryFilters().SingleAsync(n => n.Id == notification);
                item.DueAt = DateTimeOffset.UtcNow.AddSeconds(-1);
                also?.Invoke(item);
                await db.SaveChangesAsync();
            }

            stack.Api.Services.GetRequiredService<ChangeNotificationSignal>().Wake();
        }

        // Down once: the post's notification fails, waits, and arrives on the next try.
        _failures = 1;
        var post = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts", new { clientMessageId = Guid.NewGuid(), text = "kiểm kê" })))
            .GetProperty("postId").GetGuid();
        var failed = await StateAsync(n => n.Attempts == 1 && n.Error is not null);
        (failed.Done, failed.Error).Should().Be((false, "callback_status_503"));
        failed.DueAt.Should().BeAfter(DateTimeOffset.UtcNow, "a failed delivery waits before the next try");
        await DueNowAsync(failed.Id);
        var note = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == id);
        note.GetProperty("resource").GetString().Should().StartWith($"/teams/{teamId}/channels/{channel}/posts/");
        (await StateAsync(n => n.Id == failed.Id && n.Done)).Error.Should().BeNull();

        // Down for good: tried until four hours after the change, then dropped.
        _failures = int.MaxValue;
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts/{post}/replies", new { clientMessageId = Guid.NewGuid(), text = "đủ" }));
        var down = await StateAsync(n => n.Id != failed.Id && n.Attempts == 1 && n.Error is not null);
        await DueNowAsync(down.Id, n => n.CreatedAt = DateTimeOffset.UtcNow.AddHours(-4).AddMinutes(-1));
        var dropped = await StateAsync(n => n.Id == down.Id && n.Done);
        (dropped.Attempts, dropped.Error).Should().Be((2, "callback_status_503"));
    }

    [Fact]
    public async Task With_a_lifecycle_address_a_subscription_lasts_days_is_challenged_before_it_ends_and_told_when_removed()
    {
        var tid = "cl-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var cy = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Cy")), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var cyId = (await DataAsync(await cy.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Ops", participantIds = new[] { benId, cyId } })))
            .GetProperty("id").GetGuid();
        var app = stack.Client(stack.BlueId.Token(annUser with { Client = "ops-app", Scopes = "chat.read" }), "en");
        var body = new { resource = $"/chats/{chat}/messages", changeType = "created", notificationUrl = new Uri(_root, "/hook").ToString(),
            clientState = "life-1", expirationDateTime = DateTimeOffset.UtcNow.AddDays(2), lifecycleNotificationUrl = (string?)new Uri(_root, "/life").ToString() };

        // Three days at most with a lifecycle address; the lifecycle address answers the handshake too.
        var refused = await app.PostAsJsonAsync("/api/v1/subscriptions", body with { expirationDateTime = DateTimeOffset.UtcNow.AddDays(4) });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.BadRequest, "subscription_expiration_invalid"));
        refused = await app.PostAsJsonAsync("/api/v1/subscriptions", body with { lifecycleNotificationUrl = new Uri(_root, "/mute").ToString() });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.BadRequest, "subscription_validation_failed"));
        var created = await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", body));
        var id = created.GetProperty("id").GetGuid();
        created.GetProperty("lifecycleNotificationUrl").GetString().Should().Be(body.lifecycleNotificationUrl);

        // Its last hour: reauthorizationRequired, Graph's shape with no resource; the application reauthorises (204).
        await DataAsync(await app.PatchAsJsonAsync($"/api/v1/subscriptions/{id}", new { expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(50) }));
        var challenge = await NextLifecycleAsync(n => n.GetProperty("lifecycleEvent").GetString() == "reauthorizationRequired");
        challenge.GetProperty("subscriptionId").GetGuid().Should().Be(id);
        challenge.GetProperty("clientState").GetString().Should().Be("life-1");
        challenge.GetProperty("tenantId").GetString().Should().Be(tid);
        challenge.TryGetProperty("resource", out _).Should().BeFalse();
        (await app.PostAsync($"/api/v1/subscriptions/{id}/reauthorize", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await ben.PostAsync($"/api/v1/subscriptions/{id}/reauthorize", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Ann leaves the chat: the next change finds she cannot read it, so the subscription goes and the application is told.
        await DataAsync(await ann.PostAsync($"/api/v1/chats/{chat}/leave", null));
        await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "after Ann" }));
        var removed = await NextLifecycleAsync(n => n.GetProperty("lifecycleEvent").GetString() == "subscriptionRemoved");
        removed.GetProperty("subscriptionId").GetGuid().Should().Be(id);
        (await DataAsync(await app.GetAsync("/api/v1/subscriptions"))).GetArrayLength().Should().Be(0);
        _received.Should().NotContain(n => n.GetProperty("value")[0].GetProperty("subscriptionId").GetGuid() == id);
    }

    [Fact]
    public async Task A_person_subscribes_an_application_to_all_their_chats_new_ones_included_and_only_their_own()
    {
        var tid = "ca-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var cy = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Cy")), "en");
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var cyId = (await DataAsync(await cy.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var direct = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid();
        var app = stack.Client(stack.BlueId.Token(annUser with { Client = "inbox-app", Scopes = "chat.read" }), "en");
        var body = new { resource = $"/users/{annId}/chats/getAllMessages", changeType = "created", notificationUrl = new Uri(_root, "/hook").ToString(),
            clientState = "all-1", expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30) };

        var refused = await app.PostAsJsonAsync("/api/v1/subscriptions", body with { resource = $"/users/{benId}/chats/getAllMessages" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "subscription_user_not_self"));
        var id = (await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", body))).GetProperty("id").GetGuid();

        // A chat she had and one made after subscribing both count; a chat she is not in does not.
        var group = (await DataAsync(await ben.PostAsJsonAsync("/api/v1/chats/group", new { title = "Later", participantIds = new[] { annId, cyId } })))
            .GetProperty("id").GetGuid();
        var others = (await DataAsync(await ben.PostAsJsonAsync("/api/v1/chats/direct", new { userId = cyId }))).GetProperty("id").GetGuid();
        await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{others}/messages", new { clientMessageId = Guid.NewGuid(), text = "not for Ann" }));
        await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{direct}/messages", new { clientMessageId = Guid.NewGuid(), text = "one" }));
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == id && n.GetProperty("resource").GetString()!.StartsWith($"/chats/{direct}/", StringComparison.Ordinal));
        await DataAsync(await cy.PostAsJsonAsync($"/api/v1/chats/{group}/messages", new { clientMessageId = Guid.NewGuid(), text = "two" }));
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == id && n.GetProperty("resource").GetString()!.StartsWith($"/chats/{group}/", StringComparison.Ordinal));

        // Leaving one chat stops its notifications only.
        await DataAsync(await ann.PostAsync($"/api/v1/chats/{group}/leave", null));
        await DataAsync(await cy.PostAsJsonAsync($"/api/v1/chats/{group}/messages", new { clientMessageId = Guid.NewGuid(), text = "after Ann" }));
        await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{direct}/messages", new { clientMessageId = Guid.NewGuid(), text = "three" }));
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == id && n.GetProperty("resource").GetString()!.StartsWith($"/chats/{direct}/", StringComparison.Ordinal)
            && _received.Count(r => r.GetProperty("value")[0].GetProperty("resource").GetString()!.StartsWith($"/chats/{direct}/", StringComparison.Ordinal)) == 2);
        _received.Select(r => r.GetProperty("value")[0].GetProperty("resource").GetString()!)
            .Should().NotContain(r => r.StartsWith($"/chats/{others}/", StringComparison.Ordinal)).And.ContainSingle(r => r.StartsWith($"/chats/{group}/", StringComparison.Ordinal));
        (await DataAsync(await app.GetAsync("/api/v1/subscriptions"))).EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).Should().Equal(id);
    }

    [Fact]
    public async Task A_subscription_can_ask_only_for_a_keyword_or_for_mentions_of_someone()
    {
        var tid = "cf-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid();
        var app = stack.Client(stack.BlueId.Token(annUser with { Client = "filter-app", Scopes = "chat.read" }), "en");
        object Body(string resource) => new { resource, changeType = "created", notificationUrl = new Uri(_root, "/hook").ToString(),
            expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30) };

        foreach (var bad in new[] { $"/chats/{chat}/messages?$top=5", $"/chats/{chat}/messages?$search=", $"/users/{annId}/chats/getAllMessages?$filter=mentions/any(u: u/mentioned/user/id eq '{annId}')" })
        {
            var refused = await app.PostAsJsonAsync("/api/v1/subscriptions", Body(bad));
            (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.BadRequest, "validation_failed"), bad);
        }

        var keyword = (await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", Body($"/chats/{chat}/messages?$search=invoice")))).GetProperty("id").GetGuid();
        var mentions = (await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions",
            Body($"/chats/{chat}/messages?$filter=mentions/any(u: u/mentioned/user/id eq '{annId}')")))).GetProperty("id").GetGuid();

        async Task<Guid> Send(string text, string? html = null) => (await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.NewGuid(), text, html }))).GetProperty("id").GetGuid();
        var plain = await Send("lunch?");
        var invoice = await Send("The INVOICE is ready");
        var named = await Send("@Ann look", $"""<p><span data-type="mention" data-id="{annId}">@Ann</span> look</p>""");
        var last = await Send("invoice for @Ann", $"""<p>invoice for <span data-type="mention" data-id="{annId}">@Ann</span></p>""");
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == keyword && n.GetProperty("resourceData").GetProperty("id").GetGuid() == last);
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == mentions && n.GetProperty("resourceData").GetProperty("id").GetGuid() == last);

        IEnumerable<Guid> Heard(Guid subscription) => _received.Select(r => r.GetProperty("value")[0])
            .Where(v => v.GetProperty("subscriptionId").GetGuid() == subscription).Select(v => v.GetProperty("resourceData").GetProperty("id").GetGuid());
        Heard(keyword).Should().BeEquivalentTo([invoice, last]);
        Heard(mentions).Should().BeEquivalentTo([named, last]);
        Heard(keyword).Concat(Heard(mentions)).Should().NotContain(plain);
    }

    private async Task<JsonElement> NextLifecycleAsync(Func<JsonElement, bool> match)
    {
        for (var i = 0; i < 200; i++)
        {
            var found = _lifecycle.Select(n => n.GetProperty("value")[0]).FirstOrDefault(match);
            if (found.ValueKind != JsonValueKind.Undefined)
            {
                return found;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("no such lifecycle notification");
    }

    [Fact]
    public async Task An_application_hears_of_new_edited_and_deleted_messages_of_a_chat_it_subscribed_to()
    {
        var tid = "cs-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid();
        var app = stack.Client(stack.BlueId.Token(annUser with { Client = "tasks-app", Scopes = "chat.read" }), "en");
        var body = new { resource = $"/chats/{chat}/messages", changeType = "created,deleted", notificationUrl = new Uri(_root, "/hook").ToString(),
            clientState = "secret-1", expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30) };

        // The address must answer the handshake; an hour is the longest; a channel needs channel.messages.read.
        var refused = await app.PostAsJsonAsync("/api/v1/subscriptions", body with { notificationUrl = new Uri(_root, "/mute").ToString() });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.BadRequest, "subscription_validation_failed"));
        refused = await app.PostAsJsonAsync("/api/v1/subscriptions", body with { expirationDateTime = DateTimeOffset.UtcNow.AddHours(2) });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.BadRequest, "subscription_expiration_invalid"));
        refused = await app.PostAsJsonAsync("/api/v1/subscriptions", body with { resource = $"/teams/{Guid.NewGuid()}/channels/{Guid.NewGuid()}/messages" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "insufficient_scope"));

        var created = await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", body));
        _validations.Should().BeGreaterThan(0);
        var id = created.GetProperty("id").GetGuid();
        (await DataAsync(await app.GetAsync("/api/v1/subscriptions"))).EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).Should().Equal(id);

        var sent = await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hello" }));
        var messageId = sent.GetProperty("id").GetGuid();
        var note = await NextAsync(n => n.GetProperty("changeType").GetString() == "created");
        note.GetProperty("subscriptionId").GetGuid().Should().Be(id);
        note.GetProperty("clientState").GetString().Should().Be("secret-1");
        note.GetProperty("resource").GetString().Should().Be($"/chats/{chat}/messages/{messageId}");
        note.GetProperty("resourceData").GetProperty("id").GetGuid().Should().Be(messageId);
        note.GetProperty("tenantId").GetString().Should().Be(tid);
        note.TryGetProperty("bodyText", out _).Should().BeFalse("notifications carry no message content");

        // Edits were not asked for; a deletion was. Renewed, then deleted: nothing more comes.
        await DataAsync(await ben.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{messageId}", new { text = "hello again" }));
        await DataAsync(await ben.DeleteAsync($"/api/v1/chats/{chat}/messages/{messageId}"));
        await NextAsync(n => n.GetProperty("changeType").GetString() == "deleted");
        _received.Select(n => n.GetProperty("value")[0].GetProperty("changeType").GetString()).Should().NotContain("updated");
        var renewed = await DataAsync(await app.PatchAsJsonAsync($"/api/v1/subscriptions/{id}", new { expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(55) }));
        renewed.GetProperty("expirationDateTime").GetDateTimeOffset().Should().BeAfter(DateTimeOffset.UtcNow.AddMinutes(50));
        (await app.DeleteAsync($"/api/v1/subscriptions/{id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        var before = _received.Count;
        await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "unheard" }));
        await Task.Delay(1500);
        _received.Count.Should().Be(before);
    }

    /// <summary>A self-signed certificate as an application would make one; the application keeps the private key.</summary>
    private static (string Certificate, RSA Key) NewCertificate(int bits)
    {
        var key = RSA.Create(bits);
        var request = new CertificateRequest("CN=notifications", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return (Convert.ToBase64String(certificate.Export(X509ContentType.Cert)), key);
    }

    /// <summary>What Graph's samples do: unwrap the key with OAEP SHA-1, check the HMAC over the encrypted data, then AES-CBC with the key's first 16 bytes.</summary>
    private static JsonElement Decrypt(JsonElement encrypted, RSA key)
    {
        var symmetric = key.Decrypt(Convert.FromBase64String(encrypted.GetProperty("dataKey").GetString()!), RSAEncryptionPadding.OaepSHA1);
        var data = Convert.FromBase64String(encrypted.GetProperty("data").GetString()!);
        Convert.ToBase64String(HMACSHA256.HashData(symmetric, data)).Should().Be(encrypted.GetProperty("dataSignature").GetString());
        using var aes = Aes.Create();
        aes.Key = symmetric;
        return JsonDocument.Parse(aes.DecryptCbc(data, symmetric.AsSpan(0, 16), PaddingMode.PKCS7)).RootElement.Clone();
    }

    [Fact]
    public async Task With_resource_data_a_notification_carries_the_message_encrypted_for_the_application_and_the_key_can_be_rotated()
    {
        var tid = "cr-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid();
        var app = stack.Client(stack.BlueId.Token(annUser with { Client = "archive-app", Scopes = "chat.read" }), "en");
        var (first, firstKey) = NewCertificate(2048);
        using var firstOwned = firstKey;
        var body = new { resource = $"/chats/{chat}/messages", changeType = "created,updated,deleted", notificationUrl = new Uri(_root, "/hook").ToString(),
            clientState = "rich-1", expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30), includeResourceData = true,
            encryptionCertificate = (string?)first, encryptionCertificateId = (string?)"key-1" };

        // The certificate is required, must be RSA 2048–4096, and comes with its id.
        var (weak, weakKey) = NewCertificate(1024);
        weakKey.Dispose();
        foreach (var wrong in new[] { body with { encryptionCertificate = null }, body with { encryptionCertificate = weak },
                     body with { encryptionCertificate = "not a certificate" }, body with { encryptionCertificateId = null } })
        {
            var refused = await app.PostAsJsonAsync("/api/v1/subscriptions", wrong);
            (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.BadRequest, "subscription_certificate_invalid"));
        }

        var created = await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", body));
        var id = created.GetProperty("id").GetGuid();
        (created.GetProperty("includeResourceData").GetBoolean(), created.GetProperty("encryptionCertificateId").GetString()).Should().Be((true, "key-1"));
        created.TryGetProperty("encryptionCertificate", out _).Should().BeFalse("Graph does not hand the certificate back");

        var sent = await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "invoice 42" }));
        var messageId = sent.GetProperty("id").GetGuid();
        var note = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == id && n.GetProperty("changeType").GetString() == "created");
        note.GetProperty("resourceData").GetProperty("id").GetGuid().Should().Be(messageId);
        var encrypted = note.GetProperty("encryptedContent");
        encrypted.GetProperty("encryptionCertificateId").GetString().Should().Be("key-1");
        encrypted.GetProperty("encryptionCertificateThumbprint").GetString().Should()
            .Be(X509CertificateLoader.LoadCertificate(Convert.FromBase64String(first)).Thumbprint);
        var message = Decrypt(encrypted, firstKey);
        (message.GetProperty("id").GetGuid(), message.GetProperty("bodyText").GetString(), message.GetProperty("senderId").GetGuid())
            .Should().Be((messageId, "invoice 42", benId));

        // Edited: the message as it reads now.
        await DataAsync(await ben.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{messageId}", new { text = "invoice 43" }));
        note = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == id && n.GetProperty("changeType").GetString() == "updated");
        Decrypt(note.GetProperty("encryptedContent"), firstKey).GetProperty("bodyText").GetString().Should().Be("invoice 43");

        // A new certificate by PATCH (Graph rotates keys so); not for a subscription without resource data.
        var (second, secondKey) = NewCertificate(3072);
        using var secondOwned = secondKey;
        var bad = await app.PatchAsJsonAsync($"/api/v1/subscriptions/{id}", new { expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(40), encryptionCertificate = second });
        (bad.StatusCode, await CodeAsync(bad)).Should().Be((HttpStatusCode.BadRequest, "subscription_certificate_invalid"));
        var rotated = await DataAsync(await app.PatchAsJsonAsync($"/api/v1/subscriptions/{id}",
            new { expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(40), encryptionCertificate = second, encryptionCertificateId = "key-2" }));
        rotated.GetProperty("encryptionCertificateId").GetString().Should().Be("key-2");
        var plain = await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", body with { includeResourceData = false, encryptionCertificate = null,
            encryptionCertificateId = null }));
        bad = await app.PatchAsJsonAsync($"/api/v1/subscriptions/{plain.GetProperty("id").GetGuid()}",
            new { expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(40), encryptionCertificate = second, encryptionCertificateId = "key-2" });
        (bad.StatusCode, await CodeAsync(bad)).Should().Be((HttpStatusCode.BadRequest, "subscription_certificate_invalid"));

        // Deleted: encrypted with the new key, the message shown as deleted without its text.
        await DataAsync(await ben.DeleteAsync($"/api/v1/chats/{chat}/messages/{messageId}"));
        note = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == id && n.GetProperty("changeType").GetString() == "deleted");
        note.GetProperty("encryptedContent").GetProperty("encryptionCertificateId").GetString().Should().Be("key-2");
        var deleted = Decrypt(note.GetProperty("encryptedContent"), secondKey);
        deleted.GetProperty("isDeleted").GetBoolean().Should().BeTrue();
        deleted.GetProperty("bodyText").GetString().Should().NotContain("invoice");
        // The plain subscription's notification still has no content.
        (await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == plain.GetProperty("id").GetGuid()))
            .TryGetProperty("encryptedContent", out _).Should().BeFalse();
    }

    [Fact]
    public async Task An_organisations_application_subscribes_to_all_its_chats_or_channels_with_its_own_token_and_roles()
    {
        var tid = "co-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var cy = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Cy")), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        await DataAsync(await ben.GetAsync("/api/v1/me"));
        var cyId = (await DataAsync(await cy.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        // A chat Ann is not in, and a channel.
        var chat = (await DataAsync(await ben.PostAsJsonAsync("/api/v1/chats/direct", new { userId = cyId }))).GetProperty("id").GetGuid();
        var team = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        // Another organisation's chat must never reach this application.
        var otherTid = "cx-" + Guid.NewGuid().ToString("N")[..10];
        var dan = stack.Client(stack.BlueId.Token(TestUser.New(otherTid, "Dan")), "en");
        var eveId = (await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New(otherTid, "Eve")), "en").GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var otherChat = (await DataAsync(await dan.PostAsJsonAsync("/api/v1/chats/direct", new { userId = eveId }))).GetProperty("id").GetGuid();

        HttpClient App(params string[] roles) => stack.Client(stack.BlueId.Token(new TestUser("app-compliance", tid, "Archive")
            { TokenType = "app", Client = "archive-org", Scopes = "", Roles = roles }), "en");
        var chatsApp = App("Chat.Messages.Read.All");
        var channelsApp = App("Channel.Messages.Read.All");
        var (certificate, key) = NewCertificate(2048);
        using var owned = key;
        var body = new { resource = "/chats/getAllMessages", changeType = "created", notificationUrl = new Uri(_root, "/hook").ToString(), clientState = "org-1",
            expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30), includeResourceData = true, encryptionCertificate = certificate, encryptionCertificateId = "org-key" };

        // Application permissions only: a person's token cannot, nor can the application without the role; no query options; an
        // application token opens nothing else.
        var refused = await stack.Client(stack.BlueId.Token(annUser with { Client = "archive-org", Scopes = "chat.read" }), "en").PostAsJsonAsync("/api/v1/subscriptions", body);
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "insufficient_scope"));
        refused = await channelsApp.PostAsJsonAsync("/api/v1/subscriptions", body);
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "insufficient_scope"));
        refused = await chatsApp.PostAsJsonAsync("/api/v1/subscriptions", body with { resource = $"/chats/{chat}/messages" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "insufficient_scope"));
        (await chatsApp.PostAsJsonAsync("/api/v1/subscriptions", body with { resource = "/chats/getAllMessages?$search=x" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await chatsApp.GetAsync("/api/v1/me")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await App("Chat.Bot").GetAsync("/api/v1/subscriptions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var chats = await DataAsync(await chatsApp.PostAsJsonAsync("/api/v1/subscriptions", body));
        var chatsId = chats.GetProperty("id").GetGuid();
        var duplicate = await chatsApp.PostAsJsonAsync("/api/v1/subscriptions", body);
        (duplicate.StatusCode, await CodeAsync(duplicate)).Should().Be((HttpStatusCode.Conflict, "subscription_duplicate"));
        var channels = await DataAsync(await channelsApp.PostAsJsonAsync("/api/v1/subscriptions", body with { resource = "/teams/getAllMessages",
            includeResourceData = false, encryptionCertificate = (string)null!, encryptionCertificateId = (string)null! }));
        var channelsId = channels.GetProperty("id").GetGuid();
        // The application lists its own; a person using the same application does not see them.
        (await DataAsync(await chatsApp.GetAsync("/api/v1/subscriptions"))).EnumerateArray().Select(s => s.GetProperty("id").GetGuid())
            .Should().BeEquivalentTo([chatsId, channelsId]);
        (await DataAsync(await stack.Client(stack.BlueId.Token(annUser with { Client = "archive-org", Scopes = "chat.read" }), "en").GetAsync("/api/v1/subscriptions")))
            .GetArrayLength().Should().Be(0);

        await DataAsync(await dan.PostAsJsonAsync($"/api/v1/chats/{otherChat}/messages", new { clientMessageId = Guid.NewGuid(), text = "elsewhere" }));
        var sent = await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "quarterly numbers" }));
        var note = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == chatsId);
        note.GetProperty("resource").GetString().Should().Be($"/chats/{chat}/messages/{sent.GetProperty("id").GetGuid()}");
        Decrypt(note.GetProperty("encryptedContent"), key).GetProperty("bodyText").GetString().Should().Be("quarterly numbers");

        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts", new { clientMessageId = Guid.NewGuid(), text = "stock count" }));
        var post = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == channelsId);
        post.GetProperty("resource").GetString().Should().StartWith($"/teams/{teamId}/channels/{channel}/posts/");
        post.TryGetProperty("encryptedContent", out _).Should().BeFalse();
        // The address a notification names is one GET away, for the role that subscribed to it and no other.
        (await DataAsync(await chatsApp.GetAsync("/api/v1" + note.GetProperty("resource").GetString()))).GetProperty("bodyText").GetString()
            .Should().Be("quarterly numbers");
        (await DataAsync(await channelsApp.GetAsync("/api/v1" + post.GetProperty("resource").GetString()))).GetProperty("bodyText").GetString()
            .Should().Be("stock count");
        (await channelsApp.GetAsync("/api/v1" + note.GetProperty("resource").GetString())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await chatsApp.GetAsync("/api/v1" + post.GetProperty("resource").GetString())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await chatsApp.GetAsync($"/api/v1/chats/{chat}/messages")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "only one message by its address");
        var elsewhere = (await DataAsync(await dan.GetAsync($"/api/v1/chats/{otherChat}/messages"))).GetProperty("messages")[0].GetProperty("id").GetGuid();
        (await chatsApp.GetAsync($"/api/v1/chats/{otherChat}/messages/{elsewhere}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await Task.Delay(1000);
        // Each saw only its own kind, and nothing of the other organisation.
        _received.Select(n => n.GetProperty("value")[0]).Where(n => n.GetProperty("subscriptionId").GetGuid() == chatsId).Should().ContainSingle();
        _received.Select(n => n.GetProperty("value")[0]).Where(n => n.GetProperty("subscriptionId").GetGuid() == channelsId).Should().ContainSingle();

        // Presence.Read.All: people of its own organisation only, and nothing else.
        var presenceApp = App("Presence.Read.All");
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        (await DataAsync(await presenceApp.GetAsync($"/api/v1/presence?ids={benId},{cyId},{eveId}"))).EnumerateArray()
            .Select(p => p.GetProperty("userId").GetGuid()).Should().BeEquivalentTo([benId, cyId]);
        (await presenceApp.GetAsync("/api/v1" + note.GetProperty("resource").GetString())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await presenceApp.GetAsync("/api/v1/presence/me")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await chatsApp.GetAsync($"/api/v1/presence?ids={benId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Team.Read.All: every team of its organisation with every channel, private ones included, and the members.
        var priv = await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Riêng", type = 1, memberIds = Array.Empty<Guid>() }));
        var privId = priv.GetProperty("id").GetGuid();
        var benTeam = (await DataAsync(await ben.PostAsJsonAsync("/api/v1/teams", new { name = "An", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() })))
            .GetProperty("id").GetGuid();
        (await DataAsync(await dan.PostAsJsonAsync("/api/v1/teams", new { name = "Other", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() }))).ValueKind
            .Should().Be(JsonValueKind.Object);
        var teamsApp = App("Team.Read.All");
        var teams = await DataAsync(await teamsApp.GetAsync("/api/v1/teams"));
        teams.EnumerateArray().Select(t => t.GetProperty("id").GetGuid()).Should().BeEquivalentTo([teamId, benTeam]);
        var kho = await DataAsync(await teamsApp.GetAsync($"/api/v1/teams/{teamId}"));
        kho.GetProperty("channels").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).Should().Contain([channel, privId]);
        kho.TryGetProperty("myRole", out _).Should().BeFalse();
        (await DataAsync(await teamsApp.GetAsync($"/api/v1/teams/{teamId}/members"))).EnumerateArray().Should().ContainSingle();
        (await DataAsync(await teamsApp.GetAsync($"/api/v1/teams/{teamId}/channels/{privId}/members"))).EnumerateArray().Should().ContainSingle();
        (await teamsApp.GetAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await teamsApp.PostAsJsonAsync("/api/v1/teams", new { name = "X", firstChannelName = "Y", memberIds = Array.Empty<Guid>() })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
        (await chatsApp.GetAsync("/api/v1/teams")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // Another organisation's team is not found.
        var otherTeam = (await DataAsync(await dan.GetAsync("/api/v1/teams")))[0].GetProperty("id").GetGuid();
        (await teamsApp.GetAsync($"/api/v1/teams/{otherTeam}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Renewed, reauthorised (the role is checked again) and deleted by the application itself.
        await DataAsync(await chatsApp.PatchAsJsonAsync($"/api/v1/subscriptions/{chatsId}", new { expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(50) }));
        (await chatsApp.PostAsync($"/api/v1/subscriptions/{chatsId}/reauthorize", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await channelsApp.PostAsync($"/api/v1/subscriptions/{chatsId}/reauthorize", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await chatsApp.DeleteAsync($"/api/v1/subscriptions/{chatsId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DataAsync(await chatsApp.GetAsync("/api/v1/subscriptions"))).GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task An_organisations_application_creates_chats_among_its_people_with_Chat_Create_All()
    {
        var tid = "cc-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var cy = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Cy")), "en");
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var cyId = (await DataAsync(await cy.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var otherTid = "cy-" + Guid.NewGuid().ToString("N")[..10];
        var danId = (await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New(otherTid, "Dan")), "en").GetAsync("/api/v1/me")))
            .GetProperty("userId").GetGuid();
        HttpClient App(params string[] roles) => stack.Client(stack.BlueId.Token(new TestUser("app-onboarding", tid, "Onboarding")
            { TokenType = "app", Client = "onboarding-org", Scopes = "", Roles = roles }), "en");
        var app = App("Chat.Create.All");

        // A one-on-one chat between two of its people; asking again returns the same chat (Graph: "returns the existing chat").
        var direct = await DataAsync(await app.PostAsJsonAsync("/api/v1/chats", new { chatType = 0, members = new[] { annId, benId } }));
        var directId = direct.GetProperty("id").GetGuid();
        direct.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("userId").GetGuid()).Should().BeEquivalentTo([annId, benId]);
        (await DataAsync(await app.PostAsJsonAsync("/api/v1/chats", new { chatType = 0, members = new[] { benId, annId } }))).GetProperty("id").GetGuid()
            .Should().Be(directId);
        (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid().Should().Be(directId);

        // A named group chat of three; every member is an owner, the application is not a member, and the people see it in their list.
        var group = await DataAsync(await app.PostAsJsonAsync("/api/v1/chats", new { chatType = 1, topic = "Chào mừng", members = new[] { annId, benId, cyId } }));
        var groupId = group.GetProperty("id").GetGuid();
        group.GetProperty("members").EnumerateArray().Should().HaveCount(3).And.OnlyContain(m => m.GetProperty("role").GetInt32() == 0);
        (await DataAsync(await cy.GetAsync("/api/v1/chats"))).EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).Should().Contain(groupId);
        await DataAsync(await cy.PostAsJsonAsync($"/api/v1/chats/{groupId}/messages", new { clientMessageId = Guid.NewGuid(), text = "xin chào" }));

        // Wrong shapes, people of another organisation, and the application without the role, or reaching anything else.
        async Task Refused(object body, HttpStatusCode status, string code)
        {
            var response = await app.PostAsJsonAsync("/api/v1/chats", body);
            (response.StatusCode, await CodeAsync(response)).Should().Be((status, code));
        }

        await Refused(new { chatType = 0, members = new[] { annId } }, HttpStatusCode.BadRequest, "group_members_invalid");
        await Refused(new { chatType = 0, topic = "x", members = new[] { annId, cyId } }, HttpStatusCode.BadRequest, "chat_topic_invalid");
        await Refused(new { chatType = 1, members = new[] { annId, benId, cyId } }, HttpStatusCode.BadRequest, "chat_topic_invalid");
        await Refused(new { chatType = 1, topic = "x", members = new[] { annId, benId } }, HttpStatusCode.BadRequest, "group_members_invalid");
        await Refused(new { chatType = 0, members = new[] { annId, danId } }, HttpStatusCode.NotFound, "user_not_found");
        (await App("Team.Read.All").PostAsJsonAsync("/api/v1/chats", new { chatType = 0, members = new[] { annId, cyId } })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
        (await app.GetAsync($"/api/v1/chats/{groupId}/messages")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await app.PostAsJsonAsync($"/api/v1/chats/{groupId}/messages", new { clientMessageId = Guid.NewGuid(), text = "x" })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);

        // A person (another application with chat.write) creates through the same address, and must be among the members.
        var annApp = stack.Client(stack.BlueId.Token(annUser with { Client = "planner-app", Scopes = "chat.write" }), "en");
        var mine = await DataAsync(await annApp.PostAsJsonAsync("/api/v1/chats", new { chatType = 1, topic = "Kho", members = new[] { benId, annId, cyId } }));
        mine.GetProperty("type").GetInt32().Should().Be(1);
        (await ben.PostAsJsonAsync("/api/v1/chats", new { chatType = 1, topic = "Kho", members = new[] { annId, cyId, danId } })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
        (await DataAsync(await ben.PostAsJsonAsync("/api/v1/chats", new { chatType = 0, members = new[] { benId, annId } }))).GetProperty("id").GetGuid()
            .Should().Be(directId);
    }

    [Fact]
    public async Task An_organisations_application_manages_teams_with_Team_Manage_All_as_an_owner_of_every_team()
    {
        var tid = "cm-" + Guid.NewGuid().ToString("N")[..10];
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ann")), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var cy = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Cy")), "en");
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var cyId = (await DataAsync(await cy.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        HttpClient App(params string[] roles) => stack.Client(stack.BlueId.Token(new TestUser("app-provisioning", tid, "Provisioning")
            { TokenType = "app", Client = "provisioning-org", Scopes = "", Roles = roles }), "en");
        var app = App("Team.Manage.All");
        async Task<(HttpStatusCode, string?)> Status(HttpResponseMessage response) => (response.StatusCode, await CodeAsync(response));

        // Graph: with application permissions a user must be named as the team's owner.
        (await Status(await app.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = new[] { benId } })))
            .Should().Be((HttpStatusCode.BadRequest, "team_owner_invalid"));
        var team = await DataAsync(await app.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", ownerId = annId, memberIds = new[] { benId } }));
        var teamId = team.GetProperty("id").GetGuid();
        var members = await DataAsync(await ann.GetAsync($"/api/v1/teams/{teamId}/members"));
        members.EnumerateArray().Select(m => (m.GetProperty("userId").GetGuid(), m.GetProperty("role").GetInt32())).Should().BeEquivalentTo([(annId, 0), (benId, 1)]);

        // Name, settings, members and archiving, as an owner would — without being a member.
        (await DataAsync(await app.PutAsJsonAsync($"/api/v1/teams/{teamId}", new { name = "Kho Bắc", description = "Kho hàng" }))).GetProperty("name").GetString()
            .Should().Be("Kho Bắc");
        (await app.PutAsJsonAsync($"/api/v1/teams/{teamId}/settings", new { membersCanCreateUpdateChannels = false, membersCanDeleteRestoreChannels = false }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await app.PostAsJsonAsync($"/api/v1/teams/{teamId}/members", new { userIds = new[] { cyId } })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await app.PutAsJsonAsync($"/api/v1/teams/{teamId}/members/{cyId}", new { role = 0 })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await app.DeleteAsync($"/api/v1/teams/{teamId}/members/{benId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DataAsync(await app.GetAsync($"/api/v1/teams/{teamId}/members"))).EnumerateArray()
            .Select(m => (m.GetProperty("userId").GetGuid(), m.GetProperty("role").GetInt32())).Should().BeEquivalentTo([(annId, 0), (cyId, 0)]);

        // A private channel needs an owner it names, a member of the team; the application is not among the channel's people.
        (await Status(await app.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Riêng", type = 1, memberIds = new[] { annId } })))
            .Should().Be((HttpStatusCode.BadRequest, "channel_owner_required"));
        (await Status(await app.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Riêng", type = 1, ownerId = benId })))
            .Should().Be((HttpStatusCode.BadRequest, "channel_owner_required"));
        var priv = (await DataAsync(await app.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Riêng", type = 1, ownerId = cyId, memberIds = new[] { annId } })))
            .GetProperty("id").GetGuid();
        (await DataAsync(await app.GetAsync($"/api/v1/teams/{teamId}/channels/{priv}/members"))).EnumerateArray()
            .Select(m => (m.GetProperty("userId").GetGuid(), m.GetProperty("role").GetInt32())).Should().BeEquivalentTo([(cyId, 0), (annId, 1)]);
        (await app.DeleteAsync($"/api/v1/teams/{teamId}/channels/{priv}/members/{annId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        var standard = await DataAsync(await app.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Nhập hàng" }));
        (await DataAsync(await ann.GetAsync($"/api/v1/teams/{teamId}"))).GetProperty("channels").EnumerateArray().Select(c => c.GetProperty("id").GetGuid())
            .Should().Contain(standard.GetProperty("id").GetGuid());

        (await app.PostAsync($"/api/v1/teams/{teamId}/archive", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await DataAsync(await app.GetAsync($"/api/v1/teams/{teamId}"))).GetProperty("archived").GetBoolean().Should().BeTrue();
        (await app.PostAsync($"/api/v1/teams/{teamId}/unarchive", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        // Not deleting a team or renaming a channel, not posting; without the role nothing changes; the application is nobody's colleague.
        (await app.DeleteAsync($"/api/v1/teams/{teamId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await app.PutAsJsonAsync($"/api/v1/teams/{teamId}/channels/{priv}", new { name = "x" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await app.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{priv}/posts", new { clientMessageId = Guid.NewGuid(), text = "x" })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
        (await App("Team.Read.All").PostAsJsonAsync($"/api/v1/teams/{teamId}/members", new { userIds = new[] { benId } })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
        (await DataAsync(await ann.GetAsync("/api/v1/people?q=Provisioning"))).EnumerateArray().Should().BeEmpty();
    }

    [Fact]
    public async Task An_organisations_application_schedules_meetings_on_behalf_of_its_people_with_Meetings_ReadWrite_All()
    {
        var tid = "mt-" + Guid.NewGuid().ToString("N")[..10];
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ann")), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var danId = (await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New("mx-" + Guid.NewGuid().ToString("N")[..10], "Dan")), "en")
            .GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        HttpClient App(params string[] roles) => stack.Client(stack.BlueId.Token(new TestUser("app-booking", tid, "Booking")
            { TokenType = "app", Client = "booking-org", Scopes = "", Roles = roles }), "en");
        var app = App("Meetings.ReadWrite.All");
        var start = DateTimeOffset.UtcNow.AddDays(2);
        object Body(string title) => new
        {
            title, startAt = start, endAt = start.AddHours(1), timeZone = "UTC", invitees = new object[] { new { userId = benId, required = true } },
        };

        // Created on behalf of Ann: she is the organiser, Ben is invited and sees it as from her.
        var created = await DataAsync(await app.PostAsJsonAsync($"/api/v1/users/{annId}/meetings", Body("Phỏng vấn")));
        var meeting = created.GetProperty("meeting");
        var meetingId = meeting.GetProperty("id").GetGuid();
        meeting.GetProperty("organizerId").GetGuid().Should().Be(annId);
        created.GetProperty("passcode").GetString().Should().NotBeNullOrEmpty();
        (await DataAsync(await ben.GetAsync($"/api/v1/meetings/{meetingId}"))).GetProperty("organizerId").GetGuid().Should().Be(annId);

        // Read and changed through the organiser's address only.
        (await DataAsync(await app.GetAsync($"/api/v1/users/{annId}/meetings/{meetingId}"))).GetProperty("title").GetString().Should().Be("Phỏng vấn");
        (await app.GetAsync($"/api/v1/users/{benId}/meetings/{meetingId}")).StatusCode.Should().Be(HttpStatusCode.NotFound, "Ben is only invited");
        (await app.PutAsJsonAsync($"/api/v1/users/{benId}/meetings/{meetingId}", Body("x"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await DataAsync(await app.PutAsJsonAsync($"/api/v1/users/{annId}/meetings/{meetingId}", Body("Phỏng vấn vòng 2")))).GetProperty("title").GetString()
            .Should().Be("Phỏng vấn vòng 2");
        (await DataAsync(await app.DeleteAsync($"/api/v1/users/{annId}/meetings/{meetingId}"))).GetProperty("cancelled").GetBoolean().Should().BeTrue();

        // Not for a person of another organisation, not with a person's token, not without the role.
        (await app.PostAsJsonAsync($"/api/v1/users/{danId}/meetings", Body("x"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ann.PostAsJsonAsync($"/api/v1/users/{annId}/meetings", Body("x"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await App("Team.Manage.All").PostAsJsonAsync($"/api/v1/users/{annId}/meetings", Body("x"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await app.GetAsync($"/api/v1/meetings/{meetingId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Chat_membership_notifies_people_added_and_removed_for_one_chat_or_every_chat_of_the_organisation()
    {
        var tid = "mb-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var cy = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Cy")), "en");
        var dee = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Dee")), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var cyId = (await DataAsync(await cy.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var deeId = (await DataAsync(await dee.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Kho", participantIds = new[] { benId, cyId } })))
            .GetProperty("id").GetGuid();
        var expires = DateTimeOffset.UtcNow.AddMinutes(30);

        // Ann, through another application with chat.read: this chat's members. No query options on a members resource.
        var reader = stack.Client(stack.BlueId.Token(annUser with { Client = "roster-app", Scopes = "chat.read" }), "en");
        var mine = new { resource = $"/chats/{chat}/members", changeType = "created,deleted", notificationUrl = new Uri(_root, "/hook").ToString(),
            clientState = "m-1", expirationDateTime = expires };
        (await reader.PostAsJsonAsync("/api/v1/subscriptions", mine with { resource = $"/chats/{chat}/members?$search=x" })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
        (await stack.Client(stack.BlueId.Token(TestUser.New(tid, "Eve") with { Client = "roster-app", Scopes = "chat.read" }), "en")
            .PostAsJsonAsync("/api/v1/subscriptions", mine)).StatusCode.Should().Be(HttpStatusCode.NotFound, "not in the chat");
        var personal = (await DataAsync(await reader.PostAsJsonAsync("/api/v1/subscriptions", mine))).GetProperty("id").GetGuid();

        // The organisation's application: every chat's members, with the member encrypted; a person cannot ask for that.
        var (certificate, key) = NewCertificate(2048);
        using var owned = key;
        var all = new { resource = "/chats/getAllMembers", changeType = "created,deleted", notificationUrl = new Uri(_root, "/hook").ToString(),
            clientState = "m-2", expirationDateTime = expires, includeResourceData = true, encryptionCertificate = certificate, encryptionCertificateId = "k" };
        (await reader.PostAsJsonAsync("/api/v1/subscriptions", all)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var app = stack.Client(stack.BlueId.Token(new TestUser("app-roster", tid, "Roster") { TokenType = "app", Client = "roster-org", Scopes = "",
            Roles = ["Chat.Messages.Read.All"] }), "en");
        var organisation = (await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", all))).GetProperty("id").GetGuid();

        // A message is not a membership change.
        await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hello" }));
        // Dee added: created, for both; the application reads who it is.
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/members", new { userIds = new[] { deeId }, history = 0 }));
        var added = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == personal);
        (added.GetProperty("changeType").GetString(), added.GetProperty("resource").GetString(), added.GetProperty("resourceData").GetProperty("id").GetGuid())
            .Should().Be(("created", $"/chats/{chat}/members/{deeId}", deeId));
        added.TryGetProperty("encryptedContent", out _).Should().BeFalse();
        var addedAll = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == organisation && n.GetProperty("changeType").GetString() == "created");
        var member = Decrypt(addedAll.GetProperty("encryptedContent"), key);
        (member.GetProperty("userId").GetGuid(), member.GetProperty("displayName").GetString()).Should().Be((deeId, "Dee"));

        // Cy, then Ben leave: deleted, one each (removal by another member is a policy the default turns off).
        (await cy.PostAsync($"/api/v1/chats/{chat}/leave", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == personal && n.GetProperty("changeType").GetString() == "deleted"))
            .GetProperty("resourceData").GetProperty("id").GetGuid().Should().Be(cyId);
        (await ben.PostAsync($"/api/v1/chats/{chat}/leave", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == personal && n.GetProperty("resourceData").GetProperty("id").GetGuid() == benId))
            .GetProperty("changeType").GetString().Should().Be("deleted");
        await Task.Delay(1000);
        var kinds = _received.Select(n => n.GetProperty("value")[0]).Where(n => n.GetProperty("subscriptionId").GetGuid() == personal)
            .Select(n => n.GetProperty("changeType").GetString()).ToList();
        kinds.Should().Equal("created", "deleted", "deleted");
    }

    [Fact]
    public async Task Team_membership_notifies_people_added_given_another_role_and_removed()
    {
        var tid = "tm-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var cy = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Cy")), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await DataAsync(await cy.GetAsync("/api/v1/me"));
        var team = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() })))
            .GetProperty("id").GetGuid();
        var expires = DateTimeOffset.UtcNow.AddMinutes(30);
        var hook = new Uri(_root, "/hook").ToString();

        // Ann through another application with channel.read; Cy, not in the team, cannot.
        var mine = new { resource = $"/teams/{team}/members", changeType = "created,updated,deleted", notificationUrl = hook, clientState = "t-1", expirationDateTime = expires };
        (await stack.Client(stack.BlueId.Token(annUser with { Client = "hr-app", Scopes = "chat.read" }), "en").PostAsJsonAsync("/api/v1/subscriptions", mine))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "channel.read or team.manage is needed");
        (await stack.Client(stack.BlueId.Token(TestUser.New(tid, "Cy") with { Client = "hr-app", Scopes = "channel.read" }), "en")
            .PostAsJsonAsync("/api/v1/subscriptions", mine)).StatusCode.Should().NotBe(HttpStatusCode.OK);
        var reader = stack.Client(stack.BlueId.Token(annUser with { Client = "hr-app", Scopes = "channel.read" }), "en");
        var personal = (await DataAsync(await reader.PostAsJsonAsync("/api/v1/subscriptions", mine))).GetProperty("id").GetGuid();

        // The organisation's application with Team.Read.All: every team's members, encrypted; Chat.Messages.Read.All is not enough.
        var (certificate, key) = NewCertificate(2048);
        using var owned = key;
        var all = new { resource = "/teams/getAllMembers", changeType = "created,deleted", notificationUrl = hook, clientState = "t-2",
            expirationDateTime = expires, includeResourceData = true, encryptionCertificate = certificate, encryptionCertificateId = "k" };
        HttpClient App(string role) => stack.Client(stack.BlueId.Token(new TestUser("app-hr", tid, "HR") { TokenType = "app", Client = "hr-org", Scopes = "",
            Roles = [role] }), "en");
        (await App("Chat.Messages.Read.All").PostAsJsonAsync("/api/v1/subscriptions", all)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var organisation = (await DataAsync(await App("Team.Read.All").PostAsJsonAsync("/api/v1/subscriptions", all))).GetProperty("id").GetGuid();

        // Ben added, made an owner, removed.
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/members", new { userIds = new[] { benId } }));
        var added = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == personal);
        (added.GetProperty("changeType").GetString(), added.GetProperty("resource").GetString()).Should().Be(("created", $"/teams/{team}/members/{benId}"));
        var addedAll = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == organisation);
        Decrypt(addedAll.GetProperty("encryptedContent"), key).GetProperty("displayName").GetString().Should().Be("Ben");
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/teams/{team}/members/{benId}", new { role = 0 }));
        (await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == personal && n.GetProperty("changeType").GetString() == "updated"))
            .GetProperty("resourceData").GetProperty("id").GetGuid().Should().Be(benId);
        (await ann.DeleteAsync($"/api/v1/teams/{team}/members/{benId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == personal && n.GetProperty("changeType").GetString() == "deleted");
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == organisation && n.GetProperty("changeType").GetString() == "deleted");
        await Task.Delay(1000);
        _received.Select(n => n.GetProperty("value")[0]).Where(n => n.GetProperty("subscriptionId").GetGuid() == organisation)
            .Select(n => n.GetProperty("changeType").GetString()).Should().Equal(["created", "deleted"], "updated was not asked for");
    }

    [Fact]
    public async Task Channels_notify_created_renamed_and_deleted_and_a_private_one_only_to_its_people()
    {
        var tid = "ch-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var benUser = TestUser.New(tid, "Ben");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(benUser), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var team = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = new[] { benId } })))
            .GetProperty("id").GetGuid();
        var body = new { resource = $"/teams/{team}/channels", changeType = "created,updated,deleted", notificationUrl = new Uri(_root, "/hook").ToString(),
            clientState = "c-1", expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30) };
        var annSub = (await DataAsync(await stack.Client(stack.BlueId.Token(annUser with { Client = "wiki-app", Scopes = "channel.read" }), "en")
            .PostAsJsonAsync("/api/v1/subscriptions", body))).GetProperty("id").GetGuid();
        var benSub = (await DataAsync(await stack.Client(stack.BlueId.Token(benUser with { Client = "wiki-app", Scopes = "channel.read" }), "en")
            .PostAsJsonAsync("/api/v1/subscriptions", body))).GetProperty("id").GetGuid();
        var (certificate, key) = NewCertificate(2048);
        using var owned = key;
        var app = stack.Client(stack.BlueId.Token(new TestUser("app-wiki", tid, "Wiki") { TokenType = "app", Client = "wiki-org", Scopes = "",
            Roles = ["Team.Read.All"] }), "en");
        var appSub = (await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", new { resource = "/teams/getAllChannels", body.changeType,
            body.notificationUrl, body.clientState, body.expirationDateTime, includeResourceData = true, encryptionCertificate = certificate,
            encryptionCertificateId = "k" }))).GetProperty("id").GetGuid();

        // A standard channel: everyone in the team, and the application with what it is.
        var standard = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Nhập hàng" }))).GetProperty("id").GetGuid();
        (await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == benSub)).GetProperty("resource").GetString()
            .Should().Be($"/teams/{team}/channels/{standard}");
        var told = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == appSub && n.GetProperty("resourceData").GetProperty("id").GetGuid() == standard);
        Decrypt(told.GetProperty("encryptedContent"), key).GetProperty("displayName").GetString().Should().Be("Nhập hàng");

        // A private channel without Ben: Ann and the application only.
        var secret = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Riêng", type = 1 }))).GetProperty("id").GetGuid();
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == annSub && n.GetProperty("resourceData").GetProperty("id").GetGuid() == secret);
        Decrypt((await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == appSub && n.GetProperty("resourceData").GetProperty("id").GetGuid() == secret))
            .GetProperty("encryptedContent"), key).GetProperty("membershipType").GetString().Should().Be("private");

        // Renamed, then deleted.
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/teams/{team}/channels/{standard}", new { name = "Xuất hàng" }));
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == benSub && n.GetProperty("changeType").GetString() == "updated");
        (await ann.DeleteAsync($"/api/v1/teams/{team}/channels/{standard}")).StatusCode.Should().Be(HttpStatusCode.OK);
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == benSub && n.GetProperty("changeType").GetString() == "deleted");
        await Task.Delay(1000);
        _received.Select(n => n.GetProperty("value")[0]).Where(n => n.GetProperty("subscriptionId").GetGuid() == benSub)
            .Select(n => n.GetProperty("resourceData").GetProperty("id").GetGuid()).Should().NotContain(secret);
    }

    [Fact]
    public async Task Teams_notify_changes_to_themselves_for_one_team_or_every_team_of_the_organisation()
    {
        var tid = "tt-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var team = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() })))
            .GetProperty("id").GetGuid();
        var expires = DateTimeOffset.UtcNow.AddMinutes(30);
        var hook = new Uri(_root, "/hook").ToString();
        var mine = (await DataAsync(await stack.Client(stack.BlueId.Token(annUser with { Client = "dir-app", Scopes = "channel.read" }), "en")
            .PostAsJsonAsync("/api/v1/subscriptions", new { resource = $"/teams/{team}", changeType = "updated,deleted", notificationUrl = hook,
                clientState = "t", expirationDateTime = expires }))).GetProperty("id").GetGuid();
        var (certificate, key) = NewCertificate(2048);
        using var owned = key;
        var app = stack.Client(stack.BlueId.Token(new TestUser("app-dir", tid, "Dir") { TokenType = "app", Client = "dir-org", Scopes = "",
            Roles = ["Team.Read.All"] }), "en");
        (await stack.Client(stack.BlueId.Token(annUser with { Client = "dir-app", Scopes = "channel.read" }), "en").PostAsJsonAsync("/api/v1/subscriptions",
            new { resource = "/teams", changeType = "created", notificationUrl = hook, expirationDateTime = expires })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var all = (await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", new { resource = "/teams", changeType = "created,updated,deleted",
            notificationUrl = hook, clientState = "t", expirationDateTime = expires, includeResourceData = true, encryptionCertificate = certificate,
            encryptionCertificateId = "k" }))).GetProperty("id").GetGuid();

        // A new team: the application hears of it; a renamed one: both; archived: updated; deleted: both.
        var other = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Sổ sách", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() })))
            .GetProperty("id").GetGuid();
        var created = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == all && n.GetProperty("changeType").GetString() == "created");
        (created.GetProperty("resource").GetString(), Decrypt(created.GetProperty("encryptedContent"), key).GetProperty("displayName").GetString())
            .Should().Be(($"/teams/{other}", "Sổ sách"));
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/teams/{team}", new { name = "Kho Bắc" }));
        (await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == mine)).GetProperty("changeType").GetString().Should().Be("updated");
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == all && n.GetProperty("resource").GetString() == $"/teams/{team}");
        (await ann.DeleteAsync($"/api/v1/teams/{other}")).StatusCode.Should().Be(HttpStatusCode.OK);
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == all && n.GetProperty("changeType").GetString() == "deleted");
        await Task.Delay(1000);
        _received.Select(n => n.GetProperty("value")[0]).Where(n => n.GetProperty("subscriptionId").GetGuid() == mine)
            .Select(n => n.GetProperty("resource").GetString()).Should().OnlyContain(r => r == $"/teams/{team}", "only that team");
    }

    [Fact]
    public async Task Private_channel_membership_notifies_its_people_and_the_organisations_application_only()
    {
        var tid = "pc-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var cyUser = TestUser.New(tid, "Cy");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var cy = stack.Client(stack.BlueId.Token(cyUser), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var cyId = (await DataAsync(await cy.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var team = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = new[] { benId, cyId } })))
            .GetProperty("id").GetGuid();
        var channel = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Riêng", type = 1 }))).GetProperty("id").GetGuid();
        var body = new { resource = $"/teams/{team}/channels/getAllMembers", changeType = "created,updated,deleted", notificationUrl = new Uri(_root, "/hook").ToString(),
            clientState = "p", expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30) };
        var annSub = (await DataAsync(await stack.Client(stack.BlueId.Token(annUser with { Client = "acl-app", Scopes = "channel.read" }), "en")
            .PostAsJsonAsync("/api/v1/subscriptions", body))).GetProperty("id").GetGuid();
        var cySub = (await DataAsync(await stack.Client(stack.BlueId.Token(cyUser with { Client = "acl-app", Scopes = "channel.read" }), "en")
            .PostAsJsonAsync("/api/v1/subscriptions", body))).GetProperty("id").GetGuid();
        var app = stack.Client(stack.BlueId.Token(new TestUser("app-acl", tid, "Acl") { TokenType = "app", Client = "acl-org", Scopes = "",
            Roles = ["Team.Read.All"] }), "en");
        var appSub = (await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", new { resource = "/teams/getAllChannels/getAllMembers", body.changeType,
            body.notificationUrl, body.clientState, body.expirationDateTime }))).GetProperty("id").GetGuid();

        // Ben joins the private channel: Ann (in it) and the application hear; Cy (not in it) does not.
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{channel}/members", new { userIds = new[] { benId } }));
        (await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == annSub)).GetProperty("resource").GetString()
            .Should().Be($"/teams/{team}/channels/{channel}/members/{benId}");
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == appSub && n.GetProperty("changeType").GetString() == "created");
        // Made an owner, then removed.
        (await ann.PutAsJsonAsync($"/api/v1/teams/{team}/channels/{channel}/members/{benId}", new { role = 0 })).StatusCode.Should().Be(HttpStatusCode.OK);
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == annSub && n.GetProperty("changeType").GetString() == "updated");
        (await ann.DeleteAsync($"/api/v1/teams/{team}/channels/{channel}/members/{benId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == appSub && n.GetProperty("changeType").GetString() == "deleted");
        await Task.Delay(1500);
        _received.Select(n => n.GetProperty("value")[0]).Should().NotContain(n => n.GetProperty("subscriptionId").GetGuid() == cySub);
    }

    [Fact]
    public async Task Presence_notifies_only_a_change_of_availability_or_activity_of_the_people_watched()
    {
        var tid = "pr-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        await DataAsync(await stack.Client(stack.BlueId.Token(annUser), "en").GetAsync("/api/v1/me"));
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var cy = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Cy")), "en");
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var cyId = (await DataAsync(await cy.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var reader = stack.Client(stack.BlueId.Token(annUser with { Client = "pres-app", Scopes = "presence.read" }), "en");
        var (certificate, key) = NewCertificate(2048);
        using var owned = key;
        var resource = $"/communications/presences?$filter=id in ('{benId}', '{cyId}')";
        var hook = new Uri(_root, "/hook").ToString();
        object Body(string changeType, DateTimeOffset expires, string? lifecycle = null) => new
        {
            resource, changeType, notificationUrl = hook, clientState = "p", expirationDateTime = expires, lifecycleNotificationUrl = lifecycle,
            includeResourceData = true, encryptionCertificate = certificate, encryptionCertificateId = "k",
        };

        // Updated only; an hour at most, even with lifecycle notifications; delegated only.
        (await reader.PostAsJsonAsync("/api/v1/subscriptions", Body("created", DateTimeOffset.UtcNow.AddMinutes(30)))).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
        (await reader.PostAsJsonAsync("/api/v1/subscriptions", Body("updated", DateTimeOffset.UtcNow.AddHours(2), hook))).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
        var app = stack.Client(stack.BlueId.Token(new TestUser("app-pres", tid, "Pres") { TokenType = "app", Client = "pres-org", Scopes = "",
            Roles = ["Team.Read.All"] }), "en");
        (await app.PostAsJsonAsync("/api/v1/subscriptions", Body("updated", DateTimeOffset.UtcNow.AddMinutes(30)))).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
        var sub = (await DataAsync(await reader.PostAsJsonAsync("/api/v1/subscriptions", Body("updated", DateTimeOffset.UtcNow.AddMinutes(30)))))
            .GetProperty("id").GetGuid();
        // One presence subscription per person and application.
        (await reader.PostAsJsonAsync("/api/v1/subscriptions", Body("updated", DateTimeOffset.UtcNow.AddMinutes(30))))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Ben comes online, then sets Do not disturb; Cy does nothing.
        await DataAsync(await ben.PostAsJsonAsync("/api/v1/presence/heartbeat", new { deviceId = "desk", active = true }));
        var online = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == sub);
        online.GetProperty("resource").GetString().Should().Be($"/communications/presences/{benId}");
        var shown = Decrypt(online.GetProperty("encryptedContent"), key);
        (shown.GetProperty("availability").GetString(), shown.GetProperty("activity").GetString()).Should().Be(("Available", "Available"));
        await DataAsync(await ben.PutAsJsonAsync("/api/v1/presence/status", new { status = 2 }));
        Decrypt((await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == sub
                && Decrypt(n.GetProperty("encryptedContent"), key).GetProperty("availability").GetString() != "Available"))
            .GetProperty("encryptedContent"), key).GetProperty("availability").GetString().Should().Be("DoNotDisturb");
        await Task.Delay(6000);
        var told = _received.Select(n => n.GetProperty("value")[0]).Where(n => n.GetProperty("subscriptionId").GetGuid() == sub).ToList();
        told.Should().HaveCount(2, "only the two changes").And.OnlyContain(n => n.GetProperty("resource").GetString()!.EndsWith(benId.ToString()));
    }

    [Fact]
    public async Task Chats_notify_created_and_renamed_to_their_members_and_the_organisations_application()
    {
        var tid = "co-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var cyUser = TestUser.New(tid, "Cy");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var cyId = (await DataAsync(await stack.Client(stack.BlueId.Token(cyUser), "en").GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var deeId = (await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New(tid, "Dee")), "en").GetAsync("/api/v1/me")))
            .GetProperty("userId").GetGuid();
        var hook = new Uri(_root, "/hook").ToString();
        object Body(string resource, string changeType) => new
        {
            resource, changeType, notificationUrl = hook, clientState = "c", expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30),
        };
        var annReader = stack.Client(stack.BlueId.Token(annUser with { Client = "crm-app", Scopes = "chat.read" }), "en");
        var cyReader = stack.Client(stack.BlueId.Token(cyUser with { Client = "crm-app", Scopes = "chat.read" }), "en");
        (await annReader.PostAsJsonAsync("/api/v1/subscriptions", Body($"/users/{cyId}/chats", "created,updated"))).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "only one's own chats");
        (await annReader.PostAsJsonAsync("/api/v1/subscriptions", Body("/chats", "created,updated"))).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "the whole organisation is for its application");
        var annSub = (await DataAsync(await annReader.PostAsJsonAsync("/api/v1/subscriptions", Body($"/users/{annId}/chats", "created,updated"))))
            .GetProperty("id").GetGuid();
        var cySub = (await DataAsync(await cyReader.PostAsJsonAsync("/api/v1/subscriptions", Body($"/users/{cyId}/chats", "created,updated"))))
            .GetProperty("id").GetGuid();
        var (certificate, key) = NewCertificate(2048);
        using var owned = key;
        var app = stack.Client(stack.BlueId.Token(new TestUser("app-crm", tid, "Crm") { TokenType = "app", Client = "crm-org", Scopes = "",
            Roles = ["Chat.Messages.Read.All"] }), "en");
        var appSub = (await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", new { resource = "/chats", changeType = "created,updated",
            notificationUrl = hook, clientState = "c", expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30), includeResourceData = true,
            encryptionCertificate = certificate, encryptionCertificateId = "k" }))).GetProperty("id").GetGuid();

        // Ann, Ben and Dee start a group chat: Ann and the application hear of it, Cy (not in it) does not.
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Kho", participantIds = new[] { benId, deeId } })))
            .GetProperty("id").GetGuid();
        (await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == annSub)).GetProperty("resource").GetString().Should().Be($"/chats/{chat}");
        var created = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == appSub && n.GetProperty("resourceData").GetProperty("id").GetGuid() == chat);
        var content = Decrypt(created.GetProperty("encryptedContent"), key);
        (content.GetProperty("topic").GetString(), content.GetProperty("chatType").GetString()).Should().Be(("Kho", "group"));

        // One chat, renamed by Ben.
        var one = (await DataAsync(await annReader.PostAsJsonAsync("/api/v1/subscriptions", Body($"/chats/{chat}", "updated")))).GetProperty("id").GetGuid();
        await DataAsync(await ben.PutAsJsonAsync($"/api/v1/chats/{chat}/title", new { title = "Kho Bắc" }));
        (await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == one)).GetProperty("changeType").GetString().Should().Be("updated");
        Decrypt((await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == appSub && n.GetProperty("changeType").GetString() == "updated"))
            .GetProperty("encryptedContent"), key).GetProperty("topic").GetString().Should().Be("Kho Bắc");
        await Task.Delay(1500);
        _received.Select(n => n.GetProperty("value")[0]).Should().NotContain(n => n.GetProperty("subscriptionId").GetGuid() == cySub);
    }

    [Fact]
    public async Task A_ready_meeting_recording_is_told_to_its_organiser_its_people_and_the_organisations_application()
    {
        var tid = "rc-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var benUser = TestUser.New(tid, "Ben");
        var cyUser = TestUser.New(tid, "Cy");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var benId = (await DataAsync(await stack.Client(stack.BlueId.Token(benUser), "en").GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await DataAsync(await stack.Client(stack.BlueId.Token(cyUser), "en").GetAsync("/api/v1/me"));
        var meeting = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Review", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = benId, required = true } },
        }))).GetProperty("meeting");
        var (meetingId, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var hook = new Uri(_root, "/hook").ToString();
        var (certificate, key) = NewCertificate(2048);
        using var owned = key;
        object Body(string resource, bool data = false) => new
        {
            resource, changeType = "created", notificationUrl = hook, clientState = "r", expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30),
            includeResourceData = data, encryptionCertificate = data ? certificate : null, encryptionCertificateId = data ? "k" : null,
        };
        HttpClient Reader(TestUser user) => stack.Client(stack.BlueId.Token(user with { Client = "rec-app", Scopes = "meetings.artifacts.read" }), "en");
        (await Reader(annUser).PostAsJsonAsync("/api/v1/subscriptions", Body("/communications/onlineMeetings/getAllRecordings"))).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "the organisation's are for its application");
        (await Reader(cyUser).PostAsJsonAsync("/api/v1/subscriptions", Body($"/communications/onlineMeetings/{meetingId}/recordings"))).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "Cy is not in the meeting");
        var annSub = (await DataAsync(await Reader(annUser).PostAsJsonAsync("/api/v1/subscriptions", Body($"/users/{annId}/onlineMeetings/getAllRecordings"))))
            .GetProperty("id").GetGuid();
        var benSub = (await DataAsync(await Reader(benUser).PostAsJsonAsync("/api/v1/subscriptions", Body($"/communications/onlineMeetings/{meetingId}/recordings"))))
            .GetProperty("id").GetGuid();
        var app = stack.Client(stack.BlueId.Token(new TestUser("app-rec", tid, "Rec") { TokenType = "app", Client = "rec-org", Scopes = "",
            Roles = ["Meetings.ReadWrite.All"] }), "en");
        var appSub = (await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", Body("/communications/onlineMeetings/getAllRecordings", true))))
            .GetProperty("id").GetGuid();
        var adhocSub = (await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", Body("/communications/adhocCalls/getAllRecordings"))))
            .GetProperty("id").GetGuid();

        // The meeting is recorded; the recorder reports it ready.
        Guid tenantId;
        var (lookup, lookupDb) = stack.Db();
        await using (lookup)
        {
            tenantId = (await lookupDb.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == annId)).TenantId;
        }

        var (scope, db) = stack.Db(tenantId);
        Guid recordingId, callId;
        await using (scope)
        {
            var call = new Call { ConversationId = chat, StartedBy = annId, NodeId = "node-0", State = CallState.Ended };
            var recording = new Recording { CallId = call.Id, ConversationId = chat, StartedBy = annId, RecorderId = "rec-0", Status = RecordingStatus.Stopping };
            db.Calls.Add(call);
            db.Recordings.Add(recording);
            await db.SaveChangesAsync();
            recording.Status = RecordingStatus.Ready;
            recording.EndedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            (recordingId, callId) = (recording.Id, call.Id);
        }

        var expected = $"/users/{annId}/onlineMeetings/{meetingId}/recordings/{recordingId}";
        (await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == annSub)).GetProperty("resource").GetString().Should().Be(expected);
        (await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == benSub)).GetProperty("changeType").GetString().Should().Be("created");
        var told = Decrypt((await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == appSub)).GetProperty("encryptedContent"), key);
        (told.GetProperty("meetingId").GetGuid(), told.GetProperty("callId").GetGuid(), told.GetProperty("meetingOrganizer").GetProperty("user")
            .GetProperty("id").GetGuid()).Should().Be((meetingId, callId, annId));
        await Task.Delay(1500);
        _received.Select(n => n.GetProperty("value")[0]).Should().NotContain(n => n.GetProperty("subscriptionId").GetGuid() == adhocSub, "not a call outside a meeting");

        // The application reads what it was told about, through the organiser.
        var listed = await DataAsync(await app.GetAsync($"/api/v1/users/{annId}/meetings/{meetingId}/recordings"));
        listed.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).Should().Equal(recordingId);
        (await DataAsync(await app.GetAsync($"/api/v1/users/{annId}/meetings/{meetingId}/recordings/{recordingId}"))).GetProperty("callId").GetGuid()
            .Should().Be(callId);
        (await app.GetAsync($"/api/v1/users/{benId}/meetings/{meetingId}/recordings/{recordingId}")).StatusCode.Should().Be(HttpStatusCode.NotFound,
            "Ben is only invited");
        (await app.GetAsync($"/api/v1/users/{annId}/meetings/{meetingId}/recordings/{recordingId}/files/none.webm")).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "not a file of its manifest");
        (await DataAsync(await app.GetAsync($"/api/v1/users/{annId}/adhoc-calls/{callId}/recordings"))).GetArrayLength()
            .Should().Be(0, "a meeting's call is read through the meeting");

        // A call outside a meeting: its recordings are read through the person who started them.
        var direct = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid();
        Guid adhocRecording, adhocCall;
        var (scope2, db2) = stack.Db(tenantId);
        await using (scope2)
        {
            var call = new Call { ConversationId = direct, StartedBy = annId, NodeId = "node-0", State = CallState.Ended };
            var recording = new Recording { CallId = call.Id, ConversationId = direct, StartedBy = annId, RecorderId = "rec-0", Status = RecordingStatus.Ready,
                EndedAt = DateTimeOffset.UtcNow };
            db2.Calls.Add(call);
            db2.Recordings.Add(recording);
            await db2.SaveChangesAsync();
            (adhocRecording, adhocCall) = (recording.Id, call.Id);
        }

        (await DataAsync(await app.GetAsync($"/api/v1/users/{annId}/adhoc-calls/{adhocCall}/recordings/{adhocRecording}"))).GetProperty("id").GetGuid()
            .Should().Be(adhocRecording);
        (await app.GetAsync($"/api/v1/users/{benId}/adhoc-calls/{adhocCall}/recordings/{adhocRecording}")).StatusCode.Should().Be(HttpStatusCode.NotFound,
            "Ben did not start it");
        (await ann.GetAsync($"/api/v1/users/{annId}/adhoc-calls/{adhocCall}/recordings")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_meetings_call_events_are_told_to_the_organisations_application_by_join_url()
    {
        var tid = "mc-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var meeting = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Giao ban", startAt = DateTimeOffset.UtcNow.AddHours(3), endAt = DateTimeOffset.UtcNow.AddHours(4), timeZone = "UTC",
            invitees = Array.Empty<object>(),
        }))).GetProperty("meeting");
        var (chat, code) = (meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        var joinUrl = Uri.EscapeDataString($"https://chat.example.test/meet/{code}");
        var (certificate, key) = NewCertificate(2048);
        using var owned = key;
        object Body(string url, string changeType = "updated") => new
        {
            resource = $"communications/onlineMeetings(joinWebUrl='{url}')/meetingCallEvents", changeType, notificationUrl = new Uri(_root, "/hook").ToString(),
            clientState = "m", expirationDateTime = DateTimeOffset.UtcNow.AddDays(2), lifecycleNotificationUrl = new Uri(_root, "/hook").ToString(),
            includeResourceData = true, encryptionCertificate = certificate, encryptionCertificateId = "k",
        };
        HttpClient App(params string[] roles) => stack.Client(stack.BlueId.Token(new TestUser("app-mc", tid, "Calls") { TokenType = "app", Client = "mc-org",
            Scopes = "", Roles = roles }), "en");
        var app = App("Meetings.ReadWrite.All");
        (await stack.Client(stack.BlueId.Token(annUser with { Client = "mc-app", Scopes = "meetings.artifacts.read" }), "en")
            .PostAsJsonAsync("/api/v1/subscriptions", Body(joinUrl))).StatusCode.Should().Be(HttpStatusCode.Forbidden, "application permissions only");
        (await App("Team.Read.All").PostAsJsonAsync("/api/v1/subscriptions", Body(joinUrl))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await app.PostAsJsonAsync("/api/v1/subscriptions", Body(joinUrl, "created"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await app.PostAsJsonAsync("/api/v1/subscriptions", Body(Uri.EscapeDataString("https://chat.example.test/meet/000")))).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
        var sub = (await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", Body(joinUrl)))).GetProperty("id").GetGuid();
        (await app.PostAsJsonAsync("/api/v1/subscriptions", Body(Uri.EscapeDataString(joinUrl)))).StatusCode.Should().Be(HttpStatusCode.Conflict,
            "the same meeting, its URL encoded twice");

        async Task<JsonElement> EventAsync(string type)
        {
            var told = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == sub
                && Decrypt(n.GetProperty("encryptedContent"), key).GetProperty("eventType").GetString() == type);
            told.GetProperty("changeType").GetString().Should().Be("updated");
            return Decrypt(told.GetProperty("encryptedContent"), key);
        }

        Guid tenantId;
        var (lookup, lookupDb) = stack.Db();
        await using (lookup)
        {
            tenantId = (await lookupDb.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == annId)).TenantId;
        }

        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            // As a media node's call starts (no node runs here).
            var started = new Call { ConversationId = chat, StartedBy = annId, NodeId = "node-0", State = CallState.Active };
            db.Calls.Add(started);
            await db.SaveChangesAsync();
            var callId = started.Id;
            (await EventAsync("callStarted")).GetProperty("callId").GetGuid().Should().Be(callId);
            var stretch = new CallAttendance { CallId = callId, UserId = annId, JoinedAt = DateTimeOffset.UtcNow };
            db.CallAttendance.Add(stretch);
            await db.SaveChangesAsync();
            var joined = (await EventAsync("rosterUpdated")).GetProperty("participants@delta")[0];
            (joined.GetProperty("info").GetProperty("identity").GetProperty("user").GetProperty("id").GetGuid(), joined.GetProperty("isInLobby").GetBoolean(),
                joined.TryGetProperty("removedState", out _)).Should().Be((annId, false, false));
            stretch.LeftAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == sub
                && Decrypt(n.GetProperty("encryptedContent"), key).TryGetProperty("participants@delta", out var delta)
                && delta[0].TryGetProperty("removedState", out _));
            // Someone waits in the lobby, then is turned away.
            var waiting = new CallParticipant { CallId = callId, UserId = Guid.NewGuid(), Response = CallResponse.Lobby, GuestName = "Khách" };
            db.CallParticipants.Add(waiting);
            await db.SaveChangesAsync();
            await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == sub
                && Decrypt(n.GetProperty("encryptedContent"), key).TryGetProperty("participants@delta", out var lobby)
                && lobby[0].GetProperty("isInLobby").GetBoolean() && !lobby[0].TryGetProperty("removedState", out _));
            waiting.Response = CallResponse.Denied;
            await db.SaveChangesAsync();
            await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == sub
                && Decrypt(n.GetProperty("encryptedContent"), key).TryGetProperty("participants@delta", out var gone)
                && gone[0].GetProperty("isInLobby").GetBoolean() && gone[0].TryGetProperty("removedState", out _));
            var call = await db.Calls.SingleAsync(c => c.Id == callId);
            call.State = CallState.Ended;
            call.EndedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }

        await EventAsync("callEnded");
    }

    [Fact]
    public async Task A_persons_own_view_of_a_chat_is_sent_along_and_notified_when_asked()
    {
        var tid = "vp-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var deeId = (await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New(tid, "Dee")), "en").GetAsync("/api/v1/me")))
            .GetProperty("userId").GetGuid();
        var (certificate, key) = NewCertificate(2048);
        using var owned = key;
        var reader = stack.Client(stack.BlueId.Token(annUser with { Client = "view-app", Scopes = "chat.read" }), "en");
        (await reader.PostAsJsonAsync("/api/v1/subscriptions", new { resource = $"/users/{annId}/chats?notifyOnUserSpecificProperties=false",
            changeType = "updated", notificationUrl = new Uri(_root, "/hook").ToString(), expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var sub = (await DataAsync(await reader.PostAsJsonAsync("/api/v1/subscriptions", new
        {
            resource = $"/users/{annId}/chats?notifyOnUserSpecificProperties=true", changeType = "created,updated", notificationUrl = new Uri(_root, "/hook").ToString(),
            clientState = "v", expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30), includeResourceData = true, encryptionCertificate = certificate,
            encryptionCertificateId = "k",
        }))).GetProperty("id").GetGuid();
        JsonElement View(JsonElement n) => Decrypt(n.GetProperty("encryptedContent"), key).GetProperty("viewpoint");

        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Kho", participantIds = new[] { benId, deeId } })))
            .GetProperty("id").GetGuid();
        View(await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == sub && n.GetProperty("changeType").GetString() == "created"))
            .GetProperty("isHidden").GetBoolean().Should().BeFalse();

        // Ben writes; Ann reads it: her view says read up to that message.
        var sent = await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hello" }));
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/chats/{chat}/read", new { sequence = sent.GetProperty("sequence").GetInt64() }));
        var read = View(await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == sub && n.GetProperty("changeType").GetString() == "updated"
            && View(n).GetProperty("lastMessageReadDateTime").ValueKind == JsonValueKind.String));
        read.GetProperty("lastMessageReadDateTime").GetDateTimeOffset().Should().BeCloseTo(sent.GetProperty("sentAt").GetDateTimeOffset(), TimeSpan.FromMilliseconds(1));

        // Ann hides the chat.
        await DataAsync(await ann.PutAsync($"/api/v1/chats/{chat}/hidden", null));
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == sub && View(n).GetProperty("isHidden").GetBoolean());
    }

    [Fact]
    public async Task A_shared_channel_tells_when_it_is_shared_with_a_team_and_when_no_longer()
    {
        var tid = "sw-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var team = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() })))
            .GetProperty("id").GetGuid();
        var other = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Sổ sách", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() })))
            .GetProperty("id").GetGuid();
        var channel = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Chung tay", type = 2 }))).GetProperty("id").GetGuid();
        var standard = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Thường" }))).GetProperty("id").GetGuid();
        var (certificate, key) = NewCertificate(2048);
        using var owned = key;
        object Body(Guid on) => new
        {
            resource = $"/teams/{team}/channels/{on}/sharedWithTeams", changeType = "created,deleted", notificationUrl = new Uri(_root, "/hook").ToString(),
            clientState = "s", expirationDateTime = DateTimeOffset.UtcNow.AddMinutes(30), includeResourceData = true, encryptionCertificate = certificate,
            encryptionCertificateId = "k",
        };
        var reader = stack.Client(stack.BlueId.Token(annUser with { Client = "share-app", Scopes = "channel.read" }), "en");
        (await reader.PostAsJsonAsync("/api/v1/subscriptions", Body(standard))).StatusCode.Should().Be(HttpStatusCode.NotFound, "not a shared channel");
        var sub = (await DataAsync(await reader.PostAsJsonAsync("/api/v1/subscriptions", Body(channel)))).GetProperty("id").GetGuid();
        var app = stack.Client(stack.BlueId.Token(new TestUser("app-share", tid, "Share") { TokenType = "app", Client = "share-org", Scopes = "",
            Roles = ["Team.Read.All"] }), "en");
        var appSub = (await DataAsync(await app.PostAsJsonAsync("/api/v1/subscriptions", Body(channel)))).GetProperty("id").GetGuid();

        await DataAsync(await ann.PostAsync($"/api/v1/teams/{team}/channels/{channel}/shares/{other}", null));
        var shared = await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == sub);
        (shared.GetProperty("changeType").GetString(), shared.GetProperty("resource").GetString())
            .Should().Be(("created", $"/teams/{team}/channels/{channel}/sharedWithTeams/{other}"));
        Decrypt(shared.GetProperty("encryptedContent"), key).GetProperty("displayName").GetString().Should().Be("Sổ sách");
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == appSub);
        // The application reads what it was told about.
        (await DataAsync(await app.GetAsync($"/api/v1/teams/{team}/channels/{channel}/shares"))).EnumerateArray().Should().ContainSingle();
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        (await DataAsync(await app.GetAsync($"/api/v1/users/{annId}/teams"))).EnumerateArray().Select(t => t.GetProperty("id").GetGuid())
            .Should().BeEquivalentTo([team, other], "the teams Ann is in (Graph joinedTeams)");
        (await app.GetAsync($"/api/v1/users/{Guid.NewGuid()}/teams")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await app.GetAsync($"/api/v1/teams/{team}/channels/{standard}/shares")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await DataAsync(await ann.DeleteAsync($"/api/v1/teams/{team}/channels/{channel}/shares/{other}"));
        await NextAsync(n => n.GetProperty("subscriptionId").GetGuid() == sub && n.GetProperty("changeType").GetString() == "deleted");
    }

    [Fact]
    public async Task The_organisations_application_pages_a_persons_chat_messages_and_then_only_what_changed()
    {
        var tid = "dl-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var deeId = (await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New(tid, "Dee")), "en").GetAsync("/api/v1/me")))
            .GetProperty("userId").GetGuid();
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid();
        var ids = new List<Guid>();
        foreach (var text in new[] { "one", "two", "three" })
        {
            ids.Add((await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text })))
                .GetProperty("id").GetGuid());
        }

        var app = stack.Client(stack.BlueId.Token(new TestUser("app-sync", tid, "Sync") { TokenType = "app", Client = "sync-org", Scopes = "",
            Roles = ["Chat.Messages.Read.All"] }), "en");
        var teamsOnly = stack.Client(stack.BlueId.Token(new TestUser("app-dir", tid, "Dir") { TokenType = "app", Client = "dir-org", Scopes = "",
            Roles = ["Team.Read.All"] }), "en");
        (await teamsOnly.GetAsync($"/api/v1/users/{annId}/chats/messages/delta")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ann.GetAsync($"/api/v1/users/{annId}/chats/messages/delta")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "application permissions only");
        (await app.GetAsync($"/api/v1/users/{annId}/chats/messages/delta?$top=51")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // A round stops a few seconds short of now, so the messages just sent come once they have settled.
        await Task.Delay(GetUserChatMessagesDeltaHandler.Settle + TimeSpan.FromSeconds(1));
        var first = await DataAsync(await app.GetAsync($"/api/v1/users/{annId}/chats/messages/delta?$top=2"));
        first.GetProperty("value").GetArrayLength().Should().Be(2);
        first.GetProperty("deltaLink").ValueKind.Should().Be(JsonValueKind.Null);
        var second = await DataAsync(await app.GetAsync(first.GetProperty("nextLink").GetString()));
        second.GetProperty("value").GetArrayLength().Should().Be(1);
        first.GetProperty("value").EnumerateArray().Concat(second.GetProperty("value").EnumerateArray()).Select(m => m.GetProperty("bodyText").GetString())
            .Should().Equal("one", "two", "three");
        var deltaLink = second.GetProperty("deltaLink").GetString()!;
        (await DataAsync(await app.GetAsync(deltaLink))).GetProperty("value").GetArrayLength().Should().Be(0, "nothing changed");

        // Ben edits one: the next round brings only it.
        await DataAsync(await ben.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{ids[1]}", new { text = "two, edited" }));
        await Task.Delay(GetUserChatMessagesDeltaHandler.Settle + TimeSpan.FromSeconds(1));
        var changed = await DataAsync(await app.GetAsync(deltaLink));
        changed.GetProperty("value").EnumerateArray().Select(m => m.GetProperty("bodyText").GetString()).Should().Equal("two, edited");

        // Dee is not in the chat; a link made for Ann does not serve Dee.
        (await DataAsync(await app.GetAsync($"/api/v1/users/{deeId}/chats/messages/delta"))).GetProperty("value").GetArrayLength().Should().Be(0);
        var token = deltaLink[(deltaLink.IndexOf("$deltatoken=", StringComparison.Ordinal) + 12)..];
        (await app.GetAsync($"/api/v1/users/{deeId}/chats/messages/delta?$deltatoken={token}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await app.GetAsync($"/api/v1/users/{annId}/chats/messages/delta?$filter=createdDateTime gt 2026-01-01")).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

        // The plain list (getAllMessages): pages, no delta link; a range in the past has nothing.
        var listed = await DataAsync(await app.GetAsync($"/api/v1/users/{annId}/chats/messages?$top=2"));
        var rest = await DataAsync(await app.GetAsync(listed.GetProperty("nextLink").GetString()));
        (listed.GetProperty("value").GetArrayLength() + rest.GetProperty("value").GetArrayLength(), rest.GetProperty("nextLink").ValueKind,
            rest.GetProperty("deltaLink").ValueKind).Should().Be((3, JsonValueKind.Null, JsonValueKind.Null));
        (await DataAsync(await app.GetAsync($"/api/v1/users/{annId}/chats/messages?$filter=lastModifiedDateTime gt 2020-01-01T00:00:00Z and lastModifiedDateTime lt 2021-01-01T00:00:00Z")))
            .GetProperty("value").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task The_organisations_application_pages_every_message_of_a_teams_channels_replies_included()
    {
        var tid = "cm-" + Guid.NewGuid().ToString("N")[..10];
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ann")), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var team = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() })))
            .GetProperty("id").GetGuid();
        var general = (await DataAsync(await ann.GetAsync($"/api/v1/teams/{team}"))).GetProperty("channels")[0].GetProperty("id").GetGuid();
        var secret = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/channels", new { name = "Riêng", type = 1 }))).GetProperty("id").GetGuid();
        var post = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{general}/posts", new { clientMessageId = Guid.NewGuid(), text = "kiểm kê" })))
            .GetProperty("postId").GetGuid();
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{general}/posts/{post}/replies", new { clientMessageId = Guid.NewGuid(), text = "đủ" }));
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{team}/channels/{secret}/posts", new { clientMessageId = Guid.NewGuid(), text = "lương" }));
        var app = stack.Client(stack.BlueId.Token(new TestUser("app-arch", tid, "Arch") { TokenType = "app", Client = "arch-org", Scopes = "",
            Roles = ["Channel.Messages.Read.All"] }), "en");
        var chatsOnly = stack.Client(stack.BlueId.Token(new TestUser("app-sync", tid, "Sync") { TokenType = "app", Client = "sync-org", Scopes = "",
            Roles = ["Chat.Messages.Read.All"] }), "en");
        (await chatsOnly.GetAsync($"/api/v1/teams/{team}/channels/messages")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await ann.GetAsync($"/api/v1/teams/{team}/channels/messages")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "application permissions only");
        (await app.GetAsync($"/api/v1/teams/{Guid.NewGuid()}/channels/messages")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var texts = new List<string?>();
        var link = $"/api/v1/teams/{team}/channels/messages?$top=1";
        while (link is not null)
        {
            var page = await DataAsync(await app.GetAsync(link));
            texts.AddRange(page.GetProperty("value").EnumerateArray().Select(m => m.GetProperty("bodyText").GetString()));
            link = page.GetProperty("nextLink").GetString();
        }

        texts.Should().Contain(["kiểm kê", "đủ", "lương"], "posts, replies and private channels");
        var one = await DataAsync(await app.GetAsync($"/api/v1/teams/{team}/channels/{secret}/messages"));
        one.GetProperty("value").EnumerateArray().Select(m => m.GetProperty("bodyText").GetString()).Should().Equal("lương");
        (await app.GetAsync($"/api/v1/teams/{team}/channels/{Guid.NewGuid()}/messages")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var replies = await DataAsync(await app.GetAsync($"/api/v1/teams/{team}/channels/{general}/posts/{post}/replies"));
        replies.GetProperty("value").EnumerateArray().Select(m => m.GetProperty("bodyText").GetString()).Should().Equal("đủ");
        (await app.GetAsync($"/api/v1/teams/{team}/channels/{secret}/posts/{post}/replies")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Delta of one channel: posts only, then nothing until a post changes. Rounds end five seconds short of now.
        await Task.Delay(TimeSpan.FromSeconds(6));
        var round = await DataAsync(await app.GetAsync($"/api/v1/teams/{team}/channels/{general}/messages/delta?$filter=lastModifiedDateTime gt 2020-01-01T00:00:00Z"));
        round.GetProperty("value").EnumerateArray().Select(m => m.GetProperty("bodyText").GetString()).Should().Equal("kiểm kê");
        var later = round.GetProperty("deltaLink").GetString()!;
        (await DataAsync(await app.GetAsync(later))).GetProperty("value").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task The_organisations_application_lists_a_persons_chats_and_reads_a_chat_with_its_members()
    {
        var tid = "oc-" + Guid.NewGuid().ToString("N")[..10];
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ann")), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var annId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid();
        var app = stack.Client(stack.BlueId.Token(new TestUser("app-arch", tid, "Arch") { TokenType = "app", Client = "arch-org", Scopes = "",
            Roles = ["Chat.Messages.Read.All"] }), "en");
        var other = stack.Client(stack.BlueId.Token(new TestUser("app-other", "oc-" + Guid.NewGuid().ToString("N")[..10], "Other")
            { TokenType = "app", Client = "other-org", Scopes = "", Roles = ["Chat.Messages.Read.All"] }), "en");

        var chats = await DataAsync(await app.GetAsync($"/api/v1/users/{benId}/chats"));
        chats.EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).Should().Contain(chat);
        var one = await DataAsync(await app.GetAsync($"/api/v1/chats/{chat}"));
        one.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("userId").GetGuid()).Should().BeEquivalentTo([annId, benId]);
        (await DataAsync(await app.GetAsync($"/api/v1/chats/{chat}/members"))).GetArrayLength().Should().Be(2);
        var pinned = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "lịch trực" })))
            .GetProperty("id").GetGuid();
        (await app.GetAsync($"/api/v1/chats/{chat}/pinned-message")).StatusCode.Should().Be(HttpStatusCode.OK);
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/chats/{chat}/pinned-message", new { messageId = pinned }));
        (await DataAsync(await app.GetAsync($"/api/v1/chats/{chat}/pinned-message"))).GetProperty("message").GetProperty("id").GetGuid().Should().Be(pinned);
        (await other.GetAsync($"/api/v1/chats/{chat}")).StatusCode.Should().BeOneOf([HttpStatusCode.NotFound, HttpStatusCode.Forbidden],
            "another organisation's chat");
        (await other.GetAsync($"/api/v1/users/{benId}/chats")).StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);
        (await ann.GetAsync($"/api/v1/users/{benId}/chats")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "application permissions only");
        var teamsOnly = stack.Client(stack.BlueId.Token(new TestUser("app-t", tid, "T") { TokenType = "app", Client = "t-org", Scopes = "",
            Roles = ["Team.Read.All"] }), "en");
        (await teamsOnly.GetAsync($"/api/v1/chats/{chat}/members")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // A person still reads the members of their own chat as before.
        (await DataAsync(await ben.GetAsync($"/api/v1/chats/{chat}/members"))).GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task The_images_inside_a_message_are_read_with_the_right_to_read_the_message()
    {
        var tid = "hc-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var deeUser = TestUser.New(tid, "Dee");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await DataAsync(await stack.Client(stack.BlueId.Token(deeUser), "en").GetAsync("/api/v1/me"));
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid();
        // A 1×1 PNG, shown inline; a text file, sent with the message.
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        var image = await FileUploadTests.UploadAsync(ann, chat, "dot.png", png);
        var note = await FileUploadTests.UploadAsync(ann, chat, "note.txt", "x"u8.ToArray());
        var message = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.NewGuid(), text = "ảnh", attachmentIds = new[] { image, note } }))).GetProperty("id").GetGuid();
        var at = $"/api/v1/chats/{chat}/messages/{message}/hosted-contents";

        var reader = stack.Client(stack.BlueId.Token(annUser with { Client = "arch-app", Scopes = "chat.read" }), "en");
        var listed = await DataAsync(await reader.GetAsync(at));
        listed.EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).Should().Equal(image);
        (await (await reader.GetAsync($"{at}/{image}/value")).Content.ReadAsByteArrayAsync()).Should().Equal(png);
        (await reader.GetAsync($"{at}/{note}/value")).StatusCode.Should().Be(HttpStatusCode.NotFound, "a file sent with it is not hosted content");
        var app = stack.Client(stack.BlueId.Token(new TestUser("app-arch", tid, "Arch") { TokenType = "app", Client = "arch-org", Scopes = "",
            Roles = ["Chat.Messages.Read.All"] }), "en");
        (await (await app.GetAsync($"{at}/{image}/value")).Content.ReadAsByteArrayAsync()).Should().Equal(png);
        (await stack.Client(stack.BlueId.Token(deeUser with { Client = "arch-app", Scopes = "chat.read" }), "en").GetAsync($"{at}/{image}/value"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound, "Dee is not in the chat");
        (await stack.Client(stack.BlueId.Token(annUser with { Client = "arch-app", Scopes = "channel.read" }), "en").GetAsync($"{at}/{image}/value"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "reading chats needs chat.read");
    }

    [Fact]
    public async Task A_person_reads_one_message_by_the_address_a_notification_names_within_what_they_may_read()
    {
        var tid = "cg-" + Guid.NewGuid().ToString("N")[..10];
        var annUser = TestUser.New(tid, "Ann");
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Ben")), "en");
        var cy = stack.Client(stack.BlueId.Token(TestUser.New(tid, "Cy")), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await DataAsync(await cy.GetAsync("/api/v1/me"));
        var chat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/direct", new { userId = benId }))).GetProperty("id").GetGuid();
        var message = (await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hi Ann" })))
            .GetProperty("id").GetGuid();
        var team = await DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Kho", firstChannelName = "Chung", memberIds = Array.Empty<Guid>() }));
        var (teamId, channel) = (team.GetProperty("id").GetGuid(), team.GetProperty("channels")[0].GetProperty("id").GetGuid());
        var post = await DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts", new { clientMessageId = Guid.NewGuid(), text = "kiểm kê" }));
        var (postId, root) = (post.GetProperty("postId").GetGuid(), post.GetProperty("post").GetProperty("id").GetGuid());

        // Another application for Ann, with her delegated scopes.
        var app = stack.Client(stack.BlueId.Token(annUser with { Client = "reader-app", Scopes = "chat.read channel.messages.read" }), "en");
        (await DataAsync(await app.GetAsync($"/api/v1/chats/{chat}/messages/{message}"))).GetProperty("bodyText").GetString().Should().Be("hi Ann");
        (await DataAsync(await app.GetAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts/{postId}/messages/{root}"))).GetProperty("bodyText").GetString()
            .Should().Be("kiểm kê");
        // Cy is in neither; a message of another chat is not found through this one.
        (await cy.GetAsync($"/api/v1/chats/{chat}/messages/{message}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await cy.GetAsync($"/api/v1/teams/{teamId}/channels/{channel}/posts/{postId}/messages/{root}")).StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await ann.GetAsync($"/api/v1/chats/{chat}/messages/{root}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        // Deleted: still there, without its text.
        await DataAsync(await ben.DeleteAsync($"/api/v1/chats/{chat}/messages/{message}"));
        var deleted = await DataAsync(await ann.GetAsync($"/api/v1/chats/{chat}/messages/{message}"));
        (deleted.GetProperty("isDeleted").GetBoolean(), deleted.GetProperty("bodyText").GetString()).Should().Be((true, ""));
    }
}
