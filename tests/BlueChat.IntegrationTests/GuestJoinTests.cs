using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Calls;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Media;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Anonymous guests join a meeting by its link with a name (T-178, docs/00 D47).</summary>
[Collection(StackCollection.Name)]
public sealed class GuestJoinTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    /// <summary>The guest's browser: no session, its pass in a header from the second call on.</summary>
    private sealed class Guest(HttpClient client, string code, string passcode, string name)
    {
        public string? Pass { get; private set; }

        public bool Consent { get; set; }

        /// <summary>What the guest's browser says about itself (T-515): its user agent, and whether it is under automation.</summary>
        public string? UserAgent { get; init; }

        public bool Automated { get; init; }

        /// <summary>The address and one-time code a guest gives when the meeting asks them to verify (T-605).</summary>
        public string? Email { get; set; }

        public string? EmailCode { get; set; }

        /// <summary>What the guest typed for the CAPTCHA (T-758).</summary>
        public string? Captcha { get; set; }

        public async Task<HttpResponseMessage> TryJoinAsync(string? withPasscode = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/guest/meetings/{code}/join")
            {
                Content = JsonContent.Create(new { name, passcode = withPasscode ?? passcode, consent = Consent, automated = Automated, email = Email, emailCode = EmailCode, captcha = Captcha }),
            };
            if (UserAgent is not null)
            {
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            }

            if (Pass is not null)
            {
                request.Headers.Add(GuestPasses.Header, Pass);
            }

            return await client.SendAsync(request);
        }

        public async Task<JsonElement> JoinAsync()
        {
            var data = await DataAsync(await TryJoinAsync());
            Pass = data.GetProperty("pass").GetString();
            return data;
        }
    }

    private static GuestState State(JsonElement join) => (GuestState)join.GetProperty("state").GetInt32();

    /// <summary>The subject and text of the mail sent to an address, once the meeting mails have gone out (T-605).</summary>
    private async Task<string> MailToAsync(string address)
    {
        using var http = new HttpClient { BaseAddress = stack.MailApi };
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<BlueChat.Infrastructure.Meetings.MeetingMails>(stack.Api.Services).RunAsync(CancellationToken.None);
            var search = await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + address)}");
            var ids = search.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("ID").GetString()!).ToList();
            if (ids.Count > 0)
            {
                var message = await http.GetFromJsonAsync<JsonElement>($"/api/v1/message/{ids[0]}");
                return message.GetProperty("Subject").GetString() + "\n" + message.GetProperty("Text").GetString();
            }

            DateTime.UtcNow.Should().BeBefore(deadline, "the code's mail should arrive");
            await Task.Delay(200);
        }
    }

    [Fact]
    public async Task A_guest_keeps_the_role_set_in_the_meeting_and_after_a_guest_is_removed_new_guests_wait_in_the_lobby()
    {
        var tenant = "guest-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-guest2");

        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Open house", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat, code, passcode) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(),
            meeting.GetProperty("joinCode").GetString()!, created.GetProperty("passcode").GetString()!);
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Everyone", presenters = "Everyone", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
        }));
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        var vy = new Guest(stack.Client(language: "en"), code, passcode, "Vy");
        var admitted = await vy.JoinAsync();
        State(admitted).Should().Be(GuestState.Admitted, "everyone goes straight in");
        var vyId = Guid.ParseExact(admitted.GetProperty("ticket").GetProperty("participant").GetString()!, "N");
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/calls/{callId}/participants/{vyId}/role", new { role = (int)CallRole.Attendee }));
        ((CallRole)(await vy.JoinAsync()).GetProperty("ticket").GetProperty("role").GetInt32()).Should().Be(CallRole.Attendee, "the role set in the meeting stays");

        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "Remove", userIds = new[] { vyId } }));
        State(await new Guest(stack.Client(language: "en"), code, passcode, "Vy again").JoinAsync()).Should()
            .Be(GuestState.Lobby, "a removed guest dropping their pass is someone new: new guests wait now");
    }

    [Fact]
    public async Task A_guest_reads_and_writes_the_meetings_chat_while_in_the_meeting_and_colleagues_see_the_name_they_gave()
    {
        // T-1001: "On for everyone": "All participants can read and send chat messages"; anonymous participants have no chat before and after the meeting.
        var tenant = "guest-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-guest-chat");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Supplier talk", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
            invitees = new object[] { new { userId = an.Id, required = true } },
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat, code, passcode) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(),
            meeting.GetProperty("joinCode").GetString()!, created.GetProperty("passcode").GetString()!);
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Everyone", presenters = "Everyone", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
            cartCaptions = true,
        }));
        async Task<JsonElement> SayAsync(string text) =>
            await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/messages", new { clientMessageId = Guid.NewGuid(), text }));
        await SayAsync("Our price limit is secret");
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        var web = stack.Client(language: "en");
        var guest = new Guest(web, code, passcode, "Nam");
        var joined = await guest.JoinAsync();
        joined.GetProperty("chat").GetBoolean().Should().BeTrue();
        joined.GetProperty("ticket").GetProperty("cartCaptions").GetBoolean().Should().BeTrue("a guest may turn captions on too (T-1038)");
        async Task<HttpResponseMessage> AskAsync(HttpMethod method, object? body = null, long after = 0, string? pass = null)
        {
            using var request = new HttpRequestMessage(method, $"/api/v1/guest/calls/{callId}/chat" + (method == HttpMethod.Get ? $"?after={after}" : ""));
            request.Headers.Add(GuestPasses.Header, pass ?? guest.Pass);
            request.Content = body is null ? null : JsonContent.Create(body);
            return await web.SendAsync(request);
        }

        static string[] Texts(JsonElement page) => [.. page.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("text").GetString()!)];
        var hello = await SayAsync("Welcome, Nam");
        var page = await DataAsync(await AskAsync(HttpMethod.Get));
        Texts(page).Should().Equal(["Welcome, Nam"], "what was written before they came is not theirs");
        page.GetProperty("messages")[0].GetProperty("senderName").GetString().Should().Be("Organiser");

        // The same message sent again after a lost answer is stored once.
        var message = new { clientMessageId = Guid.NewGuid(), text = "  Good morning <b>all</b>  " };
        var sent = await DataAsync(await AskAsync(HttpMethod.Post, message));
        (await DataAsync(await AskAsync(HttpMethod.Post, message))).GetProperty("id").GetGuid().Should().Be(sent.GetProperty("id").GetGuid());
        (sent.GetProperty("mine").GetBoolean(), sent.GetProperty("guest").GetBoolean(), sent.GetProperty("text").GetString()).Should().Be((true, true, "Good morning <b>all</b>"));

        var seen = (await DataAsync(await an.Client.GetAsync($"/api/v1/chats/{chat}/messages?limit=20"))).GetProperty("messages").EnumerateArray()
            .Single(m => m.GetProperty("id").GetGuid() == sent.GetProperty("id").GetGuid());
        seen.GetProperty("guestName").GetString().Should().Be("Nam");
        seen.GetProperty("bodyHtml").GetString().Should().NotContain("<b>");
        var listed = (await DataAsync(await an.Client.GetAsync("/api/v1/chats"))).EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == chat);
        listed.GetProperty("lastSenderName").GetString().Should().Be("Nam");
        var found = await DataAsync(await an.Client.GetAsync("/api/v1/search?scope=messages&q=morning"));
        found.GetRawText().Should().Contain("\"senderName\":\"Nam\"");

        // Only what is new or changed since the last answer: an edited message comes again.
        var cursor = (await DataAsync(await AskAsync(HttpMethod.Get))).GetProperty("cursor").GetInt64();
        Texts(await DataAsync(await AskAsync(HttpMethod.Get, after: cursor))).Should().BeEmpty();
        (await org.Client.PutAsJsonAsync($"/api/v1/chats/{chat}/messages/{hello.GetProperty("id").GetGuid()}", new { text = "Welcome, everyone" })).EnsureSuccessStatusCode();
        Texts(await DataAsync(await AskAsync(HttpMethod.Get, after: cursor))).Should().Equal("Welcome, everyone");

        await RefusedAsync(await AskAsync(HttpMethod.Post, new { clientMessageId = Guid.NewGuid(), text = " " }), HttpStatusCode.BadRequest, "validation_failed");
        await RefusedAsync(await AskAsync(HttpMethod.Get, pass: "made-up"), HttpStatusCode.NotFound, "call_not_found");
        HttpResponseMessage last = null!;
        for (var i = 0; i < GuestChats.MaxInWindow; i++)
        {
            last = await AskAsync(HttpMethod.Post, new { clientMessageId = Guid.NewGuid(), text = "again " + i });
        }

        await RefusedAsync(last, HttpStatusCode.TooManyRequests, "rate_limited");

        // The organiser's policy "On for everyone but anonymous users": they "can't read or send any messages".
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var policy = await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "No guests in chat", settings = new { anonymousMeetingChat = false } }));
        await RefusedAsync(await AskAsync(HttpMethod.Get), HttpStatusCode.Forbidden, "meeting_chat_off");
        await RefusedAsync(await AskAsync(HttpMethod.Post, new { clientMessageId = Guid.NewGuid(), text = "hello?" }), HttpStatusCode.Forbidden, "meeting_chat_off");
        (await guest.JoinAsync()).GetProperty("chat").GetBoolean().Should().BeFalse();
        (await admin.PutAsJsonAsync($"/api/v1/admin/policies/{policy.GetProperty("id").GetGuid()}",
            new { type = (int)PolicyType.Meeting, name = "Guests in chat", settings = new { anonymousMeetingChat = true } })).EnsureSuccessStatusCode();
        (await AskAsync(HttpMethod.Get)).EnsureSuccessStatusCode();

        // Removed from the meeting: the chat is closed to them.
        var guestId = Guid.ParseExact(joined.GetProperty("ticket").GetProperty("participant").GetString()!, "N");
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/moderate", new { action = "Remove", userIds = new[] { guestId } }));
        await RefusedAsync(await AskAsync(HttpMethod.Get), HttpStatusCode.NotFound, "call_not_found");
    }

    [Fact]
    public async Task An_anonymous_person_starts_the_meeting_when_the_organisers_meeting_policy_allows_it()
    {
        // T-645: AllowAnonymousUsersToStartMeeting "Determines whether anonymous users can initiate a meeting".
        var tenant = "guest-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-guest-start");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Open door", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meeting = created.GetProperty("meeting");
        var (chat, code, passcode) = (meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!,
            created.GetProperty("passcode").GetString()!);

        // Off by default: the guest waits for someone of the organisation.
        var guest = new Guest(stack.Client(language: "en"), code, passcode, "Kim");
        State(await guest.JoinAsync()).Should().Be(GuestState.NotStarted);

        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.Meeting, name = "Open", settings = new { allowAnonymousUsersToStartMeeting = true } }));
        // Now the guest's arrival opens the room, on the organiser's behalf, and the guest waits in its lobby.
        State(await guest.JoinAsync()).Should().Be(GuestState.Lobby);
        var call = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }));
        call.GetProperty("startedBy").GetGuid().Should().Be(org.Id);
        call.GetProperty("participants").EnumerateArray().Count(p => p.TryGetProperty("guest", out var g) && g.GetBoolean()).Should().Be(1);
    }

    [Fact]
    public async Task A_guest_asking_to_join_several_times_at_once_waits_once_and_every_answer_says_so()
    {
        var tenant = "guest-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-guest3");

        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Busy door", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meeting = created.GetProperty("meeting");
        var (chat, code, passcode) = (meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!,
            created.GetProperty("passcode").GetString()!);
        // Opened before the start: the guest has a pass, then the meeting starts.
        var guest = new Guest(stack.Client(language: "en"), code, passcode, "Kim");
        State(await guest.JoinAsync()).Should().Be(GuestState.NotStarted);
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        // The page asks on opening and on a click at once (BUG-129): every answer is "in the lobby", one place is kept.
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => guest.TryJoinAsync()));
        foreach (var answer in answers)
        {
            answer.StatusCode.Should().Be(HttpStatusCode.OK);
            State(await DataAsync(answer)).Should().Be(GuestState.Lobby);
        }

        var call = await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}"));
        call.GetProperty("participants").EnumerateArray().Count(p => p.TryGetProperty("guest", out var g) && g.GetBoolean()).Should().Be(1);
    }

    [Fact]
    public async Task Guests_whose_browser_looks_automated_wait_apart_in_the_lobby_or_are_turned_away_as_the_organisers_policy_says()
    {
        // T-515: by default a suspected bot waits whatever the lobby settings say and is let in only by name, then marked until an
        // organiser says it is a person; a policy may turn suspected bots away, or not look for them at all.
        var tenant = "guest-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var org = await PersonAsync(tenant, "Organiser");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-guest-bots");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Open day", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat, code, passcode) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(),
            meeting.GetProperty("joinCode").GetString()!, created.GetProperty("passcode").GetString()!);
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Everyone", presenters = "Organization", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
        }));
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        const string Browser = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36";
        var person = new Guest(stack.Client(language: "en"), code, passcode, "Visitor Vy") { UserAgent = Browser };
        State(await person.JoinAsync()).Should().Be(GuestState.Admitted, "the lobby lets everyone past it");
        var headless = new Guest(stack.Client(language: "en"), code, passcode, "Note taker")
        {
            UserAgent = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) HeadlessChrome/140.0 Safari/537.36",
        };
        State(await headless.JoinAsync()).Should().Be(GuestState.Lobby, "a suspected bot waits whatever the lobby settings say");
        var driven = new Guest(stack.Client(language: "en"), code, passcode, "Recorder") { UserAgent = Browser, Automated = true };
        State(await driven.JoinAsync()).Should().Be(GuestState.Lobby);

        async Task<Dictionary<string, JsonElement>> GuestsAsync() =>
            (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("participants").EnumerateArray()
                .Where(p => p.GetProperty("guest").GetBoolean()).ToDictionary(p => p.GetProperty("displayName").GetString()!);
        var guests = await GuestsAsync();
        guests.ToDictionary(g => g.Key, g => g.Value.GetProperty("suspectedBot").GetBoolean())
            .Should().BeEquivalentTo(new Dictionary<string, bool> { ["Visitor Vy"] = false, ["Note taker"] = true, ["Recorder"] = true });

        // "Let everyone in" leaves them waiting; letting one in by name works, and an organiser can then clear the mark.
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = Array.Empty<Guid>(), admit = true }));
        State(await headless.JoinAsync()).Should().Be(GuestState.Lobby);
        var noteTaker = guests["Note taker"].GetProperty("userId").GetGuid();
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = new[] { noteTaker }, admit = true }));
        State(await headless.JoinAsync()).Should().Be(GuestState.Admitted);
        var attendee = await PersonAsync(tenant, "Attendee");
        await RefusedAsync(await attendee.Client.PostAsync($"/api/v1/calls/{callId}/participants/{noteTaker}/not-bot", null),
            HttpStatusCode.NotFound, "call_not_found");
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/participants/{noteTaker}/not-bot", null));
        (await GuestsAsync())["Note taker"].GetProperty("suspectedBot").GetBoolean().Should().BeFalse();
        await RefusedAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/participants/{noteTaker}/not-bot", null),
            HttpStatusCode.NotFound, "call_participant_not_found");

        // The policy turns suspected bots away; a person still comes in.
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 1, name = "Global",
            settings = new { externalBotAccessMode = "BlockDetectedBots" } }));
        await RefusedAsync(await new Guest(stack.Client(language: "en"), code, passcode, "Scraper") { UserAgent = "python-requests/2.32" }.TryJoinAsync(),
            HttpStatusCode.Forbidden, "meeting_bots_blocked");
        State(await new Guest(stack.Client(language: "en"), code, passcode, "Visitor Vu") { UserAgent = Browser }.JoinAsync()).Should().Be(GuestState.Admitted);

        // All three are on the security detections report (T-525), with the browser that gave them away.
        var report = await DataAsync(await admin.GetAsync("/api/v1/admin/security-detections"));
        report.GetProperty("items").EnumerateArray().Select(item => (item.GetProperty("kind").GetInt32(), item.GetProperty("subject").GetString(),
                item.GetProperty("callId").GetGuid() == callId))
            .Should().Equal((3, "Scraper", true), (2, "Recorder", true), (2, "Note taker", true));
        report.GetProperty("items")[0].GetProperty("detail").GetString().Should().Be("python-requests/2.32");
        report.GetProperty("items")[1].GetProperty("detail").GetString().Should().Be(Browser);
    }

    [Fact]
    public async Task A_guest_solves_a_captcha_when_the_organisers_meeting_policy_asks_for_one()
    {
        // T-758: CaptchaVerificationForMeetingJoin AnonymousUsersAndUntrustedOrganizations.
        var tenant = "guest-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var org = await PersonAsync(tenant, "Organiser");
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 1, name = "Global",
            settings = new { captchaVerificationForMeetingJoin = "AnonymousUsersAndUntrustedOrganizations" } }));
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Open day", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meeting = created.GetProperty("meeting");
        var (id, code, passcode) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!, created.GetProperty("passcode").GetString()!);
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        async Task PlantAsync(string answer)
        {
            // The picture cannot be read back here: give the stored challenge a known answer.
            var (scope, db) = stack.Db(tenantId);
            await using (scope)
            {
                var captcha = await db.GuestCaptchas.SingleAsync(c => c.MeetingId == id);
                captcha.AnswerHash = BlueChat.Application.Features.Calls.GuestCaptchas.Hash(captcha.GuestId, answer);
                await db.SaveChangesAsync();
            }
        }

        var guest = new Guest(stack.Client(language: "en"), code, passcode, "Visitor Vy");
        var asked = await guest.JoinAsync();
        State(asked).Should().Be(GuestState.CaptchaRequired);
        var picture = asked.GetProperty("captchaImage").GetString()!;
        picture.Should().StartWith("data:image/png;base64,");

        // A wrong answer brings another picture; the right one (any case, spaces ignored) lets them on, and they are not asked again.
        await PlantAsync("ACE42");
        guest.Captcha = "XXXXX";
        var again = await guest.JoinAsync();
        State(again).Should().Be(GuestState.CaptchaRequired);
        again.GetProperty("captchaImage").GetString().Should().NotBe(picture);
        await PlantAsync("ACE42");
        guest.Captcha = "ace 42";
        State(await guest.JoinAsync()).Should().Be(GuestState.NotStarted);
        guest.Captcha = null;
        State(await guest.JoinAsync()).Should().Be(GuestState.NotStarted);

        // Five wrong answers in ten minutes and a new guest is refused for a while.
        var other = new Guest(stack.Client(language: "en"), code, passcode, "Bot");
        await other.JoinAsync();
        other.Captcha = "XXXXX";
        for (var i = 0; i < 4; i++)
        {
            State(await other.JoinAsync()).Should().Be(GuestState.CaptchaRequired);
        }

        await RefusedAsync(await other.TryJoinAsync(), HttpStatusCode.BadRequest, "guest_captcha_attempts");
    }

    [Fact]
    public void A_captcha_picture_is_a_valid_greyscale_png()
    {
        var png = BlueChat.Infrastructure.Calls.CaptchaImage.Png("ACE42");
        png[..8].Should().Equal(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A);
        var (offset, pixels) = (8, new MemoryStream());
        while (offset < png.Length)
        {
            var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
            var typed = png.AsSpan(offset + 4, 4 + length);
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset + 8 + length))
                .Should().Be(BlueChat.Infrastructure.Calls.CaptchaImage.Crc32(typed));
            var type = System.Text.Encoding.ASCII.GetString(typed[..4]);
            if (type == "IHDR")
            {
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(typed[4..]).Should().Be(BlueChat.Infrastructure.Calls.CaptchaImage.Width);
            }
            else if (type == "IDAT")
            {
                using var zlib = new System.IO.Compression.ZLibStream(new MemoryStream(typed[4..].ToArray()), System.IO.Compression.CompressionMode.Decompress);
                zlib.CopyTo(pixels);
            }

            offset += 12 + length;
        }

        var rows = pixels.ToArray();
        rows.Length.Should().Be((BlueChat.Infrastructure.Calls.CaptchaImage.Width + 1) * BlueChat.Infrastructure.Calls.CaptchaImage.Height);
        rows.Count(b => b < 100).Should().BeGreaterThan(400, "the characters are drawn");
        BlueChat.Infrastructure.Calls.CaptchaImage.Crc32("123456789"u8).Should().Be(0xCBF43926u);
    }

    [Fact]
    public async Task A_guest_agrees_to_the_meetings_consent_message_before_the_lobby()
    {
        // T-495: the organiser's meeting policy asks for consent; a guest agrees before knocking, once per call.
        var tenant = "guest-" + Guid.NewGuid().ToString("N")[..10];
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var org = await PersonAsync(tenant, "Organiser");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-guest-consent");
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 1, name = "Global",
            settings = new { requirePreMeetingConsent = true, preMeetingConsentMessage = "Recorded for training." } }));
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Open day", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meeting = created.GetProperty("meeting");
        var (chat, code, passcode) = (meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!,
            created.GetProperty("passcode").GetString()!);
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/ticket", new { consent = true }));

        var guest = new Guest(stack.Client(language: "en"), code, passcode, "Visitor Vy");
        var asked = await guest.JoinAsync();
        (State(asked), asked.GetProperty("consentMessage").GetString()).Should().Be((GuestState.ConsentRequired, "Recorded for training."));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("participants").EnumerateArray()
            .Any(p => p.GetProperty("guest").GetBoolean()).Should().BeFalse("nobody knocks before agreeing");

        guest.Consent = true;
        State(await guest.JoinAsync()).Should().Be(GuestState.Lobby);
        guest.Consent = false;
        State(await guest.JoinAsync()).Should().Be(GuestState.Lobby, "agreed once for this call");
    }

    [Fact]
    public async Task A_guest_waits_for_the_meeting_to_start_then_in_the_lobby_and_joins_as_an_unverified_attendee_once_let_in()
    {
        var tenant = "guest-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-guest");

        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Open day", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat, code, passcode) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(),
            meeting.GetProperty("joinCode").GetString()!, created.GetProperty("passcode").GetString()!);
        // People of the organisation present; anyone outside it (anonymous guests too) attends.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Organization", presenters = "Organization", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
        }));
        var guest = new Guest(stack.Client(language: "en"), code, passcode, "  Visitor Vy ");

        // A wrong passcode reads like a wrong link; before anyone of the organisation starts it, the guest waits.
        await RefusedAsync(await guest.TryJoinAsync("000000"), HttpStatusCode.NotFound, "meeting_not_found");
        var waiting = await guest.JoinAsync();
        (State(waiting), waiting.GetProperty("title").GetString()).Should().Be((GuestState.NotStarted, "Open day"));

        // Started: the guest knocks and waits in the lobby (only "Everyone" lets anonymous people past it).
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        State(await guest.JoinAsync()).Should().Be(GuestState.Lobby);
        var call = await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}"));
        var knocking = call.GetProperty("participants").EnumerateArray().Single(p => p.GetProperty("guest").GetBoolean());
        knocking.GetProperty("displayName").GetString().Should().Be("Visitor Vy");
        ((CallResponse)knocking.GetProperty("response").GetInt32()).Should().Be(CallResponse.Lobby);
        var guestId = knocking.GetProperty("userId").GetGuid();

        // The organiser's lobby chat reaches the waiting guest with each answer (T-732).
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby/messages", new { text = "Starting in five minutes" }));
        var told = (await guest.JoinAsync()).GetProperty("lobbyMessages").EnumerateArray().Single();
        (told.GetProperty("text").GetString(), told.GetProperty("senderName").GetString()).Should().Be(("Starting in five minutes", "Organiser"));

        // Let in: a ticket as an attendee, under the guest's own id and name; asking again (reconnecting) keeps the same id.
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = new[] { guestId }, admit = true }));
        var admitted = await guest.JoinAsync();
        State(admitted).Should().Be(GuestState.Admitted);
        var ticket = admitted.GetProperty("ticket");
        ((CallRole)ticket.GetProperty("role").GetInt32()).Should().Be(CallRole.Attendee);
        ticket.GetProperty("participant").GetString().Should().Be(guestId.ToString("N"));
        var claims = JsonDocument.Parse(Convert.FromBase64String(Pad(ticket.GetProperty("ticket").GetString()!.Split('.')[1]))).RootElement;
        claims.GetProperty("name").GetString().Should().Be("Visitor Vy");
        (await guest.JoinAsync()).GetProperty("ticket").GetProperty("participant").GetString().Should().Be(guestId.ToString("N"));

        // The guest's browser reports their connection's quality with the pass (T-242); without it, nothing is taken.
        var sample = new { from = DateTimeOffset.UtcNow.AddMinutes(-1), to = DateTimeOffset.UtcNow, audioPackets = 3000, rttMsAvg = 40.0, rttMsMax = 80.0,
            lossUpAvg = 0.0, lossDownAvg = 0.01, jitterMsAvg = 5.0, connection = "udp" };
        (await stack.Client(language: "en").PostAsJsonAsync($"/api/v1/guest/calls/{callId}/quality", sample)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        using (var withPass = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/guest/calls/{callId}/quality") { Content = JsonContent.Create(sample) })
        {
            withPass.Headers.Add(GuestPasses.Header, guest.Pass);
            (await stack.Client(language: "en").SendAsync(withPass)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var (qualityScope, qualityDb) = stack.Db((await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid());
        await using (qualityScope)
        {
            (await qualityDb.CallQualityReports.CountAsync(r => r.CallId == callId && r.UserId == guestId)).Should().Be(1);
        }

        // When the meeting ends the guest may rate it (T-804), with the pass; the organisation can turn that off (FeedbackSurveyForAnonymousUsers).
        admitted.GetProperty("survey").GetBoolean().Should().BeTrue();
        async Task<HttpResponseMessage> GuestRateAsync(object body, bool withPass = true)
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/guest/calls/{callId}/rating") { Content = JsonContent.Create(body) };
            if (withPass) message.Headers.Add(GuestPasses.Header, guest.Pass);
            return await stack.Client(language: "en").SendAsync(message);
        }

        (await GuestRateAsync(new { rating = 5 }, withPass: false)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await GuestRateAsync(new { rating = 1, comment = "Could not hear the organiser" })).StatusCode.Should().Be(HttpStatusCode.OK);
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        (await DataAsync(await admin.GetAsync("/api/v1/admin/meeting-settings"))).GetProperty("feedbackSurveyForAnonymousUsers").GetBoolean().Should().BeTrue();
        (await org.Client.PutAsJsonAsync("/api/v1/admin/meeting-settings", new { feedbackSurveyForAnonymousUsers = false })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await DataAsync(await admin.PutAsJsonAsync("/api/v1/admin/meeting-settings", new { feedbackSurveyForAnonymousUsers = false })))
            .GetProperty("feedbackSurveyForAnonymousUsers").GetBoolean().Should().BeFalse();
        await RefusedAsync(await GuestRateAsync(new { rating = 5 }), HttpStatusCode.Forbidden, "call_survey_off");
        (await guest.JoinAsync()).GetProperty("survey").GetBoolean().Should().BeFalse();
        var (ratingScope2, ratingDb) = stack.Db((await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid());
        await using (ratingScope2)
        {
            (await ratingDb.CallRatings.SingleAsync(r => r.CallId == callId && r.UserId == guestId)).Comment.Should().Be("Could not hear the organiser");
        }

        // In the room, the guest is on the attendance report under the name they gave (T-176).
        await using (var valkey = await ConnectionMultiplexer.ConnectAsync(stack.ValkeyConnection))
        {
            await MediaNodes.ReportAsync(valkey.GetDatabase(), new MediaNodeInfo("node-guest", "wss://node-guest.media.test/media/ws", 0, 300, DateTimeOffset.UtcNow),
                new Dictionary<Guid, int>());
            await MediaNodes.ReportPeopleAsync(valkey.GetDatabase(), "node-guest", callId, [org.Id, guestId]);
        }

        await using (var sweepScope = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.CreateAsyncScope(stack.Api.Services))
        {
            await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<CallSweep>(sweepScope.ServiceProvider)
                .RunAsync(DateTimeOffset.UtcNow, CancellationToken.None);
        }

        (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}/attendance"))).GetProperty("people").EnumerateArray()
            .Select(p => p.GetProperty("displayName").GetString()).Should().Contain("Visitor Vy");

        // The pass opens nothing else: no chat of the meeting, no call through the signed-in routes.
        var anonymous = stack.Client(language: "en");
        anonymous.DefaultRequestHeaders.Add(GuestPasses.Header, guest.Pass);
        (await anonymous.GetAsync($"/api/v1/chats/{chat}/messages")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync($"/api/v1/calls/{callId}")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Turned away: the guest learns it and is not let back into this call.
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = new[] { guestId }, admit = false }));
        var other = new Guest(stack.Client(language: "en"), code, passcode, "Second");
        State(await other.JoinAsync()).Should().Be(GuestState.Lobby);
        var otherId = (await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}"))).GetProperty("participants").EnumerateArray()
            .Single(p => p.GetProperty("displayName").GetString() == "Second").GetProperty("userId").GetGuid();
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{callId}/lobby", new { userIds = new[] { otherId }, admit = false }));
        State(await other.JoinAsync()).Should().Be(GuestState.Denied);

        // The organiser's meeting policy can shut anonymous people out.
        var (scope, db) = stack.Db((await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid());
        await using (scope)
        {
            var policy = new Policy { Type = PolicyType.Meeting, Name = "No anonymous", Settings = """{"allowAnonymousUsersToJoinMeeting":false}""" };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        await RefusedAsync(await new Guest(stack.Client(language: "en"), code, passcode, "Third").TryJoinAsync(), HttpStatusCode.Forbidden,
            "anonymous_join_disabled");
    }

    [Fact]
    public async Task With_everyone_bypassing_the_lobby_a_guest_goes_straight_in_and_presents_only_when_everyone_may()
    {
        var tenant = "guest-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-guest");

        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Town", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Everyone", presenters = "Everyone", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true,
        }));
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        var guest = new Guest(stack.Client(language: "en"), meeting.GetProperty("joinCode").GetString()!, created.GetProperty("passcode").GetString()!, "Walk-in");
        var join = await guest.JoinAsync();
        State(join).Should().Be(GuestState.Admitted);
        ((CallRole)join.GetProperty("ticket").GetProperty("role").GetInt32()).Should().Be(CallRole.Presenter);
        ((CallPermissions)join.GetProperty("ticket").GetProperty("permissions").GetInt32()).Should().HaveFlag(CallPermissions.ScreenShare)
            .And.NotHaveFlag(CallPermissions.Moderate);

        // With a watermark (T-596), a guest by link has no address to draw: they hear the meeting only.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Everyone", presenters = "Everyone", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = false, allowForwarding = true, watermarkVideo = true,
        }));
        var marked = await new Guest(stack.Client(language: "en"), meeting.GetProperty("joinCode").GetString()!, created.GetProperty("passcode").GetString()!,
            "Watcher").JoinAsync();
        ((CallPermissions)marked.GetProperty("ticket").GetProperty("permissions").GetInt32()).Should().HaveFlag(CallPermissions.AudioOnly)
            .And.NotHaveFlag(CallPermissions.Camera).And.NotHaveFlag(CallPermissions.ScreenShare);

        // Locked meetings take no new guest.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new
        {
            lobbyBypass = "Everyone", presenters = "Everyone", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = true, hideAttendeeNames = false, allowForwarding = true,
        }));
        await RefusedAsync(await new Guest(stack.Client(language: "en"), meeting.GetProperty("joinCode").GetString()!, created.GetProperty("passcode").GetString()!,
            "Late").TryJoinAsync(), HttpStatusCode.Forbidden, "meeting_locked");
        _ = callId;
    }

    [Fact]
    public async Task A_meeting_that_verifies_guests_mails_them_a_code_and_lets_them_on_only_with_it()
    {
        // T-605 (Microsoft Support "Meeting options in Microsoft Teams", read 2026-12-15).
        var tenant = "guest-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-verify");
        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Partners", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid());
        var options = System.Text.Json.Nodes.JsonNode.Parse((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!.AsObject();
        options["verifyGuests"] = true;
        options["lobbyBypass"] = "Everyone";
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }));
        var guest = new Guest(stack.Client(language: "en"), meeting.GetProperty("joinCode").GetString()!, created.GetProperty("passcode").GetString()!, "Vendor");

        State(await guest.JoinAsync()).Should().Be(GuestState.VerificationRequired);
        var address = $"vendor-{tenant}@example.test";
        guest.Email = address;
        State(await guest.JoinAsync()).Should().Be(GuestState.CodeSent);
        // Asking again at once does not mail another code.
        State(await guest.JoinAsync()).Should().Be(GuestState.CodeSent);
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            (await db.MeetingMails.CountAsync(m => m.MeetingId == id && m.Method == "VERIFY")).Should().Be(1);
            (await db.GuestVerifications.SingleAsync(v => v.MeetingId == id)).Email.Should().Be(address);
        }

        // The code comes in the mail, and only there (the database keeps its hash).
        var mail = await MailToAsync(address);
        mail.Should().Contain("Partners");
        var code = System.Text.RegularExpressions.Regex.Match(mail, @"\b(\d{6})\b").Groups[1].Value;
        code.Should().HaveLength(6);
        guest.EmailCode = code == "000000" ? "000001" : "000000";
        await RefusedAsync(await guest.TryJoinAsync(), HttpStatusCode.BadRequest, "guest_code_invalid");
        guest.EmailCode = code;
        State(await guest.JoinAsync()).Should().Be(GuestState.Admitted);
        // Verified once, the guest's pass is enough when they come back.
        guest.Email = null;
        guest.EmailCode = null;
        State(await guest.JoinAsync()).Should().Be(GuestState.Admitted);

        // "AnonymousUserAuthenticationMethod" None (T-668): the organiser's meetings no longer ask guests to verify, and cannot be set to.
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("guestVerification").GetBoolean().Should().BeTrue();
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies", new { type = 1, name = "Global",
            settings = new { anonymousUserAuthenticationMethod = "None" } }));
        (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("guestVerification").GetBoolean().Should().BeFalse();
        var another = new Guest(stack.Client(language: "en"), meeting.GetProperty("joinCode").GetString()!, created.GetProperty("passcode").GetString()!, "Courier");
        State(await another.JoinAsync()).Should().Be(GuestState.Admitted);
        (await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options))).GetProperty("verifyGuests").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task With_the_lobby_closed_whoever_cannot_bypass_it_is_turned_away_at_once()
    {
        var tenant = "guest-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var bo = await PersonAsync(tenant, "Bo");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-guest");

        var created = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", new
        {
            title = "Board", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        var meeting = created.GetProperty("meeting");
        var (id, chat, code, passcode) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(),
            meeting.GetProperty("joinCode").GetString()!, created.GetProperty("passcode").GetString()!);
        var callId = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));

        // Before: an uninvited guest waits in the lobby.
        var early = new Guest(stack.Client(language: "en"), code, passcode, "Early");
        State(await early.JoinAsync()).Should().Be(GuestState.Lobby);

        // Only the organisers go straight in and nobody may wait (T-370): Bo of the organisation and a new guest are turned away at once,
        // the guest already waiting keeps their place; the organiser still enters.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}/options", new { lobbyBypass = "Organizers", rejectLobby = true }));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{id}/options"))).GetProperty("rejectLobby").GetBoolean().Should().BeTrue();
        await DataAsync(await bo.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { passcode }));
        await RefusedAsync(await bo.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null), HttpStatusCode.Forbidden, "meeting_lobby_closed");
        State(await new Guest(stack.Client(language: "en"), code, passcode, "Late").JoinAsync()).Should().Be(GuestState.Denied);
        State(await early.JoinAsync()).Should().Be(GuestState.Lobby);
        await DataAsync(await org.Client.PostAsync($"/api/v1/calls/{callId}/ticket", null));
        var call = await DataAsync(await org.Client.GetAsync($"/api/v1/calls/{callId}"));
        call.GetProperty("participants").EnumerateArray().Should().NotContain(p => p.GetProperty("userId").GetGuid() == bo.Id
            && p.GetProperty("response").GetInt32() == (int)CallResponse.Lobby, "Bo never waits");
    }

    private static string Pad(string base64Url)
    {
        var s = base64Url.Replace('-', '+').Replace('_', '/');
        return s + new string('=', (4 - s.Length % 4) % 4);
    }
}
