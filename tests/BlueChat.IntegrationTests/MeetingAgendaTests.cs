using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Domain;
using BlueChat.Infrastructure.Chat;
using BlueChat.Infrastructure.Meetings;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>The agenda written while scheduling (T-991, docs/00 D152): the meeting's shared notes from the start, sent with the invitation.</summary>
[Collection(StackCollection.Name)]
public sealed class MeetingAgendaTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id, string Email);

    private static readonly DateTimeOffset Start = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);

    private static string NewTenant() => "ag-" + Guid.NewGuid().ToString("N")[..10];

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var email = $"{Guid.NewGuid():N}@acme.test";
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid(), email);
    }

    private static object Invited(Person person) => new { userId = person.Id, required = true };

    private static object Body(string? agendaHtml, object[] invitees, string? recurrence = null, int agendaVersion = 0, DateTimeOffset? startAt = null, Guid? templateId = null) => new
    {
        title = "Weekly", descriptionHtml = "<p>Details</p>", startAt = startAt ?? Start, endAt = (startAt ?? Start).AddHours(1), timeZone = "UTC", recurrence, invitees, agendaHtml,
        agendaVersion, templateId,
    };

    private static async Task<Guid> CreateAsync(Person organizer, object body) =>
        (await DataAsync(await organizer.Client.PostAsJsonAsync("/api/v1/meetings", body))).GetProperty("meeting").GetProperty("id").GetGuid();

    private static async Task<JsonElement> NotesAsync(Person person, Guid meeting) => await DataAsync(await person.Client.GetAsync($"/api/v1/meetings/{meeting}/notes"));

    private static string At(Person person) => $"<span data-type=\"mention\" data-id=\"{person.Id}\">@x</span>";

    private static async Task<List<JsonElement>> MentionsAsync(Person person, Guid meeting) =>
        [.. (await DataAsync(await person.Client.GetAsync("/api/v1/activity?filter=Mentions"))).EnumerateArray()
            .Where(entry => entry.GetProperty("meetingId").ValueKind == JsonValueKind.String && entry.GetProperty("meetingId").GetGuid() == meeting)];

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    private sealed record Mail(string Text, string Html, string Calendar);

    /// <summary>The mails sent to an address, oldest first, once there are <paramref name="count"/>.</summary>
    private async Task<List<Mail>> MailsAsync(string address, int count)
    {
        using var http = new HttpClient { BaseAddress = stack.MailApi };
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            await stack.Api.Services.GetRequiredService<MeetingMails>().RunAsync(CancellationToken.None);
            var found = (await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + address)}")).GetProperty("messages")
                .EnumerateArray().OrderBy(m => m.GetProperty("Created").GetDateTimeOffset()).Select(m => m.GetProperty("ID").GetString()!).ToList();
            if (found.Count >= count || DateTime.UtcNow > deadline)
            {
                var mails = new List<Mail>();
                foreach (var id in found)
                {
                    var mail = await http.GetFromJsonAsync<JsonElement>($"/api/v1/message/{id}");
                    var raw = await http.GetStringAsync($"/api/v1/message/{id}/raw");
                    var at = raw.IndexOf("Content-Type: text/calendar", StringComparison.Ordinal);
                    var part = raw[(raw.IndexOf("\r\n\r\n", at, StringComparison.Ordinal) + 4)..];
                    part = part[..part.IndexOf("--", StringComparison.Ordinal)].Replace("\r\n", "", StringComparison.Ordinal);
                    mails.Add(new Mail(mail.GetProperty("Text").GetString()!.Replace("\r\n", "\n", StringComparison.Ordinal), mail.GetProperty("HTML").GetString()!,
                        System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(part)).Replace("\r\n ", "", StringComparison.Ordinal)));
                }

                mails.Should().HaveCount(count);
                return mails;
            }

            await Task.Delay(200);
        }
    }

    [Fact]
    public async Task The_agenda_is_the_meetings_notes_from_the_start_and_goes_with_the_invitation_to_those_who_can_open_it()
    {
        var tenant = NewTenant();
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An Nguyễn");
        var guest = $"guest-{Guid.NewGuid():N}@example.com";
        var html = $"<h2>Numbers; costs, <b>R&amp;D</b></h2><script>alert(1)</script><p onclick=\"x()\">{At(an)} opens</p>"
            + "<ul data-type=\"taskList\"><li data-type=\"taskItem\" data-checked=\"false\"><p>Book a room</p></li></ul><p><a href=\"javascript:x()\">bad</a> 1 &lt; 2</p>";
        var meeting = await CreateAsync(org, Body(html, [Invited(an), new { email = guest, required = true }], "FREQ=WEEKLY;BYDAY=MO;COUNT=3"));

        // Anyone in the meeting reads it, and goes on from it.
        var note = await NotesAsync(an, meeting);
        note.GetProperty("version").GetInt32().Should().Be(1);
        note.GetProperty("html").GetString().Should().Contain("@An Nguyễn").And.NotContain("script").And.NotContain("onclick").And.NotContain("javascript");
        note.GetProperty("updatedBy").GetGuid().Should().Be(org.Id);
        (await MentionsAsync(an, meeting)).Should().ContainSingle().Which.GetProperty("preview").GetString().Should().Be("@An Nguyễn opens");

        var mail = (await MailsAsync(an.Email, 1)).Single();
        mail.Text.Should().Contain("Agenda\nNumbers; costs, R&D\n@An Nguyễn opens\n☐ Book a room\n\nbad 1 < 2").And.Contain($"Open the agenda and notes: ").And.Contain($"/calendar?notes={meeting}");
        mail.Html.Should().Contain("<h2>Numbers; costs, <b>R&amp;D</b></h2>").And.Contain("☐ Book a room").And.Contain("1 &lt; 2").And.Contain($"/calendar?notes={meeting}\"")
            .And.NotContain("alert(1)").And.NotContain("onclick").And.NotContain("javascript").And.NotContain("data-type").And.NotContain("goes on in BlueChat");
        mail.Calendar.Should().Contain("""\n\nAgenda\nNumbers\; costs\, R&D\n@An Nguyễn opens\n☐ Book a room\n\nbad 1 < 2\n""").And.Contain($"/calendar?notes={meeting}")
            .And.Contain("DESCRIPTION:Details");

        // Someone from outside can't open the notes: their mail has the details and nothing of the agenda.
        var outside = (await MailsAsync(guest, 1)).Single();
        foreach (var part in new[] { outside.Text, outside.Html, outside.Calendar })
        {
            part.Should().Contain("Details").And.NotContain("Agenda").And.NotContain("Book a room").And.NotContain("calendar?notes=");
        }

        // Changing the notes later mails nobody and tells nobody again; a mail about something else has them as they are by then.
        await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/notes", new { html = note.GetProperty("html").GetString() + "<p>Budget</p>", baseVersion = 1 }));
        await stack.Api.Services.GetRequiredService<MeetingMails>().RunAsync(CancellationToken.None);
        await MailsAsync(an.Email, 1);
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}", Body(null, [Invited(an)], "FREQ=WEEKLY;BYDAY=MO;COUNT=3", startAt: Start.AddHours(1))));
        (await MailsAsync(an.Email, 2))[1].Text.Should().Contain("Budget");
        (await NotesAsync(org, meeting)).GetProperty("version").GetInt32().Should().Be(2, "an update without an agenda leaves the notes alone");
        (await MentionsAsync(an, meeting)).Should().ContainSingle();

        // A cancellation carries none.
        await DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{meeting}/cancel", null));
        (await MailsAsync(an.Email, 3))[2].Text.Should().NotContain("Budget").And.NotContain("calendar?notes=");
    }

    [Fact]
    public async Task Changing_a_meeting_changes_its_agenda_too_or_neither()
    {
        var tenant = NewTenant();
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var stranger = await PersonAsync(tenant, "Stranger");
        var foreigner = await PersonAsync(NewTenant(), "Foreigner");
        var meeting = await CreateAsync(org, Body(null, [Invited(an)]));
        (await NotesAsync(an, meeting)).GetProperty("version").GetInt32().Should().Be(0);
        (await MailsAsync(an.Email, 1)).Single().Text.Should().NotContain("Agenda");

        // Binh is invited and named in the same change; a stranger stays a plain name.
        var agenda = $"<p>{At(binh)} and {At(stranger)}</p>";
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}", Body(agenda, [Invited(an), Invited(binh)])));
        (await NotesAsync(binh, meeting)).GetProperty("html").GetString().Should().Contain("@Binh").And.Contain("<span>@x</span>");
        (await MentionsAsync(binh, meeting)).Should().ContainSingle();
        (await MentionsAsync(stranger, meeting)).Should().BeEmpty();
        (await MailsAsync(an.Email, 2))[1].Text.Should().Contain("Agenda\n@Binh and @x");

        // An saved the notes meanwhile: nothing of the organiser's change happens and nobody is mailed.
        await DataAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/notes", new { html = "<p>An's</p>", baseVersion = 1 }));
        await RefusedAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}", Body("<p>Mine</p>", [Invited(an)], agendaVersion: 1, startAt: Start.AddDays(1))),
            HttpStatusCode.Conflict, "note_changed");
        (await DataAsync(await org.Client.GetAsync($"/api/v1/meetings/{meeting}"))).GetProperty("startAt").GetDateTimeOffset().Should().Be(Start);
        (await NotesAsync(org, meeting)).GetProperty("text").GetString().Should().Be("An's");
        await MailsAsync(an.Email, 2);

        // Emptied: the mail has no agenda any more.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}", Body("", [Invited(an)], agendaVersion: 2)));
        (await NotesAsync(org, meeting)).GetProperty("text").GetString().Should().BeEmpty();
        (await MailsAsync(an.Email, 3))[2].Text.Should().NotContain("Agenda");

        // Only the organiser changes a meeting; others of the organisation and of another don't even see it.
        await RefusedAsync(await an.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}", Body("<p>x</p>", [], agendaVersion: 3)), HttpStatusCode.Forbidden, "meeting_organizer_only");
        foreach (var other in new[] { stranger, foreigner })
        {
            (await other.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}", Body("<p>x</p>", [], agendaVersion: 3))).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await other.Client.GetAsync($"/api/v1/meetings/{meeting}/notes")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        // People of another organisation can't be named either, and a blank agenda is none.
        var second = await CreateAsync(org, Body($"<p>{At(foreigner)}</p>", [Invited(an)]));
        (await MentionsAsync(foreigner, second)).Should().BeEmpty();
        (await NotesAsync(org, await CreateAsync(org, Body("<p> </p>", [Invited(an)])))).GetProperty("version").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task A_refused_agenda_leaves_nothing_behind_and_a_meeting_that_prevents_copying_mails_the_link_alone()
    {
        var tenant = NewTenant();
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var tenantId = (await DataAsync(await org.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        await RefusedAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings", Body($"<p>{new string('a', MessageContent.MaxTextLength + 1)}</p>", [Invited(an)])),
            HttpStatusCode.BadRequest, "note_invalid");
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var off = new Policy { Type = PolicyType.Meeting, Name = "No shared notes", Settings = """{"allowSharedNotes":false}""" };
            db.Policies.Add(off);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = off.Id, UserId = binh.Id, Type = PolicyType.Meeting });
            db.MeetingTemplates.Add(new MeetingTemplate { Name = "Quiet", Values = """{"preventCopying":true,"hideAttendeeNames":true}""" });
            await db.SaveChangesAsync();
            await RefusedAsync(await binh.Client.PostAsJsonAsync("/api/v1/meetings", Body("<p>x</p>", [Invited(an)])), HttpStatusCode.Forbidden, "meeting_notes_disabled");
            (await db.Meetings.CountAsync()).Should().Be(0);
            (await db.MeetingNotes.CountAsync()).Should().Be(0);
            (await db.MeetingMails.CountAsync()).Should().Be(0);
        }

        await CreateAsync(binh, Body(null, [])); // without an agenda they schedule as before
        var template = (await DataAsync(await org.Client.GetAsync("/api/v1/meeting-templates"))).EnumerateArray().Single(t => t.GetProperty("name").GetString() == "Quiet")
            .GetProperty("id").GetGuid();
        var meeting = await CreateAsync(org, Body($"<p>Secret plan {At(an)}</p>", [Invited(an)], templateId: template));
        var mail = (await MailsAsync(an.Email, 1)).Single();
        foreach (var part in new[] { mail.Text, mail.Html, mail.Calendar })
        {
            part.Should().Contain("Agenda").And.Contain($"/calendar?notes={meeting}").And.NotContain("Secret");
        }

        (await NotesAsync(an, meeting)).GetProperty("text").GetString().Should().StartWith("Secret plan");
        (await MentionsAsync(an, meeting)).Should().BeEmpty("with attendee names hidden only organisers and presenters can be mentioned");
    }

    [Fact]
    public async Task A_long_agenda_is_cut_in_the_mail_and_whole_behind_the_link()
    {
        var tenant = NewTenant();
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var meeting = await CreateAsync(org, Body(string.Concat(Enumerable.Range(1, 400).Select(n => $"<p>Điểm số {n}</p>")), [Invited(an)]));
        var mail = (await MailsAsync(an.Email, 1)).Single();
        mail.Text.Should().Contain("Điểm số 100\n").And.NotContain("Điểm số 300").And.Contain("The agenda goes on in BlueChat.").And.Contain($"/calendar?notes={meeting}");
        mail.Html.Should().NotContain("Điểm số 300").And.Contain("The agenda goes on in BlueChat.");
        (await NotesAsync(an, meeting)).GetProperty("text").GetString().Should().EndWith("Điểm số 400");
    }

    [Fact]
    public void An_excerpt_keeps_the_form_and_stops_at_a_word()
    {
        MessageContent.Excerpt("<ul><li><p>one</p></li></ul><p><strong>Bold</strong></p>", 100).Should().Be(new NoteExcerpt("<ul><li><p>one</p></li></ul><p><strong>Bold</strong></p>", "one\n\nBold", false));
        MessageContent.Excerpt("<p>one two three four</p><p>five</p>", 12).Should().Be(new NoteExcerpt("<p>one two…</p>", "one two…", true));
        MessageContent.Excerpt("<p>aaaa😀😀</p>", 6).Html.Should().Be("<p>aaaa…</p>", "a character of two halves stays whole");
        MessageContent.Excerpt("<p>all of it</p><p></p>", 10).Cut.Should().BeFalse("nothing written was left out");
        MessageContent.Excerpt(string.Concat(Enumerable.Repeat("<br>", 5000)) + "<p>end</p>", 100).Html.Length.Should().BeLessThan(600);
        var list = MessageContent.Excerpt("<ul data-type=\"taskList\"><li data-type=\"taskItem\" data-checked=\"true\"><p>Done <span data-type=\"emoji\" data-id=\"x\">:a:</span></p></li></ul>", 100);
        list.Html.Should().Be("<ul style=\"list-style: none; padding-left: 0\"><li><p>☑ Done <span>:a:</span></p></li></ul>");
        list.Text.Should().Be("☑ Done :a:");
    }
}
