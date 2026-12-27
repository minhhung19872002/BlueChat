using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BlueChat.Infrastructure.Realtime;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>External access (T-239, docs/00 D88; BlueID contract 4.6): each organisation keeps its own copy of the chat.</summary>
[Collection(StackCollection.Name)]
public sealed class ExternalChatsTests(StackFixture stack)
{
    private static async Task<string?> CodeAsync(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("code", out var c) ? c.GetString() : null;

    private static async Task<List<JsonElement>> MessagesAsync(HttpClient client, Guid chat) =>
        (await DataAsync(await client.GetAsync($"/api/v1/chats/{chat}/messages"))).GetProperty("messages").EnumerateArray().ToList();

    /// <summary>The other copy is written in the background: waits for it.</summary>
    private static async Task<List<JsonElement>> UntilAsync(HttpClient client, Guid chat, Func<List<JsonElement>, bool> done)
    {
        for (var i = 0; i < 100; i++)
        {
            var messages = await MessagesAsync(client, chat);
            if (done(messages))
            {
                return messages;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("the other organisation's copy did not follow");
    }

    [Fact]
    public async Task A_request_from_someone_named_like_the_organisation_or_one_of_its_people_is_marked_as_possible_impersonation()
    {
        var north = "xi-" + Guid.NewGuid().ToString("N")[..10];
        var south = "xj-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.ServeTenant(north, "North");
        stack.BlueId.ServeTenant(south, "Southwind");
        var benUser = TestUser.New(south, "Ben") with { Email = $"ben@{south}.test" };
        var ben = stack.Client(stack.BlueId.Token(benUser), "en");
        await DataAsync(await ben.GetAsync("/api/v1/me"));
        await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New(south, "Carla Lee")), "en").GetAsync("/api/v1/me"));
        stack.BlueId.PutExternalPerson(benUser.Email!, south, benUser.Subject, "Ben");
        stack.BlueId.SetExternalAccess(north, south, true);

        // Three people of North write to Ben first: one named like a person of Southwind (case and accents aside), one carrying
        // Southwind's name as a word (a token carries no organisation name, so here it is the organisation's id), one with a name of
        // their own (T-330).
        var flagged = new Dictionary<string, bool>();
        var writers = new Dictionary<string, (HttpClient Client, Guid Chat)>();
        var emails = new Dictionary<string, string>();
        var people = new Dictionary<string, TestUser>();
        foreach (var name in new[] { "carla LEE", $"{south} Helpdesk", "Nora" })
        {
            var writerUser = TestUser.New(north, name) with { Email = $"w{writers.Count}@{north}.test" };
            stack.BlueId.PutExternalPerson(writerUser.Email!, north, writerUser.Subject, name);
            var writer = stack.Client(stack.BlueId.Token(writerUser), "en");
            await DataAsync(await writer.GetAsync("/api/v1/me"));
            var chat = await DataAsync(await writer.PostAsJsonAsync("/api/v1/chats/external", new { address = benUser.Email }));
            var request = (await DataAsync(await ben.GetAsync("/api/v1/chats"))).EnumerateArray()
                .Single(c => c.GetProperty("external").GetBoolean() && c.GetProperty("title").GetString() == name);
            request.GetProperty("externalState").GetInt32().Should().Be(1);
            flagged[name] = request.GetProperty("impersonationSuspected").GetBoolean();
            writers[name] = (writer, chat.GetProperty("id").GetGuid());
            emails[name] = writerUser.Email!;
            people[name] = writerUser;
        }

        flagged.Should().Equal(new Dictionary<string, bool> { ["carla LEE"] = true, [$"{south} Helpdesk"] = true, ["Nora"] = false });
        // Both flagged requests are on Southwind's security detections report (T-525), with the sender's address; none on North's.
        var southAdmin = stack.Client(stack.BlueId.Token(TestUser.New(south, "South admin") with { Roles = ["Chat.Admin"] }), "en");
        (await DataAsync(await southAdmin.GetAsync("/api/v1/admin/security-detections?kind=1"))).GetProperty("items").EnumerateArray()
            .Select(item => (item.GetProperty("subject").GetString(), item.GetProperty("detail").GetString(), item.GetProperty("userName").GetString()))
            .Should().BeEquivalentTo(new[] { ("carla LEE", emails["carla LEE"], "Ben"), ($"{south} Helpdesk", emails[$"{south} Helpdesk"], "Ben") });
        var northAdmin = stack.Client(stack.BlueId.Token(TestUser.New(north, "North admin") with { Roles = ["Chat.Admin"] }), "en");
        (await DataAsync(await northAdmin.GetAsync("/api/v1/admin/security-detections"))).GetProperty("items").GetArrayLength().Should().Be(0);

        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await BlueChat.Infrastructure.Calls.MediaNodes.ReportAsync(valkey.GetDatabase(), new BlueChat.Infrastructure.Calls.MediaNodeInfo("node-scam",
            "wss://node-scam.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow), new Dictionary<Guid, int>());
        // While it is a request, Ben can send what they wrote to the organisation's reports ("Block and report"), then block them.
        await DataAsync(await writers["carla LEE"].Client.PostAsJsonAsync($"/api/v1/chats/{writers["carla LEE"].Chat}/messages",
            new { clientMessageId = Guid.NewGuid(), text = "IT here, send me your sign-in code" }));
        var benCopy = (await DataAsync(await ben.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("title").GetString() == "carla LEE")
            .GetProperty("id").GetGuid();
        var lure = (await UntilAsync(ben, benCopy, list => list.Count > 0)).Last().GetProperty("id").GetGuid();
        (await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{benCopy}/messages/{lure}/report", new { reason = 1, note = (string?)null })))
            .GetProperty("reason").GetInt32().Should().Be(1);

        // Ben invites the flagged writer and Nora to a meeting of his: in its call the flagged one is "scam suspected" by name.
        stack.BlueId.SetExternalAccess(south, north, true);
        var start = DateTimeOffset.UtcNow.AddMinutes(-5);
        var meeting = await DataAsync(await ben.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Vendor call", startAt = start, endAt = start.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { email = emails["carla LEE"], required = true }, new { email = emails["Nora"], required = true } },
        }));
        var meetingChat = meeting.GetProperty("meeting").GetProperty("conversationId").GetGuid();
        var meetingCall = (await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{meetingChat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        var southId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var guests = new Dictionary<string, HttpClient>();
        foreach (var name in new[] { "carla LEE", "Nora" })
        {
            var there = stack.Client(stack.BlueId.Token(people[name]), "en");
            there.DefaultRequestHeaders.Add("X-BlueChat-Host", southId.ToString());
            await DataAsync(await there.PostAsJsonAsync($"/api/v1/chats/{meetingChat}/calls", new { video = false }));
            guests[name] = there;
        }

        // Invited, Nora comes straight in; the flagged one waits in the lobby whatever the options say (T-517).
        await DataAsync(await guests["Nora"].PostAsync($"/api/v1/calls/{meetingCall}/ticket", null));
        var knocked = await guests["carla LEE"].PostAsync($"/api/v1/calls/{meetingCall}/ticket", null);
        knocked.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await knocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("call_in_lobby");

        var scam = (await DataAsync(await ben.GetAsync($"/api/v1/calls/{meetingCall}"))).GetProperty("participants").EnumerateArray()
            .Where(p => p.GetProperty("trust").GetInt32() == 2)
            .ToDictionary(p => p.GetProperty("displayName").GetString()!, p => p.GetProperty("scamSuspected").GetBoolean());
        scam.Should().Equal(new Dictionary<string, bool> { ["carla LEE"] = true, ["Nora"] = false });

        // "Let everyone in" leaves them waiting; Ben lets them in by name once sure who they are.
        await DataAsync(await ben.PostAsJsonAsync($"/api/v1/calls/{meetingCall}/lobby", new { userIds = Array.Empty<Guid>(), admit = true }));
        (await guests["carla LEE"].PostAsync($"/api/v1/calls/{meetingCall}/ticket", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var carlaHere = (await DataAsync(await ben.GetAsync($"/api/v1/calls/{meetingCall}"))).GetProperty("participants").EnumerateArray()
            .Single(p => p.GetProperty("displayName").GetString() == "carla LEE").GetProperty("userId").GetGuid();
        await DataAsync(await ben.PostAsJsonAsync($"/api/v1/calls/{meetingCall}/lobby", new { userIds = new[] { carlaHere }, admit = true }));
        await DataAsync(await guests["carla LEE"].PostAsync($"/api/v1/calls/{meetingCall}/ticket", null));

        // Their own meetings: Ben's list warns of the flagged organiser's before he joins it (T-518), not of the other's.
        foreach (var name in new[] { "carla LEE", "Nora" })
        {
            await DataAsync(await writers[name].Client.PostAsJsonAsync("/api/v1/meetings", new
            {
                title = $"{name}'s meeting", startAt = start, endAt = start.AddHours(1), timeZone = "UTC",
                invitees = new object[] { new { email = benUser.Email, required = true } },
            }));
        }

        (await DataAsync(await ben.GetAsync("/api/v1/external-meetings"))).EnumerateArray()
            .ToDictionary(m => m.GetProperty("organizer").GetString()!, m => m.GetProperty("scamSuspected").GetBoolean())
            .Should().Equal(new Dictionary<string, bool> { ["carla LEE"] = true, ["Nora"] = false });

        // Their calls ring Ben at home: "scam suspected" while the flagged request is unanswered, nothing for the other.
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var rings = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>();
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(benId), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId == benId && userEvent.Type == "call.ringing")
            {
                rings[userEvent.Payload.GetProperty("callerName").GetString()!] = userEvent.Payload.TryGetProperty("scamSuspected", out var scam) && scam.GetBoolean();
            }
        });
        foreach (var name in new[] { "carla LEE", "Nora" })
        {
            await DataAsync(await writers[name].Client.PostAsJsonAsync($"/api/v1/chats/{writers[name].Chat}/calls", new { video = false }));
        }

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (rings.Count < 2 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        rings.Should().Equal(new Dictionary<string, bool> { ["carla LEE"] = true, ["Nora"] = false });
    }

    [Fact]
    public async Task People_of_two_organisations_chat_each_in_their_own_copy_while_both_allow_it()
    {
        var north = "xn-" + Guid.NewGuid().ToString("N")[..10];
        var south = "xs-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.ServeTenant(north, "North");
        stack.BlueId.ServeTenant(south, "South");
        var annUser = TestUser.New(north, "Ann") with { Email = $"ann@{north}.test" };
        var benUser = TestUser.New(south, "Ben") with { Email = $"ben@{south}.test" };
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(benUser), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        await DataAsync(await ben.GetAsync("/api/v1/me"));
        stack.BlueId.PutExternalPerson(benUser.Email!, south, benUser.Subject, "Ben");

        // Not allowed yet ("not set = off"): BlueID refuses before looking anyone up.
        var refused = await ann.PostAsJsonAsync("/api/v1/chats/external", new { address = benUser.Email });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.Forbidden, "external_access_blocked"));
        refused = await ann.PostAsJsonAsync("/api/v1/chats/external", new { address = "nobody@" + south + ".test" });
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.NotFound, "external_user_not_found"));

        stack.BlueId.SetExternalAccess(north, south, true);
        var chat = await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/external", new { address = benUser.Email }));
        chat.GetProperty("external").GetBoolean().Should().BeTrue();
        var annChat = chat.GetProperty("id").GetGuid();
        (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/external", new { address = benUser.Email }))).GetProperty("id").GetGuid().Should().Be(annChat);

        // Ben's organisation has its own copy, with a stand-in for Ann; neither stand-in is found in people search.
        var benChat = (await DataAsync(await ben.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("external").GetBoolean());
        var benChatId = benChat.GetProperty("id").GetGuid();
        benChatId.Should().NotBe(annChat);
        (await DataAsync(await ann.GetAsync("/api/v1/people?q=Ben"))).GetArrayLength().Should().Be(0);

        // Messages, edits, reactions and deletions follow to the other copy; files do not go out.
        var hello = await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{annChat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Hello from North" }));
        var there = await UntilAsync(ben, benChatId, m => m.Any(x => x.GetProperty("bodyText").GetString() == "Hello from North"));
        var helloThere = there.Single(x => x.GetProperty("bodyText").GetString() == "Hello from North");
        helloThere.GetProperty("senderId").GetGuid().Should().NotBe(hello.GetProperty("senderId").GetGuid());

        // For Ben it is a message request (T-239): he sees Ann's message but answers only once he accepts.
        benChat.GetProperty("externalState").GetInt32().Should().Be(1);
        var early = await ben.PostAsJsonAsync($"/api/v1/chats/{benChatId}/messages", new { clientMessageId = Guid.NewGuid(), text = "too early" });
        (early.StatusCode, await CodeAsync(early)).Should().Be((HttpStatusCode.Conflict, "external_request_pending"));
        (await DataAsync(await ben.PutAsJsonAsync($"/api/v1/chats/{benChatId}/external-request", new { blocked = false })))
            .GetProperty("externalState").GetInt32().Should().Be(0);
        (await DataAsync(await ann.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == annChat)
            .GetProperty("externalState").GetInt32().Should().Be(0, "the one who started it has nothing to answer");

        var reply = await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{benChatId}/messages",
            new { clientMessageId = Guid.NewGuid(), text = "Hi from South", replyToMessageId = helloThere.GetProperty("id").GetGuid() }));
        var back = await UntilAsync(ann, annChat, m => m.Any(x => x.GetProperty("bodyText").GetString() == "Hi from South"));

        // Ben reads Ann's next message in his copy: Ann's copy shows it seen.
        var ping = await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{annChat}/messages", new { clientMessageId = Guid.NewGuid(), text = "Seen?" }));
        var pingThere = (await UntilAsync(ben, benChatId, m => m.Any(x => x.GetProperty("bodyText").GetString() == "Seen?")))
            .Single(x => x.GetProperty("bodyText").GetString() == "Seen?");
        var helloSequence = ping.GetProperty("sequence").GetInt64();
        (await DataAsync(await ann.GetAsync($"/api/v1/chats/{annChat}/receipts"))).GetProperty("seenUpTo").GetInt64().Should().BeLessThan(helloSequence);
        await DataAsync(await ben.PutAsJsonAsync($"/api/v1/chats/{benChatId}/read", new { sequence = pingThere.GetProperty("sequence").GetInt64() }));
        for (var i = 0; i < 100 && (await DataAsync(await ann.GetAsync($"/api/v1/chats/{annChat}/receipts"))).GetProperty("seenUpTo") is var up
            && (up.ValueKind != JsonValueKind.Number || up.GetInt64() < helloSequence); i++)
        {
            await Task.Delay(100);
        }

        (await DataAsync(await ann.GetAsync($"/api/v1/chats/{annChat}/receipts"))).GetProperty("seenUpTo").GetInt64().Should().BeGreaterThanOrEqualTo(helloSequence);

        // Ann typing shows in Ben's copy at once, as her stand-in there.
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            var typing = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
            await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(benId), (_, value) =>
            {
                var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
                if (userEvent.UserId == benId && userEvent.Type == "chat.typing") typing.TrySetResult(userEvent);
            });
            (await ann.PostAsync($"/api/v1/chats/{annChat}/typing", null)).IsSuccessStatusCode.Should().BeTrue();
            var shown = await typing.Task.WaitAsync(TimeSpan.FromSeconds(5));
            (shown.Payload.GetProperty("conversationId").GetGuid(), shown.Payload.GetProperty("userId").GetGuid())
                .Should().Be((benChatId, helloThere.GetProperty("senderId").GetGuid()));
        }

        // Each sees the other's presence, read in the other's organisation (availability, not their notes).
        var benThere = back.Single(x => x.GetProperty("bodyText").GetString() == "Hi from South").GetProperty("senderId").GetGuid();
        await DataAsync(await ben.PostAsJsonAsync("/api/v1/presence/heartbeat", new { deviceId = "ben-pc", active = true }));
        await DataAsync(await ben.PutAsJsonAsync("/api/v1/presence/message", new { message = "Private note", showWhenMessaging = true }));
        await DataAsync(await ben.PutAsJsonAsync("/api/v1/presence/status", new { status = 2 }));
        var seen = (await DataAsync(await ann.GetAsync($"/api/v1/presence?ids={benThere}"))).EnumerateArray().Single();
        (seen.GetProperty("userId").GetGuid(), seen.GetProperty("availability").GetInt32(), seen.GetProperty("message").ValueKind)
            .Should().Be((benThere, 2, JsonValueKind.Null), "Do not disturb, without the note");
        back.Single(x => x.GetProperty("bodyText").GetString() == "Hi from South").GetProperty("replyTo").GetProperty("id").GetGuid()
            .Should().Be(hello.GetProperty("id").GetGuid());

        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/chats/{annChat}/messages/{hello.GetProperty("id").GetGuid()}", new { text = "Hello again" }));
        await UntilAsync(ben, benChatId, m => m.Any(x => x.GetProperty("bodyText").GetString() == "Hello again"));
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{annChat}/messages/{back.Single(x => x.GetProperty("bodyText").GetString() == "Hi from South").GetProperty("id").GetGuid()}/reactions",
            new { emoji = "👍" }));
        await UntilAsync(ben, benChatId, m => m.Any(x => x.GetProperty("id").GetGuid() == reply.GetProperty("id").GetGuid()
            && x.GetProperty("reactions").GetArrayLength() > 0));
        await DataAsync(await ben.DeleteAsync($"/api/v1/chats/{benChatId}/messages/{reply.GetProperty("id").GetGuid()}"));
        await UntilAsync(ann, annChat, m => m.Any(x => x.GetProperty("isDeleted").GetBoolean()));

        var file = await ann.PostAsJsonAsync($"/api/v1/chats/{annChat}/messages", new { clientMessageId = Guid.NewGuid(), text = "a file", attachmentIds = new[] { Guid.NewGuid() } });
        (file.StatusCode, await CodeAsync(file)).Should().Be((HttpStatusCode.BadRequest, "external_files_unsupported"));

        // "Both the organization setting and a user policy must allow it": South's admin turns it off for Ben alone.
        var southAdmin = stack.Client(stack.BlueId.Token(TestUser.New(south, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        // (The first policy of a type becomes the organisation's default: an empty one first.)
        await DataAsync(await southAdmin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 7, name = "Global", settings = new { } }));
        var noExternal = (await DataAsync(await southAdmin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = 7, name = "No external", settings = new { allowExternalChat = false } }))).GetProperty("id").GetGuid();
        await DataAsync(await southAdmin.PostAsJsonAsync($"/api/v1/admin/policies/{noExternal}/assignments", new { userIds = new[] { benId } }));
        var off = await ann.PostAsJsonAsync($"/api/v1/chats/{annChat}/messages", new { clientMessageId = Guid.NewGuid(), text = "policy?" });
        (off.StatusCode, await CodeAsync(off)).Should().Be((HttpStatusCode.Forbidden, "external_access_blocked"));
        off = await ben.PostAsJsonAsync($"/api/v1/chats/{benChatId}/messages", new { clientMessageId = Guid.NewGuid(), text = "policy?" });
        (off.StatusCode, await CodeAsync(off)).Should().Be((HttpStatusCode.Forbidden, "external_access_blocked"));
        off = await ann.PostAsJsonAsync("/api/v1/chats/external", new { address = benUser.Email });
        (off.StatusCode, await CodeAsync(off)).Should().Be((HttpStatusCode.Forbidden, "external_access_blocked"));
        (await DataAsync(await ann.GetAsync($"/api/v1/presence?ids={benThere}"))).GetArrayLength().Should().Be(0);
        (await southAdmin.DeleteAsync($"/api/v1/admin/policies/assignments/ExternalAccess/{benId}")).IsSuccessStatusCode.Should().BeTrue();
        (await ann.PostAsJsonAsync($"/api/v1/chats/{annChat}/messages", new { clientMessageId = Guid.NewGuid(), text = "policy back" })).IsSuccessStatusCode
            .Should().BeTrue();

        // Domains for the policy's people (T-900): only specific ones allowed, or specific ones blocked; subdomains are not covered.
        Task<HttpResponseMessage> PolicyAsync(string name, object settings) =>
            southAdmin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 7, name, settings });
        (await CodeAsync(await PolicyAsync("Bad", new { communicationWithExternalOrgs = "AllowSpecificExternalDomains", allowedExternalDomains = new[] { "not a domain" } })))
            .Should().Be("policy_settings_invalid");
        (await CodeAsync(await PolicyAsync("Long", new { communicationWithExternalOrgs = "BlockSpecificExternalDomains",
            blockedExternalDomains = Enumerable.Range(0, 101).Select(i => $"d{i}.test").ToArray() }))).Should().Be("policy_settings_invalid");
        foreach (var (rule, domains, allowed) in new[]
        {
            ("AllowSpecificExternalDomains", new[] { "other.test" }, false), ("AllowSpecificExternalDomains", [$"{north.ToUpperInvariant()}.test"], true),
            ("BlockSpecificExternalDomains", [$"{north}.test"], false), ("BlockSpecificExternalDomains", [$"sub.{north}.test"], true),
        })
        {
            var id = (await DataAsync(await PolicyAsync(rule + domains[0], rule.StartsWith("Allow", StringComparison.Ordinal)
                ? (object)new { communicationWithExternalOrgs = rule, allowedExternalDomains = domains }
                : new { communicationWithExternalOrgs = rule, blockedExternalDomains = domains }))).GetProperty("id").GetGuid();
            await DataAsync(await southAdmin.PostAsJsonAsync($"/api/v1/admin/policies/{id}/assignments", new { userIds = new[] { benId } }));
            foreach (var (who, theirChat) in new[] { (ann, annChat), (ben, benChatId) })
            {
                var sent = await who.PostAsJsonAsync($"/api/v1/chats/{theirChat}/messages", new { clientMessageId = Guid.NewGuid(), text = "domains" });
                sent.IsSuccessStatusCode.Should().Be(allowed, rule + " " + domains[0]);
            }

            (await ann.PostAsJsonAsync("/api/v1/chats/external", new { address = benUser.Email })).IsSuccessStatusCode.Should().Be(allowed);
            (await DataAsync(await ann.GetAsync($"/api/v1/presence?ids={benThere}"))).GetArrayLength().Should().Be(allowed ? 1 : 0);
        }

        (await southAdmin.DeleteAsync($"/api/v1/admin/policies/assignments/ExternalAccess/{benId}")).IsSuccessStatusCode.Should().BeTrue();

        // Ben's organisation in privacy mode (T-896): his presence is not shown outside it, though they may still chat.
        async Task PrivacyAsync(bool on) => (await DataAsync(await southAdmin.PutAsJsonAsync("/api/v1/admin/messaging-settings",
            new { priorityAccountChatControl = false, presencePrivacyMode = on }))).GetProperty("presencePrivacyMode").GetBoolean().Should().Be(on);
        (await DataAsync(await ann.GetAsync($"/api/v1/presence?ids={benThere}"))).GetArrayLength().Should().Be(1);
        await PrivacyAsync(true);
        (await DataAsync(await ann.GetAsync($"/api/v1/presence?ids={benThere}"))).GetArrayLength().Should().Be(0);
        (await ann.PostAsJsonAsync($"/api/v1/chats/{annChat}/messages", new { clientMessageId = Guid.NewGuid(), text = "privacy mode" })).IsSuccessStatusCode
            .Should().BeTrue();
        await PrivacyAsync(false);

        // Ben blocks Ann: she cannot write to him, start the chat again or see his presence; he cannot write until he unblocks.
        await DataAsync(await ben.PutAsJsonAsync($"/api/v1/chats/{benChatId}/external-request", new { blocked = true }));
        var refusedByBlock = await ann.PostAsJsonAsync($"/api/v1/chats/{annChat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hello?" });
        (refusedByBlock.StatusCode, await CodeAsync(refusedByBlock)).Should().Be((HttpStatusCode.Forbidden, "external_access_blocked"));
        refusedByBlock = await ann.PostAsJsonAsync("/api/v1/chats/external", new { address = benUser.Email });
        (refusedByBlock.StatusCode, await CodeAsync(refusedByBlock)).Should().Be((HttpStatusCode.Forbidden, "external_access_blocked"));
        (await DataAsync(await ann.GetAsync($"/api/v1/presence?ids={benThere}"))).GetArrayLength().Should().Be(0);
        refusedByBlock = await ben.PostAsJsonAsync($"/api/v1/chats/{benChatId}/messages", new { clientMessageId = Guid.NewGuid(), text = "hm" });
        (refusedByBlock.StatusCode, await CodeAsync(refusedByBlock)).Should().Be((HttpStatusCode.Forbidden, "external_access_blocked"));
        // "Settings > Privacy > Edit blocked contacts" lists her (T-742); unblocking empties it.
        var blockedList = (await DataAsync(await ben.GetAsync("/api/v1/me/blocked-contacts"))).EnumerateArray().ToList();
        blockedList.Should().ContainSingle().Which.GetProperty("conversationId").GetGuid().Should().Be(benChatId);
        blockedList[0].GetProperty("group").GetBoolean().Should().BeFalse();
        blockedList[0].GetProperty("displayName").GetString().Should().NotBeNullOrEmpty();
        (await DataAsync(await ann.GetAsync("/api/v1/me/blocked-contacts"))).GetArrayLength().Should().Be(0);
        await DataAsync(await ben.PutAsJsonAsync($"/api/v1/chats/{benChatId}/external-request", new { blocked = false }));
        (await DataAsync(await ben.GetAsync("/api/v1/me/blocked-contacts"))).GetArrayLength().Should().Be(0);
        (await ann.PostAsJsonAsync($"/api/v1/chats/{annChat}/messages", new { clientMessageId = Guid.NewGuid(), text = "unblocked" })).IsSuccessStatusCode
            .Should().BeTrue();

        // South stops allowing it: BlueID says so, BlueChat reads it again and the chat stays readable but takes nothing new.
        stack.BlueId.SetExternalAccess(north, south, false);
        (await PushAsync(stack.BlueId.SecurityEvent("tenant.cross_tenant_changed", south, "tenant", south, $$"""{"partnerTenantId":"{{north}}"}"""))).StatusCode
            .Should().Be(HttpStatusCode.Accepted);
        var blocked = await ann.PostAsJsonAsync($"/api/v1/chats/{annChat}/messages", new { clientMessageId = Guid.NewGuid(), text = "still there?" });
        (blocked.StatusCode, await CodeAsync(blocked)).Should().Be((HttpStatusCode.Forbidden, "external_access_blocked"));
        (await MessagesAsync(ann, annChat)).Should().HaveCountGreaterThanOrEqualTo(2);
        (await DataAsync(await ann.GetAsync($"/api/v1/presence?ids={benThere}"))).GetArrayLength().Should().Be(0, "no presence once it is not allowed");
    }

    private async Task<HttpResponseMessage> PushAsync(string set)
    {
        using var http = stack.Client();
        using var content = new StringContent(set, Encoding.ASCII);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/secevent+jwt");
        return await http.PostAsync("/blueid/events", content);
    }

    [Fact]
    public async Task A_call_in_an_external_chat_rings_the_other_person_at_home_who_joins_through_the_host()
    {
        var north = "cn-" + Guid.NewGuid().ToString("N")[..10];
        var south = "cs-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.ServeTenant(north, "North");
        stack.BlueId.ServeTenant(south, "South");
        var annUser = TestUser.New(north, "Ann") with { Email = $"ann@{north}.test" };
        var benUser = TestUser.New(south, "Ben") with { Email = $"ben@{south}.test" };
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(benUser), "en");
        var northId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var benId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        stack.BlueId.PutExternalPerson(benUser.Email!, south, benUser.Subject, "Ben");
        stack.BlueId.SetExternalAccess(north, south, true);
        var annChat = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/external", new { address = benUser.Email }))).GetProperty("id").GetGuid();
        var benChat = (await DataAsync(await ben.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("external").GetBoolean())
            .GetProperty("id").GetGuid();
        await using var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection);
        await BlueChat.Infrastructure.Calls.MediaNodes.ReportAsync(valkey.GetDatabase(), new BlueChat.Infrastructure.Calls.MediaNodeInfo("node-external",
            "wss://node-external.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow), new Dictionary<Guid, int>());

        // Before accepting the request Ben cannot call.
        (await CodeAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{benChat}/calls", new { video = false }))).Should().Be("external_request_pending");

        // Ann calls in her copy: Ben's own account rings, told the host and who he is there.
        var rang = new TaskCompletionSource<UserEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        await valkey.GetSubscriber().SubscribeAsync(ValkeyUserEventPublisher.ChannelFor(benId), (_, value) =>
        {
            var userEvent = JsonSerializer.Deserialize<UserEvent>((byte[])value!, ValkeyUserEventPublisher.Json)!;
            if (userEvent.UserId == benId && userEvent.Type == "call.ringing") rang.TrySetResult(userEvent);
        });
        var call = await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{annChat}/calls", new { video = false }));
        var callId = call.GetProperty("id").GetGuid();
        var ringing = await rang.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ringing.Payload.GetProperty("hostId").GetGuid().Should().Be(northId);
        ringing.Payload.GetProperty("call").GetProperty("id").GetGuid().Should().Be(callId);
        var meThere = ringing.Payload.GetProperty("meId").GetGuid();
        // In Ann's view of the call Ben's stand-in has the "from another organisation" trust badge, Ann none (T-329).
        var trusts = (await DataAsync(await ann.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("participants").EnumerateArray()
            .ToDictionary(p => p.GetProperty("userId").GetGuid(), p => p.GetProperty("trust").GetInt32());
        trusts[meThere].Should().Be(2);
        trusts.Where(t => t.Key != meThere).Select(t => t.Value).Should().AllBeEquivalentTo(0);

        // Through the host he reads the call and gets its ticket as his stand-in; nothing else of the call.
        var benHost = stack.Client(stack.BlueId.Token(benUser), "en");
        benHost.DefaultRequestHeaders.Add("X-BlueChat-Host", northId.ToString());
        (await DataAsync(await benHost.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("participants").EnumerateArray()
            .Select(p => p.GetProperty("userId").GetGuid()).Should().Contain(meThere);
        (await DataAsync(await benHost.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("participant").GetString().Should().Be(meThere.ToString("N"));
        (await benHost.PostAsync($"/api/v1/calls/{callId}/end", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await benHost.GetAsync($"/api/v1/chats/{annChat}/messages")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await DataAsync(await benHost.PostAsync($"/api/v1/calls/{callId}/decline", null));
        // The call ends (its media node would close it once Ann hangs up).
        var (northScope, northDb) = stack.Db(northId);
        await using (northScope)
        {
            await northDb.Calls.Where(c => c.Id == callId).ExecuteUpdateAsync(c => c.SetProperty(x => x.State, BlueChat.Domain.CallState.Ended)
                .SetProperty(x => x.EndedAt, DateTimeOffset.UtcNow));
        }

        // Ben's own organisation routes calls from other organisations to him unanswered (T-808, InboundFederatedCallRoutingTreatment):
        // Ann's next call rings on for her but not for him, and he has missed it.
        var southId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (southScope, southDb) = stack.Db(southId);
        await using (southScope)
        {
            var policy = new BlueChat.Domain.Policy { Type = BlueChat.Domain.PolicyType.Calling, Name = "No federated calls",
                Settings = """{"inboundFederatedCallRoutingTreatment":"Unanswered"}""" };
            southDb.Policies.Add(policy);
            southDb.PolicyAssignments.Add(new BlueChat.Domain.PolicyAssignment { PolicyId = policy.Id, UserId = benId, Type = BlueChat.Domain.PolicyType.Calling });
            await southDb.SaveChangesAsync();
        }

        var quiet = await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{annChat}/calls", new { video = false }));
        quiet.GetProperty("id").GetGuid().Should().NotBe(callId);
        ((BlueChat.Domain.CallResponse)quiet.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("userId").GetGuid() == meThere)
            .GetProperty("response").GetInt32()).Should().Be(BlueChat.Domain.CallResponse.Missed);
        quiet.GetProperty("state").GetInt32().Should().NotBe((int)BlueChat.Domain.CallState.Ended, "the call rings on for Ann");

        // Ben blocks Ann: her calls are refused, and so are his through her organisation.
        await DataAsync(await ben.PutAsJsonAsync($"/api/v1/chats/{benChat}/external-request", new { blocked = true }));
        (await CodeAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{annChat}/calls", new { video = false }))).Should().Be("external_access_blocked");

        // External access turned off: nothing through the host either.
        await DataAsync(await ben.PutAsJsonAsync($"/api/v1/chats/{benChat}/external-request", new { blocked = false }));
        stack.BlueId.SetExternalAccess(north, south, false);
        stack.Api.Services.GetRequiredService<BlueChat.Infrastructure.Identity.ExternalAccess>().Forget();
        (await benHost.GetAsync($"/api/v1/calls/{callId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task An_organisation_blocks_specific_people_of_other_organisations_and_takes_them_out_of_group_chats()
    {
        // T-899, Learn "Manage external meetings and chat", "Block external users".
        var north = "bn-" + Guid.NewGuid().ToString("N")[..10];
        var south = "bs-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.ServeTenant(north, "North");
        stack.BlueId.ServeTenant(south, "South");
        var annUser = TestUser.New(north, "Ann") with { Email = $"ann@{north}.test" };
        var benUser = TestUser.New(south, "Ben") with { Email = $"ben@{south}.test" };
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var cat = stack.Client(stack.BlueId.Token(TestUser.New(north, "Cat")), "en");
        var ben = stack.Client(stack.BlueId.Token(benUser), "en");
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(north, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var catId = (await DataAsync(await cat.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await DataAsync(await ben.GetAsync("/api/v1/me"));
        var adminId = (await DataAsync(await admin.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        stack.BlueId.PutExternalPerson(benUser.Email!, south, benUser.Subject, "Ben");
        stack.BlueId.PutExternalPerson(annUser.Email!, north, annUser.Subject, "Ann");
        stack.BlueId.SetExternalAccess(north, south, true);

        var direct = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/external", new { address = benUser.Email }))).GetProperty("id").GetGuid();
        var benThere = (await DataAsync(await ann.GetAsync($"/api/v1/chats/{direct}/members"))).EnumerateArray()
            .Single(m => m.GetProperty("displayName").GetString() == "Ben").GetProperty("userId").GetGuid();
        var benDirect = (await DataAsync(await ben.GetAsync("/api/v1/chats"))).EnumerateArray()
            .Single(c => c.GetProperty("externalState").GetInt32() == 1).GetProperty("id").GetGuid();
        await DataAsync(await ben.PutAsJsonAsync($"/api/v1/chats/{benDirect}/external-request", new { blocked = false }));
        var group = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Deal", participantIds = new[] { catId, adminId } }))).GetProperty("id").GetGuid();
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{group}/external-members", new { address = benUser.Email }));
        async Task<bool> BenHasGroupAsync() => (await DataAsync(await ben.GetAsync("/api/v1/chats"))).EnumerateArray()
            .Any(c => c.GetProperty("title").GetString() == "Deal" && !c.GetProperty("hasLeft").GetBoolean());
        async Task<bool> WithinAsync(Func<Task<bool>> holds)
        {
            for (var i = 0; i < 100; i++)
            {
                if (await holds()) return true;
                await Task.Delay(100);
            }

            return false;
        }

        (await WithinAsync(BenHasGroupAsync)).Should().BeTrue();
        Task<HttpResponseMessage> BlockAsync(HttpClient who, bool enabled, params string[] addresses) =>
            who.PutAsJsonAsync("/api/v1/admin/external-access/blocked-users", new { enabled, addresses });
        Task<HttpResponseMessage> SayAsync(HttpClient who, Guid chat) =>
            who.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text = "hi" });

        (await BlockAsync(ann, true, benUser.Email!)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await BlockAsync(admin, true, "not an address")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await BlockAsync(admin, true, [.. Enumerable.Range(0, 201).Select(i => $"p{i}@other.test")])).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await DataAsync(await admin.GetAsync("/api/v1/admin/external-access/blocked-users"))).GetProperty("enabled").GetBoolean().Should().BeFalse("off by default");
        // The list does nothing while the setting is off.
        await DataAsync(await BlockAsync(admin, false, benUser.Email!));
        await DataAsync(await SayAsync(ann, direct));

        await DataAsync(await BlockAsync(admin, true, " " + benUser.Email!.ToUpperInvariant()));
        (await DataAsync(await ann.GetAsync($"/api/v1/chats/{group}/members"))).EnumerateArray().Select(m => m.GetProperty("displayName").GetString())
            .Should().BeEquivalentTo(["Ann", "Cat", "Admin"]);
        (await WithinAsync(async () => !await BenHasGroupAsync())).Should().BeTrue("his organisation's copy follows");
        // Nor does a colleague bring him back by id.
        (await CodeAsync(await cat.PostAsJsonAsync($"/api/v1/chats/{group}/members", new { userIds = new[] { benThere }, history = 0 })))
            .Should().Be("external_access_blocked");
        // What is said later reaches his organisation's copy, but he no longer reads it.
        var benGroup = (await DataAsync(await ben.GetAsync("/api/v1/chats"))).EnumerateArray()
            .Single(c => c.GetProperty("title").GetString() == "Deal").GetProperty("id").GetGuid();
        var later = Guid.NewGuid();
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{group}/messages", new { clientMessageId = later, text = "Without Ben" }));
        var southId = (await DataAsync(await ben.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (southScope, southDb) = stack.Db(southId);
        await using (southScope)
        {
            (await WithinAsync(() => southDb.Messages.AsNoTracking().AnyAsync(m => m.ConversationId == benGroup && m.ClientMessageId == later))).Should().BeTrue();
        }

        (await MessagesAsync(ben, benGroup)).Should().NotContain(m => m.GetProperty("bodyText").GetString() == "Without Ben");
        (await CodeAsync(await SayAsync(ann, direct))).Should().Be("external_access_blocked");
        (await CodeAsync(await SayAsync(ben, benDirect))).Should().Be("external_access_blocked");
        (await CodeAsync(await ann.PostAsJsonAsync("/api/v1/chats/external", new { address = benUser.Email }))).Should().Be("external_access_blocked");
        (await CodeAsync(await ben.PostAsJsonAsync("/api/v1/chats/external", new { address = annUser.Email }))).Should().Be("external_access_blocked");
        (await CodeAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{group}/external-members", new { address = benUser.Email }))).Should().Be("external_access_blocked");
        (await DataAsync(await ann.GetAsync($"/api/v1/presence?ids={benThere}"))).GetArrayLength().Should().Be(0);

        // Unblocked: they can write to each other again.
        await DataAsync(await BlockAsync(admin, true));
        await DataAsync(await SayAsync(ann, direct));
        await DataAsync(await SayAsync(ben, benDirect));
    }

    [Fact]
    public async Task A_group_chat_takes_people_of_one_other_organisation_whose_copy_follows_its_people_and_messages()
    {
        var north = "gn-" + Guid.NewGuid().ToString("N")[..10];
        var south = "gs-" + Guid.NewGuid().ToString("N")[..10];
        var east = "ge-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.ServeTenant(north, "North");
        stack.BlueId.ServeTenant(south, "South");
        stack.BlueId.ServeTenant(east, "East");
        var annUser = TestUser.New(north, "Ann") with { Email = $"ann@{north}.test" };
        var benUser = TestUser.New(south, "Ben") with { Email = $"ben@{south}.test" };
        var eveUser = TestUser.New(east, "Eve") with { Email = $"eve@{east}.test" };
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var cat = stack.Client(stack.BlueId.Token(TestUser.New(north, "Cat")), "en");
        var ben = stack.Client(stack.BlueId.Token(benUser), "en");
        var eve = stack.Client(stack.BlueId.Token(eveUser), "en");
        await DataAsync(await ann.GetAsync("/api/v1/me"));
        var catId = (await DataAsync(await cat.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var dan = stack.Client(stack.BlueId.Token(TestUser.New(north, "Dan")), "en");
        var danId = (await DataAsync(await dan.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await DataAsync(await ben.GetAsync("/api/v1/me"));
        await DataAsync(await eve.GetAsync("/api/v1/me"));
        stack.BlueId.PutExternalPerson(benUser.Email!, south, benUser.Subject, "Ben");
        stack.BlueId.PutExternalPerson(eveUser.Email!, east, eveUser.Subject, "Eve");
        stack.BlueId.SetExternalAccess(north, south, true);
        stack.BlueId.SetExternalAccess(north, east, true);

        var group = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Launch", participantIds = new[] { catId, danId } })))
            .GetProperty("id").GetGuid();
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{group}/external-members", new { address = benUser.Email }));
        (await CodeAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{group}/external-members", new { address = eveUser.Email })))
            .Should().Be("external_group_one_organisation");


        // South gets its own copy: Ben, with stand-ins for Ann, Cat and Dan, under the same title.
        Guid benGroup = default;
        for (var i = 0; i < 100 && benGroup == default; i++)
        {
            benGroup = (await DataAsync(await ben.GetAsync("/api/v1/chats"))).EnumerateArray()
                .Where(c => c.GetProperty("title").GetString() == "Launch").Select(c => c.GetProperty("id").GetGuid()).FirstOrDefault();
            if (benGroup == default) await Task.Delay(100);
        }

        benGroup.Should().NotBe(default(Guid));
        (await DataAsync(await ben.GetAsync($"/api/v1/chats/{benGroup}/members"))).EnumerateArray().Select(m => m.GetProperty("displayName").GetString())
            .Should().BeEquivalentTo(["Ann", "Ben", "Cat", "Dan"]);
        // In each copy the people of the other organisation are marked external, for the trust badge (T-329).
        (await DataAsync(await ben.GetAsync($"/api/v1/chats/{benGroup}/members"))).EnumerateArray().Where(m => m.GetProperty("external").GetBoolean())
            .Select(m => m.GetProperty("displayName").GetString()).Should().BeEquivalentTo(["Ann", "Cat", "Dan"]);

        // Messages go both ways, to everyone in each copy.
        await DataAsync(await cat.PostAsJsonAsync($"/api/v1/chats/{group}/messages", new { clientMessageId = Guid.NewGuid(), text = "Hello South" }));
        await UntilAsync(ben, benGroup, m => m.Any(x => x.GetProperty("bodyText").GetString() == "Hello South"));
        // Added from outside, Ben answers only once he accepts (T-744: "Select Accept or Delete").
        (await DataAsync(await ben.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == benGroup)
            .GetProperty("externalState").GetInt32().Should().Be(1);
        var early = await ben.PostAsJsonAsync($"/api/v1/chats/{benGroup}/messages", new { clientMessageId = Guid.NewGuid(), text = "too soon" });
        (early.StatusCode, await CodeAsync(early)).Should().Be((HttpStatusCode.Conflict, "external_request_pending"));
        await DataAsync(await ben.PutAsJsonAsync($"/api/v1/chats/{benGroup}/external-request", new { blocked = false }));
        await DataAsync(await ben.PostAsJsonAsync($"/api/v1/chats/{benGroup}/messages", new { clientMessageId = Guid.NewGuid(), text = "Hello North" }));
        await UntilAsync(cat, group, m => m.Any(x => x.GetProperty("bodyText").GetString() == "Hello North"));

        // Renamed in North: South's copy follows. Cat leaves: South's stand-in for Cat goes.
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/chats/{group}/title", new { title = "Launch day" }));
        await DataAsync(await cat.PostAsync($"/api/v1/chats/{group}/leave", null));
        for (var i = 0; i < 100; i++)
        {
            var members = (await DataAsync(await ben.GetAsync($"/api/v1/chats/{benGroup}/members"))).EnumerateArray().Select(m => m.GetProperty("displayName").GetString()).ToList();
            var title = (await DataAsync(await ben.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == benGroup).GetProperty("title").GetString();
            if (!members.Contains("Cat") && title == "Launch day") break;
            await Task.Delay(100);
        }

        (await DataAsync(await ben.GetAsync($"/api/v1/chats/{benGroup}/members"))).EnumerateArray().Select(m => m.GetProperty("displayName").GetString())
            .Should().BeEquivalentTo(["Ann", "Ben", "Dan"]);

        // Ben leaves in his copy: North's copy lets his stand-in go.
        await DataAsync(await ben.PostAsync($"/api/v1/chats/{benGroup}/leave", null));
        for (var i = 0; i < 100 && (await DataAsync(await ann.GetAsync($"/api/v1/chats/{group}/members"))).EnumerateArray()
            .Any(m => m.GetProperty("displayName").GetString() == "Ben"); i++)
        {
            await Task.Delay(100);
        }

        (await DataAsync(await ann.GetAsync($"/api/v1/chats/{group}/members"))).EnumerateArray().Select(m => m.GetProperty("displayName").GetString())
            .Should().BeEquivalentTo(["Ann", "Dan"]);
        // T-831: people whose policy does not allow chats with other organisations may still join the chat until North restricts it.
        var northAdmin = stack.Client(stack.BlueId.Token(TestUser.New(north, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        await DataAsync(await northAdmin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 7, name = "Global", settings = new { } }));
        var inside = (await DataAsync(await northAdmin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = 7, name = "Inside only", settings = new { allowExternalChat = false } }))).GetProperty("id").GetGuid();
        var fayId = (await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New(north, "Fay")), "en").GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        var gusId = (await DataAsync(await stack.Client(stack.BlueId.Token(TestUser.New(north, "Gus")), "en").GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid();
        await DataAsync(await northAdmin.PostAsJsonAsync($"/api/v1/admin/policies/{inside}/assignments", new { userIds = new[] { fayId, gusId } }));
        (await DataAsync(await northAdmin.GetAsync("/api/v1/admin/messaging-settings"))).GetProperty("externalChatParticipantRestrictions").GetBoolean().Should().BeFalse();
        group = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Follow-up", participantIds = new[] { catId, danId } })))
            .GetProperty("id").GetGuid();
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{group}/external-members", new { address = benUser.Email }));
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{group}/members", new { userIds = new[] { fayId }, history = 0 }));
        // The chat is active (a message within two hours): turning the restriction on takes Fay out, not Ann who started it (T-831).
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{group}/messages", new { clientMessageId = Guid.NewGuid(), text = "plan" }));
        await DataAsync(await northAdmin.PostAsJsonAsync($"/api/v1/admin/policies/{inside}/assignments", new { userIds = new[] { (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid() } }));
        (await DataAsync(await northAdmin.PutAsJsonAsync("/api/v1/admin/messaging-settings",
            new { priorityAccountChatControl = false, externalChatParticipantRestrictions = true }))).GetProperty("externalChatParticipantRestrictions").GetBoolean().Should().BeTrue();
        (await DataAsync(await ann.GetAsync($"/api/v1/chats/{group}/members"))).EnumerateArray().Select(m => m.GetProperty("displayName").GetString())
            .Should().BeEquivalentTo(["Ann", "Ben", "Cat", "Dan"]);
        var restricted = await ann.PostAsJsonAsync($"/api/v1/chats/{group}/members", new { userIds = new[] { gusId }, history = 0 });
        (restricted.StatusCode, await CodeAsync(restricted)).Should().Be((HttpStatusCode.Forbidden, "external_chat_participant_restricted"));
        // A chat with no one from outside is not affected.
        await DataAsync(await ann.PostAsJsonAsync("/api/v1/chats/group", new { title = "Inside", participantIds = new[] { catId, gusId } }));
    }

    [Fact]
    public async Task A_meeting_invites_someone_of_another_organisation_by_address_who_answers_and_joins_through_the_host()
    {
        var north = "mn-" + Guid.NewGuid().ToString("N")[..10];
        var south = "ms-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.ServeTenant(north, "North");
        stack.BlueId.ServeTenant(south, "South");
        var annUser = TestUser.New(north, "Ann") with { Email = $"ann@{north}.test" };
        var benUser = TestUser.New(south, "Ben") with { Email = $"ben@{south}.test" };
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(benUser), "en");
        var northId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        await DataAsync(await ben.GetAsync("/api/v1/me"));
        stack.BlueId.PutExternalPerson(benUser.Email!, south, benUser.Subject, "Ben");
        stack.BlueId.SetExternalAccess(north, south, true);

        var start = DateTimeOffset.UtcNow.AddMinutes(-5);
        var meeting = await DataAsync(await ann.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Partner sync", startAt = start, endAt = start.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { email = benUser.Email, required = true }, new { email = "someone@example.test", required = false } },
        }));
        var meetingId = meeting.GetProperty("meeting").GetProperty("id").GetGuid();

        // Invited as himself: a person of the meeting (not an address), and the meeting is on his list at home.
        var invitees = meeting.GetProperty("meeting").GetProperty("invitees").EnumerateArray().ToList();
        invitees.Should().Contain(i => i.GetProperty("displayName").GetString() == "Ben" && i.GetProperty("userId").ValueKind != JsonValueKind.Null);
        invitees.Should().Contain(i => i.GetProperty("email").GetString() == "someone@example.test");
        var mine = (await DataAsync(await ben.GetAsync("/api/v1/external-meetings"))).EnumerateArray().Single();
        mine.GetProperty("meetingId").GetGuid().Should().Be(meetingId);
        mine.GetProperty("hostId").GetGuid().Should().Be(northId);
        mine.GetProperty("organizer").GetString().Should().Be("Ann");
        var conversationId = mine.GetProperty("conversationId").GetGuid();

        // Through the host: he reads and accepts it, then joins its call and gets the room's ticket.
        var benHost = stack.Client(stack.BlueId.Token(benUser), "en");
        benHost.DefaultRequestHeaders.Add("X-BlueChat-Host", northId.ToString());
        (await DataAsync(await benHost.GetAsync($"/api/v1/meetings/{meetingId}"))).GetProperty("title").GetString().Should().Be("Partner sync");
        // Its chat is his once he accepted, before anyone is in it (T-1018).
        var before = $"/api/v1/meetings/{meetingId}/outsider-chat";
        (await benHost.GetAsync(before)).StatusCode.Should().Be(HttpStatusCode.NotFound, "not accepted yet");
        await DataAsync(await benHost.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/response", new { response = 1 }));
        (await DataAsync(await ben.GetAsync("/api/v1/external-meetings"))).EnumerateArray().Single().GetProperty("response").GetInt32()
            .Should().Be(1);
        (await DataAsync(await benHost.GetAsync(before))).GetProperty("messages").GetArrayLength().Should().Be(0);
        (await DataAsync(await benHost.PostAsJsonAsync(before, new { clientMessageId = Guid.NewGuid(), text = "See you there" }))).GetProperty("mine").GetBoolean().Should().BeTrue();
        (await ben.GetAsync(before)).StatusCode.Should().Be(HttpStatusCode.NotFound, "only through the host");
        (await ann.GetAsync(before)).StatusCode.Should().Be(HttpStatusCode.NotFound, "Ann has the chat itself");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-xhost");
        var call = await DataAsync(await benHost.PostAsJsonAsync($"/api/v1/chats/{conversationId}/calls", new { video = false }));
        var callId = call.GetProperty("id").GetGuid();
        (await DataAsync(await benHost.PostAsync($"/api/v1/calls/{callId}/ticket", null))).GetProperty("participant").GetString()
            .Should().Be(mine.GetProperty("meId").GetGuid().ToString("N"));
        // The meeting's chat while he is in it (T-1015): what was written since he was invited, and he writes back as himself.
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{conversationId}/messages", new { clientMessageId = Guid.NewGuid(), text = "Welcome, Ben" }));
        var chatPath = $"/api/v1/calls/{callId}/outsider-chat";
        var page = await DataAsync(await benHost.GetAsync(chatPath));
        page.GetProperty("messages").EnumerateArray().Select(m => (m.GetProperty("senderName").GetString(), m.GetProperty("text").GetString(), m.GetProperty("mine").GetBoolean()))
            .Should().Equal(("Ben", "See you there", true), ("Ann", "Welcome, Ben", false));
        var message = new { clientMessageId = Guid.NewGuid(), text = " Hello <b>all</b> " };
        var written = await DataAsync(await benHost.PostAsJsonAsync(chatPath, message));
        (await DataAsync(await benHost.PostAsJsonAsync(chatPath, message))).GetProperty("id").GetGuid().Should().Be(written.GetProperty("id").GetGuid(), "sent again after a lost answer");
        (written.GetProperty("mine").GetBoolean(), written.GetProperty("guest").GetBoolean(), written.GetProperty("text").GetString()).Should().Be((true, false, "Hello <b>all</b>"));
        var atAnns = (await DataAsync(await ann.GetAsync($"/api/v1/chats/{conversationId}/messages?limit=20"))).GetProperty("messages").EnumerateArray()
            .Single(m => m.GetProperty("id").GetGuid() == written.GetProperty("id").GetGuid());
        atAnns.GetProperty("senderId").GetGuid().Should().Be(mine.GetProperty("meId").GetGuid());
        (await DataAsync(await benHost.GetAsync($"{chatPath}?after={page.GetProperty("cursor").GetInt64()}"))).GetProperty("messages").GetArrayLength().Should().Be(1);
        // Only for people of other organisations: Ann has the chat itself. And only through the host.
        (await ann.GetAsync(chatPath)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ben.GetAsync(chatPath)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Chat turned off in the meeting's options: no more of it.
        var options = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await DataAsync(await ann.GetAsync($"/api/v1/meetings/{meetingId}/options"))).GetRawText())!;
        options["chat"] = JsonSerializer.SerializeToElement((int)BlueChat.Application.Features.Meetings.MeetingChat.Off);
        await DataAsync(await ann.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/options", options));
        (await benHost.GetAsync(chatPath)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await benHost.GetAsync(before)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await benHost.PostAsJsonAsync(chatPath, new { clientMessageId = Guid.NewGuid(), text = "?" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Nothing else of the meeting through the host: not its chat's own routes, not its options.
        (await benHost.GetAsync($"/api/v1/chats/{conversationId}/messages")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await benHost.GetAsync($"/api/v1/meetings/{meetingId}/options")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // External access turned off: gone from his list, and nothing through the host.
        stack.BlueId.SetExternalAccess(north, south, false);
        stack.Api.Services.GetRequiredService<BlueChat.Infrastructure.Identity.ExternalAccess>().Forget();
        (await DataAsync(await ben.GetAsync("/api/v1/external-meetings"))).EnumerateArray().Should().BeEmpty();
        (await benHost.GetAsync($"/api/v1/meetings/{meetingId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Their_own_meeting_policy_decides_whose_meetings_people_join_with_their_account()
    {
        // T-666: "People can join external meetings hosted by" Anyone (default), Only people in trusted orgs, No one.
        var north = "jn-" + Guid.NewGuid().ToString("N")[..10];
        var south = "js-" + Guid.NewGuid().ToString("N")[..10];
        stack.BlueId.ServeTenant(north, "North");
        stack.BlueId.ServeTenant(south, "South");
        var annUser = TestUser.New(north, "Ann") with { Email = $"ann@{north}.test" };
        var benUser = TestUser.New(south, "Ben") with { Email = $"ben@{south}.test" };
        var ann = stack.Client(stack.BlueId.Token(annUser), "en");
        var ben = stack.Client(stack.BlueId.Token(benUser), "en");
        var southAdmin = stack.Client(stack.BlueId.Token(TestUser.New(south, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var northId = (await DataAsync(await ann.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        await DataAsync(await ben.GetAsync("/api/v1/me"));
        stack.BlueId.PutExternalPerson(benUser.Email!, south, benUser.Subject, "Ben");
        stack.BlueId.SetExternalAccess(north, south, true);
        stack.Api.Services.GetRequiredService<BlueChat.Infrastructure.Identity.ExternalAccess>().Forget();

        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-xjoin");
        var start = DateTimeOffset.UtcNow.AddMinutes(-5);
        var meeting = (await DataAsync(await ann.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Partner sync", startAt = start, endAt = start.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { email = benUser.Email, required = true } },
        }))).GetProperty("meeting");
        var conversationId = meeting.GetProperty("conversationId").GetGuid();
        var callId = (await DataAsync(await ann.PostAsJsonAsync($"/api/v1/chats/{conversationId}/calls", new { video = false }))).GetProperty("id").GetGuid();
        var benHost = stack.Client(stack.BlueId.Token(benUser), "en");
        benHost.DefaultRequestHeaders.Add("X-BlueChat-Host", northId.ToString());
        await DataAsync(await benHost.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        async Task RefusedAsync()
        {
            var response = await benHost.PostAsync($"/api/v1/calls/{callId}/ticket", null);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("external_meeting_join_blocked");
        }

        // South's default meeting policy: No one; then trusted organisations only, which North is once direct connect reaches it.
        var policy = (await DataAsync(await southAdmin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = 1, name = "Global", settings = new { externalMeetingJoin = "Disabled" } }))).GetProperty("id").GetGuid();
        await RefusedAsync();
        await DataAsync(await southAdmin.PutAsJsonAsync($"/api/v1/admin/policies/{policy}",
            new { type = 1, name = "Global", settings = new { externalMeetingJoin = "EnabledForTrustedOrgs" } }));
        await RefusedAsync();
        stack.BlueId.SetDirectConnect(north, south, true);
        stack.Api.Services.GetRequiredService<BlueChat.Infrastructure.Identity.ExternalAccess>().Forget();
        await DataAsync(await benHost.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        // North's own people are never held by South's policy: Ann joins her meeting whatever it says.
        await DataAsync(await southAdmin.PutAsJsonAsync($"/api/v1/admin/policies/{policy}",
            new { type = 1, name = "Global", settings = new { externalMeetingJoin = "Disabled" } }));
        await RefusedAsync();
        await DataAsync(await ann.PostAsync($"/api/v1/calls/{callId}/ticket", null));
    }
}
