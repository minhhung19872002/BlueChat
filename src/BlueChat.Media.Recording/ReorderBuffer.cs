namespace BlueChat.Media.Recording;

/// <summary>
/// Puts one stream's packets back in sequence order before frames are assembled (spec §6.7). Packets the node repaired by
/// retransmission (NACK) arrive after later ones; a browser's jitter buffer waits for them, and so does this: a missing
/// packet is waited for up to <paramref name="holdMicros"/> of arrival time (or until <paramref name="maxPackets"/> are
/// held), then given up as lost. A packet behind what was already released, or a duplicate, is dropped.
/// </summary>
public sealed class ReorderBuffer(long holdMicros = 300_000, int maxPackets = 1024)
{
    private readonly SortedDictionary<long, (byte[] Packet, long Arrival)> _held = [];
    private long _next = -1;
    private long _highest = -1;

    /// <summary>Packets that came after their place was released (too late) or twice.</summary>
    public long Dropped { get; private set; }

    /// <summary>Takes one RTP packet and returns those that can go on now, in order.</summary>
    public List<(byte[] Packet, long Arrival)> Add(ReadOnlySpan<byte> packet, long arrivalMicros)
    {
        var released = new List<(byte[] Packet, long Arrival)>();
        if (packet.Length < 4)
        {
            return released;
        }

        var raw = (ushort)(packet[2] << 8 | packet[3]);
        // 16-bit sequence numbers wrap (RFC 3550): place this one next to the highest seen.
        var sequence = _highest < 0 ? raw : _highest + (short)(raw - (ushort)_highest);
        if (_next < 0)
        {
            _next = sequence;
        }

        if (sequence < _next || !_held.TryAdd(sequence, (packet.ToArray(), arrivalMicros)))
        {
            Dropped++;
            return released;
        }

        _highest = Math.Max(_highest, sequence);
        while (_held.Count > 0)
        {
            if (_held.Remove(_next, out var ready))
            {
                released.Add(ready);
                _next++;
                continue;
            }

            var (first, waiting) = _held.First();
            if (_held.Count <= maxPackets && arrivalMicros - waiting.Arrival <= holdMicros)
            {
                break;
            }

            _next = first; // what is missing before it is lost
        }

        return released;
    }

    /// <summary>Everything still held, in order (the recording ends).</summary>
    public List<(byte[] Packet, long Arrival)> Flush()
    {
        var all = _held.Values.ToList();
        _held.Clear();
        return all;
    }
}
