using System.Globalization;
using BlueChat.Application.Features.Meetings;
using BlueChat.Infrastructure.Meetings;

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

    [Fact]
    public void Every_few_days_weeks_months_and_years_as_the_scheduling_form_offers_them()
    {
        var hanoi = "Asia/Ho_Chi_Minh";
        var start = new DateTimeOffset(2026, 12, 29, 2, 0, 0, TimeSpan.Zero); // Tuesday 09:00
        Expand(start, hanoi, "FREQ=DAILY;INTERVAL=3;COUNT=3").Should().Equal("2026-12-29 02:00", "2027-01-01 02:00", "2027-01-04 02:00");
        Expand(start, hanoi, "FREQ=WEEKLY;INTERVAL=3;BYDAY=TU,SU;COUNT=4")
            .Should().Equal("2026-12-29 02:00", "2027-01-03 02:00", "2027-01-19 02:00", "2027-01-24 02:00");
        Expand(start, hanoi, "FREQ=MONTHLY;INTERVAL=2;COUNT=3").Should().Equal(new[] { "2026-12-29 02:00", "2027-04-29 02:00", "2027-06-29 02:00" }, "February 2027 has no 29th");
        Expand(start, hanoi, "FREQ=YEARLY;INTERVAL=2;UNTIL=20301229T165900Z", to: new DateTimeOffset(2040, 1, 1, 0, 0, 0, TimeSpan.Zero))
            .Should().Equal("2026-12-29 02:00", "2028-12-29 02:00", "2030-12-29 02:00");
    }

    [Fact]
    public void Yearly_on_29_february_meets_in_leap_years_only()
    {
        Expand(new DateTimeOffset(2028, 2, 29, 2, 0, 0, TimeSpan.Zero), "Asia/Ho_Chi_Minh", "FREQ=YEARLY;COUNT=3", to: new DateTimeOffset(2050, 1, 1, 0, 0, 0, TimeSpan.Zero))
            .Should().Equal("2028-02-29 02:00", "2032-02-29 02:00", "2036-02-29 02:00");
    }

    [Fact]
    public void Times_the_clock_skips_or_shows_twice_are_read_as_invitees_calendars_read_them()
    {
        // BUG-277. RFC 5545 §3.3.5: a skipped time takes the offset before the gap; one that occurs twice is the first of the two.
        Expand(new DateTimeOffset(2026, 3, 7, 7, 30, 0, TimeSpan.Zero), "America/New_York", "FREQ=DAILY;COUNT=3") // 02:30
            .Should().Equal("2026-03-07 07:30", "2026-03-08 07:30", "2026-03-09 06:30");
        Expand(new DateTimeOffset(2026, 10, 31, 5, 30, 0, TimeSpan.Zero), "America/New_York", "FREQ=DAILY;COUNT=3") // 01:30
            .Should().Equal("2026-10-31 05:30", "2026-11-01 05:30", "2026-11-02 06:30");
        // The meeting's own start stays what it is, also when it is the second of the two.
        Expand(new DateTimeOffset(2026, 11, 1, 6, 30, 0, TimeSpan.Zero), "America/New_York", "FREQ=DAILY;COUNT=2")
            .Should().Equal("2026-11-01 06:30", "2026-11-02 06:30");
    }

    [Theory]
    [InlineData("FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR;COUNT=3", "2027-01-04 02:00", "FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR;COUNT=3")] // Saturday → Monday
    [InlineData("FREQ=WEEKLY;BYDAY=TU,TH", "2027-01-05 02:00", "FREQ=WEEKLY;BYDAY=TU,TH")]
    [InlineData("FREQ=WEEKLY;INTERVAL=2;BYDAY=TU", "2027-01-12 02:00", "FREQ=WEEKLY;INTERVAL=2;BYDAY=TU")] // RFC 5545: the start's week is the first of the two
    [InlineData("FREQ=MONTHLY;BYDAY=2TU", "2027-01-12 02:00", "FREQ=MONTHLY;BYDAY=2TU")]
    [InlineData("FREQ=YEARLY", "2027-01-02 02:00", "FREQ=YEARLY")]
    [InlineData("FREQ=YEARLY;BYDAY=2TU", "2027-01-12 02:00", "FREQ=YEARLY;BYDAY=2TU;BYMONTH=1")] // without the month RFC 5545 means the year's second Tuesday
    [InlineData("FREQ=YEARLY;BYMONTHDAY=15;BYMONTH=3", "2027-03-15 02:00", "FREQ=YEARLY;BYMONTHDAY=15;BYMONTH=3")]
    [InlineData("FREQ=DAILY;UNTIL=20270110", "2027-01-02 02:00", "FREQ=DAILY;UNTIL=20270110T165959Z")] // the whole day, in UTC as §3.3.10 wants beside a time
    public void A_series_starts_at_its_first_meeting(string rule, string first, string kept)
    {
        // BUG-277. Saturday 2 January 2027, 09:00 in Hanoi.
        var start = new DateTimeOffset(2027, 1, 2, 2, 0, 0, TimeSpan.Zero);
        var series = Recurrence.Align(start, start.AddMinutes(30), "Asia/Ho_Chi_Minh", rule);
        series.Should().NotBeNull();
        series!.Value.Start.UtcDateTime.ToString("yyyy-MM-dd HH:mm").Should().Be(first);
        (series.Value.End - series.Value.Start).Should().Be(TimeSpan.FromMinutes(30));
        series.Value.Rule.Should().Be(kept);
        Recurrence.Occurrences(series.Value.Start, "Asia/Ho_Chi_Minh", kept, start, Far).Should().StartWith(series.Value.Start);
    }

    [Theory]
    [InlineData("FREQ=DAILY;UNTIL=20270101")] // ends before it starts
    [InlineData("FREQ=DAILY;INTERVAL=7;BYDAY=TU")] // every seventh day from a Saturday is never a Tuesday
    [InlineData("FREQ=MONTHLY;INTERVAL=12;BYMONTHDAY=31")] // every twelfth month from February has no 31st
    public void A_rule_without_any_meeting_is_no_series_and_does_not_run_past_the_calendar(string rule)
    {
        // BUG-278: the last one ran past the year 9999 and failed every calendar the meeting was on.
        var start = rule.Contains("MONTHLY") ? new DateTimeOffset(2027, 2, 6, 2, 0, 0, TimeSpan.Zero) : new DateTimeOffset(2027, 1, 2, 2, 0, 0, TimeSpan.Zero);
        Expand(start, "Asia/Ho_Chi_Minh", rule).Should().BeEmpty();
        Recurrence.Align(start, start.AddMinutes(30), "Asia/Ho_Chi_Minh", rule).Should().BeNull();
    }

    [Theory]
    [InlineData("FREQ=DAILY;COUNT=999", "2029-09-25 02:30")]
    [InlineData("FREQ=YEARLY;COUNT=20", "2046-01-01 02:30")]
    [InlineData("FREQ=YEARLY;UNTIL=20450601T000000Z", "2045-01-01 02:30")]
    [InlineData("FREQ=DAILY", null)]
    public void A_long_series_ends_at_its_last_meeting(string rule, string? end)
    {
        // BUG-278: only its first 500 meetings and ten years were looked at.
        var start = new DateTimeOffset(2027, 1, 1, 2, 0, 0, TimeSpan.Zero);
        var series = new BlueChat.Domain.Meeting
        {
            Title = "Stand-up", StartAt = start, EndAt = start.AddMinutes(30), TimeZone = "Asia/Ho_Chi_Minh", Recurrence = rule,
            JoinCode = "", PasscodeHash = "", IcsUid = "",
        };
        (Recurrence.EndOf(series) is { } last ? last.UtcDateTime.ToString("yyyy-MM-dd HH:mm") : null).Should().Be(end);
    }

    [Theory]
    [InlineData("FREQ=DAILY", "Every day", "Mỗi ngày")]
    [InlineData("FREQ=DAILY;INTERVAL=2;BYDAY=MO", "Every 2 days, only on Monday", "Mỗi 2 ngày, chỉ vào Thứ Hai")]
    [InlineData("FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR", "Every weekday", "Mỗi ngày làm việc")]
    [InlineData("FREQ=WEEKLY", "Every week on Tuesday", "Mỗi tuần vào Thứ Ba")]
    [InlineData("FREQ=WEEKLY;INTERVAL=2;BYDAY=FR,MO,WE;COUNT=6", "Every 2 weeks on Monday, Wednesday and Friday, 6 times", "Mỗi 2 tuần vào Thứ Hai, Thứ Tư và Thứ Sáu, 6 lần")]
    [InlineData("FREQ=MONTHLY;COUNT=1", "Every month on day 12, once", "Mỗi tháng vào ngày 12, một lần")]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=-1", "Every month on the last day", "Mỗi tháng vào ngày cuối cùng")]
    [InlineData("FREQ=MONTHLY;BYDAY=2TU,-1FR", "Every month on the second Tuesday and the last Friday", "Mỗi tháng vào Thứ Ba lần thứ 2 và Thứ Sáu cuối cùng")]
    [InlineData("FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1", "Every month on the last weekday", "Mỗi tháng vào ngày làm việc cuối cùng")]
    [InlineData("FREQ=YEARLY", "Every year on January 12", "Mỗi năm vào 12 tháng 1")]
    [InlineData("FREQ=YEARLY;INTERVAL=2;BYDAY=2TU;BYMONTH=3", "Every 2 years on the second Tuesday of March", "Mỗi 2 năm vào Thứ Ba lần thứ 2 của tháng 3")]
    // Until the end of 30 June in New York, which is 1 July in UTC.
    [InlineData("FREQ=DAILY;UNTIL=20270701T035900Z", "Every day, until Wednesday, June 30, 2027", "Mỗi ngày, đến Thứ Tư, 30 tháng 6, 2027")]
    public void A_rule_is_said_in_words_in_the_invitation(string rule, string english, string vietnamese)
    {
        // Tuesday 12 January 2027, 21:00 in New York: already the 13th in UTC.
        string Say(string language) => RecurrenceText.Of(rule, new DateTimeOffset(2027, 1, 13, 2, 0, 0, TimeSpan.Zero), TimeZoneInfo.FindSystemTimeZoneById("America/New_York"),
            CultureInfo.GetCultureInfo(language));
        Say("en").Should().Be(english);
        Say("vi").ToLowerInvariant().Should().Be(vietnamese.ToLowerInvariant());
    }
}
