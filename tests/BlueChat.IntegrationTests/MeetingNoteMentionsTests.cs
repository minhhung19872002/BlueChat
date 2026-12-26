using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BlueChat.Domain;
using BlueChat.Infrastructure.Activity;
using BlueChat.Infrastructure.Chat;
using BlueChat.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using static BlueChat.IntegrationTests.StackFixture;

namespace BlueChat.IntegrationTests;

/// <summary>Mentions and checklists in a meeting's shared notes (T-982, docs/00 D144).</summary>
[Collection(StackCollection.Name)]
public sealed class MeetingNoteMentionsTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name, string? email = null)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)), "en");
        return new Person(client, (await DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static async Task<Guid> MeetingAsync(Person organizer, params Person[] invited) => (await DataAsync(await organizer.Client.PostAsJsonAsync("/api/v1/meetings", new
    {
        title = "Weekly", startAt = DateTimeOffset.UtcNow, endAt = DateTimeOffset.UtcNow.AddHours(1), timeZone = "UTC",
        invitees = invited.Select(person => new { userId = person.Id, required = true }).ToArray(),
    }))).GetProperty("meeting").GetProperty("id").GetGuid();

    private static string At(Person person, string shown = "@someone") => $"<span data-type=\"mention\" data-id=\"{person.Id}\">{shown}</span>";

    private static string Item(string text, bool done = false, Guid? id = null) =>
        $"<li data-type=\"taskItem\" data-checked=\"{(done ? "true" : "false")}\"{(id is null ? "" : $" data-id=\"{id}\"")}><p>{text}</p></li>";

    private static string List(params string[] items) => $"<ul data-type=\"taskList\">{string.Concat(items)}</ul>";

    private static async Task<JsonElement> SaveAsync(Person person, Guid meeting, string html, int baseVersion) =>
        await DataAsync(await person.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/notes", new { html, baseVersion }));

    private static Task<HttpResponseMessage> TickAsync(Person person, Guid meeting, Guid item, bool on) =>
        person.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/notes/items/{item}", new { @checked = on });

    private static List<Guid> Items(JsonElement note) =>
        [.. Regex.Matches(note.GetProperty("html").GetString()!, "<li[^>]*data-id=\"([^\"]+)\"").Select(match => Guid.Parse(match.Groups[1].Value))];

    private static async Task<List<JsonElement>> NoteEntriesAsync(Person person, Guid meeting) =>
        [.. (await DataAsync(await person.Client.GetAsync("/api/v1/activity?filter=Mentions"))).EnumerateArray()
            .Where(entry => entry.GetProperty("meetingId").ValueKind == JsonValueKind.String && entry.GetProperty("meetingId").GetGuid() == meeting)];

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be(code);
    }

    [Fact]
    public async Task Someone_mentioned_hears_once_for_each_mention_and_not_with_every_save()
    {
        var tenant = "nm-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var email = $"an.{Guid.NewGuid():N}@acme.test";
        var an = await PersonAsync(tenant, "An Nguyễn", email);
        var meeting = await MeetingAsync(org, an);

        var first = await SaveAsync(org, meeting, $"<p>Agenda</p><p>{At(an, "@Director")} brings the numbers</p><p>{At(org)} opens</p>", 0);
        first.GetProperty("html").GetString().Should().Contain("@An Nguyễn").And.NotContain("Director", "a mention shows the name of who it tells");
        var entry = (await NoteEntriesAsync(an, meeting)).Should().ContainSingle().Subject;
        entry.GetProperty("actorName").GetString().Should().Be("Organiser");
        entry.GetProperty("detail").GetString().Should().Be("Weekly");
        entry.GetProperty("preview").GetString().Should().Be("@An Nguyễn brings the numbers");
        (await NoteEntriesAsync(org, meeting)).Should().BeEmpty("nobody is told of naming themselves");

        // Saving on, by anyone, tells nobody again; neither does a tick.
        var html = first.GetProperty("html").GetString()!;
        await SaveAsync(org, meeting, html + "<p>More</p>", 1);
        var third = await SaveAsync(an, meeting, html + "<p>More</p>" + List(Item("Book a room")), 2);
        await DataAsync(await TickAsync(org, meeting, Items(third).Single(), true));
        (await NoteEntriesAsync(an, meeting)).Should().ContainSingle();

        // Another mention of the same person is another entry, with its own line.
        await SaveAsync(org, meeting, html + List(Item($"{At(an)} sends the slides")), 4);
        var entries = await NoteEntriesAsync(an, meeting);
        entries.Should().HaveCount(2);
        entries[0].GetProperty("preview").GetString().Should().Be("@An Nguyễn sends the slides");

        // The missed activity email says where, and leads to the notes.
        await stack.Api.Services.GetRequiredService<MissedDigest>().RunAsync(DateTimeOffset.UtcNow.AddMinutes(20), CancellationToken.None);
        var text = await DigestAsync(email);
        text.Should().Contain("Organiser mentioned you in the notes of Weekly").And.Contain($"/calendar?notes={meeting}");

        // Deleting the recap's content takes the quoted lines along.
        await DataAsync(await org.Client.DeleteAsync($"/api/v1/meetings/{meeting}/recap"));
        (await NoteEntriesAsync(an, meeting)).Should().HaveCount(2).And.OnlyContain(item => item.GetProperty("preview").ValueKind == JsonValueKind.Null);
    }

    private async Task<string> DigestAsync(string address)
    {
        using var http = new HttpClient { BaseAddress = stack.MailApi };
        for (var i = 0; i < 50; i++)
        {
            var found = await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + address)}");
            foreach (var mail in found.GetProperty("messages").EnumerateArray().Where(m => !m.GetProperty("Subject").GetString()!.StartsWith("Invitation", StringComparison.Ordinal)))
            {
                return (await http.GetFromJsonAsync<JsonElement>($"/api/v1/message/{mail.GetProperty("ID").GetString()}")).GetProperty("Text").GetString()!;
            }

            await Task.Delay(200);
        }

        return "";
    }

    [Fact]
    public async Task Only_people_who_can_open_the_notes_are_offered_and_can_be_mentioned()
    {
        var tenant = "nm-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var colleague = await PersonAsync(tenant, "Colleague");
        var foreigner = await PersonAsync("nm-" + Guid.NewGuid().ToString("N")[..10], "Foreigner");
        var meeting = await MeetingAsync(org, an);
        async Task<List<Guid>> OfferedAsync(Person person) =>
            [.. (await DataAsync(await person.Client.GetAsync($"/api/v1/meetings/{meeting}/notes/people"))).EnumerateArray().Select(p => p.GetProperty("userId").GetGuid())];

        (await OfferedAsync(an)).Should().BeEquivalentTo([org.Id, an.Id]);
        foreach (var outsider in new[] { colleague, foreigner })
        {
            (await outsider.Client.GetAsync($"/api/v1/meetings/{meeting}/notes/people")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        var saved = await SaveAsync(org, meeting, $"<p>{At(colleague, "@Colleague")} {At(foreigner, "@Foreigner")} <span data-type=\"mention\" data-id=\"everyone\">@everyone</span></p>", 0);
        saved.GetProperty("html").GetString().Should()
            .Be("<p><span>@Colleague</span> <span>@Foreigner</span> <span>@everyone</span></p>", "what cannot be a mention stays as text");
        (await NoteEntriesAsync(colleague, meeting)).Should().BeEmpty();
        (await NoteEntriesAsync(foreigner, meeting)).Should().BeEmpty();

        // An turned mentions off: nothing in their feed; the note still names them.
        await DataAsync(await an.Client.PutAsJsonAsync("/api/v1/me/settings", new { chatNotifications = new { mentions = "off" } }));
        await SaveAsync(org, meeting, $"<p>{At(an)}</p>", 1);
        (await NoteEntriesAsync(an, meeting)).Should().BeEmpty();

        // With attendee names hidden, the one page everybody reads offers only organisers and presenters.
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/options", new
        {
            lobbyBypass = "Organization", presenters = "Specific", presenterIds = Array.Empty<Guid>(), attendeeMic = true, attendeeCamera = true,
            chat = "On", reactions = true, recordAutomatically = false, locked = false, hideAttendeeNames = true, allowForwarding = true,
        }));
        (await OfferedAsync(org)).Should().Equal(org.Id);
    }

    [Fact]
    public async Task Ticks_of_two_people_are_both_kept_and_change_nothing_else()
    {
        var tenant = "nm-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var stranger = await PersonAsync(tenant, "Stranger");
        var foreigner = await PersonAsync("nm-" + Guid.NewGuid().ToString("N")[..10], "Foreigner");
        var meeting = await MeetingAsync(org, an);
        var saved = await SaveAsync(org, meeting, "<p>Agenda</p>" + List([.. Enumerable.Range(1, 6).Select(n => Item($"Step {n}"))]), 0);
        var items = Items(saved);
        items.Should().HaveCount(6).And.OnlyHaveUniqueItems();
        saved.GetProperty("text").GetString().Should().Be("Agenda\n☐ Step 1\n\n☐ Step 2\n\n☐ Step 3\n\n☐ Step 4\n\n☐ Step 5\n\n☐ Step 6");

        // All at once, from the version both were looking at.
        var answers = await Task.WhenAll(items.Select((item, index) => TickAsync(index % 2 == 0 ? org : an, meeting, item, true)));
        answers.Should().OnlyContain(answer => answer.IsSuccessStatusCode);
        var note = await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{meeting}/notes"));
        note.GetProperty("text").GetString()!.Split('☑').Should().HaveCount(7, "every tick is kept");
        note.GetProperty("version").GetInt32().Should().Be(7);
        note.GetProperty("html").GetString().Should().Be(saved.GetProperty("html").GetString()!.Replace("data-checked=\"false\"", "data-checked=\"true\""));

        // The same tick again is no change; a save from before the ticks is refused, so it cannot undo them.
        (await DataAsync(await TickAsync(an, meeting, items[0], true))).GetProperty("version").GetInt32().Should().Be(7);
        await RefusedAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meeting}/notes", new { html = saved.GetProperty("html").GetString(), baseVersion = 1 }),
            HttpStatusCode.Conflict, "note_changed");
        await RefusedAsync(await TickAsync(an, meeting, Guid.NewGuid(), true), HttpStatusCode.NotFound, "note_item_not_found");

        // Someone else's meeting, in the organisation or another: not found.
        (await TickAsync(stranger, meeting, items[0], false)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await TickAsync(foreigner, meeting, items[0], false)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Reading only (meeting policy, T-616): the state shows, ticking is refused.
        var tenantId = (await DataAsync(await an.Client.GetAsync("/api/v1/me"))).GetProperty("tenantId").GetGuid();
        var (scope, db) = stack.Db(tenantId);
        await using (scope)
        {
            var off = new Policy { Type = PolicyType.Meeting, Name = "No shared notes", Settings = """{"allowSharedNotes":false}""" };
            db.Policies.Add(off);
            db.PolicyAssignments.Add(new PolicyAssignment { PolicyId = off.Id, UserId = an.Id, Type = PolicyType.Meeting });
            await db.SaveChangesAsync();
        }

        await RefusedAsync(await TickAsync(an, meeting, items[0], false), HttpStatusCode.Forbidden, "meeting_notes_disabled");
        (await DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{meeting}/notes"))).GetProperty("text").GetString().Should().Contain("☑ Step 1");
    }

    [Fact]
    public void Checklists_are_stored_clean_and_messages_have_none()
    {
        var known = Guid.NewGuid();
        var nobody = new Dictionary<Guid, string?>();
        // As an editor or a paste may send it: form controls, a script, a bad tick, a copied id, an item outside a checklist.
        var note = MessageContent.FromNoteHtml($"""
            <ul data-type="taskList" onclick="x()"><li data-type="taskItem" data-checked="true" data-id="{known}"><label><input type="checkbox" checked></label><div><p>One<script>alert(1)</script></p></div></li><li data-checked="yes" data-id="{known}"><p>Two</p></li></ul><ul><li data-type="taskItem" data-checked="true"><p>Plain</p></li></ul>
            """, nobody);
        note.Html.Should().Contain($"<li data-type=\"taskItem\" data-checked=\"true\" data-id=\"{known}\"><p>One</p></li>").And.Contain("<ul><li><p>Plain</p></li></ul>")
            .And.NotContain("input").And.NotContain("script").And.NotContain("onclick");
        Regex.Count(note.Html, known.ToString()).Should().Be(1, "a copied item gets an id of its own");
        note.Text.Should().StartWith("☑ One").And.Contain("☐ Two");
        MessageContent.FromNoteHtml(note.Html, nobody).Html.Should().Be(note.Html, "saving again changes nothing");

        const string old = "<h2>Agenda</h2><ul><li><p>one</p></li></ul><p><strong>Bold</strong></p>";
        MessageContent.FromNoteHtml(old, nobody).Html.Should().Be(old, "a note from before keeps its form");
        MessageContent.FromHtml(note.Html, new HashSet<Guid>()).Html.Should().NotContain("taskItem").And.NotContain("data-checked").And.NotContain("data-id");
    }
}
