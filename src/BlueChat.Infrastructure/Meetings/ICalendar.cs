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
    IReadOnlyList<DateTimeOffset>? ExDates = null);

/// <summary>
/// iCalendar invitations (RFC 5545) carried as iTIP messages (RFC 5546) by e-mail (iMIP, RFC 6047): METHOD:REQUEST for a
/// new or changed meeting, METHOD:CANCEL with a higher SEQUENCE to cancel it. Times are written in the meeting's own zone
/// (DTSTART;TZID=…) with a VTIMEZONE built from .NET's rules, so a recurring meeting keeps its wall-clock time across DST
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
        lines.AddRange(TimeZoneLines(zone, tzid, e.Start));
        lines.Add("BEGIN:VEVENT");
        lines.Add($"UID:{Text(e.Uid)}");
        lines.Add($"SEQUENCE:{e.Sequence}");
        lines.Add($"DTSTAMP:{Utc(now)}");
        // One occurrence of a recurring meeting (RFC 5545 §3.8.4.4): which one, by its original start.
        if (e.RecurrenceId is { } original)
        {
            lines.Add($"RECURRENCE-ID;TZID={tzid}:{Local(original, zone)}");
        }

        lines.Add($"DTSTART;TZID={tzid}:{Local(e.Start, zone)}");
        lines.Add($"DTEND;TZID={tzid}:{Local(e.End, zone)}");
        if (e.Recurrence is { Length: > 0 } rule && e.RecurrenceId is null)
        {
            lines.Add($"RRULE:{rule}");
            // Occurrences cancelled on their own stay out of the series (§3.8.5.1).
            if (e.ExDates is { Count: > 0 } exDates)
            {
                lines.Add($"EXDATE;TZID={tzid}:{string.Join(',', exDates.Select(d => Local(d, zone)))}");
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
            lines.Add($"LOCATION:{Text(url)}");
        }

        lines.Add($"ORGANIZER{Cn(e.OrganizerName)}:mailto:{e.OrganizerEmail}");
        foreach (var a in e.Attendees)
        {
            var role = a.Required ? "REQ-PARTICIPANT" : "OPT-PARTICIPANT";
            lines.Add($"ATTENDEE;CUTYPE=INDIVIDUAL;ROLE={role};PARTSTAT={(cancelled ? "NEEDS-ACTION" : a.PartStat)};RSVP={(cancelled ? "FALSE" : "TRUE")}{Cn(a.Name)}:mailto:{a.Email}");
        }

        lines.Add($"STATUS:{(cancelled ? "CANCELLED" : "CONFIRMED")}");
        lines.Add("TRANSP:OPAQUE");
        lines.Add("END:VEVENT");
        lines.Add("END:VCALENDAR");
        var output = new StringBuilder();
        foreach (var line in lines)
        {
            Fold(output, line);
        }

        return output.ToString();
    }

    private static string Cn(string? name) => name is { Length: > 0 } ? $";CN=\"{name.Replace("\"", "'", StringComparison.Ordinal)}\"" : "";

    private static string Utc(DateTimeOffset t) => t.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static string Local(DateTimeOffset t, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(t, zone).ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);

    /// <summary>§3.3.11: backslash, semicolon, comma and newline escaped.</summary>
    public static string Text(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(";", "\\;", StringComparison.Ordinal)
        .Replace(",", "\\,", StringComparison.Ordinal).Replace("\r\n", "\\n", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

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

    /// <summary>
    /// VTIMEZONE for the zone around <paramref name="at"/>: one STANDARD part without DST, else STANDARD and DAYLIGHT with the
    /// yearly rule of the adjustment in force (RFC 5545 §3.6.5).
    /// </summary>
    private static IEnumerable<string> TimeZoneLines(TimeZoneInfo zone, string tzid, DateTimeOffset at)
    {
        yield return "BEGIN:VTIMEZONE";
        yield return $"TZID:{tzid}";
        var rule = zone.GetAdjustmentRules().FirstOrDefault(r => r.DateStart <= at.UtcDateTime && at.UtcDateTime <= r.DateEnd);
        var standard = zone.BaseUtcOffset + (rule?.BaseUtcOffsetDelta ?? TimeSpan.Zero);
        if (rule is null || rule.DaylightDelta == TimeSpan.Zero)
        {
            yield return "BEGIN:STANDARD";
            yield return "DTSTART:19700101T000000";
            yield return $"TZOFFSETFROM:{Offset(standard)}";
            yield return $"TZOFFSETTO:{Offset(standard)}";
            yield return "END:STANDARD";
        }
        else
        {
            var daylight = standard + rule.DaylightDelta;
            foreach (var line in Part("DAYLIGHT", rule.DaylightTransitionStart, standard, daylight))
            {
                yield return line;
            }

            foreach (var line in Part("STANDARD", rule.DaylightTransitionEnd, daylight, standard))
            {
                yield return line;
            }
        }

        yield return "END:VTIMEZONE";
    }

    private static IEnumerable<string> Part(string kind, TimeZoneInfo.TransitionTime t, TimeSpan from, TimeSpan to)
    {
        yield return $"BEGIN:{kind}";
        yield return $"DTSTART:1970{t.Month:00}{(t.IsFixedDateRule ? t.Day : FloatingDay(1970, t)):00}T{t.TimeOfDay:HHmmss}";
        yield return t.IsFixedDateRule
            ? $"RRULE:FREQ=YEARLY;BYMONTH={t.Month};BYMONTHDAY={t.Day}"
            : $"RRULE:FREQ=YEARLY;BYMONTH={t.Month};BYDAY={(t.Week == 5 ? -1 : t.Week)}{Day(t.DayOfWeek)}";
        yield return $"TZOFFSETFROM:{Offset(from)}";
        yield return $"TZOFFSETTO:{Offset(to)}";
        yield return $"END:{kind}";
    }

    /// <summary>The day of the month a "week n, weekday" rule falls on in a year (week 5 = the last such weekday).</summary>
    private static int FloatingDay(int year, TimeZoneInfo.TransitionTime t)
    {
        var first = (7 + (int)t.DayOfWeek - (int)new DateTime(year, t.Month, 1).DayOfWeek) % 7 + 1;
        var day = first + (t.Week - 1) * 7;
        return day > DateTime.DaysInMonth(year, t.Month) ? day - 7 : day;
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
