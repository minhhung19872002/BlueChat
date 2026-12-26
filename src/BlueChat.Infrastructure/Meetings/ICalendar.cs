using System.Globalization;
using System.Text;

namespace BlueChat.Infrastructure.Meetings;

/// <summary>An attendee line of an invitation.</summary>
public sealed record ICalendarAttendee(string Email, string? Name, bool Required, string PartStat = "NEEDS-ACTION");

/// <summary>What an invitation describes (one VEVENT).</summary>
public sealed record ICalendarEvent(
    string Uid,
    int Sequence,
    DateTimeOffset Start,
    DateTimeOffset End,
    string TimeZone,
    string? Recurrence,
    string Summary,
    string? Description,
    string? Url,
    string OrganizerEmail,
    string? OrganizerName,
    IReadOnlyList<ICalendarAttendee> Attendees,
    DateTimeOffset? RecurrenceId = null,
    IReadOnlyList<DateTimeOffset>? ExDates = null,
    string? Location = null,
    bool AllDay = false,
    bool TakesProposals = true);

/// <summary>
/// iCalendar invitations (RFC 5545) carried as iTIP messages (RFC 5546) by e-mail (iMIP, RFC 6047): METHOD:REQUEST for a
/// new or changed meeting, METHOD:CANCEL with a higher SEQUENCE to cancel it. Times are written in the meeting's own zone
/// (DTSTART;TZID=…) with a VTIMEZONE built from the zone's clock changes, so a recurring meeting keeps its wall-clock time across DST
/// in Outlook, Gmail and Apple Calendar. Lines end in CRLF and fold at 75 octets (§3.1); text is escaped (§3.3.11).
/// </summary>
public static class ICalendar
{
    public static string Request(ICalendarEvent e, DateTimeOffset now) => Build("REQUEST", e, now, cancelled: false);

    public static string Cancel(ICalendarEvent e, DateTimeOffset now) => Build("CANCEL", e, now, cancelled: true);

    private static string Build(string method, ICalendarEvent e, DateTimeOffset now, bool cancelled)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(e.TimeZone);
        var tzid = zone.HasIanaId ? zone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;
        var lines = new List<string>
        {
            "BEGIN:VCALENDAR",
            "PRODID:-//BlueStar//BlueChat//EN",
            "VERSION:2.0",
            "CALSCALE:GREGORIAN",
            $"METHOD:{method}",
        };
        // Whole days are dates (§3.3.4), the same ones everywhere: no zone, no time (T-1008).
        string At(DateTimeOffset t) => e.AllDay ? $";VALUE=DATE:{Date(t, zone)}" : $";TZID={tzid}:{Local(t, zone)}";
        if (!e.AllDay)
        {
            lines.AddRange(TimeZoneLines(zone, tzid, e.Start));
        }

        lines.Add("BEGIN:VEVENT");
        lines.Add($"UID:{Text(e.Uid)}");
        lines.Add($"SEQUENCE:{e.Sequence}");
        lines.Add($"DTSTAMP:{Utc(now)}");
        // One occurrence of a recurring meeting (RFC 5545 §3.8.4.4): which one, by its original start.
        if (e.RecurrenceId is { } original)
        {
            lines.Add($"RECURRENCE-ID{At(original)}");
        }

        lines.Add($"DTSTART{At(e.Start)}");
        lines.Add($"DTEND{At(e.End)}");
        if (e.Recurrence is { Length: > 0 } rule && e.RecurrenceId is null)
        {
            lines.Add($"RRULE:{(e.AllDay ? DateUntil(rule, zone) : rule)}");
            // Occurrences cancelled on their own stay out of the series (§3.8.5.1).
            if (e.ExDates is { Count: > 0 } exDates)
            {
                lines.Add(e.AllDay ? $"EXDATE;VALUE=DATE:{string.Join(',', exDates.Select(d => Date(d, zone)))}"
                    : $"EXDATE;TZID={tzid}:{string.Join(',', exDates.Select(d => Local(d, zone)))}");
            }
        }

        lines.Add($"SUMMARY:{Text(e.Summary)}");
        if (e.Description is { Length: > 0 } description)
        {
            lines.Add($"DESCRIPTION:{Text(description)}");
        }

        if (e.Url is { Length: > 0 } url)
        {
            lines.Add($"URL:{url}");
        }

        // Where people meet (T-1006); an online meeting's place is its link.
        if ((e.Location is { Length: > 0 } ? e.Location : e.Url) is { Length: > 0 } place)
        {
            lines.Add($"LOCATION:{Text(place)}");
        }

        lines.Add($"ORGANIZER{Cn(e.OrganizerName)}:mailto:{e.OrganizerEmail}");
        foreach (var a in e.Attendees)
        {
            var role = a.Required ? "REQ-PARTICIPANT" : "OPT-PARTICIPANT";
            lines.Add($"ATTENDEE;CUTYPE=INDIVIDUAL;ROLE={role};PARTSTAT={(cancelled ? "NEEDS-ACTION" : a.PartStat)};RSVP={(cancelled ? "FALSE" : "TRUE")}{Cn(a.Name)}:mailto:{a.Email}");
        }

        lines.Add($"STATUS:{(cancelled ? "CANCELLED" : "CONFIRMED")}");
        lines.Add("TRANSP:OPAQUE");
        // "Specifies whether or not the organizer is willing to receive counter-proposals" (MS-OXCICAL "Property: X-MICROSOFT-DISALLOW-COUNTER",
        // read 2026-12-27): Outlook then does not offer another time (T-1010).
        if (!e.TakesProposals)
        {
            lines.Add("X-MICROSOFT-DISALLOW-COUNTER:TRUE");
        }

        lines.Add("END:VEVENT");
        lines.Add("END:VCALENDAR");
        var output = new StringBuilder();
        foreach (var line in lines)
        {
            Fold(output, line);
        }

        return output.ToString();
    }

    // A parameter value has no escape for a line break or a control character (§3.1): each becomes a space (BUG-326).
    private static string Cn(string? name) => name is { Length: > 0 }
        ? $";CN=\"{string.Concat(name.Select(c => c == '"' ? '\'' : char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c))}\"" : "";

    private static string Utc(DateTimeOffset t) => t.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static string Date(DateTimeOffset t, TimeZoneInfo zone) => WholeDays.DateOf(t, zone).ToString("yyyyMMdd", CultureInfo.InvariantCulture);

    /// <summary>"The value of the UNTIL rule part MUST have the same value type as the DTSTART property" (§3.3.10): a date with dates.</summary>
    private static string DateUntil(string rule, TimeZoneInfo zone) => string.Join(';', rule.Split(';').Select(part =>
        part.StartsWith("UNTIL=", StringComparison.Ordinal) && part.EndsWith('Z')
            ? "UNTIL=" + Date(DateTimeOffset.ParseExact(part[6..], "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal), zone) : part));

    private static string Local(DateTimeOffset t, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(t, zone).ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);

    /// <summary>§3.3.11: backslash, semicolon, comma and newline escaped. Any line break counts, a lone CR too, and other control characters,
    /// which TEXT cannot hold, are left out: nothing somebody wrote starts a line of its own (BUG-326).</summary>
    public static string Text(string value)
    {
        var text = new StringBuilder(value.Length + 16);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c is '\\' or ';' or ',')
            {
                text.Append('\\').Append(c);
            }
            else if (c is '\r' or '\n' or '\u0085' or '\u2028' or '\u2029')
            {
                text.Append("\\n");
                if (c == '\r' && i + 1 < value.Length && value[i + 1] == '\n')
                {
                    i++;
                }
            }
            else if (c == '\t' || !char.IsControl(c))
            {
                text.Append(c);
            }
        }

        return text.ToString();
    }

    /// <summary>§3.1: lines longer than 75 octets continue on the next line after CRLF and a space, never inside a UTF-8 character.</summary>
    private static void Fold(StringBuilder output, string line)
    {
        var bytes = 0;
        var first = true;
        foreach (var rune in line.EnumerateRunes())
        {
            var size = rune.Utf8SequenceLength;
            if (bytes + size > (first ? 75 : 74))
            {
                output.Append("\r\n ");
                bytes = 0;
                first = false;
            }

            output.Append(rune.ToString());
            bytes += size;
        }

        output.Append("\r\n");
    }

    /// <summary>Years looked at for a zone's yearly rule: in twelve, a weekday falls on every one of its seven possible days of the month.</summary>
    private const int RuleYears = 12;

    /// <summary>A change of the zone's clock: when it happens on the clock before it, and the offsets on both sides.</summary>
    private sealed record ClockChange(DateTime Local, TimeSpan From, TimeSpan To);

    /// <summary>
    /// VTIMEZONE for the zone from the year of <paramref name="at"/> on (RFC 5545 §3.6.5): one STANDARD part without DST, else a part for
    /// each yearly change. Built from the changes themselves: .NET's adjustment rules are yearly rules only on Windows; on Linux they are
    /// the dates of single years, split at the changes (BUG-249). A zone whose changes follow no yearly rule (Morocco's follow Ramadan)
    /// has them listed one by one.
    /// </summary>
    private static IEnumerable<string> TimeZoneLines(TimeZoneInfo zone, string tzid, DateTimeOffset at)
    {
        yield return "BEGIN:VTIMEZONE";
        yield return $"TZID:{tzid}";
        var first = TimeZoneInfo.ConvertTime(at, zone).Year;
        var years = Enumerable.Range(first, RuleYears).Select(year => Changes(zone, year)).ToList();
        var rules = years.TrueForAll(changes => changes.Count == years[0].Count)
            ? Enumerable.Range(0, years[0].Count).Select(i => YearlyRule(years.ConvertAll(changes => changes[i]))).ToList()
            : [null];
        if (rules.Contains(null))
        {
            var before = zone.GetUtcOffset(new DateTimeOffset(first, 1, 1, 0, 0, 0, TimeSpan.Zero));
            foreach (var line in Part(new ClockChange(new DateTime(1970, 1, 1), before, before), null)
                .Concat(years.SelectMany(changes => changes).SelectMany(change => Part(change, null))))
            {
                yield return line;
            }
        }
        else if (rules.Count == 0)
        {
            var offset = zone.GetUtcOffset(at);
            foreach (var line in Part(new ClockChange(new DateTime(1970, 1, 1), offset, offset), null))
            {
                yield return line;
            }
        }
        else
        {
            foreach (var line in rules.SelectMany(rule => Part(rule!.Value.First, rule.Value.Rule)))
            {
                yield return line;
            }
        }

        yield return "END:VTIMEZONE";
    }

    /// <summary>The changes of a zone's offset in a year, found from the offsets a week apart and then to the minute.</summary>
    private static List<ClockChange> Changes(TimeZoneInfo zone, int year)
    {
        var changes = new List<ClockChange>();
        var end = new DateTimeOffset(year + 1, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (var from = new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero); from < end;)
        {
            var to = from.AddDays(7) < end ? from.AddDays(7) : end;
            var (before, after) = (zone.GetUtcOffset(from), zone.GetUtcOffset(to));
            if (before != after)
            {
                var (low, high) = (0, (int)(to - from).TotalMinutes);
                while (high - low > 1)
                {
                    var middle = (low + high) / 2;
                    (low, high) = zone.GetUtcOffset(from.AddMinutes(middle)) == before ? (middle, high) : (low, middle);
                }

                changes.Add(new ClockChange(from.AddMinutes(high).UtcDateTime + before, before, after));
            }

            from = to;
        }

        return changes;
    }

    /// <summary>The rule the same change follows every year, with its first date from 1970; null when there is none.</summary>
    private static (ClockChange First, string Rule)? YearlyRule(List<ClockChange> changes)
    {
        var one = changes[0];
        if (!changes.TrueForAll(c => c.Local.Month == one.Local.Month && c.Local.TimeOfDay == one.Local.TimeOfDay && c.From == one.From && c.To == one.To))
        {
            return null;
        }

        var month = one.Local.Month;
        var (earliest, latest) = (changes.Min(c => c.Local.Day), changes.Max(c => c.Local.Day));
        if (earliest == latest)
        {
            return (one with { Local = new DateTime(1970, month, earliest) + one.Local.TimeOfDay }, $"FREQ=YEARLY;BYMONTH={month};BYMONTHDAY={earliest}");
        }

        // The same weekday, always within the same seven days of the month.
        if (latest - earliest != 6 || !changes.TrueForAll(c => c.Local.DayOfWeek == one.Local.DayOfWeek))
        {
            return null;
        }

        var weekday = Day(one.Local.DayOfWeek);
        var days = latest == DateTime.DaysInMonth(1970, month) ? $"BYDAY=-1{weekday}"
            : earliest % 7 == 1 ? $"BYDAY={(earliest / 7) + 1}{weekday}"
            : $"BYDAY={weekday};BYMONTHDAY={string.Join(',', Enumerable.Range(earliest, 7))}";
        var start = new DateTime(1970, month, earliest);
        start = start.AddDays((7 + (int)one.Local.DayOfWeek - (int)start.DayOfWeek) % 7);
        return (one with { Local = start + one.Local.TimeOfDay }, $"FREQ=YEARLY;BYMONTH={month};{days}");
    }

    private static IEnumerable<string> Part(ClockChange change, string? rule)
    {
        var kind = change.To > change.From ? "DAYLIGHT" : "STANDARD";
        yield return $"BEGIN:{kind}";
        yield return $"DTSTART:{change.Local.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture)}";
        if (rule is not null)
        {
            yield return $"RRULE:{rule}";
        }

        yield return $"TZOFFSETFROM:{Offset(change.From)}";
        yield return $"TZOFFSETTO:{Offset(change.To)}";
        yield return $"END:{kind}";
    }

    private static string Day(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "MO",
        DayOfWeek.Tuesday => "TU",
        DayOfWeek.Wednesday => "WE",
        DayOfWeek.Thursday => "TH",
        DayOfWeek.Friday => "FR",
        DayOfWeek.Saturday => "SA",
        _ => "SU",
    };

    private static string Offset(TimeSpan offset) =>
        (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString("hhmm", CultureInfo.InvariantCulture);
}
