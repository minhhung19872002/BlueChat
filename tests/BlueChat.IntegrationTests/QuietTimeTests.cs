using BlueChat.Infrastructure.Push;

namespace BlueChat.IntegrationTests;

/// <summary>Quiet time windows (T-095): daily hours, across midnight, whole days, in the person's time zone.</summary>
public sealed class QuietTimeTests
{
    private static readonly DateTimeOffset Monday2300Utc = new(2026, 11, 30, 23, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("""{"quietHours":{"enabled":true,"start":"22:00","end":"07:00","days":[]}}""", 23, true)]
    [InlineData("""{"quietHours":{"enabled":true,"start":"22:00","end":"07:00","days":[]}}""", 6, true)]
    [InlineData("""{"quietHours":{"enabled":true,"start":"22:00","end":"07:00","days":[]}}""", 12, false)]
    [InlineData("""{"quietHours":{"enabled":true,"start":"09:00","end":"17:00","days":[]}}""", 17, false)]
    [InlineData("""{"quietHours":{"enabled":false,"start":"00:00","end":"23:59","days":[]}}""", 12, false)]
    [InlineData("""{"quietHours":{"enabled":true,"start":"10:00","end":"10:00","days":[1]}}""", 12, true)]
    [InlineData("""{}""", 12, false)]
    public void A_window_holds_or_lets_through(string settings, int hourUtc, bool quiet) =>
        QuietTime.IsQuiet(settings, new DateTimeOffset(2026, 11, 30, hourUtc, 0, 0, TimeSpan.Zero)).Should().Be(quiet);

    [Fact]
    public void Hours_and_days_are_the_persons_local_ones()
    {
        // 23:00 UTC on Monday is 06:00 on Tuesday in Hồ Chí Minh City.
        QuietTime.IsQuiet("""{"timeZone":"Asia/Ho_Chi_Minh","quietHours":{"enabled":true,"start":"22:00","end":"05:00","days":[]}}""", Monday2300Utc).Should().BeFalse();
        QuietTime.IsQuiet("""{"timeZone":"Asia/Ho_Chi_Minh","quietHours":{"enabled":true,"start":"10:00","end":"10:00","days":[2]}}""", Monday2300Utc).Should().BeTrue();
    }
}
