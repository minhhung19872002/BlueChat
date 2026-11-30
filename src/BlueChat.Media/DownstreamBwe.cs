namespace BlueChat.Media;

/// <summary>A packet the node sent a receiver, by its transport-wide sequence number.</summary>
public readonly record struct SentPacket(long SentMicroseconds, int Size, int ProbeCluster);

/// <summary>
/// Downstream bandwidth estimation for one receiver (spec §6.5, docs/00 D35) from the transport-cc feedback their browser
/// sends about what the node sends them: Google Congestion Control (draft-ietf-rmcat-gcc-02) with
/// <list type="bullet">
/// <item>a delay-based part — packet groups (§5.2), a trendline of the queuing delay over the last 20 groups, an overuse
/// detector with an adaptive threshold (§5.4) and an AIMD rate controller (§5.5);</item>
/// <item>a loss-based part (§6): more than 10 % lost lowers the rate, never below what actually got through;</item>
/// <item>probing: a short burst well above the estimate shows whether the link carries more (padding by RTX).</item>
/// </list>
/// The estimate is the lower of the two parts. Thread-safe: sends and feedback arrive on different threads.
/// </summary>
public sealed class DownstreamBwe
{
    /// <summary>Where a receiver starts (as browsers do, low), probing up from the first second.</summary>
    public const long StartBitrate = 500_000;
    public const long MinBitrate = 100_000;
    public const long MaxBitrate = 20_000_000;

    private const int HistorySize = 1 << 13;
    private const double BurstMs = 5;
    private const int TrendWindow = 20;
    private const double TrendGain = 4.0;
    private const int TrendMinDeltas = 60;
    private const double Smoothing = 0.9;
    private const double OveruseTimeMs = 10;
    private const double ThresholdUp = 0.0087;
    private const double ThresholdDown = 0.039;
    private const double ResponseTimeMs = 200; // round trip (unknown here: ~100 ms) plus the 100 ms the detector needs
    private const long AckedWindowUs = 500_000;

    private readonly object _sync = new();
    private readonly (ushort Seq, SentPacket Packet, bool Used)[] _history = new (ushort, SentPacket, bool)[HistorySize];

    // Packet groups (§5.2): the current one and the last complete one, by last send and last arrival (µs).
    private (long FirstSend, long LastSend, long LastArrival, bool Open) _group;
    private (long LastSend, long LastArrival, bool Valid) _previous;

    // Trendline (§5.3 in the trendline form browsers use) and overuse detector (§5.4).
    private readonly Queue<(double ArrivalMs, double Smoothed)> _trend = new();
    private double _accumulated;
    private double _smoothed;
    private double _firstArrivalMs = -1;
    private int _deltas;
    private double _threshold = 12.5;
    private double _thresholdUpdatedMs = -1;
    private double _overuseMs = -1;
    private int _overuseCount;
    private double _previousSlope;

    // AIMD (§5.5).
    private enum Control { Hold, Increase, Decrease }

    private Control _control = Control.Increase;
    private long _lastChangeUs = -1;
    private double _maxThroughputAvg = -1;
    private double _maxThroughputVar = 0.4;

    // Received bytes by arrival (µs) for the acknowledged bitrate.
    private readonly Queue<(long ArrivalUs, int Size)> _acked = new();
    private long _ackedBytes;

    // Queue check (as LEDBAT and BBR do): the least one-way delay in each 250 ms, over the last 10 s. A real queue lifts the
    // recent minimum above the base; random jitter (zero mean, netem's "delay 150ms 20ms") does not, so an overuse
    // verdict without a queue behind it is noise and does not cut.
    private const long BucketUs = 250_000;
    private const int Buckets = 40;
    private const double QueueMs = 15;
    private const double ProbeQueueMs = 10;
    private readonly List<(long Start, long MinDelay)> _delayBuckets = [];

    // Loss over feedback since the last loss decision.
    private int _lossTotal;
    private int _lossLost;
    private long _lossDecidedUs = -1;
    private double _lastCutLoss = -1;
    private double _inherentLoss;
    private long _highLossUs = -1;

    // Probing.
    private int _nextCluster;
    private readonly Dictionary<int, List<(SentPacket Sent, long ArrivalUs)>> _clusters = [];
    private readonly Dictionary<int, (int Count, long StartUs)> _clusterSent = [];

    public DownstreamBwe(long startBitrate = StartBitrate)
    {
        DelayBitrate = startBitrate;
        LossBitrate = MaxBitrate;
    }

    /// <summary>What the delay-based part allows (bps).</summary>
    public long DelayBitrate { get; private set; }

    /// <summary>What the loss-based part allows (bps).</summary>
    public long LossBitrate { get; private set; }

    /// <summary>The estimate (bps): the lower of the two parts.</summary>
    public long Estimate
    {
        get
        {
            lock (_sync)
            {
                return Math.Clamp(Math.Min(DelayBitrate, LossBitrate), MinBitrate, MaxBitrate);
            }
        }
    }

    /// <summary>
    /// The least a delay-based cut leaves while the link loses under <see cref="FloorLoss"/> of packets (bps): set by the
    /// node to what audio and the most important tile's smallest layer need.
    /// </summary>
    public long Floor { get; set; }

    public const double FloorLoss = 0.05;

    /// <summary>What got through lately (bps, by arrival), 0 before any feedback.</summary>
    public long AckedBitrate { get; private set; }

    /// <summary>The detector's last verdict (for the node status and tests).</summary>
    public BandwidthUsage Usage { get; private set; } = BandwidthUsage.Normal;

    /// <summary>Probes that raised the estimate, and how often overuse lowered it.</summary>
    public int ProbesRaised { get; private set; }

    public int Decreases { get; private set; }

    /// <summary>The share of packets lost lately (smoothed over feedback): how much audio redundancy is worth sending.</summary>
    public double LossFraction { get; private set; }

    /// <summary>Whether the last probe raised the estimate (probes back off while they do not).</summary>
    public bool LastProbeRaised { get; private set; }

    /// <summary>Probes judged so far (raised the estimate or not).</summary>
    public int ProbesJudged { get; private set; }

    /// <summary>
    /// Diagnostics: each packet the feedback resolves (sequence, sent µs, arrival µs or −1, size, probe cluster), and each
    /// detector verdict change. Set by tools that record a call for replay (tools/CallLab); null in a running node.
    /// </summary>
    public Action<ushort, long, long, int, int>? TracePacket { get; set; }

    /// <summary>Diagnostics: each detector step (group delay delta ms, slope, modified trend, threshold, verdict).</summary>
    public Action<double, double, double, double, BandwidthUsage>? TraceDetector { get; set; }

    /// <summary>Overuse verdicts the detector reached (before any cut), for the node status.</summary>
    public int Overuses { get; private set; }

    /// <summary>Notes a packet the node sent (under the session's send lock).</summary>
    public void Sent(ushort sequence, long sentMicroseconds, int size, int probeCluster = -1)
    {
        lock (_sync)
        {
            _history[sequence & (HistorySize - 1)] = (sequence, new SentPacket(sentMicroseconds, size, probeCluster), true);
        }
    }

    /// <summary>Starts a probe cluster: its packets are sent with <see cref="Sent"/> and this id.</summary>
    public int StartProbe(int packets, long nowMicroseconds)
    {
        lock (_sync)
        {
            var id = _nextCluster++;
            _clusterSent[id] = (packets, nowMicroseconds);
            _clusters[id] = [];
            return id;
        }
    }

    /// <summary>
    /// One transport-cc feedback: for each reported sequence number, its arrival time in the receiver's clock (µs), or −1
    /// when it did not arrive. Sequence numbers the node did not send (or forgot) are ignored.
    /// </summary>
    public void OnFeedback(ReadOnlySpan<(ushort Sequence, long ArrivalMicroseconds)> reports, long nowMicroseconds)
    {
        lock (_sync)
        {
            foreach (var (sequence, arrival) in reports)
            {
                var entry = _history[sequence & (HistorySize - 1)];
                if (!entry.Used || entry.Seq != sequence)
                {
                    continue;
                }

                _history[sequence & (HistorySize - 1)].Used = false; // reported once
                TracePacket?.Invoke(sequence, entry.Packet.SentMicroseconds, arrival, entry.Packet.Size, entry.Packet.ProbeCluster);
                _lossTotal++;
                if (arrival < 0)
                {
                    _lossLost++;
                    continue;
                }

                _acked.Enqueue((arrival, entry.Packet.Size));
                _ackedBytes += entry.Packet.Size;
                if (entry.Packet.ProbeCluster >= 0 && _clusters.TryGetValue(entry.Packet.ProbeCluster, out var cluster))
                {
                    cluster.Add((entry.Packet, arrival));
                }

                Group(entry.Packet.SentMicroseconds, arrival);
                NoteDelay(arrival, arrival - entry.Packet.SentMicroseconds);
            }

            UpdateAcked();
            Rate(nowMicroseconds);
            Loss(nowMicroseconds);
            Probes(nowMicroseconds);
        }
    }

    /// <summary>How much the recent least one-way delay stands above the base one (ms): the queue the receiver's link holds (−1: too little history).</summary>
    public double QueueDelayMs
    {
        get
        {
            lock (_sync)
            {
                var queue = QueueDelay();
                return double.IsInfinity(queue) ? -1 : queue; // −1: not enough history yet
            }
        }
    }

    /// <summary>Overuse verdicts the queue check found to be jitter (no cut).</summary>
    public int JitterIgnored { get; private set; }

    private void NoteDelay(long arrivalUs, long delayUs)
    {
        if (_delayBuckets.Count > 0 && arrivalUs - _delayBuckets[^1].Start < BucketUs)
        {
            _delayBuckets[^1] = (_delayBuckets[^1].Start, Math.Min(_delayBuckets[^1].MinDelay, delayUs));
            return;
        }

        _delayBuckets.Add((arrivalUs, delayUs));
        if (_delayBuckets.Count > Buckets)
        {
            _delayBuckets.RemoveAt(0);
        }
    }

    private double QueueDelay()
    {
        if (_delayBuckets.Count < 4)
        {
            return double.PositiveInfinity; // too little history to tell: trust the detector
        }

        var baseDelay = _delayBuckets.Min(b => b.MinDelay);
        var recent = Math.Min(_delayBuckets[^1].MinDelay, _delayBuckets[^2].MinDelay);
        return (recent - baseDelay) / 1000.0;
    }

    // §5.2: packets sent within a burst form one group; a group is complete when the next one starts.
    private void Group(long sentUs, long arrivalUs)
    {
        if (!_group.Open)
        {
            _group = (sentUs, sentUs, arrivalUs, true);
            return;
        }

        if (sentUs < _group.FirstSend)
        {
            return; // reordered from an earlier group
        }

        if ((sentUs - _group.FirstSend) / 1000.0 <= BurstMs)
        {
            _group = (_group.FirstSend, Math.Max(_group.LastSend, sentUs), Math.Max(_group.LastArrival, arrivalUs), true);
            return;
        }

        if (_previous.Valid)
        {
            var sendDelta = (_group.LastSend - _previous.LastSend) / 1000.0;
            var arrivalDelta = (_group.LastArrival - _previous.LastArrival) / 1000.0;
            Trend(arrivalDelta - sendDelta, sendDelta, _group.LastArrival / 1000.0);
        }

        _previous = (_group.LastSend, _group.LastArrival, true);
        _group = (sentUs, sentUs, arrivalUs, true);
    }

    private double _lastDelayDelta;

    private void Trend(double delayDeltaMs, double sendDeltaMs, double arrivalMs)
    {
        _lastDelayDelta = delayDeltaMs;
        _deltas = Math.Min(_deltas + 1, 1000);
        _accumulated += delayDeltaMs;
        _smoothed = Smoothing * _smoothed + (1 - Smoothing) * _accumulated;
        if (_firstArrivalMs < 0)
        {
            _firstArrivalMs = arrivalMs;
        }

        _trend.Enqueue((arrivalMs - _firstArrivalMs, _smoothed));
        if (_trend.Count > TrendWindow)
        {
            _trend.Dequeue();
        }

        var slope = _trend.Count == TrendWindow ? Slope() : _previousSlope;
        Detect(slope, sendDeltaMs, arrivalMs);
    }

    private double Slope()
    {
        double meanX = 0, meanY = 0;
        foreach (var (x, y) in _trend)
        {
            meanX += x;
            meanY += y;
        }

        meanX /= _trend.Count;
        meanY /= _trend.Count;
        double numerator = 0, denominator = 0;
        foreach (var (x, y) in _trend)
        {
            numerator += (x - meanX) * (y - meanY);
            denominator += (x - meanX) * (x - meanX);
        }

        return denominator == 0 ? _previousSlope : numerator / denominator;
    }

    // §5.4: overuse when the trend stays above the adaptive threshold for 10 ms over more than one group and still rises.
    private void Detect(double slope, double sendDeltaMs, double nowMs)
    {
        if (_deltas < 2)
        {
            return;
        }

        var modified = Math.Min(_deltas, TrendMinDeltas) * slope * TrendGain;
        if (modified > _threshold)
        {
            _overuseMs = _overuseMs < 0 ? sendDeltaMs / 2 : _overuseMs + sendDeltaMs;
            _overuseCount++;
            if (_overuseMs > OveruseTimeMs && _overuseCount > 1 && slope >= _previousSlope)
            {
                _overuseMs = 0;
                _overuseCount = 0;
                Usage = BandwidthUsage.Overusing;
                Overuses++;
            }
        }
        else if (modified < -_threshold)
        {
            _overuseMs = -1;
            _overuseCount = 0;
            Usage = BandwidthUsage.Underusing;
        }
        else
        {
            _overuseMs = -1;
            _overuseCount = 0;
            Usage = BandwidthUsage.Normal;
        }

        _previousSlope = slope;
        TraceDetector?.Invoke(_lastDelayDelta, slope, modified, _threshold, Usage);
        if (_thresholdUpdatedMs < 0)
        {
            _thresholdUpdatedMs = nowMs;
        }

        if (Math.Abs(modified) <= _threshold + 15)
        {
            var k = Math.Abs(modified) < _threshold ? ThresholdDown : ThresholdUp;
            var dt = Math.Min(nowMs - _thresholdUpdatedMs, 100);
            _threshold = Math.Clamp(_threshold + k * (Math.Abs(modified) - _threshold) * dt, 6, 600);
        }

        _thresholdUpdatedMs = nowMs;
    }

    private void UpdateAcked()
    {
        if (_acked.Count == 0)
        {
            return;
        }

        var newest = _acked.Max(a => a.ArrivalUs);
        while (_acked.Count > 0 && newest - _acked.Peek().ArrivalUs > AckedWindowUs)
        {
            _ackedBytes -= _acked.Dequeue().Size;
        }

        var span = Math.Max(newest - _acked.Min(a => a.ArrivalUs), 100_000);
        AckedBitrate = _ackedBytes * 8 * 1_000_000 / span;
    }

    // §5.5: increase while normal (multiplicatively far from the last known capacity, additively near it), cut to 85 % of
    // what got through on overuse, hold on underuse.
    private void Rate(long nowUs)
    {
        if (_lastChangeUs < 0)
        {
            _lastChangeUs = nowUs;
            return;
        }

        if (Usage == BandwidthUsage.Overusing && QueueDelay() < QueueMs)
        {
            Usage = BandwidthUsage.Normal; // the trend rose, but no queue stands behind it: jitter
            JitterIgnored++;
        }

        _control = Usage switch
        {
            BandwidthUsage.Overusing => Control.Decrease,
            BandwidthUsage.Underusing => Control.Hold,
            _ => _control == Control.Hold || _control == Control.Decrease ? Control.Increase : _control,
        };
        var dtSeconds = Math.Min((nowUs - _lastChangeUs) / 1e6, 1.0);
        var acked = (double)AckedBitrate;
        var rate = (double)DelayBitrate;
        switch (_control)
        {
            case Control.Increase:
                if (acked > 0 && rate > 1.5 * acked + 10_000)
                {
                    break; // far above what gets through: do not grow further
                }

                var nearMax = _maxThroughputAvg > 0 && acked > 0
                    && Math.Abs(acked / 1000 - _maxThroughputAvg) < 3 * Math.Sqrt(_maxThroughputVar * _maxThroughputAvg);
                rate += nearMax
                    ? Math.Max(1000, 1200 * 8 * dtSeconds * 1000 / ResponseTimeMs) // one packet per response time
                    : rate * (Math.Pow(1.08, dtSeconds) - 1);
                break;
            case Control.Decrease:
                // To 85 % of what got through, but not under the floor while packets are not being lost: a delay spike
                // from a burst (a key frame, a probe) must not take the last small tile away; real congestion on a
                // drop-tail queue loses packets, and then the floor no longer holds.
                var target = 0.85 * (acked > 0 ? acked : rate);
                if (LossFraction < FloorLoss)
                {
                    target = Math.Max(target, Math.Min(Floor, rate));
                }

                if (target < rate)
                {
                    rate = target;
                    Decreases++;
                }

                if (acked > 0)
                {
                    var kbps = acked / 1000;
                    if (_maxThroughputAvg < 0)
                    {
                        _maxThroughputAvg = kbps;
                    }
                    else
                    {
                        _maxThroughputAvg = 0.95 * _maxThroughputAvg + 0.05 * kbps;
                        var normalised = (kbps - _maxThroughputAvg) * (kbps - _maxThroughputAvg) / Math.Max(_maxThroughputAvg, 1);
                        _maxThroughputVar = Math.Clamp(0.95 * _maxThroughputVar + 0.05 * normalised, 0.4, 2.5);
                    }
                }

                _control = Control.Hold;
                Usage = BandwidthUsage.Normal;
                break;
        }

        DelayBitrate = (long)Math.Clamp(rate, MinBitrate, MaxBitrate);
        _lastChangeUs = nowUs;
    }

    // §6: decide every 300 ms with at least 20 packets: over 10 % lost lowers the rate (by half the loss), never below what
    // got through; under 2 % lifts the limit. Loss that a lower rate did not reduce is the path's own (a lossy radio link,
    // netem): it is learnt and only loss above it counts, so random loss does not drive the rate to nothing.
    private void Loss(long nowUs)
    {
        if (_lossTotal < 20 || (_lossDecidedUs >= 0 && nowUs - _lossDecidedUs < 300_000))
        {
            return;
        }

        var loss = (double)_lossLost / _lossTotal;
        LossFraction = 0.7 * LossFraction + 0.3 * loss;
        if (_highLossUs >= 0 && nowUs - _highLossUs > 10_000_000)
        {
            _inherentLoss = 0; // ten seconds without high loss: forget what the path was like
            _lastCutLoss = -1;
        }

        if (loss > Math.Max(0.10, _inherentLoss + 0.05))
        {
            _highLossUs = nowUs;
            if (_lastCutLoss >= 0 && loss >= 0.8 * _lastCutLoss)
            {
                _inherentLoss = Math.Max(_inherentLoss, loss); // the last cut did not help
            }
            else
            {
                var current = Math.Min(DelayBitrate, LossBitrate);
                LossBitrate = (long)Math.Max(current * (1 - 0.5 * loss), 0.9 * AckedBitrate);
                _lastCutLoss = loss;
            }
        }
        else if (loss > 0.10)
        {
            _highLossUs = nowUs; // high, but no more than the path's own loss
        }
        else if (loss < 0.02)
        {
            LossBitrate = MaxBitrate;
            _lastCutLoss = -1;
        }

        _lossTotal = _lossLost = 0;
        _lossDecidedUs = nowUs;
    }

    // A probe is judged once its packets have feedback: the rate that got through, capped by the rate it was sent at;
    // a link that delivered less than 90 % of the send rate is at that limit.
    private void Probes(long nowUs)
    {
        foreach (var id in _clusters.Keys.ToList())
        {
            var (count, startUs) = _clusterSent[id];
            var got = _clusters[id];
            if (got.Count < count * 0.8 && nowUs - startUs < 1_000_000)
            {
                continue;
            }

            _clusters.Remove(id);
            _clusterSent.Remove(id);
            if (got.Count < 5)
            {
                continue;
            }

            got.Sort((a, b) => a.Sent.SentMicroseconds.CompareTo(b.Sent.SentMicroseconds));
            var sendSpan = got[^1].Sent.SentMicroseconds - got[0].Sent.SentMicroseconds;
            var arrivals = got.OrderBy(g => g.ArrivalUs).ToList();
            var arrivalSpan = arrivals[^1].ArrivalUs - arrivals[0].ArrivalUs;
            if (sendSpan <= 0 || arrivalSpan <= 0)
            {
                continue;
            }

            var sendRate = got.Take(got.Count - 1).Sum(g => (long)g.Sent.Size) * 8 * 1_000_000.0 / sendSpan;
            var receiveRate = arrivals.Skip(1).Sum(g => (long)g.Sent.Size) * 8 * 1_000_000.0 / arrivalSpan;
            // Nearly all of it arrived and the cluster's tail was not delayed more than its head (least one-way delay of
            // the last third against the first: random jitter does not move a minimum, a queue the probe built does):
            // the link carried the send rate. Jitter only stretches the arrival span, which would make the receive rate
            // read low.
            var third = Math.Max(1, got.Count / 3);
            var growthMs = (got.TakeLast(third).Min(g => g.ArrivalUs - g.Sent.SentMicroseconds)
                - got.Take(third).Min(g => g.ArrivalUs - g.Sent.SentMicroseconds)) / 1000.0;
            var result = got.Count >= count * 0.9 && growthMs < ProbeQueueMs ? sendRate
                : receiveRate < 0.9 * sendRate ? receiveRate * 0.95 : Math.Min(sendRate, receiveRate);
            ProbesJudged++;
            LastProbeRaised = result > DelayBitrate * 1.05;
            if (LastProbeRaised)
            {
                DelayBitrate = (long)Math.Min(result, MaxBitrate);
                ProbesRaised++;
            }
        }
    }
}

/// <summary>The overuse detector's verdict (draft-ietf-rmcat-gcc-02 §5.4).</summary>
public enum BandwidthUsage
{
    Normal,
    Overusing,
    Underusing,
}
