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

    /// <summary>T-1008: whole days are dates, without a zone, and so are the end of the rule and the occurrences left out (RFC 5545 §3.3.10, §3.8.5.1).</summary>
    [Fact]
    public void A_meeting_that_lasts_whole_days_is_written_as_dates()
    {
        // 24 to 26 December in Hanoi, every week until 21 January.
        var start = new DateTimeOffset(2026, 12, 23, 17, 0, 0, TimeSpan.Zero);
        var e = Event("Asia/Ho_Chi_Minh", start, "FREQ=WEEKLY;UNTIL=20270121T165959Z") with { AllDay = true, End = start.AddDays(3), ExDates = [start.AddDays(7)] };
        var lines = Lines(ICalendar.Request(e, Now));
        lines.Should().Contain("DTSTART;VALUE=DATE:20261224").And.Contain("DTEND;VALUE=DATE:20261227", "the day after the last")
            .And.Contain("RRULE:FREQ=WEEKLY;UNTIL=20270121").And.Contain("EXDATE;VALUE=DATE:20261231").And.NotContain("BEGIN:VTIMEZONE");
        Lines(ICalendar.Cancel(e with { RecurrenceId = start.AddDays(14) }, Now)).Should().Contain("RECURRENCE-ID;VALUE=DATE:20270107").And.NotContain(l => l.StartsWith("RRULE"));
    }

    [Theory]
    [InlineData("Asia/Ho_Chi_Minh", "2026-12-24T02:00Z", "2026-12-24T03:00Z", "2026-12-23T17:00Z", "2026-12-24T17:00Z")]
    // The end is the beginning of a day: that day is not in it.
    [InlineData("Asia/Ho_Chi_Minh", "2026-12-23T17:00Z", "2026-12-26T17:00Z", "2026-12-23T17:00Z", "2026-12-26T17:00Z")]
    // Berlin's clocks go back on 25 October 2026: that day has 25 hours.
    [InlineData("Europe/Berlin", "2026-10-25T10:00Z", "2026-10-25T11:00Z", "2026-10-24T22:00Z", "2026-10-25T23:00Z")]
    // Santiago's skip midnight on 6 September 2026: the day begins at 01:00.
    [InlineData("America/Santiago", "2026-09-06T15:00Z", "2026-09-06T16:00Z", "2026-09-06T04:00Z", "2026-09-07T03:00Z")]
    public void Whole_days_begin_and_end_with_their_dates(string zone, string start, string end, string first, string last)
    {
        static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        WholeDays.Of(At(start), At(end), TimeZoneInfo.FindSystemTimeZoneById(zone)).Should().Be((At(first), At(last)));
    }

    /// <summary>BUG-326: a carriage return on its own (HTML may carry one as &amp;#13;) or in a name ended the line for some readers.</summary>
    [Fact]
    public void Nothing_written_in_a_meeting_can_start_a_line_of_its_own()
    {
        var e = Event("UTC", Now) with
        {
            Summary = "Plan\rATTENDEE:mailto:x@evil.test", Description = "One\rURL:https://evil.test\r\nTwo\u0000\u000b\tthree\u0085four",
            OrganizerName = "Boss\r\nX-EVIL:1", Attendees = [new("an@acme.test", "An\nX-EVIL:2", true)],
        };
        var ics = ICalendar.Request(e, Now);
        ics.Replace("\r\n", "", StringComparison.Ordinal).Should().NotContain("\r").And.NotContain("\n").And.NotContain("\u0000").And.NotContain("\u000b");
        var lines = Lines(ics);
        lines.Should().Contain(@"DESCRIPTION:One\nURL:https://evil.test\nTwo" + "\tthree\\nfour").And.Contain(@"SUMMARY:Plan\nATTENDEE:mailto:x@evil.test")
            .And.Contain("ORGANIZER;CN=\"Boss  X-EVIL:1\":mailto:boss@acme.test");
        lines.Should().NotContain(l => l.StartsWith("X-EVIL", StringComparison.Ordinal));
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

    /// <summary>Every zone the machine knows, read back as a calendar app reads it, gives the offsets the zone really has (BUG-249).</summary>
    [Fact]
    public void The_zone_of_an_invitation_gives_the_real_offset_all_year_for_every_zone_and_the_coming_years()
    {
        var start = new DateTimeOffset(2026, 3, 2, 14, 0, 0, TimeSpan.Zero);
        var wrong = new List<string>();
        foreach (var zone in TimeZoneInfo.GetSystemTimeZones())
        {
            var parts = Observances(Lines(ICalendar.Request(Event(zone.Id, start, "FREQ=WEEKLY;BYDAY=MO"), Now)));
            for (var at = start; at.Year < 2032; at = at.AddDays(5))
            {
                var read = parts.Where(p => p.At <= at.UtcDateTime).MaxBy(p => p.At).To;
                if (read != zone.GetUtcOffset(at))
                {
                    wrong.Add($"{zone.Id} {at:yyyy-MM-dd}: {read}, really {zone.GetUtcOffset(at)}");
                    break;
                }
            }
        }

        wrong.Should().BeEmpty();
    }

    /// <summary>The changes a VTIMEZONE describes up to 2032, in UTC, with the offset from then on.</summary>
    private static List<(DateTime At, TimeSpan To)> Observances(List<string> lines)
    {
        var found = new List<(DateTime, TimeSpan)>();
        var (start, from, rule) = (default(DateTime), default(TimeSpan), new Dictionary<string, string>());
        foreach (var line in lines.TakeWhile(l => l != "END:VTIMEZONE"))
        {
            var (name, value) = (line[..line.IndexOf(':')], line[(line.IndexOf(':') + 1)..]);
            switch (name)
            {
                case "BEGIN":
                    rule = [];
                    break;
                case "DTSTART":
                    start = DateTime.ParseExact(value, "yyyyMMdd'T'HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case "RRULE":
                    rule = value.Split(';').Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1]);
                    break;
                case "TZOFFSETFROM":
                    from = Offset(value);
                    break;
                case "TZOFFSETTO":
                    var dates = rule.Count == 0 ? [start.Date] : Enumerable.Range(1970, 62).SelectMany(year => Dates(year, rule)).ToList();
                    dates.Should().Contain(start.Date, "the rule includes its own start");
                    found.AddRange(dates.Select(date => (date + start.TimeOfDay - from, Offset(value))));
                    break;
            }
        }

        return found;

        static TimeSpan Offset(string text) => (text[0] == '-' ? -1 : 1) * new TimeSpan(int.Parse(text[1..3]), int.Parse(text[3..5]), 0);
    }

    private static List<DateTime> Dates(int year, Dictionary<string, string> rule)
    {
        rule["FREQ"].Should().Be("YEARLY");
        var month = int.Parse(rule["BYMONTH"]);
        var days = Enumerable.Range(1, DateTime.DaysInMonth(year, month)).Select(day => new DateTime(year, month, day)).ToList();
        if (rule.TryGetValue("BYMONTHDAY", out var monthDays))
        {
            days = days.Where(d => monthDays.Split(',').Contains(d.Day.ToString())).ToList();
        }

        if (rule.TryGetValue("BYDAY", out var byDay))
        {
            days = days.Where(d => d.DayOfWeek.ToString()[..2].Equals(byDay[^2..], StringComparison.OrdinalIgnoreCase)).ToList();
            days = byDay[..^2] switch { "" => days, "-1" => [days[^1]], var n => [days[int.Parse(n) - 1]] };
        }

        return days;
    }
}
