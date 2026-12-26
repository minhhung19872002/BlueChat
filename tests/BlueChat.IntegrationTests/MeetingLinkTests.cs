using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Calls;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.Infrastructure.Calls;
using BlueChat.Infrastructure.Meetings;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>A meeting's shared link lets in without typing the passcode (T-1000, docs/00 D154), and does nothing else.</summary>
[Collection(StackCollection.Name)]
public sealed class MeetingLinkTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private sealed record Made(Guid Id, Guid Chat, string Code, string Passcode, string Link)
    {
        public string Secret => SecretOf(Link)!;
    }

    private static string NewTenant() => "link-" + Guid.NewGuid().ToString("N")[..10];

    private static string? SecretOf(string link) => link.Split("#k=") is [_, var secret] ? secret : null;

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static object Body(string title, params object[] invitees) => new
    {
        title, startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC", invitees,
    };

    private static async Task<Made> MeetingAsync(Person organizer, params object[] invitees)
    {
        var created = await DataAsync(await organizer.Client.PostAsJsonAsync("/api/v1/meetings", Body("Shared", invitees)));
        var meeting = created.GetProperty("meeting");
        return new Made(meeting.GetProperty("id").GetGuid(), meeting.GetProperty("conversationId").GetGuid(), meeting.GetProperty("joinCode").GetString()!,
            created.GetProperty("passcode").GetString()!, created.GetProperty("link").GetString()!);
    }

    private static async Task<JsonElement> InfoAsync(Person person, Guid meeting) => await DataAsync(await person.Client.GetAsync($"/api/v1/meetings/{meeting}/join-info"));

    private static Task<HttpResponseMessage> JoinAsync(Person person, string code, string? linkSecret = null, string? passcode = null) =>
        person.Client.PostAsJsonAsync($"/api/v1/meetings/by-code/{code}/join", new { passcode, linkSecret });

    /// <summary>Someone without an account; <paramref name="pass"/> is what an earlier answer gave them.</summary>
    private async Task<HttpResponseMessage> GuestAsync(string code, string? linkSecret = null, string passcode = "", string? pass = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/guest/meetings/{code}/join") { Content = JsonContent.Create(new { name = "Vy", passcode, linkSecret }) };
        if (pass is not null)
        {
            request.Headers.Add(GuestPasses.Header, pass);
        }

        return await stack.Client(language: "en").SendAsync(request);
    }

    private static GuestState State(JsonElement join) => (GuestState)join.GetProperty("state").GetInt32();

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    private static async Task OptionsAsync(Person organizer, Guid meeting, Action<Dictionary<string, object?>> change)
    {
        var options = (await DataAsync(await organizer.Client.GetAsync($"/api/v1/meetings/{meeting}/options"))).Deserialize<Dictionary<string, object?>>()!;
        change(options);
        await DataAsync(await organizer.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", options));
    }

    /// <summary>The newest mail to an address, once <paramref name="count"/> have come: its text and calendar.</summary>
    private async Task<List<string>> MailsAsync(string address, int count)
    {
        using var http = new HttpClient { BaseAddress = stack.MailApi };
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            await stack.Api.Services.GetRequiredService<MeetingMails>().RunAsync(CancellationToken.None);
            var search = await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + address)}");
            var ids = search.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("ID").GetString()!).ToList();
            if (ids.Count >= count)
            {
                var mails = new List<string>();
                foreach (var id in ids)
                {
                    var message = await http.GetFromJsonAsync<JsonElement>($"/api/v1/message/{id}");
                    var raw = await http.GetStringAsync($"/api/v1/message/{id}/raw");
                    var at = raw.IndexOf("Content-Type: text/calendar", StringComparison.Ordinal);
                    var body = raw[(raw.IndexOf("\r\n\r\n", at, StringComparison.Ordinal) + 4)..];
                    var calendar = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(body[..body.IndexOf("--", StringComparison.Ordinal)].Replace("\r\n", "", StringComparison.Ordinal)));
                    mails.Add(message.GetProperty("Text").GetString() + message.GetProperty("HTML").GetString() + calendar.Replace("\r\n ", "", StringComparison.Ordinal));
                }

                return mails;
            }

            DateTime.UtcNow.Should().BeBefore(deadline, "the invitation should arrive");
            await Task.Delay(200);
        }
    }

    [Fact]
    public async Task The_link_stands_in_for_the_passcode_only_and_never_crosses_organisations()
    {
        var tenant = NewTenant();
        var (org, carol, dan) = (await PersonAsync(tenant, "Organiser"), await PersonAsync(tenant, "Carol"), await PersonAsync(tenant, "Dan"));
        var stranger = await PersonAsync(NewTenant(), "Elsewhere");
        await using var node = await LiveMediaNode.StartAsync(stack.ValkeyConnection, "node-link");
        var meeting = await MeetingAsync(org);
        meeting.Secret.Should().MatchRegex("^[A-Za-z0-9]{32}$", "at least 128 bits: 32 of 62 characters is 190");
        meeting.Link.Should().EndWith($"/meet/{meeting.Code}#k={meeting.Secret}", "in the fragment, which no server is sent");
        var other = await MeetingAsync(org);

        await RefusedAsync(await JoinAsync(carol, meeting.Code), HttpStatusCode.Forbidden, "meeting_passcode_wrong");
        await RefusedAsync(await JoinAsync(carol, meeting.Code, new string('a', 32)), HttpStatusCode.Forbidden, "meeting_passcode_wrong");
        await RefusedAsync(await JoinAsync(carol, meeting.Code, other.Secret), HttpStatusCode.Forbidden, "meeting_passcode_wrong");
        await RefusedAsync(await JoinAsync(stranger, meeting.Code, meeting.Secret), HttpStatusCode.NotFound, "meeting_not_found");
        await RefusedAsync(await GuestAsync(meeting.Code, new string('a', 32)), HttpStatusCode.NotFound, "meeting_not_found");
        await RefusedAsync(await GuestAsync(meeting.Code), HttpStatusCode.NotFound, "meeting_not_found");

        // Only people invited go straight in: those with the link wait in the lobby like those with the passcode.
        await OptionsAsync(org, meeting.Id, o => o["lobbyBypass"] = "Invited");
        await DataAsync(await JoinAsync(carol, meeting.Code, meeting.Secret));
        var call = (await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/chats/{meeting.Chat}/calls", new { video = false }))).GetProperty("id").GetGuid();
        await RefusedAsync(await carol.Client.PostAsync($"/api/v1/calls/{call}/ticket", null), HttpStatusCode.Conflict, "call_in_lobby");
        var vy = await DataAsync(await GuestAsync(meeting.Code, meeting.Secret));
        State(vy).Should().Be(GuestState.Lobby);
        vy.GetProperty("ticket").ValueKind.Should().Be(JsonValueKind.Null);

        // Someone turned away stays out, and a locked meeting stays closed, link or not.
        Guid guest;
        var (scope, db) = stack.Db((await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid());
        await using (scope)
        {
            guest = await db.CallParticipants.Where(p => p.CallId == call && p.GuestName == "Vy").Select(p => p.UserId).SingleAsync();
        }

        await DataAsync(await org.Client.PostAsJsonAsync($"/api/v1/calls/{call}/lobby", new { userIds = new[] { guest }, admit = false }));
        State(await DataAsync(await GuestAsync(meeting.Code, meeting.Secret, pass: vy.GetProperty("pass").GetString()))).Should().Be(GuestState.Denied);
        await OptionsAsync(org, meeting.Id, o => o["locked"] = true);
        await RefusedAsync(await GuestAsync(meeting.Code, meeting.Secret), HttpStatusCode.Forbidden, "meeting_locked");
        await DataAsync(await JoinAsync(dan, meeting.Code, meeting.Secret));
        await RefusedAsync(await dan.Client.PostAsync($"/api/v1/calls/{call}/ticket", null), HttpStatusCode.Forbidden, "meeting_locked");
    }

    [Fact]
    public async Task The_organisers_policy_against_people_without_an_account_holds_for_the_link()
    {
        var tenant = NewTenant();
        var org = await PersonAsync(tenant, "Organiser");
        var meeting = await MeetingAsync(org);
        var (scope, db) = stack.Db((await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid());
        await using (scope)
        {
            var policy = new Policy { Type = PolicyType.Meeting, Name = "No anonymous", Settings = """{"allowAnonymousUsersToJoinMeeting":false}""" };
            db.Policies.Add(policy);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = policy.Id, UserId = org.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        await RefusedAsync(await GuestAsync(meeting.Code, meeting.Secret), HttpStatusCode.Forbidden, "anonymous_join_disabled");
    }

    [Fact]
    public async Task Only_those_who_may_share_the_meeting_get_its_secret_and_only_its_organisers_the_passcode()
    {
        var tenant = NewTenant();
        var (org, co, an, carol, dan) = (await PersonAsync(tenant, "Organiser"), await PersonAsync(tenant, "Co"), await PersonAsync(tenant, "An"),
            await PersonAsync(tenant, "Carol"), await PersonAsync(tenant, "Dan"));
        var meeting = await MeetingAsync(org, new { userId = co.Id, required = true }, new { userId = an.Id, required = true });
        await OptionsAsync(org, meeting.Id, o => o["coOrganizerIds"] = new[] { co.Id });
        await DataAsync(await JoinAsync(carol, meeting.Code, passcode: meeting.Passcode));

        foreach (var runs in new[] { org, co })
        {
            var info = await InfoAsync(runs, meeting.Id);
            info.GetProperty("link").GetString().Should().Be(meeting.Link);
            info.GetProperty("passcode").GetString().Should().Be(meeting.Passcode);
            info.GetProperty("canRenew").GetBoolean().Should().BeTrue();
        }

        var invited = await InfoAsync(an, meeting.Id);
        invited.GetProperty("link").GetString().Should().Be(meeting.Link, "the invitation has it, and may be passed on");
        invited.GetProperty("passcode").ValueKind.Should().Be(JsonValueKind.Null);
        invited.GetProperty("canRenew").GetBoolean().Should().BeFalse();
        await RefusedAsync(await an.Client.PostAsync($"/api/v1/meetings/{meeting.Id}/join-info/renew", null), HttpStatusCode.Forbidden, "meeting_organizer_only");

        SecretOf((await InfoAsync(carol, meeting.Id)).GetProperty("link").GetString()!).Should().BeNull("she came in with the passcode and was not invited");
        await RefusedAsync(await dan.Client.GetAsync($"/api/v1/meetings/{meeting.Id}/join-info"), HttpStatusCode.NotFound, "meeting_not_found");

        await OptionsAsync(org, meeting.Id, o => o["allowInviteForwarding"] = false);
        SecretOf((await InfoAsync(an, meeting.Id)).GetProperty("link").GetString()!).Should().BeNull("the organiser keeps the invitation from being passed on");
        SecretOf((await InfoAsync(co, meeting.Id)).GetProperty("link").GetString()!).Should().Be(meeting.Secret);
        // What everyone who sees the meeting gets has none of it.
        (await (await an.Client.GetAsync($"/api/v1/meetings/{meeting.Id}")).Content.ReadAsStringAsync()).Should().NotContain(meeting.Secret).And.NotContain("sealed");
    }

    [Fact]
    public async Task Renewing_ends_the_old_link_and_passcode_and_sends_the_new_to_those_still_invited()
    {
        var tenant = NewTenant();
        var (org, carol) = (await PersonAsync(tenant, "Organiser"), await PersonAsync(tenant, "Carol"));
        var (stays, dropped, later) = ($"stays-{Guid.NewGuid():N}@example.com", $"dropped-{Guid.NewGuid():N}@example.com", $"later-{Guid.NewGuid():N}@example.com");
        var meeting = await MeetingAsync(org, new { email = stays, required = true }, new { email = dropped, required = true });
        (await MailsAsync(stays, 1)).Single().Should().Contain(meeting.Link).And.Contain(meeting.Passcode);
        (await MailsAsync(dropped, 1)).Single().Should().Contain(meeting.Link);

        // Someone added later gets what the first got (BUG-337).
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting.Id}", Body("Shared", new { email = stays }, new { email = dropped }, new { email = later })));
        (await MailsAsync(later, 1)).Single().Should().Contain(meeting.Link).And.Contain(meeting.Passcode);
        await MailsAsync(dropped, 2);

        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting.Id}", Body("Shared", new { email = stays }, new { email = later })));
        var renewed = await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{meeting.Id}/join-info/renew", null));
        var (code, link, passcode) = (renewed.GetProperty("joinCode").GetString()!, renewed.GetProperty("link").GetString()!, renewed.GetProperty("passcode").GetString()!);
        code.Should().NotBe(meeting.Code);
        SecretOf(link).Should().NotBe(meeting.Secret);
        passcode.Should().NotBe(meeting.Passcode);

        await RefusedAsync(await JoinAsync(carol, meeting.Code, meeting.Secret), HttpStatusCode.NotFound, "meeting_not_found");
        await RefusedAsync(await GuestAsync(meeting.Code, meeting.Secret), HttpStatusCode.NotFound, "meeting_not_found");
        await RefusedAsync(await JoinAsync(carol, code, meeting.Secret), HttpStatusCode.Forbidden, "meeting_passcode_wrong");
        await RefusedAsync(await JoinAsync(carol, code, passcode: meeting.Passcode), HttpStatusCode.Forbidden, "meeting_passcode_wrong");
        State(await DataAsync(await GuestAsync(code, passcode: passcode))).Should().Be(GuestState.NotStarted);
        await DataAsync(await JoinAsync(carol, code, SecretOf(link)));

        // Four mails, the renewal's own among them; the update before it, if it was still queued, carries what is valid when it leaves too.
        (await MailsAsync(stays, 4)).Should().Contain(m => m.Contains(link, StringComparison.Ordinal) && m.Contains(passcode, StringComparison.Ordinal));
        // The cancellation of someone taken off may leave after the renewal: it tells them nothing new.
        (await MailsAsync(dropped, 3)).Should().NotContain(m => m.Contains(SecretOf(link)!, StringComparison.Ordinal) || m.Contains(passcode, StringComparison.Ordinal));

        var (scope, db) = stack.Db((await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid());
        await using (scope)
        {
            var log = await db.AuditLogs.SingleAsync(a => a.Action == "meeting.link_renewed" && a.EntityId == meeting.Id.ToString());
            log.UserId.Should().Be(org.Id);
            JsonSerializer.Serialize(log).Should().NotContain(SecretOf(link)).And.NotContain(passcode).And.NotContain(code);
        }

        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{meeting.Id}/cancel", null));
        await RefusedAsync(await org.Client.PostAsync($"/api/v1/meetings/{meeting.Id}/join-info/renew", null), HttpStatusCode.Conflict, "meeting_cancelled");
        SecretOf((await InfoAsync(org, meeting.Id)).GetProperty("link").GetString()!).Should().BeNull();
    }

    [Fact]
    public async Task A_meeting_from_before_keeps_its_passcode_and_gets_a_link()
    {
        var tenant = NewTenant();
        var (org, carol, dan) = (await PersonAsync(tenant, "Organiser"), await PersonAsync(tenant, "Carol"), await PersonAsync(tenant, "Dan"));
        var meeting = await MeetingAsync(org);
        var (scope, db) = stack.Db((await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid());
        await using (scope)
        {
            await db.Meetings.Where(m => m.Id == meeting.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.LinkHash, (byte[]?)null).SetProperty(m => m.SealedJoin, (string?)null));
        }

        await RefusedAsync(await JoinAsync(carol, meeting.Code, meeting.Secret), HttpStatusCode.Forbidden, "meeting_passcode_wrong");
        await DataAsync(await JoinAsync(carol, meeting.Code, passcode: meeting.Passcode));
        var asked = await Task.WhenAll(InfoAsync(org, meeting.Id), InfoAsync(org, meeting.Id));
        var link = asked[0].GetProperty("link").GetString()!;
        SecretOf(link).Should().NotBeNull();
        asked[1].GetProperty("link").GetString().Should().Be(link, "asked for twice at once, one link");
        asked[0].GetProperty("passcode").ValueKind.Should().Be(JsonValueKind.Null, "only its hash was kept");
        await DataAsync(await JoinAsync(dan, meeting.Code, SecretOf(link)));
        State(await DataAsync(await GuestAsync(meeting.Code, passcode: meeting.Passcode))).Should().Be(GuestState.NotStarted, "the old passcode still works");
    }

    [Fact]
    public async Task A_copy_of_the_database_has_no_usable_link_or_passcode()
    {
        var org = await PersonAsync(NewTenant(), "Organiser");
        var (one, two) = (await MeetingAsync(org, new { email = $"queued-{Guid.NewGuid():N}@example.com" }), await MeetingAsync(org));
        var secrets = stack.Api.Services.GetRequiredService<MeetingJoinSecrets>();
        var (scope, db) = stack.Db((await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid());
        await using (scope)
        {
            var rows = await db.Meetings.Where(m => m.Id == one.Id || m.Id == two.Id).ToDictionaryAsync(m => m.Id);
            var stored = JsonSerializer.Serialize(rows.Values) + JsonSerializer.Serialize(await db.MeetingMails.Where(m => m.MeetingId == one.Id).ToListAsync());
            stored.Should().NotContain(one.Secret).And.NotContain($"\"{one.Passcode}\"");
            (await secrets.ReadAsync(db, rows[one.Id], CancellationToken.None)).Should().Be(new MeetingJoinSecret(one.Passcode, one.Secret));
            rows[two.Id].SealedJoin = rows[one.Id].SealedJoin;
            (await secrets.ReadAsync(db, rows[two.Id], CancellationToken.None)).Should().BeNull("sealed for one meeting, it opens nothing on another");
        }
    }

    [Fact]
    public async Task A_webinar_is_joined_by_registering_and_a_town_hall_by_its_plain_link()
    {
        var org = await PersonAsync(NewTenant(), "Organiser");
        var (start, end) = (DateTimeOffset.UtcNow.AddDays(1), DateTimeOffset.UtcNow.AddDays(1).AddHours(1));
        var webinar = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/webinars", new
        {
            title = "Open talk", startAt = start, endAt = end, timeZone = "UTC", presenterIds = Array.Empty<Guid>(),
            settings = new { @public = true, capacity = (int?)null, requireApproval = false, waitlist = false, questions = Array.Empty<object>(), registrationOpen = true },
        }))).GetProperty("id").GetGuid();
        var info = await InfoAsync(org, webinar);
        SecretOf(info.GetProperty("link").GetString()!).Should().BeNull("it would let people past the registration");
        info.GetProperty("canRenew").GetBoolean().Should().BeFalse();
        await RefusedAsync(await org.Client.PostAsync($"/api/v1/meetings/{webinar}/join-info/renew", null), HttpStatusCode.BadRequest, "meeting_link_fixed");
    }

    [Fact]
    public async Task Someone_of_the_organisation_cannot_guess_a_passcode_without_limit()
    {
        var tenant = NewTenant();
        var (org, carol, dan) = (await PersonAsync(tenant, "Organiser"), await PersonAsync(tenant, "Carol"), await PersonAsync(tenant, "Dan"));
        var meeting = await MeetingAsync(org);
        for (var i = 0; i < GuestJoinLimit.PerAddress.Limit; i++)
        {
            await RefusedAsync(await JoinAsync(carol, meeting.Code, passcode: "wrong1"), HttpStatusCode.Forbidden, "meeting_passcode_wrong");
        }

        await RefusedAsync(await JoinAsync(carol, meeting.Code, passcode: meeting.Passcode), HttpStatusCode.TooManyRequests, "rate_limited");
        await DataAsync(await JoinAsync(dan, meeting.Code, meeting.Secret));
    }

    [Fact]
    public async Task Where_people_meet_is_in_the_invitation_and_stays_until_it_is_changed()
    {
        // T-1006.
        var tenant = "place-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var guest = $"place-{Guid.NewGuid():N}@example.com";
        object WithPlace(string? location) => new
        {
            title = "Visit", startAt = DateTimeOffset.UtcNow.AddDays(1), endAt = DateTimeOffset.UtcNow.AddDays(1).AddHours(1), timeZone = "UTC", location,
            invitees = new[] { new { email = guest, required = true } },
        };
        var made = (await DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", WithPlace("12 Lotus Street,\n floor 3")))).GetProperty("meeting");
        made.GetProperty("location").GetString().Should().Be("12 Lotus Street, floor 3", "a place is one line");
        var path = $"/api/v1/meetings/{made.GetProperty("id").GetGuid()}";
        var mail = (await MailsAsync(guest, 1)).Single();
        mail.Should().Contain("Location: 12 Lotus Street, floor 3").And.Contain("LOCATION:12 Lotus Street\\, floor 3");

        (await DataAsync(await org.Client.PutAsJsonAsync(path, WithPlace(null)))).GetProperty("location").GetString().Should().Be("12 Lotus Street, floor 3", "not said: left as it is");
        (await DataAsync(await org.Client.PutAsJsonAsync(path, WithPlace("")))).GetProperty("location").ValueKind.Should().Be(JsonValueKind.Null);
        (await org.Client.PutAsJsonAsync(path, WithPlace(new string('x', 257)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
