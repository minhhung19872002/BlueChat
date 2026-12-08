namespace BlueChat.Media.Tests;

public sealed class ReceiveStatsTests
{
    private const long Hz = 1000; // ticks per second in these tests (milliseconds)

    [Fact]
    public void Reports_count_loss_per_interval_and_in_total_like_rfc3550()
    {
        var stats = new ReceiveStats(0xAA, 48_000);
        // 100 packets every 20 ms, every 10th lost.
        for (ushort i = 0; i < 100; i++)
        {
            if (i % 10 != 5)
            {
                stats.Record(i, (uint)(i * 960), i * 20, Hz);
            }
        }

        var first = stats.Report(2000, Hz);
        first.ExtendedHighestSequence.Should().Be(99u);
        first.CumulativeLost.Should().Be(10);
        first.FractionLost.Should().Be((byte)(10 * 256 / 100));
        first.Jitter.Should().Be(0u, "packets arrived exactly on time");

        // Next interval: nothing lost.
        for (ushort i = 100; i < 150; i++)
        {
            stats.Record(i, (uint)(i * 960), i * 20, Hz);
        }

        var second = stats.Report(3000, Hz);
        second.FractionLost.Should().Be(0);
        second.CumulativeLost.Should().Be(10);
    }

    [Fact]
    public void Jitter_stays_right_on_a_host_up_for_a_month_with_a_nanosecond_clock()
    {
        // BUG-065: arrival ticks × 90 000 overflowed a long after ~28 h of uptime on Linux (Stopwatch = 1 GHz).
        const long nanoseconds = 1_000_000_000;
        var start = 30L * 86_400 * nanoseconds;
        var stats = new ReceiveStats(0xCC, 90_000);
        for (ushort i = 0; i < 50; i++)
        {
            stats.Record(i, (uint)(i * 3000), start + i * 33_333_333L, nanoseconds);
        }

        stats.Report(start + 2 * nanoseconds, nanoseconds).Jitter.Should().BeLessThan(2u, "frames every 1/30 s on time");
        TimeMath.Scale(start, 1_000_000, nanoseconds).Should().Be(30L * 86_400 * 1_000_000);
    }

    [Fact]
    public void The_sequence_wraps_and_the_last_sender_report_is_echoed_with_its_delay()
    {
        var stats = new ReceiveStats(0xBB, 90_000);
        stats.Record(65534, 0, 0, Hz);
        stats.Record(65535, 3000, 33, Hz);
        stats.Record(0, 6000, 66, Hz);
        stats.SenderReport(0x12345678, 100);
        var report = stats.Report(600, Hz);
        report.ExtendedHighestSequence.Should().Be(65536u, "cycle count in the high bits (RFC 3550 §6.4.1)");
        report.CumulativeLost.Should().Be(0);
        report.LastSenderReport.Should().Be(0x12345678u);
        report.DelaySinceLastSenderReport.Should().Be(500u * 65536 / 1000, "half a second in 1/65536 s");
    }

    [Fact]
    public void Gaps_are_asked_for_at_once_then_retried_and_forgotten_when_filled_or_too_old()
    {
        var nacks = new NackGenerator();
        Span<ushort> due = stackalloc ushort[64];
        nacks.Arrived(10, 0);
        nacks.Arrived(14, 5); // 11, 12, 13 missing
        nacks.Due(5, Hz, due).Should().Be(3);
        due[..3].ToArray().Should().Equal(11, 12, 13);
        nacks.Due(20, Hz, due).Should().Be(0, "not again before 60 ms");

        nacks.Arrived(12, 30); // a retransmission arrives
        var n = nacks.Due(70, Hz, due);
        due[..n].ToArray().Should().Equal(11, 13);
        nacks.Due(140, Hz, due).Should().Be(2);
        nacks.Due(210, Hz, due).Should().Be(0, "three tries each");
        nacks.Missing.Should().Be(0);

        nacks.Arrived(20, 300); // 15..19 missing
        nacks.Due(2000, Hz, due).Should().Be(0, "older than a second: a key frame request takes over");
    }

    [Fact]
    public void Only_a_packet_that_fills_a_gap_or_moves_on_is_new_and_a_copy_of_one_already_here_is_not()
    {
        // BUG-140: a sender's RTX of a packet the node already has (Chrome probes its bandwidth with such copies) was forwarded
        // again, so every receiver got the same sequence number twice and its SRTP refused the second as a replay.
        var nacks = new NackGenerator();
        nacks.Arrived(10, 0).Should().BeTrue("the first packet");
        nacks.Arrived(11, 0).Should().BeTrue();
        nacks.Arrived(11, 0).Should().BeFalse("the same packet twice");
        nacks.Arrived(14, 0).Should().BeTrue("a jump forward; 12 and 13 missing");
        nacks.Repaired(12).Should().BeTrue("a retransmission filling the gap");
        nacks.Repaired(12).Should().BeFalse("filled already");
        nacks.Repaired(11).Should().BeFalse("never missing: a probe copy");
        nacks.Arrived(13, 0).Should().BeTrue("late, but still missing");
        nacks.Arrived(13, 0).Should().BeFalse();
    }
}
