using BlueChat.Media;

namespace BlueChat.Media.Tests;

/// <summary>
/// Receivers of one call behind one bottleneck, each with the node's own estimator, controller and allocator: a FIFO
/// drained at the link rate with a drop-tail buffer, 20 ms of path, feedback every 100 ms as browsers send it. Each watches
/// two tiles whose camera has three simulcast layers; the node sends what the allocation gives plus audio, and probes
/// (RTX copies paced over ~100 ms) when the controller asks.
/// </summary>
public sealed class DownlinkSimulationTests
{
    private static readonly long[] Layers = [150_000, 500_000, 1_200_000];
    private const long Audio = 80_000;
    private const int StepUs = 5_000;

    private sealed class ManualClock : TimeProvider
    {
        public long Ticks { get; set; } = TimeSpan.TicksPerSecond;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Ticks;
    }

    private sealed class Receiver(TimeProvider clock)
    {
        public DownstreamBwe Bwe { get; } = new();
        public DownlinkController Controller { get; private set; } = null!;
        public int[] Allocation { get; set; } = [-1, -1];
        public ushort Seq { get; set; }
        public double Credit { get; set; }
        public (long TargetBps, int Left, double Credit) Probe { get; set; }
        public int Cluster { get; set; } = -1;
        public List<(ushort Seq, long SentUs, long ArrivalUs)> Pending { get; } = [];
        public List<long> SentBits { get; } = [];

        /// <summary>Bytes of key frames still to go out: a tile that comes on or goes up a layer starts with one.</summary>
        public double KeyFrameBytes { get; set; }

        public Receiver Start()
        {
            Controller = new DownlinkController(Bwe, clock);
            return this;
        }

        public long MediaRate() => Audio + Allocation.Sum(l => l >= 0 ? Layers[l] : 0);
    }

    private sealed record Result(List<long[]> Estimates, List<int[][]> Allocations, double MeanQueueMs, double Utilisation, long[] Probes);

    private static Result Run(int receivers, long capacityBps, int seconds, double bufferSeconds = 1.0, Func<int, long>? capacityAt = null)
    {
        var clock = new ManualClock();
        var rx = Enumerable.Range(0, receivers).Select(_ => new Receiver(clock).Start()).ToList();
        long nowUs = 0, linkFreeUs = 0, deliveredBits = 0, queueSamples = 0;
        double queueMsSum = 0;
        var estimates = new List<long[]>();
        var allocations = new List<int[][]>();
        TileDemand Tile(bool speaker) => new(false, speaker, 2, Layers);

        for (var step = 0; step < seconds * 1_000_000 / StepUs; step++)
        {
            var capacity = capacityAt?.Invoke((int)(nowUs / 1_000_000)) ?? capacityBps;
            var bufferBits = (long)(capacity * bufferSeconds);

            void Send(Receiver r, int size, int cluster)
            {
                var queuedBits = Math.Max(0, linkFreeUs - nowUs) * capacity / 1_000_000;
                r.Bwe.Sent(r.Seq, nowUs, size, cluster);
                long arrival = -1;
                if (queuedBits + size * 8 <= bufferBits)
                {
                    linkFreeUs = Math.Max(nowUs, linkFreeUs) + size * 8L * 1_000_000 / capacity;
                    arrival = linkFreeUs + 20_000;
                    deliveredBits += size * 8;
                }

                r.Pending.Add((r.Seq, nowUs, arrival));
                r.Seq++;
            }

            foreach (var r in rx)
            {
                // Media, paced evenly in 1200-byte packets; a key frame goes out as fast as the node forwards it (a burst).
                if (r.KeyFrameBytes > 0)
                {
                    var burst = Math.Min(r.KeyFrameBytes, 12_000);
                    r.Credit += burst;
                    r.KeyFrameBytes -= burst;
                }

                r.Credit += r.MediaRate() * StepUs / 8.0 / 1_000_000;
                while (r.Credit >= 1200)
                {
                    Send(r, 1200, -1);
                    r.Credit -= 1200;
                }

                // A probe: RTX copies paced at its target rate on top of the media, as the node sends them.
                if (r.Probe.Left > 0)
                {
                    var extra = r.Probe.TargetBps;
                    var credit = r.Probe.Credit + extra * StepUs / 8.0 / 1_000_000;
                    var left = r.Probe.Left;
                    while (credit >= 1200 && left > 0)
                    {
                        Send(r, 1200, r.Cluster);
                        credit -= 1200;
                        left--;
                    }

                    r.Probe = (r.Probe.TargetBps, left, credit);
                }
            }

            queueMsSum += Math.Max(0, linkFreeUs - nowUs) / 1000.0;
            queueSamples++;
            nowUs += StepUs;
            clock.Ticks += StepUs * 10;

            if (step % (100_000 / StepUs) == 0)
            {
                foreach (var r in rx)
                {
                    // Feedback for what was sent up to 30 ms ago: arrived by now, or lost.
                    var due = r.Pending.Where(p => p.SentUs <= nowUs - 30_000 && (p.ArrivalUs < 0 || p.ArrivalUs <= nowUs)).ToList();
                    r.Bwe.OnFeedback(due.Select(p => (p.Seq, p.ArrivalUs)).ToArray(), nowUs);
                    r.Pending.RemoveAll(p => due.Contains(p));
                    if (r.Controller.Allocate([Tile(true), Tile(false)], Audio) is { } layers)
                    {
                        for (var t = 0; t < layers.Length; t++)
                        {
                            if (layers[t] > r.Allocation[t] || (layers[t] >= 0 && r.Allocation[t] < 0))
                            {
                                r.KeyFrameBytes += Layers[layers[t]] * 0.3 / 8; // a key frame: about 0.3 s of that layer at once
                            }
                        }

                        r.Allocation = layers;
                    }

                    if (r.Probe.Left == 0 && r.Controller.ProbeTarget() is var target and > 0)
                    {
                        r.Cluster = r.Bwe.StartProbe(15, nowUs);
                        r.Probe = (target, 15, 0);
                    }
                }
            }

            if (step % (1_000_000 / StepUs) == 0)
            {
                estimates.Add(rx.Select(r => r.Bwe.Estimate).ToArray());
                allocations.Add(rx.Select(r => r.Allocation.ToArray()).ToArray());
            }
        }

        return new Result(estimates, allocations, queueMsSum / queueSamples, deliveredBits / (double)seconds / capacityBps,
            rx.Select(r => (long)r.Bwe.ProbesRaised).ToArray());
    }

    [Fact]
    public void One_receiver_on_a_wide_link_climbs_to_full_size_tiles_by_probing()
    {
        var result = Run(1, 20_000_000, 20);
        result.Allocations[^1][0].Should().Equal(new[] { 2, 2 }, string.Join(" ", result.Estimates.Select(e => e[0] / 1000)));
        result.Probes[0].Should().BeGreaterThan(0);
        result.Allocations.Skip(10).Should().AllSatisfy(a => a[0].Should().Equal(new[] { 2, 2 }, string.Join(" ", result.Estimates.Select(e => e[0] / 1000))), "no falling back once there");
    }

    [Fact]
    public void Three_receivers_sharing_a_one_megabit_link_each_keep_video_and_the_queue_stays_short()
    {
        var result = Run(3, 1_000_000, 60);
        var late = result.Allocations.Skip(20).ToList();
        foreach (var receiver in Enumerable.Range(0, 3))
        {
            late.Count(a => a[receiver].Any(l => l >= 0)).Should().BeGreaterThan(late.Count * 8 / 10,
                $"receiver {receiver} sees at least one tile most of the time");
        }

        result.MeanQueueMs.Should().BeLessThan(400, "the estimators keep the shared queue short");
        result.Utilisation.Should().BeGreaterThan(0.5);
    }

    [Fact]
    public void When_the_link_narrows_mid_call_tiles_step_down_and_come_back_when_it_widens()
    {
        var result = Run(1, 5_000_000, 70, capacityAt: second => second is >= 20 and < 45 ? 600_000 : 5_000_000);
        result.Allocations[18][0].Should().Equal(new[] { 2, 2 }, string.Join(" ", result.Allocations.Select(a => string.Join("", a[0].Select(l => l < 0 ? "x" : l.ToString())))) + " | " + string.Join(" ", result.Estimates.Select(e => e[0] / 1000)));
        result.Allocations.Skip(30).Take(14).Should().AllSatisfy(a => a[0].Sum().Should().BeLessThanOrEqualTo(1), "600 kbps holds a small and a paused or two small tiles");
        result.Allocations[^1][0].Should().Equal(new[] { 2, 2 }, "the link is wide again");
    }
}
