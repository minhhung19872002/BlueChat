using BlueChat.Media.Rtp;
using BlueChat.Media.Rtp.Rtcp;

namespace BlueChat.Media;

/// <summary>
/// What the SFU received of one sender stream, for the receiver reports it sends back (RFC 3550 §6.4.1, §A.3, §A.8). The
/// sender's congestion control and Opus' in-band FEC react to the loss these report. Not thread-safe (one receive loop).
/// </summary>
public sealed class ReceiveStats(uint ssrc, int clockRate)
{
    private readonly SequenceUnwrapper _unwrapper = new();
    private long _base = -1;
    private long _max = -1;
    private long _received;
    private long _expectedPrior;
    private long _receivedPrior;
    private double _jitter;
    private long _lastTransit = long.MinValue;
    private uint _lastSr;
    private long _lastSrAtTicks;

    public uint Ssrc { get; } = ssrc;

    public long Received => _received;

    /// <summary>One packet arrived; <paramref name="arrivalTicks"/> on a clock of <paramref name="ticksPerSecond"/>.</summary>
    public long Record(ushort sequence, uint rtpTimestamp, long arrivalTicks, long ticksPerSecond)
    {
        var extended = _unwrapper.Unwrap(sequence);
        if (_base < 0)
        {
            _base = extended;
        }

        _max = Math.Max(_max, extended);
        _received++;
        // RFC 3550 §A.8: interarrival jitter in timestamp units, smoothed by 1/16.
        var arrival = TimeMath.Scale(arrivalTicks, clockRate, ticksPerSecond);
        var transit = arrival - rtpTimestamp;
        if (_lastTransit != long.MinValue)
        {
            var d = Math.Abs(transit - _lastTransit);
            _jitter += (d - _jitter) / 16.0;
        }

        _lastTransit = transit;
        return extended;
    }

    /// <summary>The sender's last SR (RFC 3550 §6.4.1 LSR: the middle 32 bits of its NTP time) and when it arrived.</summary>
    public void SenderReport(uint compactNtp, long arrivalTicks)
    {
        _lastSr = compactNtp;
        _lastSrAtTicks = arrivalTicks;
    }

    /// <summary>Cumulative loss so far without starting a new reporting interval (diagnostics).</summary>
    public ReportBlock Peek() => _base < 0 ? new ReportBlock(Ssrc, 0, 0, 0, 0, 0, 0)
        : new ReportBlock(Ssrc, 0, (int)Math.Clamp(_max - _base + 1 - _received, -0x800000, 0x7FFFFF), (uint)_max, (uint)_jitter, _lastSr, 0);

    /// <summary>The report block for now (RFC 3550 §A.3): fraction lost since the last report, cumulative lost, jitter, LSR/DLSR.</summary>
    public ReportBlock Report(long nowTicks, long ticksPerSecond)
    {
        if (_base < 0)
        {
            return new ReportBlock(Ssrc, 0, 0, 0, 0, 0, 0);
        }

        var expected = _max - _base + 1;
        var lost = Math.Clamp(expected - _received, -0x800000, 0x7FFFFF);
        var expectedInterval = expected - _expectedPrior;
        var receivedInterval = _received - _receivedPrior;
        _expectedPrior = expected;
        _receivedPrior = _received;
        var lostInterval = expectedInterval - receivedInterval;
        var fraction = expectedInterval <= 0 || lostInterval <= 0 ? (byte)0 : (byte)Math.Min(255, (lostInterval << 8) / expectedInterval);
        var dlsr = _lastSr == 0 ? 0u : (uint)((nowTicks - _lastSrAtTicks) * 65536 / ticksPerSecond); // 1/65536 s units
        return new ReportBlock(Ssrc, fraction, (int)lost, (uint)_max, (uint)_jitter, _lastSr, dlsr);
    }
}

/// <summary>
/// Asks a sender again for packets the SFU did not get (RFC 4585 §6.2.1 generic NACK): a gap is requested at once, then
/// again every <see cref="RetryAfter"/> up to <see cref="MaxTries"/> times, and forgotten after <see cref="GiveUpAfter"/>
/// (a key frame request takes over). Not thread-safe (one receive loop).
/// </summary>
public sealed class NackGenerator
{
    public const int MaxTries = 3;
    public const int MaxMissing = 512;
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMilliseconds(60);
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(1);

    private readonly SortedDictionary<long, (long FirstTicks, long LastAskedTicks, int Tries)> _missing = [];
    private long _highest = -1;

    public int Missing => _missing.Count;

    /// <summary>An arrival by extended sequence number: a jump forward records the gap; a late one fills it. False: a packet
    /// already here (or too late to be waited for), which must not be forwarded again (BUG-140).</summary>
    public bool Arrived(long extended, long nowTicks)
    {
        if (_highest < 0 || extended == _highest + 1)
        {
            _highest = Math.Max(_highest, extended);
            return true;
        }

        if (extended <= _highest)
        {
            return _missing.Remove(extended);
        }

        for (var s = Math.Max(_highest + 1, extended - MaxMissing); s < extended; s++)
        {
            _missing[s] = (nowTicks, long.MinValue, 0);
        }

        _highest = extended;
        while (_missing.Count > MaxMissing)
        {
            _missing.Remove(_missing.Keys.First());
        }

        return true;
    }

    /// <summary>A retransmission (RTX, 16-bit original sequence number) near the newest packet. True when it fills a gap; false for
    /// a copy of a packet already here (a sender probing its bandwidth with RTX, BUG-140), which must not be forwarded again.</summary>
    public bool Repaired(ushort sequence) =>
        _highest >= 0 && _missing.Remove(_highest + SequenceNumbers.Diff(sequence, (ushort)_highest));

    /// <summary>Sequence numbers (16-bit) to ask for now; at most <paramref name="into"/>.Length.</summary>
    public int Due(long nowTicks, long ticksPerSecond, Span<ushort> into)
    {
        var retry = RetryAfter.Ticks * ticksPerSecond / TimeSpan.TicksPerSecond;
        var giveUp = GiveUpAfter.Ticks * ticksPerSecond / TimeSpan.TicksPerSecond;
        var count = 0;
        List<long>? drop = null;
        foreach (var (seq, state) in _missing)
        {
            if (nowTicks - state.FirstTicks > giveUp || state.Tries >= MaxTries)
            {
                (drop ??= []).Add(seq);
                continue;
            }

            if (count < into.Length && (state.LastAskedTicks == long.MinValue || nowTicks - state.LastAskedTicks >= retry))
            {
                into[count++] = (ushort)seq;
            }
        }

        if (drop is not null)
        {
            foreach (var seq in drop)
            {
                _missing.Remove(seq);
            }
        }

        // Mark what goes out now (the window is under 2^16, so a 16-bit value names one key).
        var asked = new HashSet<ushort>();
        for (var i = 0; i < count; i++)
        {
            asked.Add(into[i]);
        }

        foreach (var key in _missing.Keys.Where(k => asked.Contains((ushort)k)).ToList())
        {
            var state = _missing[key];
            _missing[key] = (state.FirstTicks, nowTicks, state.Tries + 1);
        }

        return count;
    }
}
