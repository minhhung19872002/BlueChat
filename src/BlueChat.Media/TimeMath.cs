namespace BlueChat.Media;

/// <summary>
/// Clock arithmetic that does not overflow on long-running hosts: Stopwatch ticks are nanoseconds on Linux, so a
/// timestamp times a clock rate (or a million) passes <see cref="long.MaxValue"/> after hours of uptime (BUG-065).
/// </summary>
public static class TimeMath
{
    /// <summary><paramref name="value"/> × <paramref name="multiplier"/> / <paramref name="divisor"/>, computed in 128 bits.</summary>
    public static long Scale(long value, long multiplier, long divisor) => (long)((Int128)value * multiplier / divisor);

    /// <summary>The clock's current timestamp in microseconds.</summary>
    public static long Microseconds(TimeProvider clock) => Scale(clock.GetTimestamp(), 1_000_000, clock.TimestampFrequency);
}
