using System.Text;
using BlueChat.Infrastructure.Meetings;

namespace BlueChat.IntegrationTests;

/// <summary>iCalendar invitations (RFC 5545 / iTIP RFC 5546) as calendar apps read them. Pure: no stack needed.</summary>
public sealed class ICalendarTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

    private static ICalendarEvent Event(string zone, DateTimeOffset start, string? rrule = null, int sequence = 0) => new(
        "abc123@bluechat", sequence, start, start.AddMinutes(30), zone, rrule, "Sprint review; planning, Q4",
        "Line one\nLine two \\ done", "https://chat.example/meet/123456789012", "boss@acme.test", "Boss Người",
        [new("an@acme.test", "An", true), new("guest@example.com", null, false)]);

    /// <summary>Unfolds (§3.1) and splits into lines.</summary>
    private static List<string> Lines(string ics)
    {
        ics.Should().EndWith("\r\n");
        ics.Replace("\r\n", "\n").Split('\n').Should().NotContain(l => l.Length > 0 && Encoding.UTF8.GetByteCount(l) > 75, "folded at 75 octets");
        return ics.Replace("\r\n ", "").Split("\r\n", StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    [Fact]
    public void A_request_carries_uid_sequence_local_time_with_its_zone_and_both_kinds_of_attendee()
    {
        var lines = Lines(ICalendar.Request(Event("Asia/Ho_Chi_Minh", new DateTimeOffset(2026, 12, 10, 7, 30, 0, TimeSpan.Zero)), Now));
        lines.Should().Contain("METHOD:REQUEST").And.Contain("UID:abc123@bluechat").And.Contain("SEQUENCE:0");
        lines.Should().Contain("DTSTART;TZID=Asia/Ho_Chi_Minh:20261210T143000");
        lines.Should().Contain("DTEND;TZID=Asia/Ho_Chi_Minh:20261210T150000");
        lines.Should().Contain("DTSTAMP:20261130T100000Z");
        lines.Should().Contain(@"SUMMARY:Sprint review\; planning\, Q4");
        lines.Should().Contain(@"DESCRIPTION:Line one\nLine two \\ done");
        lines.Should().Contain("ORGANIZER;CN=\"Boss Người\":mailto:boss@acme.test");
        lines.Should().Contain(l => l.StartsWith("ATTENDEE;", StringComparison.Ordinal) && l.Contains("ROLE=REQ-PARTICIPANT") && l.EndsWith("mailto:an@acme.test"));
        lines.Should().Contain(l => l.StartsWith("ATTENDEE;", StringComparison.Ordinal) && l.Contains("ROLE=OPT-PARTICIPANT") && l.EndsWith("mailto:guest@example.com"));
        lines.Should().Contain("STATUS:CONFIRMED");
        // Hanoi has no DST: one STANDARD part at +0700.
        lines.Should().ContainInOrder("BEGIN:VTIMEZONE", "TZID:Asia/Ho_Chi_Minh", "BEGIN:STANDARD", "TZOFFSETFROM:+0700", "TZOFFSETTO:+0700", "END:STANDARD", "END:VTIMEZONE");
    }

    [Fact]
    public void A_recurring_meeting_in_a_dst_zone_has_both_rules_so_its_time_holds_across_the_change()
    {
        var lines = Lines(ICalendar.Request(Event("America/New_York", new DateTimeOffset(2026, 3, 2, 14, 0, 0, TimeSpan.Zero), "FREQ=WEEKLY;BYDAY=MO;COUNT=6"), Now));
        lines.Should().Contain("DTSTART;TZID=America/New_York:20260302T090000");
        lines.Should().Contain("RRULE:FREQ=WEEKLY;BYDAY=MO;COUNT=6");
        // US rules since 2007: second Sunday in March to first Sunday in November, at 02:00; the 1970 DTSTARTs match them.
        lines.Should().ContainInOrder("BEGIN:DAYLIGHT", "DTSTART:19700308T020000", "RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=2SU", "TZOFFSETFROM:-0500", "TZOFFSETTO:-0400", "END:DAYLIGHT");
        lines.Should().ContainInOrder("BEGIN:STANDARD", "DTSTART:19701101T020000", "RRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=1SU", "TZOFFSETFROM:-0400", "TZOFFSETTO:-0500", "END:STANDARD");
    }

    [Fact]
    public void A_cancellation_keeps_the_uid_and_is_marked_cancelled_with_the_higher_sequence()
    {
        var lines = Lines(ICalendar.Cancel(Event("Europe/London", new DateTimeOffset(2026, 7, 1, 9, 0, 0, TimeSpan.Zero), sequence: 3), Now));
        lines.Should().Contain("METHOD:CANCEL").And.Contain("UID:abc123@bluechat").And.Contain("SEQUENCE:3").And.Contain("STATUS:CANCELLED");
        lines.Should().Contain("DTSTART;TZID=Europe/London:20260701T100000", "British Summer Time in July");
        lines.Should().ContainInOrder("BEGIN:DAYLIGHT", "DTSTART:19700329T010000", "RRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU");
        lines.Should().NotContain(l => l.Contains("RSVP=TRUE"));
    }

    [Fact]
    public void One_occurrence_is_named_by_recurrence_id_and_the_series_leaves_out_occurrences_cancelled_on_their_own()
    {
        var start = new DateTimeOffset(2026, 3, 2, 14, 0, 0, TimeSpan.Zero);
        var moved = Event("America/New_York", start.AddDays(7).AddHours(2), "FREQ=WEEKLY;BYDAY=MO;COUNT=6", sequence: 2)
            with { RecurrenceId = start.AddDays(7) };
        var one = Lines(ICalendar.Request(moved, Now));
        one.Should().Contain("RECURRENCE-ID;TZID=America/New_York:20260309T100000", "9 March is after the DST change: 14:00Z is 10:00 local");
        one.Should().Contain("DTSTART;TZID=America/New_York:20260309T120000");
        one.Should().NotContain(l => l.StartsWith("RRULE:", StringComparison.Ordinal) && !l.Contains("YEARLY"), "an occurrence carries no rule of its own");

        var series = Event("America/New_York", start, "FREQ=WEEKLY;BYDAY=MO;COUNT=6", sequence: 3) with { ExDates = [start.AddDays(14), start.AddDays(21)] };
        Lines(ICalendar.Request(series, Now)).Should().Contain("EXDATE;TZID=America/New_York:20260316T100000,20260323T100000");
    }
}
