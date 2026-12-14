using System.Globalization;
using BlueChat.Domain;

namespace BlueChat.Application.Features.Meetings;

/// <summary>
/// Expands the RRULE subset BlueChat schedules (<see cref="MeetingRules.IsRecurrence"/>; RFC 5545 §3.3.10) into the
/// occurrences that fall in a range. Expansion is in the meeting's own time zone (09:00 stays 09:00 across DST) and each
/// occurrence is then turned into UTC; a local time that does not exist on a DST day moves forward like the clock does.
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

        var rule = meeting.Recurrence.ToUpperInvariant();
        if (!rule.Contains("COUNT=", StringComparison.Ordinal) && !rule.Contains("UNTIL=", StringComparison.Ordinal))
        {
            return null;
        }

        var last = Occurrences(meeting.StartAt, meeting.TimeZone, meeting.Recurrence, meeting.StartAt, meeting.StartAt.AddYears(10))
            .DefaultIfEmpty(meeting.StartAt).Max();
        return last + (meeting.EndAt - meeting.StartAt);
    }


    private sealed record Rule(string Freq, int Interval, int? Count, DateTime? Until, List<(int Nth, DayOfWeek Day)> ByDay, int? ByMonthDay, int? BySetPos);

    /// <summary>Occurrence starts (UTC) in [from, to), at most <paramref name="limit"/>; the first is the meeting's own start.</summary>
    public static IReadOnlyList<DateTimeOffset> Occurrences(DateTimeOffset start, string timeZone, string rrule, DateTimeOffset from, DateTimeOffset to,
        int limit = 500)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        var rule = Parse(rrule);
        if (rrule.Contains("UNTIL=", StringComparison.Ordinal) && rrule.Split(';').First(p => p.StartsWith("UNTIL=", StringComparison.Ordinal)).EndsWith('Z')
            && rule.Until is { } untilUtc)
        {
            rule = rule with { Until = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(untilUtc, DateTimeKind.Utc), zone) };
        }

        var local = TimeZoneInfo.ConvertTime(start, zone).DateTime;
        var time = local.TimeOfDay;
        var result = new List<DateTimeOffset>();
        var produced = 0;
        // Walk period by period (day, week, month or year), each period giving its candidate days in order.
        for (var period = 0; period < 20_000; period++)
        {
            foreach (var day in Candidates(rule, local.Date, period))
            {
                if (day < local.Date)
                {
                    continue;
                }

                var wall = day + time;
                if (rule.Until is { } until && wall > until)
                {
                    return result;
                }

                if (rule.Count is { } count && produced >= count)
                {
                    return result;
                }

                produced++;
                var utc = ToUtc(wall, zone);
                if (utc >= to)
                {
                    return result;
                }

                if (utc >= from)
                {
                    result.Add(utc);
                    if (result.Count >= limit)
                    {
                        return result;
                    }
                }
            }
        }

        return result;
    }

    private static DateTimeOffset ToUtc(DateTime wall, TimeZoneInfo zone)
    {
        while (zone.IsInvalidTime(wall))
        {
            wall = wall.AddMinutes(30); // skipped by the clock (spring forward): the first valid time after it
        }

        return new DateTimeOffset(wall, zone.GetUtcOffset(wall)).ToUniversalTime();
    }

    private static IEnumerable<DateTime> Candidates(Rule rule, DateTime first, int period)
    {
        switch (rule.Freq)
        {
            case "DAILY":
                var day = first.AddDays((long)period * rule.Interval);
                if (rule.ByDay.Count == 0 || rule.ByDay.Any(b => b.Day == day.DayOfWeek))
                {
                    yield return day;
                }

                break;
            case "WEEKLY":
                // Weeks start on Monday (RFC 5545 default WKST=MO).
                var monday = first.AddDays(-(((int)first.DayOfWeek + 6) % 7)).AddDays(7L * period * rule.Interval);
                var days = rule.ByDay.Count == 0 ? [first.DayOfWeek] : rule.ByDay.Select(b => b.Day).Distinct().ToList();
                foreach (var d in days.OrderBy(d => ((int)d + 6) % 7))
                {
                    yield return monday.AddDays(((int)d + 6) % 7);
                }

                break;
            case "MONTHLY":
                var month = new DateTime(first.Year, first.Month, 1).AddMonths(period * rule.Interval);
                foreach (var d in MonthDays(rule, month, first.Day))
                {
                    yield return d;
                }

                break;
            default: // YEARLY: the same month each year, by the rule's days or the start's date
                var year = new DateTime(first.Year, first.Month, 1).AddYears(period * rule.Interval);
                foreach (var d in MonthDays(rule, year, first.Day))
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
            parts.TryGetValue("COUNT", out var c) ? int.Parse(c, CultureInfo.InvariantCulture) : null, until, byDay,
            parts.TryGetValue("BYMONTHDAY", out var m) ? int.Parse(m, CultureInfo.InvariantCulture) : null,
            parts.TryGetValue("BYSETPOS", out var s) ? int.Parse(s, CultureInfo.InvariantCulture) : null);
    }
}
