using BlueChat.Media;

namespace BlueChat.Media.Tests;

/// <summary>
/// Receivers of one call behind one bottleneck, each with the node's own estimator, controller and allocator: a FIFO
/// drained at the link rate with a drop-tail buffer, 20 ms of path, feedback every 100 ms as browsers send it. In a call of
/// N people each receiver watches the others (up to two tiles); cameras have three simulcast layers. A tile that comes on
/// or goes up asks its sender for a key frame on that layer, and that key frame reaches everyone watching the layer (as an
/// SFU forwards it), as fast as the node forwards it.
/// </summary>
public sealed class DownlinkSimulationTests
{
    private const int StepUs = 5_000;

    private sealed record Sim
    {
        public int People { get; init; } = 2;
        public long CapacityBps { get; init; } = 10_000_000;
        public int Seconds { get; init; } = 30;
        public double BufferSeconds { get; init; } = 1.0;
        public Func<int, long>? CapacityAt { get; init; }
        public long AudioBps { get; init; } = 80_000;
        public long[] Layers { get; init; } = [150_000, 500_000, 1_200_000];
        public double KeyFrameSeconds { get; init; } = 0.3;

        /// <summary>The browser reads its socket in batches: arrival times land on this grid (µs; 0 = exact).</summary>
        public long ReceiveBatchUs { get; init; }

        /// <summary>Random extra delay per packet, uniform in [0, this) µs, as netem "delay 150ms 20ms" adds (and reorders).</summary>
        public long JitterUs { get; init; }
    }

    private sealed class ManualClock : TimeProvider
    {
        public long Ticks { get; set; } = TimeSpan.TicksPerSecond;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Ticks;
    }

    private sealed class Receiver(int index, Sim sim)
    {
        public int Index { get; } = index;
        public DownstreamBwe Bwe { get; } = new();
        public int[] Senders { get; init; } = [];
        public int[] Allocation { get; set; } = [];
        public ushort Seq { get; set; }
        public double Credit { get; set; }
        public double KeyFrameBytes { get; set; }
        public double PendingVideo { get; set; }
        public (long TargetBps, int Left, double Credit) Probe { get; set; }
        public int Cluster { get; set; } = -1;
        public List<(ushort Seq, long SentUs, long ArrivalUs)> Pending { get; } = [];

        public long VideoRate() => Allocation.Sum(l => l >= 0 ? sim.Layers[l] : 0);
    }

    private sealed record Result(List<long[]> Estimates, List<int[][]> Allocations, double MeanQueueMs, double Utilisation, long[] Probes, long[] Overuses)
    {
        public double ShownShare(int receiver, int from) =>
            Allocations.Skip(from).Count(a => a[receiver].Any(l => l >= 0)) / (double)Allocations.Skip(from).Count();

        public string Trace(int receiver) => string.Join(" ", Allocations.Select(a => string.Concat(a[receiver].Select(l => l < 0 ? "x" : l.ToString()))))
            + " | " + string.Join(" ", Estimates.Select(e => e[receiver] / 1000));
    }

    private static Result Run(Sim sim)
    {
        var clock = new ManualClock();
        var rx = Enumerable.Range(0, sim.People == 1 ? 1 : sim.People).Select(i =>
        {
            var others = sim.People == 1 ? new[] { 1, 2 } : Enumerable.Range(0, sim.People).Where(s => s != i).Take(2).ToArray();
            return new Receiver(i, sim) { Senders = others, Allocation = others.Select(_ => -1).ToArray() };
        }).ToList();
        // The controller must drive the receiver's own estimator.
        var controllers = rx.ToDictionary(r => r, r => new DownlinkController(r.Bwe, clock));
        long nowUs = 0, linkFreeUs = 0, deliveredBits = 0, queueSamples = 0;
        double queueMsSum = 0;
        var jitter = new Random(7);
        var estimates = new List<long[]>();
        var allocations = new List<int[][]>();

        for (var step = 0; step < sim.Seconds * 1_000_000 / StepUs; step++)
        {
            var capacity = sim.CapacityAt?.Invoke((int)(nowUs / 1_000_000)) ?? sim.CapacityBps;
            var bufferBits = (long)(capacity * sim.BufferSeconds);

            void Send(Receiver r, int size, int cluster)
            {
                var queuedBits = Math.Max(0, linkFreeUs - nowUs) * capacity / 1_000_000;
                r.Bwe.Sent(r.Seq, nowUs, size, cluster);
                long arrival = -1;
                if (queuedBits + size * 8 <= bufferBits)
                {
                    linkFreeUs = Math.Max(nowUs, linkFreeUs) + size * 8L * 1_000_000 / capacity;
                    arrival = linkFreeUs + 20_000 + (sim.JitterUs > 0 ? jitter.NextInt64(sim.JitterUs) : 0);
                    if (sim.ReceiveBatchUs > 0)
                    {
                        arrival = (arrival / sim.ReceiveBatchUs + 1) * sim.ReceiveBatchUs;
                    }

                    deliveredBits += size * 8;
                }

                r.Pending.Add((r.Seq, nowUs, arrival));
                r.Seq++;
            }

            foreach (var r in rx)
            {
                // Audio: 200-byte packets, never paced.
                r.Credit += sim.AudioBps * StepUs / 8.0 / 1_000_000;
                while (r.Credit >= 200)
                {
                    Send(r, 200, -1);
                    r.Credit -= 200;
                }

                // Video: the steady stream plus key frames (all at once from the senders), in 1200-byte packets.
                r.PendingVideo += r.VideoRate() * StepUs / 8.0 / 1_000_000 + r.KeyFrameBytes;
                r.KeyFrameBytes = 0;
                while (r.PendingVideo >= 1200)
                {
                    Send(r, 1200, -1);
                    r.PendingVideo -= 1200;
                }

                // A probe: RTX copies paced at its target rate on top of the media, as the node sends them.
                if (r.Probe.Left > 0)
                {
                    var credit = r.Probe.Credit + r.Probe.TargetBps * StepUs / 8.0 / 1_000_000;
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
                var keyFrames = new HashSet<(int Sender, int Layer)>();
                foreach (var r in rx)
                {
                    var due = r.Pending.Where(p => p.SentUs <= nowUs - 30_000 && (p.ArrivalUs < 0 || p.ArrivalUs <= nowUs)).ToList();
                    r.Bwe.OnFeedback(due.Select(p => (p.Seq, p.ArrivalUs)).ToArray(), nowUs);
                    r.Pending.RemoveAll(p => due.Contains(p));
                    // Until a stream is measured (its first second) the node prices its layers at the nominal rates.
                    var rates = nowUs < 1_000_000 ? Room.NominalLayerRates.Take(sim.Layers.Length).ToArray() : sim.Layers;
                    var tiles = r.Senders.Select((_, t) => new TileDemand(false, t == 0, 2, rates)).ToList();
                    var controller = controllers[r];
                    if (controller.Allocate(tiles, sim.AudioBps) is { } layers)
                    {
                        for (var t = 0; t < layers.Length; t++)
                        {
                            if (layers[t] >= 0 && layers[t] != r.Allocation[t])
                            {
                                keyFrames.Add((r.Senders[t], layers[t]));
                            }
                        }

                        r.Allocation = layers;
                    }

                    if (r.Probe.Left == 0 && controller.ProbeTarget() is var target and > 0)
                    {
                        r.Cluster = r.Bwe.StartProbe(15, nowUs);
                        r.Probe = (target, 15, 0);
                    }
                }

                // Each requested key frame reaches every receiver on that sender's layer.
                foreach (var (sender, layer) in keyFrames)
                {
                    foreach (var r in rx)
                    {
                        for (var t = 0; t < r.Senders.Length; t++)
                        {
                            if (r.Senders[t] == sender && r.Allocation[t] == layer)
                            {
                                r.KeyFrameBytes += sim.Layers[layer] * sim.KeyFrameSeconds / 8;
                            }
                        }
                    }
                }
            }

            if (step % (1_000_000 / StepUs) == 0)
            {
                estimates.Add(rx.Select(r => r.Bwe.Estimate).ToArray());
                allocations.Add(rx.Select(r => r.Allocation.ToArray()).ToArray());
            }
        }

        return new Result(estimates, allocations, queueMsSum / queueSamples, deliveredBits / (double)sim.Seconds / sim.CapacityBps,
            rx.Select(r => (long)r.Bwe.ProbesRaised).ToArray(), rx.Select(r => (long)r.Bwe.Overuses).ToArray());
    }

    [Fact]
    public void One_receiver_on_a_wide_link_climbs_to_full_size_tiles_by_probing()
    {
        var result = Run(new Sim { People = 1, CapacityBps = 20_000_000, Seconds = 20 });
        result.Allocations[^1][0].Should().Equal(new[] { 2, 2 }, result.Trace(0));
        result.Probes[0].Should().BeGreaterThan(0);
        result.Allocations.Skip(10).Should().AllSatisfy(a => a[0].Should().Equal(new[] { 2, 2 }), "no falling back once there");
    }

    [Fact]
    public void Three_people_sharing_a_one_megabit_downlink_each_keep_video_and_the_queue_stays_short()
    {
        var result = Run(new Sim { People = 3, CapacityBps = 1_000_000, Seconds = 60 });
        foreach (var receiver in Enumerable.Range(0, 3))
        {
            result.ShownShare(receiver, 20).Should().BeGreaterThan(0.8, result.Trace(receiver));
        }

        result.MeanQueueMs.Should().BeLessThan(400, "the estimators keep the shared queue short");
        result.Utilisation.Should().BeGreaterThan(0.5);
    }

    [Fact]
    public void When_the_link_narrows_mid_call_tiles_step_down_and_come_back_when_it_widens()
    {
        var result = Run(new Sim { People = 1, CapacityBps = 5_000_000, Seconds = 70, CapacityAt = second => second is >= 20 and < 45 ? 600_000 : 5_000_000 });
        result.Allocations[18][0].Should().Equal(new[] { 2, 2 }, result.Trace(0));
        result.Allocations.Skip(30).Take(14).Should().AllSatisfy(a => a[0].Sum().Should().BeLessThanOrEqualTo(1), "600 kbps holds a small and a paused or two small tiles");
        result.Allocations[^1][0].Should().Equal(new[] { 2, 2 }, "the link is wide again");
    }

    /// <summary>
    /// The lab's call (docs/00 D35): three people with browser audio (~110 kbps a speaker with RED), 720p cameras, a deep netem
    /// queue, key frames shared by everyone on a layer — on 1.5 Mbit, where audio and one small tile each fit (1 Mbit cannot
    /// carry 3 × (220 k + 200 k) at all).
    /// </summary>
    [Fact]
    public void Lab_like_shared_downlink_keeps_a_tile_for_everyone()
    {
        Sim lab = new()
        {
            People = 3, CapacityBps = 1_500_000, Seconds = 60, BufferSeconds = 5, AudioBps = 220_000,
            Layers = [200_000, 600_000, 1_500_000], KeyFrameSeconds = 0.5,
        };
        var result = Run(lab);
        foreach (var receiver in Enumerable.Range(0, 3))
        {
            result.ShownShare(receiver, 20).Should().BeGreaterThan(0.8, result.Trace(receiver));
        }

        result.MeanQueueMs.Should().BeLessThan(500);

    }

    [Fact]
    public void Batched_receive_times_do_not_read_as_congestion()
    {
        // One person on a wide link: nothing queues, but the browser stamps arrivals on a 10 ms grid.
        var result = Run(new Sim { People = 1, CapacityBps = 20_000_000, Seconds = 30, ReceiveBatchUs = 10_000 });
        result.Overuses[0].Should().BeLessThan(5, result.Trace(0));
        result.Allocations[^1][0].Should().Equal(new[] { 2, 2 }, result.Trace(0));
    }

    [Fact]
    public void A_call_starting_on_a_wide_link_does_not_hold_a_tile_paused()
    {
        // Two cameras without simulcast (~400 kbps each) against a 500 kbps start estimate: the second tile may not fit for
        // a moment, but the early probe finds the link and the start-up guess must not hold it down for seconds.
        var result = Run(new Sim { People = 1, CapacityBps = 20_000_000, Seconds = 15, Layers = [400_000] });
        result.Allocations.Skip(2).Should().AllSatisfy(a => a[0].Should().NotContain(-1), result.Trace(0));
    }

    [Fact]
    public void Random_delay_jitter_on_a_wide_link_is_not_congestion()
    {
        // netem "delay 150ms 20ms" on a link with room for everything: the delay varies by 40 ms packet to packet (and
        // reorders), but no queue builds. Nine people's worth of tiles must stay on.
        var result = Run(new Sim { People = 3, CapacityBps = 50_000_000, Seconds = 40, JitterUs = 40_000, Layers = [300_000] });
        foreach (var receiver in Enumerable.Range(0, 3))
        {
            result.Allocations.Skip(10).Should().AllSatisfy(a => a[receiver].Should().NotContain(-1), result.Trace(receiver));
        }
    }

    [Fact]
    public void Probes_on_a_jittery_wide_link_still_find_room_for_full_size_tiles()
    {
        var result = Run(new Sim { People = 1, CapacityBps = 20_000_000, Seconds = 25, JitterUs = 40_000 });
        result.Allocations[^1][0].Should().Equal(new[] { 2, 2 }, result.Trace(0));
        result.Allocations.Skip(12).Should().AllSatisfy(a => a[0].Should().NotContain(-1), result.Trace(0));
    }
}
