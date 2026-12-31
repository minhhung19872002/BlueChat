using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Webinar registration: capacity, waitlist, questions, approval, private webinars, confirmation links (T-185, T-186, T-188, docs/00 D60).</summary>
[Collection(StackCollection.Name)]
public sealed class WebinarTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage r) => (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    private static object Webinar(string title, bool isPublic, int? capacity, bool approval, bool waitlist, object[] questions, Guid[] presenters) => new
    {
        title, startAt = DateTimeOffset.UtcNow.AddDays(3), endAt = DateTimeOffset.UtcNow.AddDays(3).AddHours(1), timeZone = "UTC", presenterIds = presenters,
        settings = new { @public = isPublic, capacity, requireApproval = approval, waitlist, questions, registrationOpen = true },
    };

    [Fact]
    public async Task An_event_is_themed_with_a_banner_a_logo_and_a_readable_colour_on_its_page_and_in_its_mails()
    {
        var tenant = "wth-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Themed", true, null, false, false, [], [speaker.Id])));
        var (meetingId, code, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!, meeting.GetProperty("conversationId").GetGuid());
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0];
        var banner = await FileUploadTests.UploadAsync(org.Client, chat, "banner.png", png);
        var logo = await FileUploadTests.UploadAsync(org.Client, chat, "logo.png", png);
        var text = await FileUploadTests.UploadAsync(org.Client, chat, "notes.txt", "hello"u8.ToArray());

        // Only images, only a colour white text reads on, only by the organisers (T-337).
        (await CodeAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/theming", new { bannerFileId = text }))).Should().Be("event_image_invalid");
        (await CodeAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/theming", new { themeColor = "#ffee00" }))).Should().Be("event_theme_color_invalid");
        (await speaker.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/theming", new { themeColor = "#1b5e20" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var themed = await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/theming", new { bannerFileId = banner, logoFileId = logo, themeColor = "#1B5E20" }));
        (themed.GetProperty("themeColor").GetString(), themed.GetProperty("banner").GetBoolean(), themed.GetProperty("logo").GetBoolean()).Should().Be(("#1b5e20", true, true));

        // The registration page shows it to anyone with the link, images included.
        var anon = stack.Client(language: "en");
        var page = await DataAsync(await anon.GetAsync($"/api/v1/webinars/{code}"));
        page.GetProperty("theming").GetProperty("themeColor").GetString().Should().Be("#1b5e20");
        var image = await anon.GetAsync($"/api/v1/events/{code}/banner");
        (image.StatusCode, image.Content.Headers.ContentType?.MediaType).Should().Be((HttpStatusCode.OK, "image/png"));
        (await image.Content.ReadAsByteArrayAsync()).Should().Equal(png);
        (await anon.GetAsync($"/api/v1/events/{code}/logo")).StatusCode.Should().Be(HttpStatusCode.OK);

        // The registrant's invitation carries the banner and the coloured join link.
        await DataAsync(await anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Tam", email = $"tam-{tenant}@ext.test", answers = new Dictionary<string, string>() }));
        string html = "";
        for (var i = 0; i < 100 && html.Length == 0; i++)
        {
            using var mail = new HttpClient { BaseAddress = stack.MailApi };
            var found = (await mail.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString($"to:tam-{tenant}@ext.test")}")).GetProperty("messages");
            if (found.GetArrayLength() > 0)
            {
                html = (await mail.GetFromJsonAsync<JsonElement>($"/api/v1/message/{found[0].GetProperty("ID").GetString()}")).GetProperty("HTML").GetString()!;
            }
            else
            {
                await Task.Delay(200);
            }
        }

        html.Should().Contain($"/api/v1/events/{code}/banner").And.Contain("background:#1b5e20");

        // Clearing the theming leaves BlueChat's own.
        var cleared = await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/theming", new { }));
        (cleared.GetProperty("banner").GetBoolean(), cleared.GetProperty("themeColor").ValueKind).Should().Be((false, JsonValueKind.Null));
        (await anon.GetAsync($"/api/v1/events/{code}/banner")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_webinar_saved_as_a_draft_is_its_organisers_until_they_publish_the_site()
    {
        var tenant = "web-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var colleague = await PersonAsync(tenant, "Colleague");
        var speaker = await PersonAsync(tenant, "Speaker");
        var body = Webinar("Draft launch", true, null, false, false, [], []);
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", new Dictionary<string, object?>
        {
            ["title"] = "Draft launch", ["startAt"] = DateTimeOffset.UtcNow.AddDays(3), ["endAt"] = DateTimeOffset.UtcNow.AddDays(3).AddHours(1), ["timeZone"] = "UTC",
            ["presenterIds"] = new[] { speaker.Id }, ["settings"] = body.GetType().GetProperty("settings")!.GetValue(body), ["publish"] = false,
        }));
        var (meetingId, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        var anon = stack.Client(language: "en");

        // "View draft": the organiser sees the page marked as a draft; nobody else finds it, and nobody registers yet.
        (await DataAsync(await org.Client.GetAsync($"/api/v1/webinars/{code}"))).GetProperty("draft").GetBoolean().Should().BeTrue();
        (await anon.GetAsync($"/api/v1/webinars/{code}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await colleague.Client.GetAsync($"/api/v1/webinars/{code}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        // Those running it see the draft too: its presenter.
        (await DataAsync(await speaker.Client.GetAsync($"/api/v1/webinars/{code}"))).GetProperty("draft").GetBoolean().Should().BeTrue();
        (await CodeAsync(await anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Ann", email = $"draft-{code}@ext.test" })))
            .Should().Be("webinar_not_published");
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar"))).GetProperty("publishedAt").ValueKind
            .Should().Be(JsonValueKind.Null);

        // "Publish site": only the organiser; then the page is everyone's and registration opens.
        (await colleague.Client.PostAsync($"/api/v1/meetings/{meetingId}/webinar/publish", null)).StatusCode.Should().Be(HttpStatusCode.NotFound, "not theirs to see");
        var published = await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{meetingId}/webinar/publish", null));
        published.GetProperty("publishedAt").ValueKind.Should().Be(JsonValueKind.String);
        (await DataAsync(await anon.GetAsync($"/api/v1/webinars/{code}"))).GetProperty("draft").GetBoolean().Should().BeFalse();
        ((RegistrationStatus)(await DataAsync(await anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Ann", email = $"draft-{code}@ext.test" })))
            .GetInt32()).Should().Be(RegistrationStatus.Registered);

        // A co-organiser and a meeting option, to be copied.
        var cora = await PersonAsync(tenant, "Cora");
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}", new
        {
            title = "Draft launch", startAt = meeting.GetProperty("startAt").GetDateTimeOffset(), endAt = meeting.GetProperty("endAt").GetDateTimeOffset(),
            timeZone = "UTC", invitees = new[] { new { userId = cora.Id, required = true } },
        }));
        var options = (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/options"))).Deserialize<Dictionary<string, JsonElement>>()!;
        options["coOrganizerIds"] = JsonSerializer.SerializeToElement(new[] { cora.Id });
        options["registrantsBypassLobby"] = JsonSerializer.SerializeToElement(true);
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/options", options));

        // The calendar marks a draft (T-860); "Duplicate" (T-861) makes a new draft with the same details and settings, without the registrations.
        var copy = await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{meetingId}/webinar/duplicate", null));
        (copy.GetProperty("title").GetString(), copy.GetProperty("eventDraft").GetBoolean(), copy.GetProperty("type").GetInt32())
            .Should().Be(("Draft launch", true, meeting.GetProperty("type").GetInt32()));
        copy.GetProperty("joinCode").GetString().Should().NotBe(code);
        var copyId = copy.GetProperty("id").GetGuid();
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{copyId}/webinar"))).GetProperty("public").GetBoolean().Should().BeTrue();
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{copyId}/webinar/registrations"))).GetArrayLength().Should().Be(0);
        var copiedOptions = await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{copyId}/options"));
        copiedOptions.GetProperty("coOrganizerIds").EnumerateArray().Select(e => e.GetGuid()).Should().Equal(cora.Id);
        copiedOptions.GetProperty("registrantsBypassLobby").GetBoolean().Should().BeTrue();
        copiedOptions.GetProperty("presenterIds").EnumerateArray().Select(e => e.GetGuid()).Should().Equal(speaker.Id);
        (await colleague.Client.PostAsync($"/api/v1/meetings/{meetingId}/webinar/duplicate", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Discover (T-863): the colleague, not invited, finds the published webinar but not the draft copy; another organisation finds neither.
        var discovered = (await DataAsync(await colleague.Client.GetAsync("/api/v1/events/discover"))).EnumerateArray()
            .Select(item => item.GetProperty("meetingId").GetGuid()).ToList();
        discovered.Should().Contain(meetingId).And.NotContain(copyId);
        // Its organiser takes it out of there (T-1042); the link still works.
        var shownOptions = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/options"))).GetRawText())!;
        shownOptions["discoverable"] = JsonSerializer.SerializeToElement(false);
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/options", shownOptions));
        (await DataAsync(await colleague.Client.GetAsync("/api/v1/events/discover"))).EnumerateArray()
            .Select(item => item.GetProperty("meetingId").GetGuid()).Should().NotContain(meetingId);
        var outsider = await PersonAsync("web-" + Guid.NewGuid().ToString("N")[..10], "Outsider");
        (await DataAsync(await outsider.Client.GetAsync("/api/v1/events/discover"))).EnumerateArray()
            .Select(item => item.GetProperty("meetingId").GetGuid()).Should().NotContain(meetingId);
    }

    [Fact]
    public async Task A_public_webinar_takes_registrations_up_to_its_capacity_waitlists_the_rest_and_moves_them_up_when_someone_cancels()
    {
        var tenant = "web-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var speaker = await PersonAsync(tenant, "Speaker");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Launch", true, 2, false, true,
            [new { id = "company", label = "Company", required = true }], [speaker.Id])));
        var (meetingId, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        var options = await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/options"));
        (options.GetProperty("attendeeMic").GetBoolean(), options.GetProperty("attendeeCamera").GetBoolean()).Should().Be((false, false), "attendees watch");

        var anon = stack.Client(language: "en");
        var page = await DataAsync(await anon.GetAsync($"/api/v1/webinars/{code}"));
        (page.GetProperty("title").GetString(), page.GetProperty("seatsLeft").GetInt32(), page.GetProperty("questions").GetArrayLength()).Should().Be(("Launch", 2, 1));

        async Task<HttpResponseMessage> RegisterAsync(string name, string email, string? company = "Acme") =>
            await anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register",
                new { name, email, answers = company is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["company"] = company } });

        (await CodeAsync(await RegisterAsync("Ann", "ann@ext.test", null))).Should().Be("webinar_answers_invalid");
        ((RegistrationStatus)(await DataAsync(await RegisterAsync("Ann", "Ann@Ext.test"))).GetInt32()).Should().Be(RegistrationStatus.Registered);
        (await CodeAsync(await RegisterAsync("Ann again", "ann@ext.test"))).Should().Be("webinar_already_registered");
        ((RegistrationStatus)(await DataAsync(await RegisterAsync("Bob", "bob@ext.test"))).GetInt32()).Should().Be(RegistrationStatus.Registered);
        ((RegistrationStatus)(await DataAsync(await RegisterAsync("Cy", "cy@ext.test"))).GetInt32()).Should().Be(RegistrationStatus.Waitlisted);
        (await DataAsync(await anon.GetAsync($"/api/v1/webinars/{code}"))).GetProperty("seatsLeft").GetInt32().Should().Be(0);

        // Each registered person gets an invitation with their own link; Ann cancels with hers and Cy moves up.
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        string LinkOf(string email)
        {
            var (scope, db) = stack.Db(tenantId);
            using (scope)
            {
                return db.MeetingMails.Where(m => m.MeetingId == meetingId && m.Email == email && m.JoinUrl != null).Select(m => m.JoinUrl!).Single();
            }
        }

        var annLink = LinkOf("ann@ext.test");
        annLink.Should().Contain($"/webinar/{code}?t=");
        await DataAsync(await anon.PostAsJsonAsync($"/api/v1/webinars/{code}/cancel", new { token = annLink[(annLink.IndexOf("?t=", StringComparison.Ordinal) + 3)..] }));
        LinkOf("cy@ext.test").Should().NotBe(annLink);

        // The organiser sees and exports the registrations; others cannot.
        var registrations = (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/registrations"))).EnumerateArray().ToList();
        registrations.Select(r => (r.GetProperty("email").GetString(), (RegistrationStatus)r.GetProperty("status").GetInt32())).Should().Equal(
            ("ann@ext.test", RegistrationStatus.Cancelled), ("bob@ext.test", RegistrationStatus.Registered), ("cy@ext.test", RegistrationStatus.Registered));
        var csv = await (await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/registrations/export")).Content.ReadAsStringAsync();
        csv.Should().Contain("Name,Email,Status,Registered,Attended (s),Company").And.Contain("Bob,bob@ext.test,Registered");
        (await speaker.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/registrations")).IsSuccessStatusCode.Should().BeFalse();
    }

    [Fact]
    public async Task A_private_webinar_needs_approval_and_people_of_the_organisation_register_as_themselves()
    {
        var tenant = "web-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var dan = await PersonAsync(tenant, "Dan");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Town talk", false, null, true, false, [], [])));
        var (meetingId, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        var anon = stack.Client(language: "en");
        (await anon.GetAsync($"/api/v1/webinars/{code}")).StatusCode.Should().Be(HttpStatusCode.NotFound, "private: only its organisation sees it");
        (await CodeAsync(await anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "X", email = "x@ext.test" }))).Should().Be("webinar_sign_in_required");

        ((RegistrationStatus)(await DataAsync(await dan.Client.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { })))
            .GetInt32()).Should().Be(RegistrationStatus.Pending);
        var registration = (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/registrations"))).EnumerateArray().Single();
        registration.GetProperty("name").GetString().Should().Be("Dan");
        // Discover says where a registration stands (T-1043): Dan waits, his colleague has none.
        async Task<JsonElement> StandingAsync(Person by) => (await DataAsync(await by.Client.GetAsync("/api/v1/events/discover"))).EnumerateArray().Single().GetProperty("myRegistration");
        (await StandingAsync(dan)).GetInt32().Should().Be((int)RegistrationStatus.Pending);
        (await StandingAsync(await PersonAsync(tenant, "Eva"))).ValueKind.Should().Be(JsonValueKind.Null);
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/registrations/{registration.GetProperty("id").GetGuid()}",
            new { status = (int)RegistrationStatus.Registered }));

        // Approved, Dan is an invitee: the webinar is in his calendar and he can open its chat.
        var his = await DataAsync(await dan.Client.GetAsync($"/api/v1/meetings/{meetingId}"));
        (his.GetProperty("title").GetString(), his.GetProperty("registered").GetBoolean()).Should().Be(("Town talk", true));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}"))).GetProperty("registered").GetBoolean().Should().BeFalse();

        // Q&A leading up to the event (T-872): Dan asks before it starts, the organiser answers, both see it.
        var question = await DataAsync(await dan.Client.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/questions", new { text = "Will slides be shared?" }));
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/questions/{question.GetProperty("id").GetGuid()}/replies",
            new { text = "Yes, after the event.", asOrganizer = true }));
        var seen = (await DataAsync(await dan.Client.GetAsync($"/api/v1/meetings/{meetingId}/questions"))).EnumerateArray().Single();
        seen.GetProperty("replies").EnumerateArray().Single().GetProperty("text").GetString().Should().Be("Yes, after the event.");
    }
    [Fact]
    public async Task A_registrant_joins_with_their_own_link_gets_reminders_and_is_told_when_the_webinar_is_cancelled()
    {
        var tenant = "web-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Deep dive", true, null, false, false, [], [])));
        var (meetingId, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        var startAt = meeting.GetProperty("startAt").GetDateTimeOffset();
        var anon = stack.Client(language: "en");
        await DataAsync(await anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Eve", email = "eve@ext.test" }));
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        List<(string Method, string? JoinUrl)> Mails()
        {
            var (scope, db) = stack.Db(tenantId);
            using (scope)
            {
                return db.MeetingMails.Where(m => m.MeetingId == meetingId && m.Email == "eve@ext.test").OrderBy(m => m.CreatedAt)
                    .Select(m => new { m.Method, m.JoinUrl }).AsEnumerable().Select(m => (m.Method, m.JoinUrl)).ToList();
            }
        }

        var link = Mails().Single().JoinUrl!;
        var token = link[(link.IndexOf("?t=", StringComparison.Ordinal) + 3)..];

        // The link stands in for name and passcode: before the start she waits, named as she registered.
        var join = await DataAsync(await anon.PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join", new { webinarToken = token }));
        ((BlueChat.Application.Features.Calls.GuestState)join.GetProperty("state").GetInt32()).Should().Be(BlueChat.Application.Features.Calls.GuestState.NotStarted);
        (await anon.PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join", new { webinarToken = "wrong" })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A day before, then an hour before: one reminder each, with the same link.
        async Task RemindAsync(DateTimeOffset now)
        {
            await using var scope = stack.Api.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<WebinarReminders>().RunAsync(now, CancellationToken.None);
        }

        await RemindAsync(startAt.AddHours(-23));
        await RemindAsync(startAt.AddHours(-22));
        await RemindAsync(startAt.AddMinutes(-50));
        Mails().Select(m => m.Method).Should().Equal("REQUEST", "REMINDER", "REMINDER");
        Mails().Skip(1).Select(m => m.JoinUrl).Should().AllBe(link);

        // A new time (T-866): she gets the update with her own link; renaming alone sends nothing more.
        async Task MoveAsync(string title, DateTimeOffset at) => await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}", new
        {
            title, startAt = at, endAt = at.AddHours(1), timeZone = "UTC", invitees = Array.Empty<object>(),
        }));
        await MoveAsync("Deep dive", startAt.AddHours(2));
        Mails().Select(m => m.Method).Should().Equal("REQUEST", "REMINDER", "REMINDER", "REQUEST");
        Mails().Last().JoinUrl.Should().Be(link);
        await MoveAsync("Deeper dive", startAt.AddHours(2));
        Mails().Should().HaveCount(4);

        // She came for ten minutes: the registrations show it (T-188).
        var registrationId = (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/registrations"))).EnumerateArray().Single()
            .GetProperty("id").GetGuid();
        {
            var (scope, db) = stack.Db(tenantId);
            await using (scope)
            {
                var conversationId = db.Meetings.Single(m => m.Id == meetingId).ConversationId;
                var call = new Call { ConversationId = conversationId, StartedBy = org.Id, NodeId = "node-web", EndedAt = startAt.AddHours(1) };
                db.Calls.Add(call);
                db.CallAttendance.Add(new CallAttendance { CallId = call.Id, UserId = registrationId, JoinedAt = startAt, LeftAt = startAt.AddMinutes(10) });
                await db.SaveChangesAsync();
            }
        }

        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/registrations"))).EnumerateArray().Single()
            .GetProperty("attendedSeconds").GetInt32().Should().Be(600);

        // Cancelling the webinar withdraws her invitation, and the link no longer opens it.
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{meetingId}/cancel", null));
        Mails().Last().Method.Should().Be("CANCEL");
        (await anon.PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join", new { webinarToken = token })).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }
    [Fact]
    public async Task One_mailbox_is_registered_by_strangers_only_a_few_times_a_day()
    {
        var tenant = "web-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var anon = stack.Client(language: "en");
        var email = $"target-{Guid.NewGuid():N}@ext.test";
        for (var i = 0; i < 4; i++)
        {
            var code = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar($"Talk {i}", true, null, false, false, [], []))))
                .GetProperty("joinCode").GetString();
            var response = await anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Someone", email });
            if (i < 3)
            {
                await DataAsync(response);
            }
            else
            {
                ((int)response.StatusCode, await CodeAsync(response)).Should().Be((429, "rate_limited"), "the fourth confirmation mail to one address in a day");
            }
        }
    }
    [Fact]
    public async Task Registrants_coming_with_their_own_link_bypass_the_lobby_where_the_organiser_lets_them()
    {
        // T-651: "Attendees with a registration link can bypass the lobby."
        var tenant = "wbl-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-wbl");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Deep dive", true, null, false, false, [], [])));
        var (meetingId, code, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!, meeting.GetProperty("conversationId").GetGuid());
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var anon = stack.Client(language: "en");
        async Task<string> RegisterAsync(string email)
        {
            await DataAsync(await anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Eve", email }));
            var (scope, db) = stack.Db(tenantId);
            using (scope)
            {
                var link = db.MeetingMails.Where(m => m.MeetingId == meetingId && m.Email == email).Select(m => m.JoinUrl).First()!;
                return link[(link.IndexOf("?t=", StringComparison.Ordinal) + 3)..];
            }
        }

        var first = await RegisterAsync($"eve-{tenant}@ext.test");
        var second = await RegisterAsync($"ivy-{tenant}@ext.test");
        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }));
        async Task<BlueChat.Application.Features.Calls.GuestState> JoinAsync(string token) => (BlueChat.Application.Features.Calls.GuestState)
            (await DataAsync(await stack.Client(language: "en").PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join", new { webinarToken = token })))
            .GetProperty("state").GetInt32();

        (await JoinAsync(first)).Should().Be(BlueChat.Application.Features.Calls.GuestState.Lobby, "off by default: registrants wait as other guests do");
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/options", new { registrantsBypassLobby = true }));
        (await JoinAsync(second)).Should().Be(BlueChat.Application.Features.Calls.GuestState.Admitted);
    }
    [Fact]
    public async Task The_event_site_shows_the_presenters_in_the_organisers_order_without_the_hidden_ones()
    {
        // T-865: "the first six presenters in the presenter list will appear on the event site"; "To top", "Hide from attendees".
        var tenant = "wsp-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var pat = await PersonAsync(tenant, "Pat");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Panel", true, null, false, false, [], [pat.Id])));
        var (meetingId, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        foreach (var name in new[] { "Sam", "Tom", "Uma", "Val", "Wes", "Xia" })
        {
            await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/external-presenters", new { name, email = $"{name.ToLowerInvariant()}-{tenant}@ext.test" }));
        }

        async Task<List<string?>> PageAsync() => (await DataAsync(await stack.Client(language: "en").GetAsync($"/api/v1/webinars/{code}")))
            .GetProperty("presenters").EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToList();
        (await PageAsync()).Should().Equal("Pat", "Sam", "Tom", "Uma", "Val", "Wes");
        // Insights (T-870): a view counts when the page is opened by someone not running the webinar; refreshing does not count.
        await DataAsync(await stack.Client(language: "en").GetAsync($"/api/v1/webinars/{code}?view=true"));
        await DataAsync(await stack.Client(language: "en").GetAsync($"/api/v1/webinars/{code}?view=true"));
        await DataAsync(await org.Client.GetAsync($"/api/v1/webinars/{code}?view=true"));
        await DataAsync(await stack.Client(language: "en").GetAsync($"/api/v1/webinars/{code}"));
        await DataAsync(await stack.Client(language: "en").PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Ann", email = $"ann-{tenant}@ext.test" }));
        var insights = await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/insights"));
        (insights.GetProperty("pageViews").GetInt32(), insights.GetProperty("registered").GetInt32(), insights.GetProperty("attended").GetInt32())
            .Should().Be((2, 1, 0), "the organiser's own visit and a refresh are not views; external presenters are not registrants");
        // Sign-ups per day (T-876): one day so far, with Ann's sign-up on it.
        var daily = insights.GetProperty("daily").EnumerateArray().ToList();
        daily.Should().ContainSingle();
        daily[0].GetProperty("registrations").GetInt32().Should().Be(1);
        DateOnly.Parse(daily[0].GetProperty("date").GetString()!).Should().BeOnOrAfter(DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1)));
        (await pat.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/insights")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Sharing from the site (T-867): on by default for a public webinar; the organiser may turn it off.
        async Task<bool> SharingAsync() => (await DataAsync(await stack.Client(language: "en").GetAsync($"/api/v1/webinars/{code}"))).GetProperty("socialSharing").GetBoolean();
        (await SharingAsync()).Should().BeTrue();
        var settings = (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar"))).Deserialize<Dictionary<string, JsonElement>>()!;
        settings["socialSharing"] = JsonSerializer.SerializeToElement(false);
        settings.Remove("publishedAt");
        (await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar", settings))).GetProperty("socialSharing").GetBoolean().Should().BeFalse();
        (await SharingAsync()).Should().BeFalse();
        var list = (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/site-presenters"))).EnumerateArray().ToList();
        list.Select(p => p.GetProperty("external").GetBoolean()).Should().Equal(false, true, true, true, true, true, true);
        Guid Id(string name) => list.Single(p => p.GetProperty("name").GetString() == name).GetProperty("id").GetGuid();

        (await pat.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/site-presenters", new { order = new[] { Id("Xia") } }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "presenters do not arrange the site");
        var saved = await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/site-presenters",
            new { order = new[] { Id("Xia"), Guid.NewGuid() }, hidden = new[] { Id("Pat") } }));
        saved.EnumerateArray().First().GetProperty("name").GetString().Should().Be("Xia");
        (await PageAsync()).Should().Equal("Xia", "Sam", "Tom", "Uma", "Val", "Wes");

        // Bios (T-868): the organiser writes one; the page carries it; a photo must be an image uploaded to the event, and none is served yet.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/site-presenters/{Id("Sam")}/bio",
            new { title = " Head of research, Contoso ", bio = "Sam leads the lab." }));
        var sam = (await DataAsync(await stack.Client(language: "en").GetAsync($"/api/v1/webinars/{code}"))).GetProperty("presenters").EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == "Sam");
        (sam.GetProperty("title").GetString(), sam.GetProperty("bio").GetString(), sam.GetProperty("photo").GetBoolean())
            .Should().Be(("Head of research, Contoso", "Sam leads the lab.", false));
        (await CodeAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/site-presenters/{Id("Sam")}/bio",
            new { photoFileId = Guid.NewGuid() }))).Should().Be("event_image_invalid");
        (await stack.Client(language: "en").GetAsync($"/api/v1/events/{code}/presenters/{Id("Sam")}/photo")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await pat.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/site-presenters/{Id("Sam")}/bio", new { bio = "x" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        // Reordering keeps the bios.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/site-presenters", new { order = new[] { Id("Sam") } }));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/site-presenters"))).EnumerateArray().First()
            .GetProperty("bio").GetString().Should().Be("Sam leads the lab.");
    }
    [Fact]
    public async Task A_webinars_copy_has_its_external_presenters_who_are_invited_once_it_is_published()
    {
        // T-1017: "the event details, added people and groups, and settings will be copied over to a new one."
        var tenant = "wdx-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var pat = await PersonAsync(tenant, "Pat");
        var meetingId = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Talk", true, null, false, false, [], [pat.Id])))).GetProperty("id").GetGuid();
        var email = $"sam-{tenant}@ext.test";
        var sam = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/external-presenters", new { name = "Sam", email }))).GetProperty("id").GetGuid();
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/site-presenters", new { order = new[] { sam, pat.Id }, hidden = new[] { pat.Id } }));
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/site-presenters/{sam}/bio", new { title = "Head of research", bio = "Leads the lab." }));

        using var http = new HttpClient { BaseAddress = stack.MailApi };
        async Task<List<JsonElement>> MailsAsync(int count)
        {
            for (var i = 0; ; i++)
            {
                await stack.Api.Services.GetRequiredService<BlueChat.Infrastructure.Meetings.MeetingMails>().RunAsync(CancellationToken.None);
                var found = (await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + email)}")).GetProperty("messages").EnumerateArray().ToList();
                if (found.Count >= count || i == 100)
                {
                    return found;
                }

                await Task.Delay(100);
            }
        }

        async Task<JsonElement> CopyAsync() => await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{meetingId}/webinar/duplicate", null));
        (await MailsAsync(1)).Should().HaveCount(1, "the webinar itself");
        var copy = await CopyAsync();
        var (copyId, code) = (copy.GetProperty("id").GetGuid(), copy.GetProperty("joinCode").GetString()!);
        var presenter = (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{copyId}/webinar/external-presenters"))).EnumerateArray().Should().ContainSingle().Subject;
        presenter.GetProperty("email").GetString().Should().Be(email);
        var link = presenter.GetProperty("link").GetString()!;
        link.Should().Contain($"/webinar/{code}?t=");
        var site = (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{copyId}/webinar/site-presenters"))).EnumerateArray().ToList();
        site.Select(p => (p.GetProperty("name").GetString(), p.GetProperty("hidden").GetBoolean())).Should().Equal(("Sam", false), ("Pat", true));
        site[0].GetProperty("bio").GetString().Should().Be("Leads the lab.");

        // The copy is a draft with the old date: neither moving it nor calling another copy off says a word to them; publishing it invites them.
        var start = DateTimeOffset.UtcNow.AddDays(40);
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{copyId}", new { title = "Talk", startAt = start, endAt = start.AddHours(1), timeZone = "UTC", invitees = new[] { new { userId = pat.Id } } }));
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{(await CopyAsync()).GetProperty("id").GetGuid()}/cancel", null));
        await MailsAsync(1);
        await Task.Delay(1000);
        (await MailsAsync(1)).Should().HaveCount(1, "nothing yet about a draft");
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{copyId}/webinar/publish", null));
        var mails = await MailsAsync(2);
        mails.Should().HaveCount(2);
        var texts = await Task.WhenAll(mails.Select(async m => (await http.GetFromJsonAsync<JsonElement>($"/api/v1/message/{m.GetProperty("ID").GetString()}")).GetProperty("Text").GetString()!));
        texts.Count(text => text.Contains(link[link.IndexOf("/webinar/", StringComparison.Ordinal)..])).Should().Be(1, "the link the organiser may have copied before");
    }

    [Fact]
    public async Task An_external_presenter_comes_in_with_their_own_link_as_a_presenter_past_the_lobby()
    {
        // T-864: "add up to 20 external presenters"; "a unique join link that'll allow them to enter the webinar without waiting in the lobby".
        var tenant = "wxp-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var colleague = await PersonAsync(tenant, "Colleague");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-wxp");
        // Kept to the organisation: outside attendees cannot come, the invited presenter can.
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Guest talk", false, 1, false, false, [], [])));
        var (meetingId, code, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!, meeting.GetProperty("conversationId").GetGuid());
        var email = $"speaker-{tenant}@ext.test";
        (await colleague.Client.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/external-presenters", new { name = "Sam", email }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound, "only the organiser adds presenters");
        var added = await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/external-presenters", new { name = " Sam ", email = email.ToUpperInvariant() }));
        (added.GetProperty("name").GetString(), added.GetProperty("email").GetString()).Should().Be(("Sam", email));
        var link = added.GetProperty("link").GetString()!;
        link.Should().Contain($"/webinar/{code}?t=");
        (await org.Client.PostAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/external-presenters", new { name = "Sam", email }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);
        // Not a registrant: no seat taken (the only seat stays free), not on the list.
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/registrations"))).GetArrayLength().Should().Be(0);
        (await DataAsync(await org.Client.GetAsync($"/api/v1/webinars/{code}"))).GetProperty("seatsLeft").GetInt32().Should().Be(1);

        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{chat}/calls", new { video = true }));
        async Task<JsonElement> JoinAsync(string token) =>
            await DataAsync(await stack.Client(language: "en").PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join", new { webinarToken = token }));
        var token = link[(link.IndexOf("?t=", StringComparison.Ordinal) + 3)..];
        var join = await JoinAsync(token);
        ((BlueChat.Application.Features.Calls.GuestState)join.GetProperty("state").GetInt32()).Should().Be(BlueChat.Application.Features.Calls.GuestState.Admitted);
        ((CallRole)join.GetProperty("ticket").GetProperty("role").GetInt32()).Should().Be(CallRole.Presenter);

        // "Reload": a new link; the old one no longer works. Removing them ends the new one too.
        var renewed = await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{meetingId}/webinar/external-presenters/{added.GetProperty("id").GetGuid()}/link", null));
        var newLink = renewed.GetProperty("link").GetString()!;
        newLink.Should().NotBe(link);
        (await stack.Client(language: "en").PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join", new { webinarToken = token })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        await DataAsync(await org.Client.DeleteAsync($"/api/v1/meetings/{meetingId}/webinar/external-presenters/{added.GetProperty("id").GetGuid()}"));
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/external-presenters"))).GetArrayLength().Should().Be(0);
        var newToken = newLink[(newLink.IndexOf("?t=", StringComparison.Ordinal) + 3)..];
        (await stack.Client(language: "en").PostAsJsonAsync($"/api/v1/guest/meetings/{code}/join", new { webinarToken = newToken })).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
    [Fact]
    public async Task Registrants_are_told_by_mail_when_they_wait_for_approval_go_on_the_waitlist_or_are_turned_down()
    {
        // T-652: "Attendee pending approval", "Attendee waitlisting" and "Attendee rejection" mails, sent "Immediately".
        var tenant = "wn-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var anon = stack.Client(language: "en");
        var approval = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Deep dive", true, null, true, false, [], [])));
        var full = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Launch", true, 1, false, true, [], [])));
        var (pending, seated, waiting) = ($"p-{tenant}@ext.test", $"s-{tenant}@ext.test", $"w-{tenant}@ext.test");
        Task<HttpResponseMessage> Register(JsonElement webinar, string email) =>
            anon.PostAsJsonAsync($"/api/v1/webinars/{webinar.GetProperty("joinCode").GetString()}/register", new { name = "Eve", email });
        await DataAsync(await Register(approval, pending));
        await DataAsync(await Register(full, seated));
        await DataAsync(await Register(full, waiting));

        (await SubjectsAsync(pending, 1)).Should().Equal("Registration received: Deep dive");
        (await SubjectsAsync(waiting, 1)).Should().Equal("On the waitlist: Launch");
        (await SubjectsAsync(seated, 1)).Should().Equal("Invitation: Launch");

        var meetingId = approval.GetProperty("id").GetGuid();
        var registration = (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/registrations"))).EnumerateArray().Single();
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/registrations/{registration.GetProperty("id").GetGuid()}",
            new { status = RegistrationStatus.Rejected }));
        (await SubjectsAsync(pending, 2)).Should().Contain("Registration not accepted: Deep dive");
    }

    [Fact]
    public async Task The_first_reminder_goes_as_many_hours_before_as_the_organiser_chose()
    {
        // T-653: "Set how many hours or days before the event to send the reminder email"; "a minimum of one hour before the event starts".
        var tenant = "wr-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Deep dive", true, null, false, false, [], [])));
        var (meetingId, code, startAt) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!, meeting.GetProperty("startAt").GetDateTimeOffset());
        var settings = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar"))).GetRawText())!;
        settings["reminderHours"].ValueKind.Should().Be(JsonValueKind.Null, "a day before unless chosen");
        settings["reminderHours"] = JsonSerializer.SerializeToElement(0);
        (await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar", settings)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        settings["reminderHours"] = JsonSerializer.SerializeToElement(3);
        (await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar", settings))).GetProperty("reminderHours").GetInt32().Should().Be(3);

        var email = $"eve-{tenant}@ext.test";
        await DataAsync(await stack.Client(language: "en").PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Eve", email }));
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        List<string> Methods()
        {
            var (scope, db) = stack.Db(tenantId);
            using (scope)
            {
                return db.MeetingMails.Where(m => m.MeetingId == meetingId && m.Email == email).OrderBy(m => m.CreatedAt).Select(m => m.Method).ToList();
            }
        }

        async Task RemindAsync(DateTimeOffset now)
        {
            await using var scope = stack.Api.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<WebinarReminders>().RunAsync(now, CancellationToken.None);
        }

        await RemindAsync(startAt.AddHours(-23));
        Methods().Should().Equal("REQUEST");
        await RemindAsync(startAt.AddHours(-2.5));
        await RemindAsync(startAt.AddHours(-2));
        await RemindAsync(startAt.AddMinutes(-30));
        Methods().Should().Equal("REQUEST", "REMINDER", "REMINDER");
    }

    [Fact]
    public async Task The_organiser_publishes_the_recording_registrants_get_a_mail_and_watch_it_with_their_own_link()
    {
        // T-654: "Event recording available": "Notifies attendee that the event recording is published and ready to review".
        var tenant = "wrec-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Deep dive", true, null, false, false, [], [])));
        var (meetingId, code, chat) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!, meeting.GetProperty("conversationId").GetGuid());
        var anon = stack.Client(language: "en");
        var email = $"eve-{tenant}@ext.test";
        await DataAsync(await anon.PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Eve", email }));
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        string token;
        var (lookup, lookupDb) = stack.Db(tenantId);
        using (lookup)
        {
            var link = lookupDb.MeetingMails.Single(m => m.MeetingId == meetingId && m.Email == email).JoinUrl!;
            token = link[(link.IndexOf("?t=", StringComparison.Ordinal) + 3)..];
        }

        // A ready recording of the webinar with its file, and one of another chat.
        var call = new Call { ConversationId = chat, StartedBy = org.Id, NodeId = "node-wrec", EndedAt = DateTimeOffset.UtcNow };
        var ready = new Recording { CallId = call.Id, ConversationId = chat, StartedBy = org.Id, RecorderId = "rec-0", Status = RecordingStatus.Ready, DurationMs = 1000,
            Manifest = """{"version":1,"durationMs":1000,"streams":[{"id":"audio-x","kind":"audio","participant":"x","file":"audio-x.webm","offsetMs":0,"durationMs":1000,"frames":50}]}""" };
        var (scope, db) = stack.Db(tenantId);
        using (scope)
        {
            db.Calls.Add(call);
            db.Recordings.Add(ready);
            await db.SaveChangesAsync();
        }

        var objects = new BlueChat.Infrastructure.Storage.S3ObjectStore(new HttpClient(), stack.Garage.Options, TimeProvider.System);
        await objects.PutAsync(GarageFixture.RecordingsBucket, BlueChat.Media.Recording.RecorderProtocol.ObjectKey(tenantId, ready.Id, "audio-x.webm"),
            new byte[] { 1, 2, 3 }, "video/webm", CancellationToken.None);

        // Nothing published yet: the link shows nothing.
        (await anon.GetAsync($"/api/v1/webinars/{code}/recording?t={token}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await anon.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/recording", new { recordingId = ready.Id })).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized);
        (await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/recording", new { recordingId = Guid.NewGuid() })).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
        (await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/recording", new { recordingId = ready.Id })))
            .GetProperty("recordingId").GetGuid().Should().Be(ready.Id);

        var subjects = await SubjectsAsync(email, 2);
        subjects.Should().Contain("Recording available: Deep dive");
        (await DataAsync(await anon.GetAsync($"/api/v1/webinars/{code}"))).GetProperty("recording").GetBoolean().Should().BeTrue();
        var watched = await DataAsync(await anon.GetAsync($"/api/v1/webinars/{code}/recording?t={token}"));
        watched.GetProperty("id").GetGuid().Should().Be(ready.Id);
        var file = await anon.GetAsync($"/api/v1/webinars/{code}/recording/files/audio-x.webm?t={token}");
        (await file.Content.ReadAsByteArrayAsync()).Should().Equal(1, 2, 3);
        (await anon.GetAsync($"/api/v1/webinars/{code}/recording/files/other.webm?t={token}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await anon.GetAsync($"/api/v1/webinars/{code}/recording?t=wrong")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Taken back: the link no longer shows it.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/recording", new { recordingId = (Guid?)null }));
        (await anon.GetAsync($"/api/v1/webinars/{code}/recording?t={token}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // The organiser's events policy lets only webinars for the organisation publish (T-809): this public one may not.
        var (policyScope, policyDb) = stack.Db(tenantId);
        using (policyScope)
        {
            var policy = new Policy { Type = PolicyType.LiveEvents, Name = "Private webinars publish",
                Settings = """{"allowedWebinarTypesForRecordingPublish":"EveryoneInCompanyIncludingGuests"}""" };
            policyDb.Policies.Add(policy);
            policyDb.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = org.Id, Type = PolicyType.LiveEvents });
            await policyDb.SaveChangesAsync();
        }

        var refused = await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/recording", new { recordingId = ready.Id });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("recording_publish_off");
    }

    [Theory]
    [InlineData(BlueChat.Infrastructure.Policies.RecordingPublishTypes.Everyone, true, true)]
    [InlineData(BlueChat.Infrastructure.Policies.RecordingPublishTypes.Everyone, false, true)]
    [InlineData(BlueChat.Infrastructure.Policies.RecordingPublishTypes.EveryoneInCompanyIncludingGuests, true, false)]
    [InlineData(BlueChat.Infrastructure.Policies.RecordingPublishTypes.EveryoneInCompanyIncludingGuests, false, true)]
    [InlineData(BlueChat.Infrastructure.Policies.RecordingPublishTypes.InviteOnly, false, false)]
    [InlineData(BlueChat.Infrastructure.Policies.RecordingPublishTypes.None, false, false)]
    public void Which_webinars_may_publish_their_recording(BlueChat.Infrastructure.Policies.RecordingPublishTypes types, bool publicWebinar, bool allowed) =>
        BlueChat.Application.Features.Meetings.PublishWebinarRecordingHandler.PublishAllowed(types, publicWebinar).Should().Be(allowed);

    [Fact]
    public async Task The_organiser_words_registrant_mails_where_the_events_policy_allows()
    {
        // T-655: "You can edit: Sender name; Email subject; Banner and logo images; Body of the email"; AllowEmailEditing Disabled:
        // "Organizers and co-organizers can't edit any email templates for their events."
        var tenant = "wm-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var admin = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Admin") with { Roles = ["Chat.Admin"] }), "en");
        var meeting = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Deep dive", true, null, true, false, [], [])));
        var (meetingId, code) = (meeting.GetProperty("id").GetGuid(), meeting.GetProperty("joinCode").GetString()!);
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meetingId}/webinar/mails"))).EnumerateObject().Should().BeEmpty();
        (await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/mails", new Dictionary<string, object> { ["birthday"] = new { subject = "Hi" } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var saved = await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/mails", new Dictionary<string, object>
        {
            // T-875: the sender's name, with RFC 5322 specials that must not turn into another address.
            ["pending"] = new { subject = " Thanks for signing up ", body = "We read every request.\nExpect news within a day.", senderName = "Acme Events, Hà Nội <x@evil.test>" },
            ["reminder"] = new { subject = "  ", body = "" },
        }));
        saved.EnumerateObject().Select(p => p.Name).Should().Equal("pending");

        var email = $"eve-{tenant}@ext.test";
        await DataAsync(await stack.Client(language: "en").PostAsJsonAsync($"/api/v1/webinars/{code}/register", new { name = "Eve", email }));
        (await SubjectsAsync(email, 1)).Should().Equal("Thanks for signing up");
        using (var http = new HttpClient { BaseAddress = stack.MailApi })
        {
            var search = await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + email)}");
            var id = search.GetProperty("messages").EnumerateArray().First().GetProperty("ID").GetString();
            var message = await http.GetFromJsonAsync<JsonElement>($"/api/v1/message/{id}");
            message.GetProperty("Text").GetString().Should().Contain("We read every request.").And.Contain($"/webinar/{code}");
            message.GetProperty("HTML").GetString().Should().Contain("We read every request.<br>Expect news within a day.");
            message.GetProperty("From").GetProperty("Name").GetString().Should().Be("Acme Events, Hà Nội <x@evil.test>");
            message.GetProperty("From").GetProperty("Address").GetString().Should().NotBe("x@evil.test");
        }

        // The policy takes editing away.
        (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("eventEmailEditing").GetBoolean().Should().BeTrue();
        await DataAsync(await admin.PostAsJsonAsync("/api/v1/admin/policies",
            new { type = (int)PolicyType.LiveEvents, name = "No editing", settings = new { allowEmailEditing = false } }));
        (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("eventEmailEditing").GetBoolean().Should().BeFalse();
        var refused = await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/mails", new Dictionary<string, object>());
        (refused.StatusCode, (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString())
            .Should().Be((HttpStatusCode.Forbidden, "webinar_mail_editing_disabled"));
    }

    [Fact]
    public async Task With_attendee_emails_off_registrants_get_no_mail_and_the_choice_is_fixed_once_someone_registered()
    {
        // T-659: "This setting will turn off all Teams webinar emails"; "You can only change this setting before the event site is published."
        var tenant = "wa-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var email = $"ann-{tenant}@acme.test";
        var ann = stack.Client(stack.BlueId.Token(TestUser.New(tenant, "Ann", email)), "en");
        var quiet = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Quiet", false, null, false, false, [], [])));
        var loud = await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", Webinar("Loud", false, null, false, false, [], [])));
        var quietId = quiet.GetProperty("id").GetGuid();
        var settings = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>((await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{quietId}/webinar"))).GetRawText())!;
        settings["attendeeMails"].GetBoolean().Should().BeTrue("emails are on by default");

        // Guests get their join link only by mail: a public webinar keeps its mails.
        settings["attendeeMails"] = JsonSerializer.SerializeToElement(false);
        settings["public"] = JsonSerializer.SerializeToElement(true);
        var refused = await org.Client.PutAsJsonAsync($"/api/v1/meetings/{quietId}/webinar", settings);
        (refused.StatusCode, await CodeAsync(refused)).Should().Be((HttpStatusCode.BadRequest, "webinar_attendee_mails_public"));
        settings["public"] = JsonSerializer.SerializeToElement(false);
        (await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{quietId}/webinar", settings))).GetProperty("attendeeMails").GetBoolean().Should().BeFalse();

        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/webinars/{quiet.GetProperty("joinCode").GetString()}/register", new { }));
        await DataAsync(await ann.PostAsJsonAsync($"/api/v1/webinars/{loud.GetProperty("joinCode").GetString()}/register", new { }));
        (await SubjectsAsync(email, 1)).Should().Equal("Invitation: Loud");
        await stack.Api.Services.GetRequiredService<BlueChat.Infrastructure.Meetings.MeetingMails>().RunAsync(CancellationToken.None);
        (await SubjectsAsync(email, 1)).Should().Equal(["Invitation: Loud"], "the quiet webinar sends nothing");

        settings["attendeeMails"] = JsonSerializer.SerializeToElement(true);
        var locked = await org.Client.PutAsJsonAsync($"/api/v1/meetings/{quietId}/webinar", settings);
        (locked.StatusCode, await CodeAsync(locked)).Should().Be((HttpStatusCode.Conflict, "webinar_attendee_mails_locked"));
        settings.Remove("attendeeMails");
        (await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{quietId}/webinar", settings))).GetProperty("attendeeMails").GetBoolean()
            .Should().BeFalse("left out, the choice stays");
    }

    /// <summary>The subjects of the mails sent to an address, once there are this many.</summary>
    private async Task<List<string>> SubjectsAsync(string address, int count)
    {
        using var http = new HttpClient { BaseAddress = stack.MailApi };
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            await stack.Api.Services.GetRequiredService<BlueChat.Infrastructure.Meetings.MeetingMails>().RunAsync(CancellationToken.None);
            var search = await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + address)}");
            var subjects = search.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("Subject").GetString()!).ToList();
            if (subjects.Count >= count)
            {
                return subjects;
            }

            DateTime.UtcNow.Should().BeBefore(deadline, "the mails should arrive");
            await Task.Delay(200);
        }
    }
}
