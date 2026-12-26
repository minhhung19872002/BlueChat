using System.Globalization;
using BlueChat.Domain;
using BlueChat.Infrastructure.Meetings;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// Expands the RRULE subset BlueChat schedules (<see cref="MeetingRules.IsRecurrence"/>; RFC 5545 §3.3.10) into the
/// occurrences that fall in a range. Expansion is in the meeting's own time zone (09:00 stays 09:00 across DST) and each
/// occurrence is then turned into UTC the way invitees' calendars do (§3.3.5): a local time the clock skips takes the offset before the
/// gap (02:30 becomes 03:30), one it shows twice is the first of the two.
/// </summary>
public static class Recurrence
{
    /// <summary>When a meeting's chat ends for someone it was forwarded to: the meeting's end, the last occurrence's for a series with an
    /// end, none for a series without one.</summary>
    public static DateTimeOffset? EndOf(Meeting meeting)
    {
        if (meeting.Recurrence is null)
        {
            return meeting.EndAt;
        }

        var rule = Parse(meeting.Recurrence);
        if (rule.Count is null && rule.Until is null)
        {
            return null;
        }

        var last = Starts(meeting.StartAt, meeting.TimeZone, rule, DateTimeOffset.MaxValue).DefaultIfEmpty(meeting.StartAt).Last();
        return EndOf(meeting, last);
    }

    /// <summary>When the occurrence that begins at <paramref name="start"/> ends: as long after it as the meeting's own end, or for whole days
    /// (T-1008) as many days, whatever the clocks do meanwhile.</summary>
    public static DateTimeOffset EndOf(Meeting meeting, DateTimeOffset start) => EndOf(meeting.StartAt, meeting.EndAt, meeting.AllDay, meeting.TimeZone, start);

    private static DateTimeOffset EndOf(DateTimeOffset first, DateTimeOffset firstEnd, bool allDay, string timeZone, DateTimeOffset start)
    {
        if (!allDay)
        {
            return start + (firstEnd - first);
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        return WholeDays.Begin(WholeDays.DateOf(start, zone).AddDays(WholeDays.DateOf(firstEnd, zone).DayNumber - WholeDays.DateOf(first, zone).DayNumber), zone);
    }

    /// <summary>The longest an occurrence lasts: how far before a range one that reaches into it may begin.</summary>
    public static TimeSpan Reach(Meeting meeting) => meeting.EndAt - meeting.StartAt + (meeting.AllDay ? TimeSpan.FromHours(3) : TimeSpan.Zero);

    /// <summary>
    /// A series as it is kept (BUG-277): from its first meeting — the day chosen may not be one the rule meets on, and an invitation's DTSTART
    /// must be (§3.8.5.3) — and with a rule every calendar reads as this one does: an UNTIL in UTC, a whole last day included, and the month of a
    /// yearly rule that names days. Null when the rule never meets.
    /// </summary>
    public static (DateTimeOffset Start, DateTimeOffset End, string Rule)? Align(DateTimeOffset start, DateTimeOffset end, string timeZone, string rrule,
        bool allDay = false)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var rule = Parse(rrule);
        if (rule.Freq == "YEARLY" && rule.ByMonth is null && (rule.ByDay.Count > 0 || rule.ByMonthDay is not null))
        {
            rrule += $";BYMONTH={TimeZoneInfo.ConvertTime(start, zone).Month}";
        }

        if (rule is { Until: { } until, UntilUtc: false })
        {
            var utc = ToUtc(until.Date.AddDays(1).AddSeconds(-1), zone).UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            rrule = string.Join(';', rrule.Split(';').Select(p => p.StartsWith("UNTIL=", StringComparison.Ordinal) ? "UNTIL=" + utc : p));
        }

        foreach (var first in Starts(start, timeZone, Parse(rrule), DateTimeOffset.MaxValue))
        {
            return (first, EndOf(start, end, allDay, timeZone, first), rrule);
        }

        return null;
    }

    private sealed record Rule(string Freq, int Interval, int? Count, DateTime? Until, bool UntilUtc, List<(int Nth, DayOfWeek Day)> ByDay, int? ByMonthDay,
        int? BySetPos, int? ByMonth);

    /// <summary>Occurrence starts (UTC) in [from, to), at most <paramref name="limit"/>; the first is the meeting's own start.</summary>
    public static IReadOnlyList<DateTimeOffset> Occurrences(DateTimeOffset start, string timeZone, string rrule, DateTimeOffset from, DateTimeOffset to,
        int limit = 500) => [.. Starts(start, timeZone, Parse(rrule), to).Where(o => o >= from).Take(limit)];

    /// <summary>How many occurrences come before the one that starts at <paramref name="occurrence"/>; null when the rule makes none then.</summary>
    public static int? CountBefore(DateTimeOffset start, string timeZone, string rrule, DateTimeOffset occurrence)
    {
        var before = 0;
        foreach (var at in Starts(start, timeZone, Parse(rrule), occurrence.AddMinutes(1)))
        {
            if (at == occurrence)
            {
                return before;
            }

            before++;
        }

        return null;
    }

    /// <summary>The rule from a later occurrence on (T-1009): one that ends after a number of them has those <paramref name="before"/> it less.</summary>
    public static string Without(string rrule, int before) => string.Join(';', rrule.Split(';').Select(part => part.StartsWith("COUNT=", StringComparison.Ordinal)
        ? "COUNT=" + (int.Parse(part[6..], CultureInfo.InvariantCulture) - before).ToString(CultureInfo.InvariantCulture) : part));

    /// <summary>The rule ending at <paramref name="last"/> (T-1009) instead of where it did.</summary>
    public static string Until(string rrule, DateTimeOffset last) => string.Join(';', rrule.Split(';')
        .Where(part => !part.StartsWith("COUNT=", StringComparison.Ordinal) && !part.StartsWith("UNTIL=", StringComparison.Ordinal))
        .Append("UNTIL=" + last.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)));

    /// <summary>Every occurrence start (UTC) before <paramref name="to"/>, in order.</summary>
    private static IEnumerable<DateTimeOffset> Starts(DateTimeOffset start, string timeZone, Rule rule, DateTimeOffset to)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var until = rule is { Until: { } untilUtc, UntilUtc: true }
            ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(untilUtc, DateTimeKind.Utc), zone) : rule.Until;
        var local = TimeZoneInfo.ConvertTime(start, zone).DateTime;
        // No day after this one can count. A rule may never meet again, or at all, so the walk ends by the calendar too (BUG-278).
        var lastDay = to.Year > LastYear ? new DateTime(LastYear, 12, 31) : to.UtcDateTime.Date.AddDays(2);
        lastDay = until < lastDay ? until.Value.Date : lastDay;
        var produced = 0;
        // Walk period by period (day, week, month or year), each period giving its candidate days in order.
        for (var period = 0; period < 20_000 && PeriodStart(rule, local.Date, period) is { } from && from <= lastDay; period++)
        {
            foreach (var day in Candidates(rule, local.Date, from))
            {
                if (day < local.Date)
                {
                    continue;
                }

                var wall = day + local.TimeOfDay;
                if (wall > until || produced >= rule.Count)
                {
                    yield break;
                }

                produced++;
                var utc = day == local.Date ? start.ToUniversalTime() : ToUtc(wall, zone);
                if (utc >= to)
                {
                    yield break;
                }

                yield return utc;
            }
        }
    }

    private const int LastYear = 9000;

    private static DateTimeOffset ToUtc(DateTime wall, TimeZoneInfo zone)
    {
        var offset = zone.IsInvalidTime(wall) ? zone.GetUtcOffset(wall.AddHours(-2))
            : zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max()
            : zone.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset).ToUniversalTime();
    }

    /// <summary>The first day of the period <paramref name="period"/> steps of the rule's interval after the start's; null past the last year.</summary>
    private static DateTime? PeriodStart(Rule rule, DateTime first, int period)
    {
        var steps = (long)period * rule.Interval;
        var (day, months) = rule.Freq switch
        {
            "DAILY" => (first, 0L),
            "WEEKLY" => (first.AddDays(-(((int)first.DayOfWeek + 6) % 7)), 0L), // weeks start on Monday (RFC 5545 default WKST=MO)
            "MONTHLY" => (new DateTime(first.Year, first.Month, 1), steps),
            _ => (new DateTime(first.Year, rule.ByMonth ?? first.Month, 1), 12 * steps), // the same month each year
        };
        var days = rule.Freq switch { "DAILY" => steps, "WEEKLY" => 7 * steps, _ => 0L };
        return day.Year + months / 12 + days / 365 > LastYear ? null : day.AddMonths((int)months).AddDays(days);
    }

    private static IEnumerable<DateTime> Candidates(Rule rule, DateTime first, DateTime from)
    {
        switch (rule.Freq)
        {
            case "DAILY":
                if (rule.ByDay.Count == 0 || rule.ByDay.Any(b => b.Day == from.DayOfWeek))
                {
                    yield return from;
                }

                break;
            case "WEEKLY":
                var days = rule.ByDay.Count == 0 ? [first.DayOfWeek] : rule.ByDay.Select(b => b.Day).Distinct().ToList();
                foreach (var d in days.OrderBy(d => ((int)d + 6) % 7))
                {
                    yield return from.AddDays(((int)d + 6) % 7);
                }

                break;
            default: // MONTHLY, or YEARLY in its month: by the rule's days or the start's date
                foreach (var d in MonthDays(rule, from, first.Day))
                {
                    yield return d;
                }

                break;
        }
    }

    private static IEnumerable<DateTime> MonthDays(Rule rule, DateTime month, int startDay)
    {
        var length = DateTime.DaysInMonth(month.Year, month.Month);
        List<DateTime> days;
        if (rule.ByMonthDay is { } md)
        {
            var d = md < 0 ? length + md + 1 : md;
            days = d >= 1 && d <= length ? [month.AddDays(d - 1)] : [];
        }
        else if (rule.ByDay.Count > 0)
        {
            days = [];
            foreach (var (nth, weekday) in rule.ByDay)
            {
                var all = Enumerable.Range(0, length).Select(i => month.AddDays(i)).Where(x => x.DayOfWeek == weekday).ToList();
                if (nth == 0)
                {
                    days.AddRange(all);
                }
                else
                {
                    var index = nth > 0 ? nth - 1 : all.Count + nth;
                    if (index >= 0 && index < all.Count)
                    {
                        days.Add(all[index]);
                    }
                }
            }

            days = days.Distinct().Order().ToList();
            if (rule.BySetPos is { } pos)
            {
                var index = pos > 0 ? pos - 1 : days.Count + pos;
                days = index >= 0 && index < days.Count ? [days[index]] : [];
            }
        }
        else
        {
            // The start's day of month; a month without it (31st, 29 Feb) has no occurrence (RFC 5545 §3.3.10).
            days = startDay <= length ? [month.AddDays(startDay - 1)] : [];
        }

        return days;
    }

    private static Rule Parse(string rrule)
    {
        var parts = rrule.Split(';').Select(p => p.Split('=')).ToDictionary(p => p[0], p => p[1]);
        DateTime? until = parts.TryGetValue("UNTIL", out var u)
            ? DateTime.ParseExact(u.TrimEnd('Z'), u.Length > 8 ? "yyyyMMdd'T'HHmmss" : "yyyyMMdd", CultureInfo.InvariantCulture)
                .AddDays(u.Length > 8 ? 0 : 1).AddTicks(u.Length > 8 ? 0 : -1)
            : null;
        var byDay = parts.TryGetValue("BYDAY", out var bd)
            ? bd.Split(',').Select(token =>
            {
                var code = token[^2..];
                var nth = token.Length > 2 ? int.Parse(token[..^2], CultureInfo.InvariantCulture) : 0;
                return (nth, code switch
                {
                    "MO" => DayOfWeek.Monday, "TU" => DayOfWeek.Tuesday, "WE" => DayOfWeek.Wednesday, "TH" => DayOfWeek.Thursday,
                    "FR" => DayOfWeek.Friday, "SA" => DayOfWeek.Saturday, _ => DayOfWeek.Sunday,
                });
            }).ToList()
            : [];
        return new Rule(parts["FREQ"], parts.TryGetValue("INTERVAL", out var i) ? int.Parse(i, CultureInfo.InvariantCulture) : 1,
            parts.TryGetValue("COUNT", out var c) ? int.Parse(c, CultureInfo.InvariantCulture) : null, until, u?.EndsWith('Z') == true, byDay,
            parts.TryGetValue("BYMONTHDAY", out var m) ? int.Parse(m, CultureInfo.InvariantCulture) : null,
            parts.TryGetValue("BYSETPOS", out var s) ? int.Parse(s, CultureInfo.InvariantCulture) : null,
            parts.TryGetValue("BYMONTH", out var month) ? int.Parse(month, CultureInfo.InvariantCulture) : null);
    }
}
