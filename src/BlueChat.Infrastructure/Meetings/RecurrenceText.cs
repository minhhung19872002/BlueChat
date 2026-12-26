using System.Globalization;
using BlueChat.Infrastructure.Localization;

namespace BlueChat.Infrastructure.Meetings;

/// <summary>
/// A series' rule in words, for an invitation's text (BUG-353): "Every 2 weeks on Monday and Thursday, until 30 June 2027". The same
/// wording as the web's describeRepeat, over the RRULE subset BlueChat schedules. A rule without a day means the day the series starts on.
/// </summary>
public static class RecurrenceText
{
    private static readonly string[] Weekdays = ["MO", "TU", "WE", "TH", "FR", "SA", "SU"];

    public static string Of(string rule, DateTimeOffset start, TimeZoneInfo zone, CultureInfo culture)
    {
        string L(string key, params object[] args) => string.Format(culture, JsonStringLocalizerFactory.Get("meetingMail.repeat." + key, culture), args);
        string Many(string key, int n, params object[] args) => L(n == 1 ? key : key + "Many", [n, .. args]);
        string List(IReadOnlyList<string> items, string word) => items.Count < 2 ? string.Concat(items) : L(word, string.Join(", ", items.SkipLast(1)), items[^1]);
        // 1 January 2024 was a Monday.
        string Day(string code) => new DateTime(2024, 1, 1 + Array.IndexOf(Weekdays, code)).ToString("dddd", culture);

        var parts = rule.Split(';').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1], StringComparer.Ordinal);
        var local = TimeZoneInfo.ConvertTime(start, zone);
        var every = parts.TryGetValue("INTERVAL", out var interval) ? int.Parse(interval, CultureInfo.InvariantCulture) : 1;
        var byDay = (parts.GetValueOrDefault("BYDAY")?.Split(',') ?? []).Select(d => (Nth: d[..^2], Code: d[^2..])).OrderBy(d => Array.IndexOf(Weekdays, d.Code)).ToList();
        var codes = string.Join(',', byDay.Select(d => d.Code));
        var days = byDay.Select(d => Day(d.Code)).ToList();
        var freq = parts["FREQ"];

        string words;
        if (freq is "DAILY" or "WEEKLY")
        {
            words = every == 1 && codes == "MO,TU,WE,TH,FR" ? L("weekdays")
                : freq == "DAILY" && days.Count == 0 ? Many("days", every)
                : freq == "DAILY" && every > 1 ? L("daysOnly", every, List(days, "and"))
                : Many("weeks", every, days.Count == 0 ? local.ToString("dddd", culture) : List(days, "and"));
        }
        else
        {
            var yearly = freq == "YEARLY";
            var month = parts.TryGetValue("BYMONTH", out var named) ? int.Parse(named, CultureInfo.InvariantCulture) : local.Month;
            string on;
            if (byDay.Count > 0)
            {
                var each = byDay.Select(d => d.Nth.Length == 0 ? L("every", Day(d.Code)) : L("nthDay", L("nth" + d.Nth), Day(d.Code))).ToList();
                on = !parts.TryGetValue("BYSETPOS", out var position) ? List(each, "and")
                    : byDay.Any(d => d.Nth.Length > 0) ? L("nthOfThese", L("nth" + position), List(each, "or"))
                    : L("nthDay", L("nth" + position), codes switch
                    {
                        "MO,TU,WE,TH,FR" => L("aWeekday"),
                        "SA,SU" => L("aWeekendDay"),
                        _ => days.Count == 7 ? L("aDay") : List(days, "or"),
                    });
            }
            else
            {
                on = parts.GetValueOrDefault("BYMONTHDAY") is "-1" ? L("lastDay")
                    : parts.GetValueOrDefault("BYMONTHDAY") ?? local.Day.ToString(CultureInfo.InvariantCulture);
                if (on.All(char.IsAsciiDigit))
                {
                    // A leap year, so that 29 February has a name.
                    on = yearly ? new DateTime(2024, month, Math.Min(int.Parse(on, CultureInfo.InvariantCulture), DateTime.DaysInMonth(2024, month))).ToString("M", culture) : L("dayOfMonth", on);
                    return Ended(Many(yearly ? "years" : "months", every, on));
                }
            }

            words = Many(yearly ? "years" : "months", every, yearly ? L("ofMonth", on, new DateTime(2024, month, 1).ToString("MMMM", culture)) : on);
        }

        return Ended(words);

        string Ended(string pattern)
        {
            if (parts.TryGetValue("COUNT", out var count))
            {
                return count == "1" ? L("once", pattern) : L("times", pattern, count);
            }

            if (!parts.TryGetValue("UNTIL", out var until))
            {
                return pattern;
            }

            var last = until.Length == 8 ? DateTime.ParseExact(until, "yyyyMMdd", CultureInfo.InvariantCulture)
                : TimeZoneInfo.ConvertTime(DateTimeOffset.ParseExact(until, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal), zone).DateTime;
            return L("until", pattern, last.ToString("D", culture));
        }
    }
}
