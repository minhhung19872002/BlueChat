using BlueChat.Media.Rtp;
using BlueChat.Media.Rtp.Rtcp;

namespace BlueChat.Media;

/// <summary>
/// Transport-wide congestion control feedback for what a browser sends (draft-holmer-rmcat-transport-wide-cc-extensions-01
/// §3.1; spec §6.5 "chiều lên: SFU gửi phản hồi transport-cc"): arrival times by transport-wide sequence number, turned every
/// few tens of milliseconds into one feedback packet; the browser's congestion control sets its send rate from them.
/// Not thread-safe (one receive loop plus the room tick, under the session's lock).
/// </summary>
public sealed class TwccRecorder
{
    /// <summary>At most this many sequence numbers in one feedback; a longer gap starts over (the older ones count as lost).</summary>
    public const int MaxStatuses = 1000;

    private readonly SequenceUnwrapper _unwrapper = new();
    private readonly SortedDictionary<long, long> _arrivals = []; // extended sequence → arrival in µs
    private long _next = -1;
    private byte _count;

    public int Pending => _arrivals.Count;

    /// <summary>A packet with transport-wide sequence <paramref name="sequence"/> arrived at <paramref name="arrivalMicroseconds"/>.</summary>
    public void Record(ushort sequence, long arrivalMicroseconds)
    {
        var extended = _unwrapper.Unwrap(sequence);
        if (_next >= 0 && extended < _next)
        {
            return; // already reported (as lost); a late arrival cannot be reported again
        }

        _arrivals.TryAdd(extended, arrivalMicroseconds);
    }

    /// <summary>Writes the next feedback packet (RTPFB FMT 15) into <paramref name="dest"/>; 0 when there is nothing to report.</summary>
    public int Build(Span<byte> dest, uint senderSsrc, uint mediaSsrc)
    {
        if (_arrivals.Count == 0)
        {
            return 0;
        }

        var first = _arrivals.Keys.First();
        if (_next < 0 || first - _next > MaxStatuses)
        {
            _next = first;
        }

        var last = Math.Min(_arrivals.Keys.Last(), _next + MaxStatuses - 1);
        var count = (int)(last - _next + 1);
        Span<TwccPacketStatus> statuses = count <= 1024 ? stackalloc TwccPacketStatus[count] : new TwccPacketStatus[count];
        // Reference time: the first arrival, rounded down to 64 ms (24 bits); each delta is from the previous arrival (250 µs ticks).
        var firstArrival = _arrivals[first]; // nothing below _next is ever recorded
        var reference = firstArrival / (TwccFeedback.ReferenceTimeMs * 1000);
        var previous = reference * TwccFeedback.ReferenceTimeMs * 1000;
        for (var i = 0; i < count; i++)
        {
            var seq = _next + i;
            if (_arrivals.TryGetValue(seq, out var arrival))
            {
                var delta = (int)Math.Clamp((arrival - previous) / 250, short.MinValue, short.MaxValue);
                statuses[i] = new TwccPacketStatus((ushort)seq, delta is >= 0 and <= 255 ? TwccSymbol.SmallDelta : TwccSymbol.LargeOrNegativeDelta, delta);
                previous = previous + (long)delta * 250;
            }
            else
            {
                statuses[i] = new TwccPacketStatus((ushort)seq, TwccSymbol.NotReceived, 0);
            }
        }

        var length = TransportCc.Write(dest, senderSsrc, mediaSsrc, (ushort)_next, (uint)(reference & 0xFFFFFF), _count++, statuses);
        foreach (var key in _arrivals.Keys.Where(k => k <= last).ToList())
        {
            _arrivals.Remove(key);
        }

        _next = last + 1;
        return length;
    }
}
