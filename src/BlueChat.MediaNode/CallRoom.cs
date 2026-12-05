using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Buffers.Binary;
using BlueChat.Media;

namespace BlueChat.MediaNode;

/// <summary>A call session on this node: the SFU <see cref="Media.Room"/>, each participant's connection and signalling
/// channel, the speaker timer, and key frame requests merged per sender stream.</summary>
public sealed class CallRoom : IDisposable
{
    public static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(100);

    private readonly ConcurrentDictionary<string, Member> _members = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<uint, KeyFrameRequests> _keyFrames = new();
    private readonly ITimer _timer;
    private readonly List<string> _hands = [];
    private RecordingTap? _tap;
    private Action? _recordingClosed;
    private string? _spotlight;
    private readonly ConcurrentDictionary<string, MediaState> _states = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _lastReaction = new(StringComparer.Ordinal);
    private string? _lastSpeaker;
    private string _lastSharing = "";

    public CallRoom(Guid callId, TimeProvider clock)
    {
        CallId = callId;
        Clock = clock;
        Room = new Room(callId.ToString("N"), clock, NewSsrc) { AutoCreateVideoSlots = false };
        DeliverDelegate = (receiver, slot, packet) =>
        {
            if (receiver.Id == RecordingTap.ParticipantId)
            {
                _tap?.OnVideo(slot, packet);
            }
            else if (_members.TryGetValue(receiver.Id, out var member))
            {
                member.Session.Deliver(slot, packet);
            }
        };
        _timer = clock.CreateTimer(_ => OnTick(), null, Tick, Tick);
    }

    public Guid CallId { get; }

    public TimeProvider Clock { get; }

    public Room Room { get; }

    public Room.Deliver DeliverDelegate { get; }

    public int Count => _members.Count;

    public IEnumerable<CallSession> Sessions => _members.Values.Select(m => m.Session);

    /// <summary>Who is connected now (their user ids, N format).</summary>
    public IReadOnlyList<string> ParticipantIds => [.. _members.Keys];

    internal void Add(CallSession session, ISignalChannel channel)
    {
        if (_members.TryRemove(session.Participant.Id, out var previous))
        {
            // The same person again (reconnect, another tab): the newer connection wins (spec §6.5).
            previous.Session.Dispose();
            previous.Channel.Close("replaced");
        }

        _members[session.Participant.Id] = new Member(session, channel);
        BroadcastRoster();
        _tap?.Refresh();
        // Someone arriving sees the hands already up and everyone's mic and camera.
        lock (_hands)
        {
            channel.Send(Signals.Hands([.. _hands]));
        }

        channel.Send(Signals.States([.. _states.Values.OrderBy(s => s.Id, StringComparer.Ordinal)]));
        if (Volatile.Read(ref _spotlight) is { } spotlight)
        {
            channel.Send(Signals.Spotlight(spotlight));
        }
    }

    internal void Remove(CallSession session)
    {
        if (_members.TryGetValue(session.Participant.Id, out var member) && member.Session == session && _members.TryRemove(session.Participant.Id, out _))
        {
            session.Dispose();
            Room.Leave(session.Participant.Id);
            BroadcastRoster();
            _tap?.Refresh();
            _states.TryRemove(session.Participant.Id, out _);
            SetHand(session.Participant.Id, false); // someone who left has no hand up
            if (Interlocked.CompareExchange(ref _spotlight, null, session.Participant.Id) == session.Participant.Id)
            {
                Broadcast(Signals.Spotlight(null)); // nor the spotlight
            }
        }
    }

    /// <summary>A receiver asked for a key frame on one of its slots (PLI/FIR): ask that slot's sender, merged.</summary>
    internal void KeyFrameFor(Participant receiver, uint slotSsrc)
    {
        if (receiver.VideoSlotList.FirstOrDefault(s => s.Ssrc == slotSsrc) is { } slot)
        {
            KeyFrameForSlot(slot);
        }
    }

    /// <summary>A key frame for what a slot carries (or is switching to), from its sender, merged.</summary>
    internal void KeyFrameForSlot(SlotForwarder slot)
    {
        var source = slot.PendingSource != 0 ? slot.PendingSource : slot.Source;
        if (source != 0 && Room.PublicationOf(source) is { } publication)
        {
            KeyFrameFromSender(publication.Participant, source);
        }
    }

    internal void KeyFrameFromSender(string senderId, uint ssrc)
    {
        if (_keyFrames.GetOrAdd(ssrc, _ => new KeyFrameRequests(Clock)).Due() && _members.TryGetValue(senderId, out var sender))
        {
            sender.Session.SendPli(ssrc);
        }
    }

    /// <summary>Hold or resume (T-137); everyone learns who is on hold.</summary>
    internal void Hold(CallSession session, bool onHold)
    {
        Room.SetHold(session.Participant.Id, onHold);
        var held = Room.OnHold();
        foreach (var member in _members.Values)
        {
            member.Channel.Send(Signals.Held(held));
        }
    }

    /// <summary>
    /// Raise or lower a hand (T-154): the node keeps the order hands went up and everyone gets it. Lowering someone else's
    /// hand takes the moderator right (the organiser).
    /// </summary>
    internal void Hand(CallSession session, bool up, string? participant)
    {
        if (participant is not null && participant != session.Participant.Id)
        {
            if (up || !session.Participant.Permissions.HasFlag(CallPermissions.Moderate))
            {
                return;
            }

            SetHand(participant, false);
            return;
        }

        SetHand(session.Participant.Id, up);
    }

    private void SetHand(string participant, bool up)
    {
        string[] hands;
        lock (_hands)
        {
            var changed = up ? !_hands.Contains(participant) : _hands.Contains(participant);
            if (!changed)
            {
                return;
            }

            if (up)
            {
                _hands.Add(participant);
            }
            else
            {
                _hands.Remove(participant);
            }

            hands = [.. _hands];
        }

        Broadcast(Signals.Hands(hands));
    }

    /// <summary>Puts someone in the room in the spotlight for everyone, or ends it (T-162): the moderator right (the organiser).</summary>
    internal void Spotlight(CallSession session, string? participant)
    {
        if (!session.Participant.Permissions.HasFlag(CallPermissions.Moderate) || (participant is not null && !_members.ContainsKey(participant)))
        {
            return;
        }

        if (Interlocked.Exchange(ref _spotlight, participant) != participant)
        {
            Broadcast(Signals.Spotlight(participant));
        }
    }

    /// <summary>A reaction for everyone's screen (T-155): with the right to react, at most one every 300 ms per person.</summary>
    internal void React(CallSession session, string reaction)
    {
        var now = Clock.GetTimestamp();
        var id = session.Participant.Id;
        if (!session.Participant.Permissions.HasFlag(CallPermissions.React)
            || (_lastReaction.TryGetValue(id, out var last) && Clock.GetElapsedTime(last, now) < TimeSpan.FromMilliseconds(300)))
        {
            return;
        }

        _lastReaction[id] = now;
        Broadcast(Signals.Reaction(id, reaction));
    }

    /// <summary>My microphone and camera as I say (T-157); the list goes to everyone when it changes.</summary>
    internal void State(CallSession session, bool mic, bool camera)
    {
        var state = new MediaState(session.Participant.Id, mic, camera);
        if (_states.TryGetValue(state.Id, out var previous) && previous == state)
        {
            return;
        }

        _states[state.Id] = state;
        Broadcast(Signals.States([.. _states.Values.OrderBy(s => s.Id, StringComparer.Ordinal)]));
    }

    private void Broadcast(string json)
    {
        foreach (var member in _members.Values)
        {
            member.Channel.Send(json);
        }
    }

    /// <summary>
    /// Starts sending copies of every stream to the recorder (one recorder per call); false when one is recording already.
    /// <paramref name="closed"/> runs when the call's room goes away.
    /// </summary>
    internal bool StartRecording(Action<byte[]> send, Action<string> sendText, Action closed)
    {
        lock (_hands)
        {
            if (_tap is not null)
            {
                return false;
            }

            _recordingClosed = closed;
            _tap = new RecordingTap(this, send, sendText);
            // Where the call stands when recording starts: the player's layout begins from it.
            if (_lastSpeaker is { } speaker)
            {
                _tap.OnSpeaker(speaker);
            }

            _tap.OnScreens(Room.Sharing().ToList());
            return true;
        }
    }

    internal void StopRecording()
    {
        lock (_hands)
        {
            _tap?.Stop();
            _tap = null;
            _recordingClosed = null;
        }
    }

    /// <summary>A recorder is connected to this call (spec §6.7).</summary>
    public bool Recording => _tap is not null;

    /// <summary>An audio packet of a participant, decrypted: the recorder gets every speaker, not only the loudest.</summary>
    internal void TapAudio(string participantId, ReadOnlySpan<byte> packet) => _tap?.OnAudio(participantId, packet);

    /// <summary>The recorder waits for a key frame of someone's camera or screen (its PLI, docs/00 D45).</summary>
    internal void RecorderWantsKeyFrame(bool screen, string participantId) => _tap?.KeyFrameFor(screen, participantId);

    /// <summary>Unmuting myself after an organiser muted me; only while I still have the microphone right.</summary>
    internal void Unmute(CallSession session)
    {
        if (session.Participant.Permissions.HasFlag(CallPermissions.Microphone))
        {
            Room.Unmute(session.Participant.Id);
        }
    }

    /// <summary>
    /// Applies a moderation command from the API (docs/00 D38): mute someone, change what they may send, remove them, or end
    /// the call for everyone. A participant not (or no longer) here is ignored: the API's records decide who joins again.
    /// </summary>
    public void Apply(NodeCommand command)
    {
        if (command.Action == NodeAction.End)
        {
            foreach (var member in _members.Values)
            {
                Disconnect(member, "ended");
            }

            return;
        }

        if (command.Participant is not { } id || !_members.TryGetValue(id, out var target))
        {
            return;
        }

        switch (command.Action)
        {
            case NodeAction.Mute:
                Room.ForceMute(id);
                target.Channel.Send(Signals.Muted());
                break;
            case NodeAction.Permissions:
                Room.SetPermissions(id, command.Permissions!.Value);
                target.Channel.Send(Signals.Permissions(command.Permissions.Value));
                break;
            case NodeAction.Remove:
                Disconnect(target, "removed");
                break;
        }
    }

    /// <summary>Media stops at once; the socket closes with the reason the browser shows.</summary>
    private void Disconnect(Member member, string reason)
    {
        Remove(member.Session);
        member.Channel.Close(reason);
    }

    internal void Watch(CallSession session, IReadOnlyList<string> participants, IReadOnlyList<int>? layers = null)
    {
        Room.Subscribe(session.Participant.Id, participants, layers);
        SendSlots(session.Participant.Id, force: true);
    }

    private long _ticks;

    private void OnTick()
    {
        if (Room.RefreshAudio() && Room.Speakers.Dominant is { } speaker && speaker != _lastSpeaker)
        {
            _lastSpeaker = speaker;
            _tap?.OnSpeaker(speaker);
            foreach (var member in _members.Values)
            {
                member.Channel.Send(Signals.Speaker(speaker));
            }
        }

        var sharing = Room.Sharing();
        if (string.Join(",", sharing) is var sharingKey && sharingKey != _lastSharing)
        {
            _lastSharing = sharingKey;
            _tap?.Refresh(); // a screen started or stopped: the recorder watches it too
            _tap?.OnScreens(sharing.ToList());
            foreach (var member in _members.Values)
            {
                member.Channel.Send(Signals.Screens(sharing));
            }
        }

        // Once a second: what each stream costs now, then each receiver's share of their downlink (spec §6.5).
        if (++_ticks % 10 == 0)
        {
            Room.UpdateRates();
        }

        foreach (var (id, member) in _members)
        {
            member.Session.Allocate();
            SendSlots(id, force: false);
            member.Session.Tick();
        }

        // Once a second, each sender learns which of their layers anyone watches (spec §6.5 "chiều lên"): the browser stops
        // the others and saves its uplink; a layer someone switches to is turned back on before the switch needs it.
        if (_ticks % 10 == 5)
        {
            foreach (var (id, member) in _members)
            {
                var watched = Room.WatchedLayers(id);
                var key = string.Concat(watched.Select(w => w ? '1' : '0'));
                if (watched.Length > 0 && key != member.LastLayers)
                {
                    member.LastLayers = key;
                    member.Channel.Send(Signals.Layers(watched));
                }
            }
        }
    }

    /// <summary>Tells a receiver which participant each of its slots carries (its tiles show the right name), when it changed.</summary>
    private void SendSlots(string participantId, bool force)
    {
        if (!_members.TryGetValue(participantId, out var member))
        {
            return;
        }

        var participant = member.Session.Participant;
        var audio = participant.AudioSlots.Select(s => new SlotInfo(s.Ssrc, Room.CarriedBy(s))).ToList();
        var video = participant.VideoSlotList.Select(s => new SlotInfo(s.Ssrc, Room.CarriedBy(s))).ToList();
        var snapshot = string.Join(",", audio.Concat(video).Select(s => $"{s.Ssrc}:{s.Participant}"));
        if (force || snapshot != member.LastSlots)
        {
            member.LastSlots = snapshot;
            member.Channel.Send(Signals.Slots(audio, video));
        }
    }

    private void BroadcastRoster()
    {
        var roster = _members.Values.Select(m => new RosterEntry(m.Session.Participant.Id, m.Session.DisplayName)).ToList();
        foreach (var member in _members.Values)
        {
            member.Channel.Send(Signals.Roster(roster));
        }
    }

    public void Dispose()
    {
        _recordingClosed?.Invoke();
        StopRecording();
        _timer.Dispose();
        foreach (var member in _members.Values)
        {
            member.Session.Dispose();
        }
    }

    private static uint NewSsrc() => BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4)) | 1;

    private sealed class Member(CallSession session, ISignalChannel channel)
    {
        public CallSession Session { get; } = session;

        public ISignalChannel Channel { get; } = channel;

        public string? LastSlots { get; set; }

        public string? LastLayers { get; set; }
    }
}
