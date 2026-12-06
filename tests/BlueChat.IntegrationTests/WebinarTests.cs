using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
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
        csv.Should().Contain("Name,Email,Status,Registered,Company").And.Contain("Bob,bob@ext.test,Registered");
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
        await DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{meetingId}/webinar/registrations/{registration.GetProperty("id").GetGuid()}",
            new { status = (int)RegistrationStatus.Registered }));

        // Approved, Dan is an invitee: the webinar is in his calendar and he can open its chat.
        (await DataAsync(await dan.Client.GetAsync($"/api/v1/meetings/{meetingId}"))).GetProperty("title").GetString().Should().Be("Town talk");
    }
}
