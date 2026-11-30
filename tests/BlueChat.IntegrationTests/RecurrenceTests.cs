using BlueChat.Application.Features.Meetings;

namespace BlueChat.IntegrationTests;

/// <summary>RRULE expansion (RFC 5545 §3.3.10 subset) in the meeting's zone. Pure: no stack needed.</summary>
public sealed class RecurrenceTests
{
    private static readonly DateTimeOffset Far = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static List<string> Expand(DateTimeOffset start, string zone, string rule, DateTimeOffset? from = null, DateTimeOffset? to = null) =>
        Recurrence.Occurrences(start, zone, rule, from ?? start, to ?? Far).Select(o => o.UtcDateTime.ToString("yyyy-MM-dd HH:mm")).ToList();

    [Fact]
    public void Weekly_on_two_days_keeps_nine_oclock_across_the_dst_change()
    {
        // Monday 2 March 2026, 09:00 in New York (UTC-5); DST starts on Sunday 8 March (UTC-4).
        var start = new DateTimeOffset(2026, 3, 2, 14, 0, 0, TimeSpan.Zero);
        Expand(start, "America/New_York", "FREQ=WEEKLY;BYDAY=MO,WE;COUNT=4")
            .Should().Equal("2026-03-02 14:00", "2026-03-04 14:00", "2026-03-09 13:00", "2026-03-11 13:00");
    }

    [Fact]
    public void Daily_on_weekdays_skips_the_weekend_and_until_is_inclusive()
    {
        var start = new DateTimeOffset(2026, 12, 3, 2, 0, 0, TimeSpan.Zero); // Thursday 09:00 in Hanoi
        Expand(start, "Asia/Ho_Chi_Minh", "FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR;UNTIL=20261208")
            .Should().Equal("2026-12-03 02:00", "2026-12-04 02:00", "2026-12-07 02:00", "2026-12-08 02:00");
    }

    [Fact]
    public void Monthly_by_nth_weekday_last_day_and_a_31st_that_some_months_lack()
    {
        var hanoi = "Asia/Ho_Chi_Minh";
        Expand(new DateTimeOffset(2026, 1, 13, 3, 0, 0, TimeSpan.Zero), hanoi, "FREQ=MONTHLY;BYDAY=2TU;COUNT=3")
            .Should().Equal("2026-01-13 03:00", "2026-02-10 03:00", "2026-03-10 03:00");
        Expand(new DateTimeOffset(2026, 1, 31, 3, 0, 0, TimeSpan.Zero), hanoi, "FREQ=MONTHLY;BYMONTHDAY=-1;COUNT=3")
            .Should().Equal("2026-01-31 03:00", "2026-02-28 03:00", "2026-03-31 03:00");
        Expand(new DateTimeOffset(2026, 1, 31, 3, 0, 0, TimeSpan.Zero), hanoi, "FREQ=MONTHLY;COUNT=3")
            .Should().Equal(new[] { "2026-01-31 03:00", "2026-03-31 03:00", "2026-05-31 03:00" }, "months without a 31st are skipped");
        Expand(new DateTimeOffset(2026, 1, 30, 3, 0, 0, TimeSpan.Zero), hanoi, "FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1;COUNT=3")
            .Should().Equal(new[] { "2026-01-30 03:00", "2026-02-27 03:00", "2026-03-31 03:00" }, "the last weekday of each month");
    }

    [Fact]
    public void Intervals_years_and_a_range_window()
    {
        var start = new DateTimeOffset(2026, 3, 2, 2, 0, 0, TimeSpan.Zero);
        Expand(start, "Asia/Ho_Chi_Minh", "FREQ=WEEKLY;INTERVAL=2;COUNT=3").Should().Equal("2026-03-02 02:00", "2026-03-16 02:00", "2026-03-30 02:00");
        Expand(start, "Asia/Ho_Chi_Minh", "FREQ=YEARLY;COUNT=2").Should().Equal("2026-03-02 02:00", "2027-03-02 02:00");
        Expand(start, "Asia/Ho_Chi_Minh", "FREQ=DAILY", new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 13, 0, 0, 0, TimeSpan.Zero))
            .Should().Equal("2026-03-10 02:00", "2026-03-11 02:00", "2026-03-12 02:00");
    }
}
