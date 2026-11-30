using BlueChat.Media;

namespace BlueChat.Media.Tests;

/// <summary>
/// The estimator against a simulated bottleneck: a queue drained at <c>capacity</c> bps after a fixed 20 ms path; the node
/// sends at its current estimate in 1200-byte packets and gets feedback every 100 ms, as browsers send it.
/// </summary>
public sealed class DownstreamBweTests
{
    private sealed class Link(long capacityBps, double loss = 0, int seed = 1)
    {
        private readonly Random _random = new(seed);
        private long _queueFreeUs;

        public long CapacityBps { get; set; } = capacityBps;

        /// <summary>Arrival time (µs) of a packet sent at <paramref name="sentUs"/>, or −1 when lost.</summary>
        public long Arrive(long sentUs, int size)
        {
            if (_random.NextDouble() < loss)
            {
                return -1;
            }

            var start = Math.Max(sentUs + 20_000, _queueFreeUs);
            _queueFreeUs = start + size * 8L * 1_000_000 / CapacityBps;
            return _queueFreeUs;
        }
    }

    private ushort _seq;
    private long _now;

    /// <summary>Runs <paramref name="seconds"/> of sending at the estimate; returns the estimates seen each second.</summary>
    private List<long> Run(DownstreamBwe bwe, Link link, int seconds)
    {
        var perSecond = new List<long>();
        for (var tick = 0; tick < seconds * 10; tick++)
        {
            var reports = new List<(ushort, long)>();
            var bytes = bwe.Estimate / 8 / 10;
            var packets = Math.Max(1, (int)(bytes / 1200));
            for (var i = 0; i < packets; i++)
            {
                var sent = _now + i * 100_000L / packets;
                bwe.Sent(_seq, sent, 1200);
                reports.Add((_seq, link.Arrive(sent, 1200)));
                _seq++;
            }

            _now += 100_000;
            bwe.OnFeedback(reports.ToArray(), _now);
            if (tick % 10 == 9)
            {
                perSecond.Add(bwe.Estimate);
            }
        }

        return perSecond;
    }

    [Fact]
    public void Starting_above_a_link_it_backs_off_to_about_the_link_and_stays_there()
    {
        var bwe = new DownstreamBwe(startBitrate: 3_000_000);
        var seen = Run(bwe, new Link(1_000_000), 40);
        bwe.Decreases.Should().BeGreaterThan(0, "the queue grew: overuse");
        seen.Skip(20).Should().AllSatisfy(e => e.Should().BeInRange(500_000, 1_300_000), "it settles around the 1 Mbps link");
    }

    [Fact]
    public void On_a_wide_link_it_grows_from_its_start()
    {
        var bwe = new DownstreamBwe(startBitrate: 800_000);
        var seen = Run(bwe, new Link(10_000_000), 20);
        seen[^1].Should().BeGreaterThan(2_000_000, "8 % a second for 20 s with no queue");
        bwe.Decreases.Should().Be(0);
    }

    [Fact]
    public void When_the_link_narrows_the_estimate_follows_it_down()
    {
        var bwe = new DownstreamBwe(startBitrate: 2_000_000);
        var link = new Link(3_000_000);
        Run(bwe, link, 10);
        link.CapacityBps = 600_000;
        var seen = Run(bwe, link, 20);
        seen.Skip(10).Should().AllSatisfy(e => e.Should().BeLessThan(900_000));
    }

    [Fact]
    public void Random_loss_lowers_the_loss_part_but_never_below_what_gets_through()
    {
        var bwe = new DownstreamBwe(startBitrate: 1_000_000);
        Run(bwe, new Link(50_000_000, loss: 0.2), 15);
        bwe.LossBitrate.Should().BeLessThan(DownstreamBwe.MaxBitrate, "20 % lost");
        bwe.LossBitrate.Should().BeGreaterThanOrEqualTo((long)(0.9 * bwe.AckedBitrate) - 1);
        bwe.Estimate.Should().BeGreaterThan(300_000, "random loss alone does not collapse the estimate");
    }

    [Fact]
    public void A_probe_raises_the_estimate_to_what_the_link_carries_and_no_further()
    {
        foreach (var (capacity, low, high) in new[] { (5_000_000L, 2_500_000L, 3_200_000L), (2_000_000L, 1_500_000L, 2_100_000L) })
        {
            var bwe = new DownstreamBwe(startBitrate: 1_000_000);
            var link = new Link(capacity);
            Run(bwe, link, 2);
            // 20 packets at 3 Mbps: one every 3.2 ms.
            var cluster = bwe.StartProbe(20, _now);
            var reports = new List<(ushort, long)>();
            for (var i = 0; i < 20; i++)
            {
                var sent = _now + i * 3_200;
                bwe.Sent(_seq, sent, 1200, cluster);
                reports.Add((_seq, link.Arrive(sent, 1200)));
                _seq++;
            }

            _now += 100_000;
            bwe.OnFeedback(reports.ToArray(), _now);
            bwe.ProbesRaised.Should().Be(1);
            bwe.DelayBitrate.Should().BeInRange(low, high, $"a {capacity / 1_000_000} Mbps link probed at 3 Mbps");
        }
    }

    [Fact]
    public void Feedback_for_unknown_or_already_reported_packets_changes_nothing()
    {
        var bwe = new DownstreamBwe();
        bwe.OnFeedback(new (ushort, long)[] { (7, 1000), (8, -1) }, 100_000);
        bwe.AckedBitrate.Should().Be(0);
        bwe.Sent(1, 0, 1200);
        bwe.OnFeedback(new (ushort, long)[] { (1, 20_000) }, 100_000);
        var acked = bwe.AckedBitrate;
        bwe.OnFeedback(new (ushort, long)[] { (1, 20_000) }, 200_000);
        bwe.AckedBitrate.Should().Be(acked);
    }
}
