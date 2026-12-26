using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BlueChat.IntegrationTests;

/// <summary>Web Push end to end (docs/00 D26): the test plays the browser (its own P-256 keys, RFC 8291 decryption) and
/// a push service that receives what BlueChat sends.</summary>
[Collection(StackCollection.Name)]
public sealed class WebPushTests(StackFixture stack)
{
    [Fact]
    public async Task Messages_and_mentions_reach_a_subscribed_browser_encrypted_and_signed()
    {
        var (ann, ben, cat) = await PeopleAsync();
        var config = await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/push/config"));
        config.GetProperty("enabled").GetBoolean().Should().BeTrue();
        var publicKey = config.GetProperty("publicKey").GetString()!;

        (await ben.Client.PostAsJsonAsync("/api/v1/push/subscriptions", new { endpoint = "https://evil.example/push", p256dh = Key(), auth = Base64Url.EncodeToString(new byte[16]) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ben.Client.PostAsJsonAsync("/api/v1/push/subscriptions", new { endpoint = $"{stack.Push.Origin}/x", p256dh = "AAAA", auth = "AAAA" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var browser = await SubscribeAsync(ben, $"ben/{Guid.NewGuid():N}");

        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        await SendAsync(ann, chat, "xin chào");
        var push = await NextPushAsync(browser.Path, 1);
        push.ContentEncoding.Should().Be("aes128gcm");
        push.Urgency.Should().Be("normal");
        var payload = Decrypt(push.Body, browser.Key, browser.Auth);
        payload.GetProperty("title").GetString().Should().Be("Ann");
        payload.GetProperty("body").GetString().Should().Be("xin chào");
        payload.GetProperty("url").GetString().Should().StartWith($"/chat?c={chat}&s=");
        VerifyVapid(push.Authorization!, publicKey, stack.Push.Origin);

        // A mention notifies once, through the feed, with its own wording.
        var group = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/group", new { title = "Ca đêm", participantIds = new[] { ben.Id, cat.Id } })))
            .GetProperty("id").GetGuid();
        await SendAsync(ann, group, "x", $"""<p><span data-type="mention" data-id="{ben.Id}">@Ben</span> trực nhé</p>""");
        var mention = Decrypt((await NextPushAsync(browser.Path, 2)).Body, browser.Key, browser.Auth);
        mention.GetProperty("title").GetString().Should().Be("Ann mentioned you · Ca đêm", "it says which chat of several people it is from (T-940)");
        await DrainAsync(ben.Id);
        stack.Push.Received.Count(item => item.Path == browser.Path).Should().Be(2);

        // Nothing while Ben is using BlueChat, in a muted chat, or in Do not disturb unless Ann is on his priority list.
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync("/api/v1/presence/heartbeat", new { deviceId = "web", active = true }));
        await SendAsync(ann, chat, "đang online");
        await DrainAsync(ben.Id);
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync("/api/v1/presence/heartbeat", new { deviceId = "web", active = false }));
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/mute", new { }));
        await SendAsync(ann, chat, "tắt tiếng");
        await DrainAsync(ben.Id);
        await StackFixture.DataAsync(await ben.Client.DeleteAsync($"/api/v1/chats/{chat}/mute"));
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/presence/status", new { status = (int)PresenceAvailability.DoNotDisturb }));
        await SendAsync(ann, chat, "không làm phiền");
        await DrainAsync(ben.Id);
        stack.Push.Received.Count(item => item.Path == browser.Path).Should().Be(2);
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/presence/priority", new { userIds = new[] { ann.Id } }));
        await SendAsync(ann, chat, "ưu tiên");
        Decrypt((await NextPushAsync(browser.Path, 3)).Body, browser.Key, browser.Auth).GetProperty("body").GetString().Should().Be("ưu tiên");

        // With message previews off (T-358) the push says who, not what.
        var settings = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(
            (await StackFixture.DataAsync(await ben.Client.GetAsync("/api/v1/me/settings"))).GetRawText())!;
        settings["notificationPreview"].GetBoolean().Should().BeTrue();
        settings["notificationPreview"] = System.Text.Json.JsonSerializer.SerializeToElement(false);
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", settings));
        await SendAsync(ann, chat, "bảng lương tháng 12");
        var hidden = Decrypt((await NextPushAsync(browser.Path, 4)).Body, browser.Key, browser.Auth);
        hidden.GetProperty("title").GetString().Should().Be("Ann");
        hidden.GetProperty("body").GetString().Should().BeEmpty();
    }

    [Fact]
    public async Task In_a_meeting_hiding_attendee_names_a_push_names_another_attendee_only_as_one()
    {
        // T-509 (Microsoft Support "Hide attendee names in Microsoft Teams meetings and webinars", read 2026-12-14).
        var (ann, ben, cat) = await PeopleAsync();
        var meeting = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Forum", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = ben.Id, required = true }, new { userId = cat.Id, required = true } },
        }))).GetProperty("meeting");
        var chat = meeting.GetProperty("conversationId").GetGuid();
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting.GetProperty("id").GetGuid()}/options", new
        {
            lobbyBypass = "Organization", presenters = "Specific", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = true, allowForwarding = true,
        }));
        // Ben accepts: an unanswered meeting's chat is muted (T-550).
        await StackFixture.DataAsync(await ben.Client.PostAsJsonAsync($"/api/v1/meetings/{meeting.GetProperty("id").GetGuid()}/response", new { response = 1 }));
        await DrainAsync(ben.Id);
        var browser = await SubscribeAsync(ben, $"ben/{Guid.NewGuid():N}");

        await SendAsync(cat, chat, "Hello all");
        var fromCat = Decrypt((await NextPushAsync(browser.Path, 1)).Body, browser.Key, browser.Auth);
        fromCat.GetProperty("title").GetString().Should().NotContain("Cat").And.Contain("Attendee");
        fromCat.GetProperty("body").GetString().Should().Be("Hello all");

        await SendAsync(ann, chat, "", $"<p>Thanks <span data-type=\"mention\" data-id=\"{cat.Id}\">@Cat</span></p>");
        var fromAnn = Decrypt((await NextPushAsync(browser.Path, 2)).Body, browser.Key, browser.Auth);
        fromAnn.GetProperty("title").GetString().Should().Contain("Ann");
        fromAnn.GetProperty("body").GetString().Should().Be("Thanks @Attendee");
    }

    [Fact]
    public async Task An_incoming_call_push_names_the_call_and_its_answer_and_decline_buttons()
    {
        var (ann, ben, _) = await PeopleAsync();
        var browser = await SubscribeAsync(ben, $"ben/{Guid.NewGuid():N}");
        await using (var valkey = await StackExchange.Redis.ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await BlueChat.Infrastructure.Calls.MediaNodes.ReportAsync(valkey.GetDatabase(),
                new BlueChat.Infrastructure.Calls.MediaNodeInfo("node-push", "wss://node-push.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
                new Dictionary<Guid, int>());
        }

        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var callId = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false })))
            .GetProperty("id").GetGuid();
        var push = await NextPushAsync(browser.Path, 1);
        push.Urgency.Should().Be("high");
        var payload = Decrypt(push.Body, browser.Key, browser.Auth);
        payload.GetProperty("title").GetString().Should().Be("Ann is calling you");
        payload.GetProperty("tag").GetString().Should().Be($"call-{callId}");
        var call = payload.GetProperty("call");
        call.GetProperty("id").GetGuid().Should().Be(callId);
        call.GetProperty("answer").GetString().Should().Be("Answer");
        call.GetProperty("decline").GetString().Should().Be("Decline");

        // Sharing a screen from the chat (T-481): the call says so, and the push asks Ben to watch it.
        await StackFixture.DataAsync(await ben.Client.PostAsync($"/api/v1/calls/{callId}/decline", null));
        var shared = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false, screenShare = true }));
        shared.GetProperty("screenShare").GetBoolean().Should().BeTrue();
        var sharePush = Decrypt((await NextPushAsync(browser.Path, 2)).Body, browser.Key, browser.Auth);
        sharePush.GetProperty("title").GetString().Should().Be("Ann wants to share their screen");
        sharePush.GetProperty("call").GetProperty("id").GetGuid().Should().Be(shared.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Each_reminder_of_an_unread_urgent_message_alerts_again_under_its_notification()
    {
        var (ann, ben, _) = await PeopleAsync();
        var browser = await SubscribeAsync(ben, $"ben/{Guid.NewGuid():N}");
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        var urgent = await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages",
            new { clientMessageId = Guid.CreateVersion7(), text = "server room is flooding", importance = (int)MessageImportance.Urgent }));
        var messageId = urgent.GetProperty("id").GetGuid();
        var first = Decrypt((await NextPushAsync(browser.Path, 1)).Body, browser.Key, browser.Auth);
        first.GetProperty("tag").GetString().Should().Be(messageId.ToString());

        // Two minutes on, unread: the reminder (T-032) comes as a push too, under the same tag, alerting again. Only this
        // message's reminder is made due, so the pass at the real time leaves other tests' reminders alone (BUG-090).
        var (dbScope, db) = stack.Db();
        await using (dbScope)
        {
            await db.UrgentNotifications.IgnoreQueryFilters().Where(row => row.MessageId == messageId)
                .ExecuteUpdateAsync(s => s.SetProperty(row => row.NextAt, DateTimeOffset.UtcNow.AddSeconds(-1)));
        }

        await using (var scope = stack.Api.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Chat.UrgentReminders>()
                .ProcessDueAsync(DateTimeOffset.UtcNow, CancellationToken.None);
        }

        var reminder = await NextPushAsync(browser.Path, 2);
        reminder.Urgency.Should().Be("high");
        var payload = Decrypt(reminder.Body, browser.Key, browser.Auth);
        payload.GetProperty("title").GetString().Should().Be("Ann sent you an urgent message");
        payload.GetProperty("body").GetString().Should().Be("server room is flooding");
        payload.GetProperty("tag").GetString().Should().Be(messageId.ToString());
        payload.GetProperty("renotify").GetBoolean().Should().BeTrue();
        first.GetProperty("renotify").GetBoolean().Should().BeFalse("the message itself alerts once");
    }

    [Fact]
    public async Task A_mention_in_a_meetings_notes_pushes_with_the_meeting_and_opens_the_notes()
    {
        // T-982.
        var (ann, ben, _) = await PeopleAsync();
        var browser = await SubscribeAsync(ben, $"ben/{Guid.NewGuid():N}");
        var meeting = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Weekly", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = ben.Id, required = true } },
        }))).GetProperty("meeting").GetProperty("id").GetGuid();
        await NextPushAsync(browser.Path, 1); // the invitation
        await StackFixture.DataAsync(await ann.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/notes",
            new { html = $"""<p><span data-type="mention" data-id="{ben.Id}">@Ben</span> opens</p>""", baseVersion = 0 }));
        var push = Decrypt((await NextPushAsync(browser.Path, 2)).Body, browser.Key, browser.Auth);
        push.GetProperty("title").GetString().Should().Be("Ann mentioned you in the notes of Weekly");
        push.GetProperty("body").GetString().Should().Be("@Ben opens");
        push.GetProperty("url").GetString().Should().Be($"/calendar?notes={meeting}");
    }

    [Fact]
    public async Task Quiet_time_holds_pushes_and_bad_quiet_hours_are_refused()
    {
        var (ann, ben, _) = await PeopleAsync();
        var browser = await SubscribeAsync(ben, $"quiet/{Guid.NewGuid():N}");
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", new { quietHours = new { enabled = true, start = "25:00", end = "07:00", days = Array.Empty<int>() } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings",
            new { quietHours = new { enabled = true, start = "00:00", end = "00:00", days = new[] { 0, 1, 2, 3, 4, 5, 6 } } }));
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        await SendAsync(ann, chat, "khuya rồi");
        await DrainAsync(ben.Id);
        stack.Push.Received.Count(item => item.Path == browser.Path).Should().Be(0);
    }

    [Fact]
    public async Task Muting_all_notifications_still_lets_meetings_through()
    {
        // T-572: "Mute all notifications (except for calls and meetings)".
        var (ann, ben, _) = await PeopleAsync();
        var browser = await SubscribeAsync(ben, $"muteall/{Guid.NewGuid():N}");
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", new { muteAllNotifications = true }));
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        await SendAsync(ann, chat, "im lặng");
        await DrainAsync(ben.Id);
        stack.Push.Received.Count(item => item.Path == browser.Path).Should().Be(0);
        var start = DateTimeOffset.UtcNow.AddDays(1);
        await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Họp", descriptionHtml = (string?)null, startAt = start, endAt = start.AddHours(1), timeZone = "UTC", recurrence = (string?)null,
            invitees = new[] { new { userId = ben.Id, required = true } },
        }));
        Decrypt((await NextPushAsync(browser.Path, 1)).Body, browser.Key, browser.Auth).GetProperty("url").GetString().Should().Be("/calendar");
    }

    [Fact]
    public async Task Pausing_notifications_holds_them_until_the_pause_ends()
    {
        // T-850: "temporarily pause all notifications ... without changing their existing notification settings".
        var (ann, ben, _) = await PeopleAsync();
        var browser = await SubscribeAsync(ben, $"pause/{Guid.NewGuid():N}");
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", new { notificationsPausedUntil = DateTimeOffset.UtcNow.AddHours(1) }));
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        await SendAsync(ann, chat, "đang tạm dừng");
        await DrainAsync(ben.Id);
        stack.Push.Received.Count(item => item.Path == browser.Path).Should().Be(0);
        (await ben.Client.PutAsJsonAsync("/api/v1/me/settings", new { notificationsPausedUntil = DateTimeOffset.UtcNow.AddDays(30) }))
            .StatusCode.Should().Be(System.Net.HttpStatusCode.BadRequest, "a pause, not muting for good");
        await StackFixture.DataAsync(await ben.Client.PutAsJsonAsync("/api/v1/me/settings", new { notificationsPausedUntil = DateTimeOffset.UtcNow.AddMinutes(-1) }));
        await SendAsync(ann, chat, "đã hết tạm dừng");
        await NextPushAsync(browser.Path, 1);
    }

    [Fact]
    public async Task A_subscription_the_push_service_dropped_is_dropped_too()
    {
        var (ann, ben, _) = await PeopleAsync();
        await SubscribeAsync(ben, $"gone/{Guid.NewGuid():N}");
        var chat = (await StackFixture.DataAsync(await ann.Client.PostAsJsonAsync("/api/v1/chats/direct", new { userId = ben.Id }))).GetProperty("id").GetGuid();
        await SendAsync(ann, chat, "còn đó không");
        await DrainAsync(ben.Id);
        var (scope, db) = stack.Db();
        await using (scope)
        {
            (await db.PushSubscriptions.IgnoreQueryFilters().CountAsync(item => item.UserId == ben.Id && item.DeletedAt == null)).Should().Be(0);
        }
    }

    [Fact]
    public async Task A_mention_in_another_organisations_shared_channel_reaches_the_persons_own_browser()
    {
        // T-073, D92: Ann's organisation hosts the channel; Ben of another organisation is in it through his stand-in.
        var north = "pn-" + Guid.NewGuid().ToString("N")[..10];
        var south = "ps-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.ServeTenant(north, "North");
        stack.BlueId.ServeTenant(south, "South");
        var annUser = TestUser.New(north, "Ann") with { Email = $"ann@{north}.test" };
        var benUser = TestUser.New(south, "Ben") with { Email = $"ben@{south}.test" };
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(benUser), "en");
        await StackFixture.DataAsync(await ann.GetAsync("/api/v1/me"));
        var benId = (await StackFixture.DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        stack.BlueId.PutExternalPerson(benUser.Email!, south, benUser.Subject, "Ben");
        stack.BlueId.SetExternalAccess(north, south, true);
        stack.BlueId.SetDirectConnect(north, south, true);
        stack.Api.Services.GetRequiredService<BlueChat.Infrastructure.Identity.ExternalAccess>().Forget();
        var team = await StackFixture.DataAsync(await ann.PostAsJsonAsync("/api/v1/teams", new { name = "Partners", firstChannelName = "General" }));
        var teamId = team.GetProperty("id").GetGuid();
        var shared = (await StackFixture.DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels", new { name = "Joint", type = (int)ChannelType.Shared })))
            .GetProperty("id").GetGuid();
        var standIn = (await StackFixture.DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{shared}/external-members", new { address = benUser.Email })))
            .EnumerateArray().Single(m => m.GetProperty("external").GetBoolean()).GetProperty("userId").GetGuid();
        var browser = await SubscribeAsync(new Person(ben, benId), $"far/{Guid.NewGuid():N}");

        await StackFixture.DataAsync(await ann.PostAsJsonAsync($"/api/v1/teams/{teamId}/channels/{shared}/posts", new
        {
            clientMessageId = Guid.CreateVersion7(), text = "x", html = $"""<p><span data-type="mention" data-id="{standIn}">@Ben</span> please review</p>""",
        }));
        var payload = Decrypt((await NextPushAsync(browser.Path, 1)).Body, browser.Key, browser.Auth);
        payload.GetProperty("title").GetString().Should().Be("Ann mentioned you");
        payload.GetProperty("url").GetString().Should().Be("/teams?external=1");
    }

    private sealed record Person(HttpClient Client, Guid Id);

    private sealed record Browser(string Path, ECDiffieHellman Key, byte[] Auth);

    private static string Key()
    {
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return Base64Url.EncodeToString(BlueChat.Infrastructure.Push.WebPushCrypto.PublicKey(key));
    }

    private async Task<Browser> SubscribeAsync(Person person, string path)
    {
        var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var auth = RandomNumberGenerator.GetBytes(16);
        await StackFixture.DataAsync(await person.Client.PostAsJsonAsync("/api/v1/push/subscriptions", new
        {
            endpoint = $"{stack.Push.Origin}/{path}", p256dh = Base64Url.EncodeToString(BlueChat.Infrastructure.Push.WebPushCrypto.PublicKey(key)),
            auth = Base64Url.EncodeToString(auth),
        }));
        return new Browser("/" + path, key, auth);
    }

    /// <summary>The <paramref name="number"/>th push to <paramref name="path"/>, once it has arrived.</summary>
    private async Task<ReceivedPush> NextPushAsync(string path, int number)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            await RunSenderAsync();
            var received = stack.Push.Received.Where(item => item.Path == path).ToList();
            if (received.Count >= number)
            {
                return received[number - 1];
            }

            await Task.Delay(200);
        }

        throw new TimeoutException("No push arrived.");
    }

    /// <summary>Until nothing is waiting for <paramref name="userId"/> (sent, held or dropped).</summary>
    private async Task DrainAsync(Guid userId)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            await RunSenderAsync();
            var (scope, db) = stack.Db();
            await using (scope)
            {
                if (!await db.PushMessages.IgnoreQueryFilters().AnyAsync(item => item.UserId == userId && item.DeletedAt == null))
                {
                    return;
                }
            }

            await Task.Delay(200);
        }

        throw new TimeoutException("Pushes still waiting.");
    }

    private async Task RunSenderAsync()
    {
        await using var scope = stack.Api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<BlueChat.Infrastructure.Push.PushSender>().ProcessDueAsync(DateTimeOffset.UtcNow, CancellationToken.None);
    }

    /// <summary>The browser's side of RFC 8291.</summary>
    private static JsonElement Decrypt(byte[] body, ECDiffieHellman key, byte[] auth)
    {
        var salt = body[..16];
        BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16)).Should().Be(4096u);
        body[20].Should().Be(65);
        var serverPublic = body[21..86];
        using var server = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = serverPublic[1..33], Y = serverPublic[33..65] } });
        var secret = key.DeriveRawSecretAgreement(server.PublicKey);
        var keyInfo = Encoding.ASCII.GetBytes("WebPush: info\0").Concat(BlueChat.Infrastructure.Push.WebPushCrypto.PublicKey(key)).Concat(serverPublic).Append((byte)1).ToArray();
        var ikm = HMACSHA256.HashData(HMACSHA256.HashData(auth, secret), keyInfo);
        var prk = HMACSHA256.HashData(salt, ikm);
        var cek = HMACSHA256.HashData(prk, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0\u0001"))[..16];
        var nonce = HMACSHA256.HashData(prk, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0\u0001"))[..12];
        var cipher = body[86..^16];
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(cek, 16))
        {
            aes.Decrypt(nonce, cipher, body[^16..], plain);
        }

        plain[^1].Should().Be(2);
        return JsonDocument.Parse(plain.AsMemory(0, plain.Length - 1)).RootElement.Clone();
    }

    private static void VerifyVapid(string header, string publicKey, string origin)
    {
        header.Should().StartWith("vapid t=").And.EndWith($", k={publicKey}");
        var token = header["vapid t=".Length..header.IndexOf(", k=", StringComparison.Ordinal)].Split('.');
        JsonDocument.Parse(Base64Url.DecodeFromChars(token[1])).RootElement.GetProperty("aud").GetString().Should().Be(origin);
        var point = Base64Url.DecodeFromChars(publicKey);
        using var verifier = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = point[1..33], Y = point[33..65] } });
        verifier.VerifyData(Encoding.ASCII.GetBytes($"{token[0]}.{token[1]}"), Base64Url.DecodeFromChars(token[2]), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation).Should().BeTrue();
    }

    private async Task<(Person Ann, Person Ben, Person Cat)> PeopleAsync()
    {
        var tenant = "wp-" + Guid.NewGuid().ToString("N")[..10];
        var people = new List<Person>();
        foreach (var name in new[] { "Ann", "Ben", "Cat" })
        {
            var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
            people.Add(new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid()));
        }

        return (people[0], people[1], people[2]);
    }

    private static async Task SendAsync(Person author, Guid chat, string text, string? html = null) =>
        await StackFixture.DataAsync(await author.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.CreateVersion7(), text, html }));
}
