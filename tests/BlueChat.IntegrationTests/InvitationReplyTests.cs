using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using BlueChat.Domain;
using BlueChat.Infrastructure.Configuration;
using BlueChat.Infrastructure.Meetings;
using BlueChat.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace BlueChat.IntegrationTests;

/// <summary>
/// Answers from the buttons of calendar apps (T-977, docs/00 D141): the reply address in the invitation, and what the mail system hands over. The
/// Outlook replies have the shape of MS-OXCICAL ("Attendee's Meeting Acceptance", "Attendee's Tentative Acceptance of the Series"), the Gmail ones
/// that of Google Calendar's; none came from the real services.
/// </summary>
[Collection(StackCollection.Name)]
public sealed partial class InvitationReplyTests(StackFixture stack)
{
    private const string ReplyDomain = "replies.bluechat.test";
    private const string Weekly = "FREQ=WEEKLY;BYDAY=MO;COUNT=4";
    private static readonly DateTimeOffset Monday = new(2027, 1, 4, 2, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_guest_answers_with_the_buttons_of_outlook_and_gmail_and_the_organiser_sees_it()
    {
        var (org, _, _) = await PeopleAsync();
        var (outlook, gmail) = (Guest(), Guest());
        var id = await MeetingAsync(org, [new { email = outlook }, new { email = gmail }]);
        var first = await InvitationAsync(outlook);
        var second = await InvitationAsync(gmail);

        // Each invitation names its own address, as the organiser and for replies; the name is still the organiser's.
        first.Organizer.Should().MatchRegex($"^r-[0-9a-f]{{32}}-[0-9a-f]{{24}}@{Regex.Escape(ReplyDomain)}$");
        first.Organizer.IndexOf('@').Should().BeLessThanOrEqualTo(64);
        second.Organizer.Should().NotBe(first.Organizer);
        first.Raw.Should().Contain($"Reply-To: <{first.Organizer}>").And.NotContain(second.Organizer);
        first.Calendar.Should().NotContain(second.Organizer).And.Contain("ORGANIZER;CN=\"Organiser\"");

        (await ResultAsync(await Deliver(first.Organizer, Outlook(first, outlook, "ACCEPTED")))).Should().Be("Recorded");
        (await ResultAsync(await Deliver($"<{second.Organizer.ToUpperInvariant()}>", Gmail(second, gmail, "DECLINED")))).Should().Be("Recorded");
        var seen = await InviteesAsync(org, id);
        seen[outlook].Should().Be(MeetingResponse.Accepted);
        seen[gmail].Should().Be(MeetingResponse.Declined);
    }

    [Fact]
    public async Task Another_time_proposed_in_a_calendar_app_reaches_the_organiser_who_moves_the_meeting_to_it()
    {
        // T-1010.
        var (org, an, _) = await PeopleAsync();
        var (guest, other) = (Guest(), Guest());
        var id = await MeetingAsync(org, [new { email = guest }, new { userId = an.Id }, new { email = other }]);
        var invitation = await InvitationAsync(guest);
        invitation.Calendar.Should().NotContain("X-MICROSOFT-DISALLOW-COUNTER");
        async Task<DateTimeOffset?> ProposedAsync(string address) => (await StackFixture.DataAsync(await org.GetAsync($"/api/v1/meetings/{id}"))).GetProperty("invitees").EnumerateArray()
            .Where(i => i.GetProperty("email").GetString() == address || address == an.Email && i.GetProperty("userId").ValueKind == JsonValueKind.String)
            .Select(i => i.TryGetProperty("proposedStartAt", out var at) && at.ValueKind == JsonValueKind.String ? at.GetDateTimeOffset() : (DateTimeOffset?)null).Single();

        var asked = Monday.AddDays(1).AddHours(3);
        (await ResultAsync(await Deliver(invitation.Organizer, Counter(invitation, guest, asked)))).Should().Be("Recorded");
        (await ProposedAsync(guest)).Should().Be(asked);
        (await InviteesAsync(org, id, i => i.GetProperty("email").GetString() is not null))[guest].Should().Be(MeetingResponse.Tentative);
        var told = (await StackFixture.DataAsync(await org.GetAsync("/api/v1/activity"))).EnumerateArray()
            .Single(e => e.GetProperty("kind").GetInt32() == (int)ActivityKind.MeetingResponse);
        told.GetProperty("detail").GetString().Should().Be("5|Planning");
        told.GetProperty("preview").GetString().Should().Be(guest);
        // Only the organiser and whoever asked know.
        (await StackFixture.DataAsync(await an.Client.GetAsync($"/api/v1/meetings/{id}"))).GetProperty("invitees").EnumerateArray()
            .Should().OnlyContain(i => i.GetProperty("proposedStartAt").ValueKind == JsonValueKind.Null);

        // Someone of the organisation, from their own calendar app; a time given as a length.
        var mine = await InvitationAsync(an.Email);
        (await ResultAsync(await Deliver(mine.Organizer, Counter(mine, an.Email, asked.AddHours(2), end: "DURATION:PT1H")))).Should().Be("Recorded");
        (await ProposedAsync(an.Email)).Should().Be(asked.AddHours(2));

        // Not a proposal: a yes, two attendees, no end, an end before the start, a time gone by.
        foreach (var bad in new[]
        {
            Counter(invitation, guest, asked, partStat: "ACCEPTED"), Counter(invitation, guest, asked, more: $"ATTENDEE;PARTSTAT=TENTATIVE:mailto:{other}"),
            Counter(invitation, guest, asked, end: "PRIORITY:5"), Counter(invitation, guest, asked, end: $"DTEND:{Utc(asked.AddHours(-1))}"),
            Counter(invitation, guest, asked, end: "DURATION:P99999999D"),
        })
        {
            await RefusedAsync(await Deliver(invitation.Organizer, bad), HttpStatusCode.BadRequest, "meeting_reply_invalid");
        }

        (await Deliver(invitation.Organizer, Counter(invitation, guest, DateTimeOffset.UtcNow.AddDays(-1), stamp: DateTimeOffset.UtcNow.AddSeconds(3)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ProposedAsync(guest)).Should().Be(asked, "a refused mail changes nothing");

        // The organiser takes the guest's: everyone gets the new time, no proposal is left.
        (await org.PostAsJsonAsync($"/api/v1/meetings/{id}/proposal/accept", new { email = other, startAt = asked })).StatusCode.Should().Be(HttpStatusCode.Conflict);
        var moved = await StackFixture.DataAsync(await org.PostAsJsonAsync($"/api/v1/meetings/{id}/proposal/accept", new { email = guest, startAt = asked }));
        moved.GetProperty("startAt").GetDateTimeOffset().Should().Be(asked);
        (await ProposedAsync(guest)).Should().BeNull();
        (await ProposedAsync(an.Email)).Should().BeNull();
        var again = await InvitationAsync(guest, 1);
        // The old invitation's proposal comes too late; the next answer without one takes a proposal back.
        (await ResultAsync(await Deliver(invitation.Organizer, Counter(invitation, guest, asked.AddDays(1))))).Should().Be("Outdated");
        (await ResultAsync(await Deliver(again.Organizer, Counter(again, guest, asked.AddDays(1), stamp: DateTimeOffset.UtcNow.AddSeconds(5))))).Should().Be("Recorded");
        (await ResultAsync(await Deliver(again.Organizer, Outlook(again, guest, "ACCEPTED", stamp: DateTimeOffset.UtcNow.AddMinutes(1))))).Should().Be("Recorded");
        (await ProposedAsync(guest)).Should().BeNull();
    }

    [Fact]
    public async Task A_series_and_a_meeting_whose_organiser_turned_it_off_take_no_other_time_by_mail()
    {
        // T-1010: Outlook does not offer it, and one sent all the same goes back to its sender.
        var (org, _, _) = await PeopleAsync();
        var guest = Guest();
        await MeetingAsync(org, [new { email = guest }], Weekly);
        var series = await InvitationAsync(guest);
        series.Calendar.Should().Contain("X-MICROSOFT-DISALLOW-COUNTER:TRUE");
        await RefusedAsync(await Deliver(series.Organizer, Counter(series, guest, Monday.AddDays(1))), HttpStatusCode.Conflict, "meeting_proposal_not_allowed");

        var closed = Guest();
        var id = await MeetingAsync(org, [new { email = closed }]);
        var invitation = await InvitationAsync(closed);
        var options = System.Text.Json.Nodes.JsonNode.Parse((await StackFixture.DataAsync(await org.GetAsync($"/api/v1/meetings/{id}/options"))).GetRawText())!;
        options["allowTimeProposals"] = false;
        await StackFixture.DataAsync(await org.PutAsJsonAsync($"/api/v1/meetings/{id}/options", options));
        await RefusedAsync(await Deliver(invitation.Organizer, Counter(invitation, closed, Monday.AddDays(1))), HttpStatusCode.Conflict, "meeting_proposal_not_allowed");
        (await InviteesAsync(org, id))[closed].Should().Be(MeetingResponse.None);
    }

    [Fact]
    public async Task Without_the_reply_domain_invitations_are_as_before_and_stay_so_for_those_already_invited()
    {
        var (org, _, orgEmail) = await PeopleAsync();
        var values = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
            .Where(e => ((string)e.Key).StartsWith("BC_", StringComparison.Ordinal) && (string)e.Key != "BC_MEETING_REPLY_DOMAIN").ToDictionary(e => (string)e.Key, e => (string?)e.Value);
        var services = stack.Api.Services;
        var before = new MeetingMails(services.GetRequiredService<IServiceScopeFactory>(), BcSettings.Load(new ConfigurationBuilder().AddInMemoryCollection(values).Build()),
            services.GetRequiredService<MeetingResponseLinks>(), services.GetRequiredService<MeetingJoinSecrets>(), TimeProvider.System, NullLogger<MeetingMails>.Instance);

        // The API's own sender runs every 15 seconds: when it got to a mail first, look at another.
        for (var attempt = 1; ; attempt++)
        {
            var guest = Guest();
            var id = await MeetingAsync(org, [new { email = guest }]);
            await before.RunAsync(CancellationToken.None);
            var invitation = await InvitationAsync(guest);
            if (invitation.Organizer.EndsWith(ReplyDomain, StringComparison.Ordinal) && attempt < 4)
            {
                continue;
            }

            invitation.Organizer.Should().Be(orgEmail);
            invitation.Raw.Should().NotContain("Reply-To:");
            // The domain is set up later: their calendar knows the organiser by the old address and would not take an update from another.
            await StackFixture.DataAsync(await org.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Moved", Monday.AddHours(1), [new { email = guest }])));
            (await InvitationAsync(guest, sequence: 1)).Organizer.Should().Be(orgEmail);
            return;
        }
    }

    [Fact]
    public async Task A_forged_reply_changes_nothing()
    {
        var (org, _, _) = await PeopleAsync();
        var (guest, other) = (Guest(), Guest());
        var id = await MeetingAsync(org, [new { email = guest }, new { email = other }]);
        var invitation = await InvitationAsync(guest);
        var others = await InvitationAsync(other);
        var good = Outlook(invitation, guest, "DECLINED");

        // Right From, right meeting, but not the address only that invitee has.
        var at = invitation.Organizer.IndexOf('@');
        var wrong = invitation.Organizer[..(at - 1)] + (invitation.Organizer[at - 1] == '0' ? '1' : '0') + invitation.Organizer[at..];
        await RefusedAsync(await Deliver(wrong, good), HttpStatusCode.NotFound, "meeting_reply_not_found");
        await RefusedAsync(await Deliver($"r-{Guid.NewGuid():N}-{new string('0', 24)}@{ReplyDomain}", good), HttpStatusCode.NotFound, "meeting_reply_not_found");
        await RefusedAsync(await Deliver(guest, good), HttpStatusCode.NotFound, "meeting_reply_not_found");
        await RefusedAsync(await Deliver(invitation.Organizer.Replace(ReplyDomain, "elsewhere.test"), good), HttpStatusCode.NotFound, "meeting_reply_not_found");
        // Another invitee's own address answers for nobody else, whatever From and ATTENDEE say.
        await RefusedAsync(await Deliver(others.Organizer, good), HttpStatusCode.Forbidden, "meeting_reply_not_invited");
        // Forwarded: the third person's own answer is not the invitee's.
        await RefusedAsync(await Deliver(invitation.Organizer, Gmail(invitation, "third@example.com", "ACCEPTED")), HttpStatusCode.Forbidden, "meeting_reply_not_invited");
        // Not the mail system.
        (await Deliver(invitation.Organizer, good, "wrong")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await InviteesAsync(org, id)).Values.Should().AllBeEquivalentTo(MeetingResponse.None);

        // Taken off the meeting: the address is dead, and the cancellation came from it.
        await StackFixture.DataAsync(await org.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Planning", Monday, [new { email = other }])));
        (await InvitationAsync(guest, sequence: 1)).Calendar.Should().Contain("METHOD:CANCEL").And.Contain(invitation.Organizer);
        await RefusedAsync(await Deliver(invitation.Organizer, good), HttpStatusCode.NotFound, "meeting_reply_not_found");
    }

    [Fact]
    public async Task Replies_to_a_replaced_invitation_repeated_ones_and_late_ones_are_left_aside()
    {
        var (org, _, _) = await PeopleAsync();
        var guest = Guest();
        var id = await MeetingAsync(org, [new { email = guest }]);
        var first = await InvitationAsync(guest);
        var now = DateTimeOffset.UtcNow;
        var accepted = Outlook(first, guest, "ACCEPTED", stamp: now.AddMinutes(-10));
        (await ResultAsync(await Deliver(first.Organizer, accepted))).Should().Be("Recorded");
        (await ResultAsync(await Deliver(first.Organizer, Outlook(first, guest, "DECLINED", stamp: now.AddMinutes(-5))))).Should().Be("Recorded");
        // The first one again, and one written between them: the last answer stays.
        (await ResultAsync(await Deliver(first.Organizer, accepted))).Should().Be("Duplicate");
        (await ResultAsync(await Deliver(first.Organizer, Outlook(first, guest, "TENTATIVE", stamp: now.AddMinutes(-7))))).Should().Be("Duplicate");
        (await InviteesAsync(org, id))[guest].Should().Be(MeetingResponse.Declined);
        // A calendar whose clock is a year ahead cannot shut out the next answer.
        (await ResultAsync(await Deliver(first.Organizer, Outlook(first, guest, "TENTATIVE", stamp: now.AddYears(1))))).Should().Be("Recorded");
        (await ResultAsync(await Deliver(first.Organizer, Outlook(first, guest, "DECLINED", stamp: DateTimeOffset.UtcNow.AddMinutes(1))))).Should().Be("Recorded");

        await StackFixture.DataAsync(await org.PutAsJsonAsync($"/api/v1/meetings/{id}", Body("Planning", Monday.AddDays(1), [new { email = guest }])));
        var second = await InvitationAsync(guest, sequence: 1);
        second.Organizer.Should().Be(first.Organizer, "a calendar takes an update only from the organiser it knows");
        (await ResultAsync(await Deliver(first.Organizer, Outlook(first, guest, "ACCEPTED", stamp: now.AddMinutes(5))))).Should().Be("Outdated");
        (await InviteesAsync(org, id))[guest].Should().Be(MeetingResponse.Declined);
        (await ResultAsync(await Deliver(second.Organizer, Outlook(second, guest, "ACCEPTED", stamp: now.AddMinutes(5))))).Should().Be("Recorded");

        await StackFixture.DataAsync(await org.PostAsync($"/api/v1/meetings/{id}/cancel", null));
        (await ResultAsync(await Deliver(second.Organizer, Outlook(second, guest, "DECLINED", stamp: now.AddMinutes(6))))).Should().Be("Cancelled");
        (await InviteesAsync(org, id))[guest].Should().Be(MeetingResponse.Accepted);
    }

    [Fact]
    public async Task A_person_of_the_organisation_answers_a_series_and_one_of_its_occurrences()
    {
        var (org, an, _) = await PeopleAsync();
        var id = await MeetingAsync(org, [new { userId = an.Id, required = true }], Weekly);
        var invitation = await InvitationAsync(an.Email);
        var now = DateTimeOffset.UtcNow;
        var second = Monday.AddDays(7);
        async Task<int[]> AnswersAsync() => (await StackFixture.DataAsync(await org.GetAsync(
                $"/api/v1/meetings?from={At(Monday.AddDays(-1))}&to={At(Monday.AddDays(27))}"))).EnumerateArray().Where(m => m.GetProperty("id").GetGuid() == id)
            .Select(m => m.GetProperty("invitees")[0].GetProperty("response").GetInt32()).ToArray();
        async Task<int> ToldAsync() => (await StackFixture.DataAsync(await org.GetAsync("/api/v1/activity?limit=100"))).EnumerateArray()
            .Count(e => e.GetProperty("kind").GetInt32() == (int)ActivityKind.MeetingResponse && e.GetProperty("actorName").GetString() == "An");

        // Outlook names the zone by its own display name, with a VTIMEZONE: read in the meeting's zone.
        var series = Outlook(invitation, an.Email, "TENTATIVE", stamp: now.AddMinutes(-30));
        (await ResultAsync(await Deliver(invitation.Organizer, series))).Should().Be("Recorded");
        (await AnswersAsync()).Should().Equal(2, 2, 2, 2);
        (await ToldAsync()).Should().Be(1, "the organiser is told as for an answer in the app");

        var one = Outlook(invitation, an.Email, "DECLINED", second, "(UTC+07:00) Bangkok, Hanoi, Jakarta", now.AddMinutes(-20));
        (await ResultAsync(await Deliver(invitation.Organizer, one))).Should().Be("Recorded");
        (await AnswersAsync()).Should().Equal(2, 3, 2, 2);
        (await ToldAsync()).Should().Be(2);
        (await ResultAsync(await Deliver(invitation.Organizer, one))).Should().Be("Duplicate");
        (await ResultAsync(await Deliver(invitation.Organizer, series))).Should().Be("Duplicate");
        (await AnswersAsync()).Should().Equal(2, 3, 2, 2);
        (await ToldAsync()).Should().Be(2, "a repeated mail tells nobody again");

        // Gmail names it in UTC; a time the series does not meet is refused.
        (await ResultAsync(await Deliver(invitation.Organizer, Gmail(invitation, an.Email, "ACCEPTED", Monday.AddDays(14), now.AddMinutes(-15))))).Should().Be("Recorded");
        (await Deliver(invitation.Organizer, Gmail(invitation, an.Email, "ACCEPTED", Monday.AddDays(15), now.AddMinutes(-15)))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await AnswersAsync()).Should().Equal(2, 3, 1, 2);

        // The second occurrence moves: the answer to the series mail is old for it, not for the others.
        await StackFixture.DataAsync(await org.PutAsJsonAsync($"/api/v1/meetings/{id}/occurrences?occurrence={At(second)}",
            new { startAt = second.AddHours(2), endAt = second.AddHours(3) }));
        (await ResultAsync(await Deliver(invitation.Organizer, Outlook(invitation, an.Email, "ACCEPTED", second, "SE Asia Standard Time", now.AddMinutes(-9))))).Should().Be("Outdated");
        var moved = await InvitationAsync(an.Email, sequence: 1);
        moved.Organizer.Should().Be(invitation.Organizer);
        (await ResultAsync(await Deliver(moved.Organizer, Outlook(moved, an.Email, "ACCEPTED", second, "SE Asia Standard Time", now.AddMinutes(-8))))).Should().Be("Recorded");
        (await ResultAsync(await Deliver(invitation.Organizer, Outlook(invitation, an.Email, "DECLINED", Monday, "SE Asia Standard Time", now.AddMinutes(-7))))).Should().Be("Recorded");
        (await AnswersAsync()).Should().Equal(3, 1, 1, 2);

        // An answer to the series written before those to single occurrences, but arriving after them, leaves them.
        (await ResultAsync(await Deliver(invitation.Organizer, Gmail(invitation, an.Email, "ACCEPTED", stamp: now.AddMinutes(-14))))).Should().Be("Recorded");
        (await AnswersAsync()).Should().Equal(3, 1, 1, 1);
        // One written last replaces them all.
        (await ResultAsync(await Deliver(invitation.Organizer, Gmail(invitation, an.Email, "DECLINED", stamp: now)))).Should().Be("Recorded");
        (await AnswersAsync()).Should().Equal(3, 3, 3, 3);

        await StackFixture.DataAsync(await org.PostAsync($"/api/v1/meetings/{id}/occurrences/cancel?occurrence={At(Monday)}", null));
        (await ResultAsync(await Deliver(invitation.Organizer, Gmail(invitation, an.Email, "ACCEPTED", Monday, now.AddMinutes(1))))).Should().Be("Cancelled");
    }

    [Fact]
    public async Task A_guests_answer_to_one_occurrence_is_never_taken_for_the_series()
    {
        var (org, _, _) = await PeopleAsync();
        var guest = Guest();
        var id = await MeetingAsync(org, [new { email = guest }], Weekly);
        var invitation = await InvitationAsync(guest);
        await RefusedAsync(await Deliver(invitation.Organizer, Gmail(invitation, guest, "DECLINED", Monday.AddDays(7))), HttpStatusCode.BadRequest, "meeting_reply_occurrence");
        (await InviteesAsync(org, id))[guest].Should().Be(MeetingResponse.None);
    }

    [Fact]
    public async Task Mail_that_is_not_a_reply_to_this_meeting_is_refused()
    {
        var (org, _, _) = await PeopleAsync();
        var guest = Guest();
        var id = await MeetingAsync(org, [new { email = guest }]);
        var invitation = await InvitationAsync(guest);
        var good = Encoding.UTF8.GetString(OutlookCalendar(invitation, guest, "ACCEPTED", null, null, DateTimeOffset.UtcNow));
        string[] bad =
        [
            "", "not a calendar", good.Replace("METHOD:REPLY", "METHOD:REQUEST"), good.Replace("METHOD:REPLY", "METHOD:COUNTER"), good.Replace("METHOD:REPLY\r\n", ""),
            good.Replace("PARTSTAT=ACCEPTED", "PARTSTAT=NEEDS-ACTION"), good.Replace("PARTSTAT=ACCEPTED", "PARTSTAT=DELEGATED"), good.Replace(";PARTSTAT=ACCEPTED", ""),
            good.Replace($"UID:{invitation.Uid}", "UID:other@bluechat"), Regex.Replace(good, "SEQUENCE:0", "SEQUENCE:-1"), good.Replace("DTSTAMP:", "X-STAMP:"),
            good.Replace("CLASS:PUBLIC", $"ATTENDEE;PARTSTAT=DECLINED:mailto:{guest}"), good.Replace("END:VEVENT\r\n", ""), good.Replace("END:VCALENDAR\r\n", ""),
            good.Replace("CLASS:PUBLIC", "RECURRENCE-ID:yesterday"), good.Replace("CLASS:PUBLIC", "RECURRENCE-ID;RANGE=THISANDFUTURE:20270111T020000Z"),
            good.Replace("CLASS:PUBLIC", "a line without a value"), good.Replace("CLASS:PUBLIC", "COMMENT:" + new string('x', ICalendarReply.MaxLength)),
        ];
        foreach (var calendar in bad)
        {
            await RefusedAsync(await Deliver(invitation.Organizer, OutlookMail(invitation, guest, Encoding.UTF8.GetBytes(calendar))), HttpStatusCode.BadRequest, "meeting_reply_invalid");
        }

        // A person's words, a broken mail, an empty body, and one too large.
        await RefusedAsync(await Deliver(invitation.Organizer, Encoding.UTF8.GetBytes($"From: {guest}\r\nSubject: Re: Planning\r\n\r\nI will be late\r\n")), HttpStatusCode.BadRequest, "meeting_reply_invalid");
        await RefusedAsync(await Deliver(invitation.Organizer, [0xFF, 0xFE, 0, 1, 2]), HttpStatusCode.BadRequest, "meeting_reply_invalid");
        await RefusedAsync(await Deliver(invitation.Organizer, []), HttpStatusCode.BadRequest, "meeting_reply_invalid");
        await RefusedAsync(await Deliver(invitation.Organizer, new byte[1024 * 1024 + 1]), HttpStatusCode.RequestEntityTooLarge, "meeting_reply_too_large");
        (await InviteesAsync(org, id))[guest].Should().Be(MeetingResponse.None);
        (await ResultAsync(await Deliver(invitation.Organizer, OutlookMail(invitation, guest, Encoding.UTF8.GetBytes(good))))).Should().Be("Recorded");
    }

    [Fact]
    public async Task A_person_of_the_organisation_who_answers_by_the_link_in_the_mail_is_seen_as_one_who_answers_in_the_app()
    {
        // BUG-270: the link only wrote the answer; the organiser was not told and an earlier answer to one occurrence still stood.
        var (org, an, _) = await PeopleAsync();
        var id = await MeetingAsync(org, [new { userId = an.Id, required = true }], Weekly);
        await StackFixture.DataAsync(await an.Client.PostAsJsonAsync($"/api/v1/meetings/{id}/response", new { response = 3, occurrenceStart = Monday }));
        Guid tenantId;
        var (scope, db) = stack.Db();
        await using (scope)
        {
            tenantId = (await db.Meetings.IgnoreQueryFilters().SingleAsync(m => m.Id == id)).TenantId;
        }

        using var anonymous = stack.Client();
        (await anonymous.PostAsync("/invite/respond", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["t"] = stack.Api.Services.GetRequiredService<MeetingResponseLinks>().Token(tenantId, id, an.Email), ["r"] = "accepted",
        }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StackFixture.DataAsync(await org.GetAsync("/api/v1/activity?limit=100"))).EnumerateArray()
            .Should().Contain(e => e.GetProperty("kind").GetInt32() == (int)ActivityKind.MeetingResponse && e.GetProperty("detail").GetString() == "1|Planning");
        (await StackFixture.DataAsync(await org.GetAsync($"/api/v1/meetings?from={At(Monday.AddDays(-1))}&to={At(Monday.AddDays(27))}"))).EnumerateArray()
            .Select(m => m.GetProperty("invitees")[0].GetProperty("response").GetInt32()).Should().Equal(1, 1, 1, 1);
    }

    private sealed record Invitation(string Raw, string Calendar, string Organizer, string Uid, int Sequence);

    private sealed record Person(HttpClient Client, Guid Id, string Email);

    private static string Guest() => $"guest-{Guid.NewGuid():N}@example.com";

    private static string At(DateTimeOffset time) => Uri.EscapeDataString(time.ToString("O"));

    private static object Body(string title, DateTimeOffset start, object[] invitees, string? rrule = null) => new
    {
        title, startAt = start, endAt = start.AddMinutes(30), timeZone = "Asia/Ho_Chi_Minh", recurrence = rrule, invitees,
    };

    private async Task<(HttpClient Organiser, Person An, string OrganiserEmail)> PeopleAsync()
    {
        var tenant = "reply-" + Guid.NewGuid().ToString("N")[..10];
        var org = await PersonAsync(tenant, "Organiser");
        return (org.Client, await PersonAsync(tenant, "An"), org.Email);
    }

    private async Task<Person> PersonAsync(string tenant, string name)
    {
        var email = $"{name.ToLowerInvariant()}@{tenant}.test";
        var client = stack.Client(stack.BlueId.Token(TestUser.New(tenant, name, email)), "en");
        return new Person(client, (await StackFixture.DataAsync(await client.GetAsync("/api/v1/me"))).GetProperty("userId").GetGuid(), email);
    }

    private static async Task<Guid> MeetingAsync(HttpClient organiser, object[] invitees, string? rrule = null) =>
        (await StackFixture.DataAsync(await organiser.PostAsJsonAsync("/api/v1/meetings", Body("Planning", Monday, invitees, rrule))))
            .GetProperty("meeting").GetProperty("id").GetGuid();

    private static async Task<Dictionary<string, MeetingResponse>> InviteesAsync(HttpClient organiser, Guid id, Func<JsonElement, bool>? only = null) =>
        (await StackFixture.DataAsync(await organiser.GetAsync($"/api/v1/meetings/{id}"))).GetProperty("invitees").EnumerateArray().Where(only ?? (_ => true))
            .ToDictionary(i => i.GetProperty("email").GetString()!, i => (MeetingResponse)i.GetProperty("response").GetInt32());

    /// <summary>The invitation (or cancellation) with that SEQUENCE as it arrived at the address.</summary>
    private async Task<Invitation> InvitationAsync(string address, int sequence = 0)
    {
        using var http = new HttpClient { BaseAddress = stack.MailApi };
        for (var deadline = DateTime.UtcNow.AddSeconds(60); DateTime.UtcNow < deadline; await Task.Delay(200))
        {
            await stack.Api.Services.GetRequiredService<MeetingMails>().RunAsync(CancellationToken.None);
            var found = await http.GetFromJsonAsync<JsonElement>($"/api/v1/search?query={Uri.EscapeDataString("to:" + address)}");
            foreach (var message in found.GetProperty("messages").EnumerateArray())
            {
                var raw = await http.GetStringAsync($"/api/v1/message/{message.GetProperty("ID").GetString()}/raw");
                var body = raw[(raw.IndexOf("\r\n\r\n", raw.IndexOf("Content-Type: text/calendar", StringComparison.Ordinal), StringComparison.Ordinal) + 4)..];
                var calendar = Encoding.UTF8.GetString(Convert.FromBase64String(body[..body.IndexOf("--", StringComparison.Ordinal)].Replace("\r\n", ""))).Replace("\r\n ", "");
                if (calendar.Contains($"SEQUENCE:{sequence}\r\n"))
                {
                    return new Invitation(raw, calendar, OrganizerLine().Match(calendar).Groups[1].Value, UidLine().Match(calendar).Groups[1].Value, sequence);
                }
            }
        }

        throw new TimeoutException($"No invitation {sequence} for {address}.");
    }

    [GeneratedRegex("ORGANIZER[^\r\n]*:mailto:([^\r\n]+)")]
    private static partial Regex OrganizerLine();

    [GeneratedRegex("UID:([^\r\n]+)")]
    private static partial Regex UidLine();

    private async Task<HttpResponseMessage> Deliver(string to, byte[] raw, string secret = "inbound-test-secret")
    {
        using var client = stack.Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/inbound/meeting-reply?to={Uri.EscapeDataString(to)}")
        {
            Content = new ByteArrayContent(raw) { Headers = { ContentType = new MediaTypeHeaderValue("message/rfc822") } },
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        return await client.SendAsync(request);
    }

    private static async Task<string?> ResultAsync(HttpResponseMessage response) => (await StackFixture.DataAsync(response)).GetProperty("result").GetString();

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, body);
        JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().Should().Be(code);
    }

    private static string Utc(DateTimeOffset time) => time.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Folded as Outlook and Google do, at 75 characters with a space or a tab.</summary>
    private static byte[] Calendar(IEnumerable<string> lines, char fold)
    {
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            text.Append(line.AsSpan(0, Math.Min(75, line.Length)));
            for (var i = 75; i < line.Length; i += 74)
            {
                text.Append("\r\n").Append(fold).Append(line.AsSpan(i, Math.Min(74, line.Length - i)));
            }

            text.Append("\r\n");
        }

        return Encoding.UTF8.GetBytes(text.ToString());
    }

    private static byte[] Outlook(Invitation to, string from, string partStat, DateTimeOffset? occurrence = null, string? zone = null, DateTimeOffset? stamp = null) =>
        OutlookMail(to, from, OutlookCalendar(to, from, partStat, occurrence, zone, stamp ?? DateTimeOffset.UtcNow));

    /// <summary>A proposal as MS-OXCICAL describes it: the time asked for in DTSTART and DTEND, the meeting's own in X-MS-OLK-ORIGINALSTART and -END.</summary>
    private static byte[] Counter(Invitation to, string from, DateTimeOffset start, string partStat = "TENTATIVE", string? end = null, string? more = null, DateTimeOffset? stamp = null)
    {
        var now = Utc(stamp ?? DateTimeOffset.UtcNow);
        List<string> lines =
        [
            "BEGIN:VCALENDAR", "PRODID:-//Microsoft Corporation//Outlook 16.0 MIMEDIR//EN", "VERSION:2.0", "METHOD:COUNTER", "BEGIN:VEVENT",
            $"ATTENDEE;PARTSTAT={partStat}:mailto:{from}", "CLASS:PUBLIC", $"DTSTAMP:{now}", $"DTSTART:{Utc(start)}", end ?? $"DTEND:{Utc(start.AddMinutes(30))}",
            $"SEQUENCE:{to.Sequence}", "SUMMARY:New Time Proposed: Planning", $"UID:{to.Uid}", $"X-MS-OLK-ORIGINALEND:{Utc(Monday.AddMinutes(30))}",
            $"X-MS-OLK-ORIGINALSTART:{Utc(Monday)}",
        ];
        if (more is not null)
        {
            lines.Add(more);
        }

        lines.AddRange(["END:VEVENT", "END:VCALENDAR"]);
        return OutlookMail(to, from, Calendar(lines, '\t'));
    }

    /// <summary>No ORGANIZER, the attendee's address alone, the occurrence in the zone's quoted display name.</summary>
    private static byte[] OutlookCalendar(Invitation to, string from, string partStat, DateTimeOffset? occurrence, string? zone, DateTimeOffset stamp)
    {
        var name = zone ?? "(UTC+07:00) Bangkok, Hanoi, Jakarta";
        var local = (occurrence ?? Monday).ToOffset(TimeSpan.FromHours(7)).ToString("yyyyMMdd'T'HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        List<string> lines =
        [
            "BEGIN:VCALENDAR", "PRODID:-//Microsoft Corporation//Outlook 16.0 MIMEDIR//EN", "VERSION:2.0", "METHOD:REPLY", "X-MS-OLK-FORCEINSPECTOROPEN:TRUE",
            "BEGIN:VTIMEZONE", $"TZID:{name}", "BEGIN:STANDARD", "DTSTART:16010101T000000", "TZOFFSETFROM:+0700", "TZOFFSETTO:+0700", "END:STANDARD", "END:VTIMEZONE",
            "BEGIN:VEVENT", $"ATTENDEE;PARTSTAT={partStat}:mailto:{from}", "CLASS:PUBLIC", $"CREATED:{Utc(stamp)}", $"DTSTAMP:{Utc(stamp)}",
            $"DTSTART;TZID=\"{name}\":{local}", $"LAST-MODIFIED:{Utc(stamp)}", "PRIORITY:5",
        ];
        if (occurrence is not null)
        {
            lines.Add($"RECURRENCE-ID;TZID=\"{name}\":{local}");
        }

        lines.AddRange([$"SEQUENCE:{to.Sequence}", "SUMMARY:Accepted: Planning", "TRANSP:OPAQUE", $"UID:{to.Uid}", "X-MICROSOFT-CDO-BUSYSTATUS:BUSY",
            "X-MICROSOFT-CDO-IMPORTANCE:1", "END:VEVENT", "END:VCALENDAR"]);
        return Calendar(lines, '\t');
    }

    private static byte[] OutlookMail(Invitation to, string from, byte[] calendar) => Encoding.UTF8.GetBytes(
        $"From: Guest <{from}>\r\nTo: Organiser <{to.Organizer}>\r\nSubject: Accepted: Planning\r\nThread-Topic: Planning\r\nAccept-Language: en-US\r\n"
        + "MIME-Version: 1.0\r\nContent-Type: multipart/alternative;\r\n\tboundary=\"_000_AM0PR01MB_\"\r\n\r\n"
        + "--_000_AM0PR01MB_\r\nContent-Type: text/plain; charset=\"us-ascii\"\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n\r\n"
        + "--_000_AM0PR01MB_\r\nContent-Type: text/calendar; charset=\"utf-8\"; method=REPLY\r\nContent-Transfer-Encoding: base64\r\n\r\n"
        + Convert.ToBase64String(calendar, Base64FormattingOptions.InsertLineBreaks) + "\r\n\r\n--_000_AM0PR01MB_--\r\n");

    /// <summary>The organiser and the attendee with all their parameters, times in UTC; the calendar also as invite.ics.</summary>
    private static byte[] Gmail(Invitation to, string from, string partStat, DateTimeOffset? occurrence = null, DateTimeOffset? stamp = null)
    {
        var start = occurrence ?? Monday;
        List<string> lines =
        [
            "BEGIN:VCALENDAR", "PRODID:-//Google Inc//Google Calendar 70.9054//EN", "VERSION:2.0", "CALSCALE:GREGORIAN", "METHOD:REPLY", "BEGIN:VEVENT",
            $"DTSTART:{Utc(start)}", $"DTEND:{Utc(start.AddMinutes(30))}", $"DTSTAMP:{Utc(stamp ?? DateTimeOffset.UtcNow)}", $"ORGANIZER;CN=Organiser:mailto:{to.Organizer}", $"UID:{to.Uid}",
            $"ATTENDEE;CUTYPE=INDIVIDUAL;ROLE=REQ-PARTICIPANT;PARTSTAT={partStat};CN={from};X-NUM-GUESTS=0:mailto:{from}",
        ];
        if (occurrence is not null)
        {
            lines.Add($"RECURRENCE-ID:{Utc(start)}");
        }

        lines.AddRange(["CREATED:20261220T080000Z", @"DESCRIPTION:Join\, or not", "LAST-MODIFIED:20261226T080000Z", $"SEQUENCE:{to.Sequence}", "STATUS:CONFIRMED",
            "SUMMARY:Planning", "TRANSP:OPAQUE", "END:VEVENT", "END:VCALENDAR"]);
        var calendar = Calendar(lines, ' ');
        return Encoding.UTF8.GetBytes(
            $"MIME-Version: 1.0\r\nReply-To: {from}\r\nSender: Google Calendar <calendar-notification@google.com>\r\nSubject: Accepted: Planning\r\nFrom: {from}\r\nTo: {to.Organizer}\r\n"
            + "Content-Type: multipart/mixed; boundary=\"0000mixed\"\r\n\r\n--0000mixed\r\nContent-Type: multipart/alternative; boundary=\"0000alt\"\r\n\r\n"
            + "--0000alt\r\nContent-Type: text/plain; charset=\"UTF-8\"; format=flowed; delsp=yes\r\nContent-Transfer-Encoding: base64\r\n\r\nQWNjZXB0ZWQ=\r\n"
            + "--0000alt\r\nContent-Type: text/html; charset=\"UTF-8\"\r\nContent-Transfer-Encoding: quoted-printable\r\n\r\n<p>Accepted</p>\r\n"
            + "--0000alt\r\nContent-Type: text/calendar; charset=\"UTF-8\"; method=REPLY\r\nContent-Transfer-Encoding: 7bit\r\n\r\n" + Encoding.UTF8.GetString(calendar)
            + "\r\n--0000alt--\r\n--0000mixed\r\nContent-Type: application/ics; name=\"invite.ics\"\r\nContent-Disposition: attachment; filename=\"invite.ics\"\r\n"
            + "Content-Transfer-Encoding: base64\r\n\r\n" + Convert.ToBase64String(calendar, Base64FormattingOptions.InsertLineBreaks) + "\r\n--0000mixed--\r\n");
    }
}
