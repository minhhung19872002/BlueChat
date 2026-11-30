namespace BlueChat.Media;

/// <summary>
/// What the node does with one receiver's downstream estimate (spec §6.5): once a second, share it between their tiles
/// (<see cref="LayerAllocator"/>, after the audio they get); start a probe when their tiles want more than the estimate
/// allows — a second after joining at up to three times the estimate (as browsers probe when a call starts), again a
/// second after a probe that found more, else every 5 s, or 10 s while probes find nothing; and how much audio redundancy
/// their link is worth (two frames back only where packets are being lost). While the call starts (until the first probe
/// is judged, at most <see cref="StartUp"/>) lowering a tile does not hold it down: the start estimate is a guess.
/// Not thread-safe (the room tick).
/// </summary>
public sealed class DownlinkController(DownstreamBwe bwe, TimeProvider clock)
{
    public static readonly TimeSpan AllocateEvery = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan FirstProbe = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan NextProbe = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan StartUp = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan ProbeEvery = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan ProbeAtMost = TimeSpan.FromSeconds(10);
    public const double RedLoss = 0.03;

    /// <summary>A tile goes up a layer only this long after anything went down (each switch costs a key frame burst).</summary>
    public static readonly TimeSpan UpAfterDown = TimeSpan.FromSeconds(5);

    /// <summary>...and this long after the estimate was last cut.</summary>
    public static readonly TimeSpan UpAfterCut = TimeSpan.FromSeconds(3);

    private readonly long _startedAt = clock.GetTimestamp();
    private long _allocatedAt = -1;
    private long _probedAt = -1;
    private int _backoff;
    private int _judgedSeen;
    private int[] _current = [];
    private long _downAt = -1;
    private int _decreasesSeen;
    private long _cutAt = -1;
    private long _raisedAt = -1;

    public DownstreamBwe Bwe => bwe;

    /// <summary>What their tiles would cost at the layers they asked for, plus audio (bps).</summary>
    public long Desired { get; private set; }

    /// <summary>The estimate at which the allocation gives every tile what it asked for (its headroom and the 5 % kept back).</summary>
    public long Needed { get; private set; }

    private const double Share = 0.95;

    /// <summary>The last allocation changes (ms since the receiver joined, layers, estimate), for the node status.</summary>
    public IReadOnlyCollection<string> History => _history;

    private readonly Queue<string> _history = new();

    /// <summary>Audio frames of redundancy to send them: two where their link loses packets, else one.</summary>
    public int RedDepth => bwe.LossFraction >= RedLoss ? 2 : 1;

    /// <summary>The share for each tile (−1 paused) when an allocation is due, else null.</summary>
    public int[]? Allocate(IReadOnlyList<TileDemand> demands, long audioBps)
    {
        var now = clock.GetTimestamp();
        if (_allocatedAt >= 0 && clock.GetElapsedTime(_allocatedAt, now) < AllocateEvery)
        {
            return null;
        }

        _allocatedAt = now;
        NoteCuts(now);
        var (layers, desired) = LayerAllocator.Allocate(demands, Math.Max(0, (long)(bwe.Estimate * Share) - audioBps));
        Desired = desired + audioBps;
        Needed = (long)((desired * LayerAllocator.Headroom + audioBps) / Share);
        // 2 % above the exact fit, so an estimate held at the floor still fits that tile after rounding.
        bwe.Floor = (long)Math.Ceiling((LayerAllocator.FirstTileFloor(demands) * LayerAllocator.Headroom + audioBps) / Share * 1.02);

        // Down at once; up only once things have been quiet (the same tiles as last time, else start from this allocation).
        if (_current.Length == layers.Length)
        {
            var calm = (_downAt < 0 || clock.GetElapsedTime(_downAt, now) >= UpAfterDown)
                && (_cutAt < 0 || clock.GetElapsedTime(_cutAt, now) >= UpAfterCut);
            var down = false;
            for (var i = 0; i < layers.Length; i++)
            {
                if (layers[i] > _current[i] && !calm)
                {
                    layers[i] = _current[i];
                }

                down |= layers[i] < _current[i];
            }

            var startingUp = bwe.ProbesJudged == 0 && clock.GetElapsedTime(_startedAt, now) < StartUp;
            if (down && !startingUp)
            {
                _downAt = now;
            }
        }

        if (!_current.SequenceEqual(layers))
        {
            _history.Enqueue($"{(long)clock.GetElapsedTime(_startedAt, now).TotalMilliseconds}ms {string.Join(",", layers)} @{bwe.Estimate / 1000}k");
            if (_history.Count > 20)
            {
                _history.Dequeue();
            }
        }

        _current = layers;
        return layers;
    }

    /// <summary>The rate (bps) a probe should aim at now, or 0: none is due, the estimate covers the tiles, or the link is overused.</summary>
    public long ProbeTarget()
    {
        var now = clock.GetTimestamp();
        NoteCuts(now);
        if (bwe.ProbesJudged > _judgedSeen)
        {
            _judgedSeen = bwe.ProbesJudged;
            _backoff = bwe.LastProbeRaised ? 0 : 1;
            _raisedAt = bwe.LastProbeRaised ? now : -1;
        }

        var wait = _probedAt < 0 ? FirstProbe
            : _backoff == 0 && _raisedAt >= 0 ? NextProbe
            : TimeSpan.FromTicks(Math.Min(ProbeEvery.Ticks << _backoff, ProbeAtMost.Ticks));
        if (Needed <= bwe.Estimate || bwe.Usage == BandwidthUsage.Overusing
            || clock.GetElapsedTime(_probedAt < 0 ? _startedAt : _probedAt, now) < wait)
        {
            return 0;
        }

        // A little above what the tiles need, at least half again the estimate (enough to tell), at most double it — three
        // times on the first probe, when the estimate is only the start guess.
        var most = _probedAt < 0 ? bwe.Estimate * 3 : bwe.Estimate * 2;
        _probedAt = now;
        return Math.Clamp(Needed * 11 / 10, bwe.Estimate * 3 / 2, most);
    }

    private void NoteCuts(long now)
    {
        if (bwe.Decreases > _decreasesSeen)
        {
            _decreasesSeen = bwe.Decreases;
            _cutAt = now;
        }
    }
}
