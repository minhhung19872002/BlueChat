using BlueChat.Media.Rtp;

namespace BlueChat.Media;

/// <summary>One stream a participant sends (an RTP SSRC of their microphone, camera or screen).</summary>
/// <summary>One stream a participant sends. <see cref="Layer"/>: simulcast layer, 0 the smallest (−1: not simulcast).</summary>
public sealed record Publication(string Participant, uint Ssrc, MediaKind Kind, bool IsScreen, int Layer = -1);

/// <summary>A participant of a room: what they may send and the slots they receive on.</summary>
public sealed class Participant
{
    internal Participant(string id, CallPermissions permissions, uint[] audioSlotSsrcs)
    {
        Id = id;
        Permissions = permissions;
        AudioSlots = audioSlotSsrcs.Select(ssrc => new SlotForwarder(ssrc, MediaKind.Audio, 48_000)).ToArray();
    }

    public string Id { get; }

    /// <summary>Granted by the ticket; an organiser can take mic/camera away (spec §6.5).</summary>
    public CallPermissions Permissions { get; internal set; }

    /// <summary>Muted by an organiser: allowed to send, but nothing is forwarded until they unmute themselves.</summary>
    public bool ForceMuted { get; internal set; }

    /// <summary>On hold (T-137): nothing of theirs is forwarded and nothing is sent to them until they resume.</summary>
    public bool OnHold { get; internal set; }

    public IReadOnlyList<SlotForwarder> AudioSlots { get; }

    internal List<SlotForwarder> VideoSlots { get; } = [];

    public IReadOnlyList<SlotForwarder> VideoSlotList => VideoSlots;

    /// <summary>Whose video this participant wants, in tile order (spec §6.5 "Last-N, phân trang ô"); which slot carries whom: <see cref="Room.CarriedBy"/>.</summary>
    public IReadOnlyList<string> Watching { get; internal set; } = [];

    /// <summary>The simulcast layer wanted for each watched tile (from its size on screen), same order as <see cref="Watching"/>.</summary>
    public IReadOnlyList<int> WatchLayers { get; internal set; } = [];

    /// <summary>
    /// The layer each watched tile gets from their downstream estimate (<see cref="LayerAllocator"/>; −1: paused), in the
    /// order of <see cref="Watching"/>. Null until the first allocation: tiles then get the layer they asked for.
    /// </summary>
    public IReadOnlyList<int>? Allocated { get; internal set; }
}

/// <summary>
/// A call session on one media node (spec §6.5, docs/00 D33): participants publish streams, each receiver has three
/// audio slots (the loudest others) and as many video slots as tiles on their screen. A packet is forwarded only from a
/// publication its sender may send; a locked microphone or camera is not forwarded at all. Thread-safe: every entry
/// point takes the room lock (one room is small; the hot path does no allocation).
/// </summary>
public sealed class Room
{
    public const int AudioSlotCount = 3;

    private readonly object _sync = new();
    private readonly Dictionary<string, Participant> _participants = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, Publication> _bySsrc = [];
    private readonly ActiveSpeakers _speakers;
    private readonly Func<uint> _newSsrc;
    private readonly byte[] _scratch = new byte[PacketCache.MaxPacket];

    // When each stream last sent a packet: a simulcast layer the sender paused (its congestion control) is not waited for.
    private readonly Dictionary<uint, long> _lastPacket = [];

    // What each stream brings in (bytes since the last rate update, and the smoothed rate in bps): the cost of a layer.
    private readonly Dictionary<uint, long> _bytesIn = [];
    private readonly Dictionary<uint, long> _rates = [];
    private long _ratesAt = -1;

    /// <summary>A stream silent this long counts as stopped (layer choice falls back to one that flows).</summary>
    public static readonly TimeSpan StoppedAfter = TimeSpan.FromSeconds(1);

    public Room(string id, TimeProvider clock, Func<uint> newSsrc)
    {
        Id = id;
        Clock = clock;
        _speakers = new ActiveSpeakers(clock);
        _newSsrc = newSsrc;
    }

    public string Id { get; }

    public TimeProvider Clock { get; }

    public ActiveSpeakers Speakers => _speakers;

    /// <summary>True: <see cref="Subscribe"/> creates missing video slots. A media node sets false, because a slot needs a
    /// video section in the receiver's SDP first (<see cref="EnsureVideoSlots"/>); extra tiles then wait for renegotiation.</summary>
    public bool AutoCreateVideoSlots { get; init; } = true;

    /// <summary>Called for every rewritten packet that should go to <c>receiver</c> on <c>slot</c>.</summary>
    public delegate void Deliver(Participant receiver, SlotForwarder slot, ReadOnlySpan<byte> packet);

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _participants.Count;
            }
        }
    }

    public Participant Join(string participantId, CallPermissions permissions)
    {
        lock (_sync)
        {
            if (_participants.TryGetValue(participantId, out var existing))
            {
                // Reconnecting with the same identity (spec §6.5, two minutes): same participant, new permissions.
                existing.Permissions = permissions;
                return existing;
            }

            var participant = new Participant(participantId, permissions, Enumerable.Range(0, AudioSlotCount).Select(_ => _newSsrc()).ToArray());
            _participants[participantId] = participant;
            return participant;
        }
    }

    public void Leave(string participantId)
    {
        lock (_sync)
        {
            if (!_participants.Remove(participantId))
            {
                return;
            }

            var gone = _bySsrc.Where(kv => kv.Value.Participant == participantId).Select(kv => kv.Key).ToList();
            foreach (var ssrc in gone)
            {
                _bySsrc.Remove(ssrc);
                _lastPacket.Remove(ssrc);
            }

            _speakers.Remove(participantId);
            foreach (var other in _participants.Values)
            {
                foreach (var slot in other.AudioSlots.Concat(other.VideoSlots).Where(slot => gone.Contains(slot.Source) || gone.Contains(slot.PendingSource)))
                {
                    slot.SetSource(0);
                }

                if (other.Watching.Any(tile => Owner(tile) == participantId))
                {
                    var keep = other.Watching.Select((p, i) => (p, i)).Where(x => Owner(x.p) != participantId).ToList();
                    Watch(other, keep.Select(x => x.p).ToList(), keep.Select(x => x.i < other.WatchLayers.Count ? other.WatchLayers[x.i] : MaxLayer).ToList());
                }
            }
        }
    }

    /// <summary>Declares a stream; refused (false) when the participant may not send that kind.</summary>
    public bool Publish(string participantId, uint ssrc, MediaKind kind, bool isScreen = false, int layer = -1)
    {
        lock (_sync)
        {
            if (!_participants.TryGetValue(participantId, out var participant) || !Allowed(participant, kind, isScreen)
                || (_bySsrc.TryGetValue(ssrc, out var taken) && taken.Participant != participantId))
            {
                return false;
            }

            _bySsrc[ssrc] = new Publication(participantId, ssrc, kind, isScreen, layer);
            foreach (var other in _participants.Values.Where(p => p.Watching.Any(tile => Owner(tile) == participantId)))
            {
                Watch(other, other.Watching, other.WatchLayers);
            }

            return true;
        }
    }

    /// <summary>The organiser takes a right away (lock mic/camera/screen) or gives it back.</summary>
    public void SetPermissions(string participantId, CallPermissions permissions)
    {
        lock (_sync)
        {
            if (_participants.TryGetValue(participantId, out var participant))
            {
                participant.Permissions = permissions;
            }
        }
    }

    /// <summary>"Mute" by an organiser (the participant may unmute: <see cref="Unmute"/>); nothing of their mic is forwarded meanwhile.</summary>
    public void ForceMute(string participantId)
    {
        lock (_sync)
        {
            if (_participants.TryGetValue(participantId, out var participant))
            {
                participant.ForceMuted = true;
            }
        }
    }

    /// <summary>
    /// Smooths each stream's incoming rate (call about once a second, from the room tick): half the last second, half
    /// what it was. Streams that stopped fall to nothing.
    /// </summary>
    public void UpdateRates()
    {
        lock (_sync)
        {
            var now = Clock.GetTimestamp();
            if (_ratesAt >= 0)
            {
                var seconds = Clock.GetElapsedTime(_ratesAt, now).TotalSeconds;
                if (seconds > 0)
                {
                    foreach (var ssrc in _bySsrc.Keys)
                    {
                        var bits = _bytesIn.GetValueOrDefault(ssrc) * 8 / seconds;
                        _rates[ssrc] = _rates.TryGetValue(ssrc, out var old) ? (long)(0.5 * old + 0.5 * bits) : (long)bits;
                    }
                }
            }

            _bytesIn.Clear();
            _ratesAt = now;
        }
    }

    /// <summary>
    /// The simulcast layers of a participant's camera that anyone can use (spec §6.5 "yêu cầu trình duyệt tắt lớp simulcast
    /// không ai xem"): index = layer. A layer counts when a slot carries it or is switching to it, and every layer up to the
    /// largest a tile showing them asks for by its size counts too — the downstream allocation only picks layers that flow,
    /// so any it may yet give a tile must keep flowing. Only layers above every request stop. The smallest layer always
    /// counts, so a tile that comes on can start at once. Empty when they send no simulcast.
    /// </summary>
    public bool[] WatchedLayers(string participantId)
    {
        lock (_sync)
        {
            var layers = _bySsrc.Values.Where(p => p.Participant == participantId && p.Kind == MediaKind.Video && !p.IsScreen && p.Layer >= 0)
                .ToDictionary(p => p.Ssrc, p => p.Layer);
            if (layers.Count == 0)
            {
                return [];
            }

            var watched = new bool[MaxLayer + 1];
            watched[0] = true;
            foreach (var slot in _participants.Values.SelectMany(p => p.VideoSlots))
            {
                foreach (var source in new[] { slot.Source, slot.PendingSource })
                {
                    if (layers.TryGetValue(source, out var layer))
                    {
                        watched[layer] = true;
                    }
                }
            }

            // Every layer up to the largest a tile showing them asks for: the allocation may pick any of them.
            var asked = -1;
            foreach (var receiver in _participants.Values)
            {
                for (var i = 0; i < receiver.Watching.Count; i++)
                {
                    if (receiver.Watching[i] == participantId)
                    {
                        asked = Math.Max(asked, i < receiver.WatchLayers.Count ? receiver.WatchLayers[i] : MaxLayer);
                    }
                }
            }

            for (var layer = 0; layer <= asked; layer++)
            {
                watched[layer] = true;
            }

            return watched;
        }
    }

    /// <summary>The smoothed incoming rate of a stream (bps), 0 before it is measured.</summary>
    public long RateOf(uint ssrc)
    {
        lock (_sync)
        {
            return _rates.GetValueOrDefault(ssrc);
        }
    }

    /// <summary>What a simulcast layer (¼, ½, full) and a shared screen usually cost (bps), until measured.</summary>
    public static readonly long[] NominalLayerRates = [150_000, 500_000, 1_500_000];

    public const long NominalScreenRate = 1_000_000;

    /// <summary>A receiver's visible tiles as the allocator sees them, in the order of <see cref="Participant.Watching"/>.</summary>
    public IReadOnlyList<TileDemand> Demands(string receiverId)
    {
        lock (_sync)
        {
            if (!_participants.TryGetValue(receiverId, out var receiver))
            {
                return [];
            }

            var speaker = _speakers.Dominant;
            var demands = new List<TileDemand>(receiver.Watching.Count);
            for (var i = 0; i < receiver.Watching.Count; i++)
            {
                var tile = receiver.Watching[i];
                var asked = i < receiver.WatchLayers.Count ? receiver.WatchLayers[i] : MaxLayer;
                if (tile.StartsWith(ScreenPrefix, StringComparison.Ordinal))
                {
                    var screen = ScreenOf(tile[ScreenPrefix.Length..]);
                    demands.Add(new TileDemand(true, false, 0, [screen == 0 ? 0 : _rates.GetValueOrDefault(screen) is > 0 and var r ? r : NominalScreenRate]));
                    continue;
                }

                // Rate per simulcast layer of the camera (a camera without simulcast is layer 0); 0 = not flowing. A layer
                // not measured yet costs what such a layer usually does, so a new call starts small rather than full.
                var rates = new long[MaxLayer + 1];
                foreach (var p in _bySsrc.Values.Where(p => p.Participant == tile && p.Kind == MediaKind.Video && !p.IsScreen && Flowing(p.Ssrc)))
                {
                    var layer = Math.Clamp(p.Layer, 0, MaxLayer);
                    rates[layer] = _rates.GetValueOrDefault(p.Ssrc) is > 0 and var measured ? measured : NominalLayerRates[layer];
                }

                demands.Add(new TileDemand(false, tile == speaker, asked, rates));
            }

            return demands;
        }
    }

    /// <summary>
    /// Applies a receiver's allocation (one layer per tile of <paramref name="forWatching"/>, −1 paused); ignored when they
    /// have changed their tiles since. Tiles switch layer at the next key frame.
    /// </summary>
    public void SetAllocation(string participantId, IReadOnlyList<string> forWatching, IReadOnlyList<int> layers)
    {
        lock (_sync)
        {
            if (!_participants.TryGetValue(participantId, out var receiver) || !receiver.Watching.SequenceEqual(forWatching)
                || (receiver.Allocated is { } current && current.SequenceEqual(layers)))
            {
                return;
            }

            receiver.Allocated = layers.ToArray();
            Watch(receiver, receiver.Watching, receiver.WatchLayers);
        }
    }

    /// <summary>Puts a participant on hold or back (T-137).</summary>
    public void SetHold(string participantId, bool onHold)
    {
        lock (_sync)
        {
            if (_participants.TryGetValue(participantId, out var participant))
            {
                participant.OnHold = onHold;
            }
        }
    }

    public IReadOnlyList<string> OnHold()
    {
        lock (_sync)
        {
            return _participants.Values.Where(p => p.OnHold).Select(p => p.Id).Order(StringComparer.Ordinal).ToList();
        }
    }

    public void Unmute(string participantId)
    {
        lock (_sync)
        {
            if (_participants.TryGetValue(participantId, out var participant))
            {
                participant.ForceMuted = false;
            }
        }
    }

    /// <summary>Makes sure the receiver has at least <paramref name="count"/> video slots (one per video section of its SDP).</summary>
    public IReadOnlyList<SlotForwarder> EnsureVideoSlots(string receiverId, int count)
    {
        lock (_sync)
        {
            if (!_participants.TryGetValue(receiverId, out var receiver))
            {
                return [];
            }

            while (receiver.VideoSlots.Count < count)
            {
                receiver.VideoSlots.Add(new SlotForwarder(_newSsrc(), MediaKind.Video, 90_000));
            }

            return receiver.VideoSlots.ToList();
        }
    }

    /// <summary>The participant whose stream a slot carries now (or is switching to), or null.</summary>
    public string? CarriedBy(SlotForwarder slot)
    {
        lock (_sync)
        {
            return SourceParticipant(slot);
        }
    }

    /// <summary>The publication of an SSRC, or null.</summary>
    public Publication? PublicationOf(uint ssrc)
    {
        lock (_sync)
        {
            return _bySsrc.GetValueOrDefault(ssrc);
        }
    }

    public IReadOnlyList<string> ParticipantIds()
    {
        lock (_sync)
        {
            return _participants.Keys.ToList();
        }
    }

    /// <summary>The receiver's visible tiles, in order; one video slot each, created as needed (the client adds transceivers).</summary>
    /// <summary>Highest simulcast layer a tile can ask for (browsers send three: quarter, half, full resolution).</summary>
    public const int MaxLayer = 2;

    /// <summary>
    /// The receiver's visible tiles, in order, each with the layer it wants (<paramref name="layers"/>, default the highest;
    /// a small tile asks for a small layer, spec §6.5 "Last-N, phân trang ô").
    /// </summary>
    public IReadOnlyList<SlotForwarder> Subscribe(string receiverId, IReadOnlyList<string> watching, IReadOnlyList<int>? layers = null)
    {
        lock (_sync)
        {
            if (!_participants.TryGetValue(receiverId, out var receiver))
            {
                return [];
            }

            var tiles = watching.Select((p, i) => (p, Layer: layers is not null && i < layers.Count ? Math.Clamp(layers[i], 0, MaxLayer) : MaxLayer))
                .Where(t => Owner(t.p) is var owner && owner != receiverId && _participants.ContainsKey(owner))
                .DistinctBy(t => t.p, StringComparer.Ordinal).ToList();
            var shown = tiles.Select(t => t.p).ToList();
            if (!shown.SequenceEqual(receiver.Watching))
            {
                receiver.Allocated = null; // other tiles: the next allocation is for them
            }

            Watch(receiver, shown, tiles.Select(t => t.Layer).ToList());
            return receiver.VideoSlots.ToList();
        }
    }

    /// <summary>
    /// One decrypted RTP packet from <paramref name="senderId"/>. Returns true when the sender should be asked for a key
    /// frame (a slot is waiting to switch to it). <paramref name="audioLevel"/> is the RFC 6464 level (−1 when absent).
    /// </summary>
    public bool OnRtp(string senderId, ReadOnlySpan<byte> packet, bool isKeyFrame, bool isVp8, int audioLevel, Deliver deliver)
    {
        if (packet.Length > _scratch.Length || !RtpHeader.TryParse(packet, out var header, out _))
        {
            return false;
        }

        lock (_sync)
        {
            if (!_bySsrc.TryGetValue(header.Ssrc, out var publication) || publication.Participant != senderId
                || !_participants.TryGetValue(senderId, out var sender) || !Allowed(sender, publication.Kind, publication.IsScreen)
                || (publication.Kind == MediaKind.Audio && sender.ForceMuted) || sender.OnHold)
            {
                return false; // never forwarded: not declared, not theirs, or locked (spec §15 lesson 3)
            }

            _lastPacket[header.Ssrc] = Clock.GetTimestamp();
            _bytesIn[header.Ssrc] = _bytesIn.GetValueOrDefault(header.Ssrc) + packet.Length;
            if (publication.Kind == MediaKind.Audio && audioLevel >= 0)
            {
                _speakers.Report(senderId, audioLevel);
            }

            var now = Clock.GetTimestamp();
            var wantKeyFrame = false;
            foreach (var receiver in _participants.Values)
            {
                if (receiver.Id == senderId || receiver.OnHold)
                {
                    continue;
                }

                var slots = publication.Kind == MediaKind.Audio ? (IReadOnlyList<SlotForwarder>)receiver.AudioSlots : receiver.VideoSlots;
                for (var i = 0; i < slots.Count; i++)
                {
                    var slot = slots[i];
                    if (slot.Source != header.Ssrc && slot.PendingSource != header.Ssrc)
                    {
                        continue;
                    }

                    // Each receiver gets its own rewrite of the packet.
                    var copy = _scratch.AsSpan(0, packet.Length);
                    packet.CopyTo(copy);
                    switch (slot.Forward(copy, header, isKeyFrame, isVp8, now, Clock.TimestampFrequency))
                    {
                        case ForwardResult.Send:
                            deliver(receiver, slot, copy);
                            break;
                        case ForwardResult.NeedKeyFrame:
                            wantKeyFrame = true;
                            break;
                    }
                }
            }

            return wantKeyFrame;
        }
    }

    /// <summary>
    /// Whether a packet of <paramref name="ssrc"/> from <paramref name="senderId"/> may go anywhere (the checks of
    /// <see cref="OnRtp"/>): declared, theirs, allowed by their rights, not muted by an organiser, not on hold.
    /// </summary>
    public bool Forwardable(string senderId, uint ssrc)
    {
        lock (_sync)
        {
            return _bySsrc.TryGetValue(ssrc, out var publication) && publication.Participant == senderId
                && _participants.TryGetValue(senderId, out var sender) && Allowed(sender, publication.Kind, publication.IsScreen)
                && !(publication.Kind == MediaKind.Audio && sender.ForceMuted) && !sender.OnHold;
        }
    }

    /// <summary>Re-points every receiver's audio slots at the loudest others; returns true when the dominant speaker changed.</summary>
    public bool RefreshAudio()
    {
        lock (_sync)
        {
            // Senders pause and resume simulcast layers as their bandwidth changes: re-pick every tile's layer from what flows.
            foreach (var receiver in _participants.Values)
            {
                Watch(receiver, receiver.Watching, receiver.WatchLayers);
            }

            var changed = _speakers.Update();
            foreach (var receiver in _participants.Values)
            {
                // All heard others: a receiver outside the heard set has four candidates for three slots, and Assign keeps
                // whoever already holds a slot, so the loudness order shifting among them moves nobody.
                var loudest = _speakers.Heard().Where(p => p != receiver.Id).ToList();

                // Room to spare: everyone else with a microphone is heard (Last-N only matters in bigger calls).
                foreach (var other in _bySsrc.Values.Where(p => p.Kind == MediaKind.Audio && p.Participant != receiver.Id
                             && _participants.TryGetValue(p.Participant, out var who) && Allowed(who, MediaKind.Audio, false) && !who.ForceMuted)
                             .Select(p => p.Participant).Distinct().OrderBy(p => p, StringComparer.Ordinal))
                {
                    if (loudest.Count >= AudioSlotCount)
                    {
                        break;
                    }

                    if (!loudest.Contains(other))
                    {
                        loudest.Add(other);
                    }
                }

                // No audio either way (T-672): every slot stays empty.
                if (receiver.Permissions.HasFlag(CallPermissions.NoAudio))
                {
                    loudest.Clear();
                }

                var current = receiver.AudioSlots.Select(slot => SourceParticipant(slot)).ToList();
                var next = AudioSlotAssignment.Assign(current, loudest);
                for (var i = 0; i < next.Length; i++)
                {
                    if (next[i] != current[i])
                    {
                        receiver.AudioSlots[i].SetSource(next[i] is { } who ? MicrophoneOf(who) : 0);
                    }
                }
            }

            return changed;
        }
    }

    private string? SourceParticipant(SlotForwarder slot)
    {
        var ssrc = slot.PendingSource != 0 ? slot.PendingSource : slot.Source;
        return ssrc != 0 && _bySsrc.TryGetValue(ssrc, out var publication)
            ? publication.IsScreen ? ScreenPrefix + publication.Participant : publication.Participant
            : null;
    }

    private uint MicrophoneOf(string participantId) =>
        _bySsrc.Values.FirstOrDefault(p => p.Participant == participantId && p.Kind == MediaKind.Audio)?.Ssrc ?? 0;

    /// <summary>The camera stream for a tile: the highest layer not above <paramref name="layer"/>, else the smallest there is.</summary>
    private uint CameraOf(string participantId, int layer)
    {
        var all = _bySsrc.Values.Where(p => p.Participant == participantId && p.Kind == MediaKind.Video && !p.IsScreen).ToList();
        // Only streams that flow, when any does (a new stream that has not sent yet still counts while nothing flows).
        var now = Clock.GetTimestamp();
        var flowing = all.Where(p => _lastPacket.TryGetValue(p.Ssrc, out var at) && Clock.GetElapsedTime(at, now) < StoppedAfter).ToList();
        var cameras = flowing.Count > 0 ? flowing : all;
        return (cameras.Where(p => p.Layer <= layer).OrderByDescending(p => p.Layer).FirstOrDefault()
                ?? cameras.OrderBy(p => p.Layer).FirstOrDefault())?.Ssrc ?? 0;
    }

    private static string Owner(string tile) => tile.StartsWith(ScreenPrefix, StringComparison.Ordinal) ? tile[ScreenPrefix.Length..] : tile;

    /// <summary>A watched tile: "&lt;id&gt;" is the person's camera, "screen:&lt;id&gt;" their shared screen.</summary>
    public const string ScreenPrefix = "screen:";

    private uint SourceFor(string tile, int layer) => tile.StartsWith(ScreenPrefix, StringComparison.Ordinal)
        ? ScreenOf(tile[ScreenPrefix.Length..])
        : CameraOf(tile, layer);

    /// <summary>The person's shared screen (a single stream, sent for detail, not simulcast).</summary>
    private uint ScreenOf(string participantId) =>
        _bySsrc.Values.FirstOrDefault(p => p.Participant == participantId && p.Kind == MediaKind.Video && p.IsScreen && Flowing(p.Ssrc))?.Ssrc ?? 0;

    private bool Flowing(uint ssrc) => _lastPacket.TryGetValue(ssrc, out var at) && Clock.GetElapsedTime(at) < StoppedAfter;

    /// <summary>People whose shared screen is flowing now.</summary>
    public IReadOnlyList<string> Sharing()
    {
        lock (_sync)
        {
            return _bySsrc.Values.Where(p => p.IsScreen && Flowing(p.Ssrc)).Select(p => p.Participant).Distinct().Order(StringComparer.Ordinal).ToList();
        }
    }

    private void Watch(Participant receiver, IReadOnlyList<string> watching, IReadOnlyList<int> layers)
    {
        receiver.Watching = watching;
        receiver.WatchLayers = layers;
        if (AutoCreateVideoSlots)
        {
            while (receiver.VideoSlots.Count < watching.Count)
            {
                receiver.VideoSlots.Add(new SlotForwarder(_newSsrc(), MediaKind.Video, 90_000));
            }
        }

        // A tile stays on the slot that plays it: someone leaving, or an order that changes, moves nobody else (each move costs a key
        // frame). The other tiles take the free slots in order; tiles beyond the slots wait for a renegotiation.
        var slots = receiver.VideoSlots;
        var shown = Math.Min(watching.Count, slots.Count);
        Span<int> tileOf = slots.Count <= 128 ? stackalloc int[slots.Count] : new int[slots.Count];
        Span<bool> placed = shown <= 128 ? stackalloc bool[shown] : new bool[shown];
        tileOf.Fill(-1);
        placed.Clear();
        for (var s = 0; s < slots.Count; s++)
        {
            for (var i = 0; i < shown && tileOf[s] < 0; i++)
            {
                if (!placed[i] && Shows(slots[s].Source, watching[i]))
                {
                    tileOf[s] = i;
                    placed[i] = true;
                }
            }
        }

        var next = 0;
        for (var s = 0; s < slots.Count; s++)
        {
            if (tileOf[s] < 0)
            {
                while (next < shown && placed[next])
                {
                    next++;
                }

                tileOf[s] = next < shown ? next++ : -1;
                if (slots[s].Source != 0)
                {
                    // It carried someone not shown any more: their picture ends now, not when the next one's key frame comes.
                    slots[s].SetSource(0);
                }
            }

            var tile = tileOf[s];
            if (tile < 0)
            {
                slots[s].SetSource(0);
                continue;
            }

            var layer = tile < layers.Count ? layers[tile] : MaxLayer;
            if (receiver.Allocated is { } allocated && tile < allocated.Count)
            {
                layer = allocated[tile]; // −1: no room for this tile on their downlink now
            }

            slots[s].SetSource(layer >= 0 ? SourceFor(watching[tile], layer) : 0);
        }
    }

    /// <summary>Whether a stream is the one a tile shows: that person's camera (any layer), or their screen.</summary>
    private bool Shows(uint ssrc, string tile)
    {
        if (ssrc == 0 || !_bySsrc.TryGetValue(ssrc, out var publication))
        {
            return false;
        }

        return publication.IsScreen
            ? tile.Length == ScreenPrefix.Length + publication.Participant.Length && tile.StartsWith(ScreenPrefix, StringComparison.Ordinal)
              && tile.EndsWith(publication.Participant, StringComparison.Ordinal)
            : tile == publication.Participant;
    }

    private static bool Allowed(Participant participant, MediaKind kind, bool isScreen) =>
        kind == MediaKind.Audio ? participant.Permissions.HasFlag(CallPermissions.Microphone)
        : isScreen ? participant.Permissions.HasFlag(CallPermissions.ScreenShare)
        : participant.Permissions.HasFlag(CallPermissions.Camera);
}
