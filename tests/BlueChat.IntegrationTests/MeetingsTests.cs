using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BlueChat.Application.Features.Meetings;
using BlueChat.Domain;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace BlueChat.IntegrationTests;

/// <summary>Scheduled meetings (spec §9.2, T-140): who sees them, who changes them, SEQUENCE, the meeting's chat.</summary>
[Collection(StackCollection.Name)]
public sealed class MeetingsTests(StackFixture stack)
{
    private sealed record Person(HttpClient Client, Guid Id);

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name)), "en");
        return new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid());
    }

    private static object Body(string title, DateTimeOffset start, object[] invitees, string? rrule = null, string zone = "Asia/Ho_Chi_Minh") => new
    {
        title, descriptionHtml = "<p>Agenda</p>", startAt = start, endAt = start.AddMinutes(30), timeZone = zone, recurrence = rrule, invitees,
    };

    [Fact]
    public async Task A_meeting_is_seen_by_its_people_changed_by_its_organiser_and_every_change_raises_its_sequence()
    {
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var binh = await PersonAsync(tenant, "Binh");
        var outsider = await PersonAsync(tenant, "Outsider");
        var start = DateTimeOffset.UtcNow.AddDays(1).Date.AddHours(3);

        var created = await StackFixture.DataAsync(await org.Client.PostAsJsonAsync("/api/v1/meetings",
            Body("Sprint review", start, [new { userId = an.Id, required = true }, new { email = "Guest@Example.COM", required = false }],
                rrule: "FREQ=WEEKLY;BYDAY=MO,WE;COUNT=10")));
        var passcode = created.GetProperty("passcode").GetString()!;
        passcode.Should().HaveLength(6);
        var meeting = created.GetProperty("meeting");
        var id = meeting.GetProperty("id").GetGuid();
        meeting.GetProperty("joinCode").GetString().Should().MatchRegex("^[1-9][0-9]{11}$");
        meeting.GetProperty("sequence").GetInt32().Should().Be(0);
        meeting.GetProperty("invitees").EnumerateArray().Select(i => i.GetProperty("email").GetString()).Should().Contain("guest@example.com");

        // An is invited: sees it in her range, answers; the outsider does not see it at all.
        var hers = await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings?from={Uri.EscapeDataString(start.AddDays(-1).ToString("O"))}&to={Uri.EscapeDataString(start.AddDays(1).ToString("O"))}"));
        hers.EnumerateArray().Select(m => m.GetProperty("id").GetGuid()).Should().Contain(id);
        var answered = await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = (int)MeetingResponse.Tentative }));
        answered.GetProperty("myResponse").GetInt32().Should().Be((int)MeetingResponse.Tentative);
        (await outsider.Client.GetAsync($"/api/v1/meetings/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await an.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Taken over", start, []))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // The organiser adds Binh and drops the guest: SEQUENCE 1, An keeps her answer, Binh joins the meeting's chat.
        var updated = await StackFixture.DataAsync(await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}",
            Body("Sprint review (moved)", start.AddHours(1), [new { userId = an.Id, required = true }, new { userId = binh.Id, required = false }])));
        updated.GetProperty("sequence").GetInt32().Should().Be(1);
        updated.GetProperty("title").GetString().Should().Be("Sprint review (moved)");
        var invitees = updated.GetProperty("invitees").EnumerateArray().ToList();
        invitees.Should().HaveCount(2);
        invitees.Single(i => i.GetProperty("userId").GetGuid() == an.Id).GetProperty("response").GetInt32().Should().Be((int)MeetingResponse.Tentative);
        var chat = updated.GetProperty("conversationId").GetGuid();
        (await binh.Client.GetAsync($"/api/v1/chats/{chat}/messages?limit=5")).StatusCode.Should().Be(HttpStatusCode.OK);

        var cancelled = await StackFixture.DataAsync(await org.Client.PostAsync($"/api/v1/meetings/{id}/cancel", null));
        cancelled.GetProperty("cancelled").GetBoolean().Should().BeTrue();
        cancelled.GetProperty("sequence").GetInt32().Should().Be(2);
        (await org.Client.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Again", start, []))).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var (scope, db) = stack.Db();
        await using (scope)
        {
            var row = await db.Meetings.IgnoreQueryFilters().SingleAsync(m => m.Id == id);
            row.PasscodeHash.Should().StartWith("pbkdf2$").And.NotContain(passcode);
            MeetingRules.PasscodeMatches(passcode, row.PasscodeHash).Should().BeTrue();
            MeetingRules.PasscodeMatches("wrong1", row.PasscodeHash).Should().BeFalse();
            (await db.Conversations.IgnoreQueryFilters().SingleAsync(c => c.Id == chat)).Type.Should().Be(ConversationType.Meeting);
        }
    }

    [Theory]
    [InlineData("end", "endAt")]
    [InlineData("zone", "timeZone")]
    [InlineData("rrule", "recurrence")]
    [InlineData("twice", "invitees")]
    [InlineData("self", "meeting_invitees_invalid")]
    public async Task Bad_meetings_are_refused_with_their_reason(string what, string field)
    {
        var tenant = "meet-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        var an = await PersonAsync(tenant, "An");
        var start = DateTimeOffset.UtcNow.AddDays(2);
        object body = what switch
        {
            "end" => new { title = "x", startAt = start, endAt = start.AddMinutes(-5), timeZone = "UTC", invitees = Array.Empty<object>() },
            "zone" => Body("x", start, [], zone: "Mars/Olympus"),
            "rrule" => Body("x", start, [], rrule: "FREQ=SECONDLY"),
            "twice" => Body("x", start, [new { userId = an.Id }, new { userId = an.Id }]),
            _ => Body("x", start, [new { userId = org.Id }]),
        };
        var response = await org.Client.PostAsJsonAsync("/api/v1/meetings", body);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (what == "self")
        {
            problem.GetProperty("code").GetString().Should().Be(field, "the organiser cannot invite themselves");
        }
        else
        {
            problem.GetProperty("errors").TryGetProperty(field, out _).Should().BeTrue(problem.ToString());
        }
    }

    [Theory]
    [InlineData("FREQ=DAILY;COUNT=5", true)]
    [InlineData("FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,FR;UNTIL=20271231T000000Z", true)]
    [InlineData("FREQ=MONTHLY;BYDAY=2TU", true)]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=-1", true)]
    [InlineData("BYDAY=MO", false)]
    [InlineData("FREQ=DAILY;COUNT=5;UNTIL=20271231", false)]
    [InlineData("FREQ=DAILY;FREQ=WEEKLY", false)]
    [InlineData("FREQ=HOURLY", false)]
    public void Recurrence_rules_are_the_supported_rfc5545_subset(string rule, bool ok) => MeetingRules.IsRecurrence(rule).Should().Be(ok);
}
