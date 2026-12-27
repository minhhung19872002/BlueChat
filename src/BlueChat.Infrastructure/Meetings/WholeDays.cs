using System.Globalization;

namespace BlueChat.Infrastructure.Meetings;

/// <summary>
/// Meetings that last whole days (T-1008; Microsoft Graph "event resource type", updated 2026-04-20, read 2026-12-27: "regardless of whether
/// it's a single-day or multi-day event, start, and endtime must be set to midnight and be in the same time zone"). A day's beginning is the
/// first instant of its date in the meeting's zone, which is not 00:00 where the clocks skip midnight.
/// </summary>
public static class WholeDays
{
    /// <summary>The most days one of them lasts.</summary>
    public const int Max = 366;

    /// <summary>The start of the first day <paramref name="start"/> falls on, and of the day after the last one the meeting touches.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End) Of(DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone) =>
        (Begin(DateOf(start, zone), zone), Begin(DateOf(end.AddTicks(-1), zone).AddDays(1), zone));

    public static DateOnly DateOf(DateTimeOffset instant, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);

    public static DateTimeOffset Begin(DateOnly day, TimeZoneInfo zone)
    {
        var wall = day.ToDateTime(TimeOnly.MinValue);
        var offset = zone.IsInvalidTime(wall) ? zone.GetUtcOffset(wall.AddHours(-2))
            : zone.IsAmbiguousTime(wall) ? zone.GetAmbiguousTimeOffsets(wall).Max()
            : zone.GetUtcOffset(wall);
        return new DateTimeOffset(wall, offset).ToUniversalTime();
    }

    /// <summary>When the occurrence that begins at <paramref name="start"/> ends, in a series whose first lasts from <paramref name="first"/> to
    /// <paramref name="firstEnd"/>: as long after it, or for whole days as many days, whatever the clocks do meanwhile.</summary>
    public static DateTimeOffset EndOf(DateTimeOffset first, DateTimeOffset firstEnd, bool allDay, string timeZone, DateTimeOffset start)
    {
        if (!allDay)
        {
            return start + (firstEnd - first);
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        return Begin(DateOf(start, zone).AddDays(DateOf(firstEnd, zone).DayNumber - DateOf(first, zone).DayNumber), zone);
    }

    /// <summary>When a meeting is, in words for a mail or a page: its date and time, or the days it lasts, with its time zone.</summary>
    public static string Words(DateTimeOffset start, DateTimeOffset end, bool allDay, string timeZone, CultureInfo culture)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        if (!allDay)
        {
            return TimeZoneInfo.ConvertTime(start, zone).ToString("f", culture) + " (" + timeZone + ")";
        }

        var (first, last) = (DateOf(start, zone), DateOf(end.AddTicks(-1), zone));
        return first == last ? first.ToString("D", culture) : first.ToString("D", culture) + " – " + last.ToString("D", culture);
    }
}
