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

    /// <summary>A town hall as its audience gets it, kept so that they can rewind (T-1020).</summary>
    private RecordingTap? _rewind;
    private Action? _rewindClosed;

    /// <summary>Who is in the spotlight for everyone, first come first (T-162, T-1024); replaced as a whole under <see cref="_spotlightGate"/>.</summary>
    private IReadOnlyList<string> _spotlights = [];
    private readonly Lock _spotlightGate = new();

    /// <summary>Who a town hall's view-only audience sees (T-334, "Manage what attendees see"); null: everyone on stage.</summary>
    private IReadOnlyList<string>? _onScreen;

    /// <summary>How the audience sees shared content (T-502); null until a producer chooses.</summary>
    private StageChoice? _stageLayout;
    /// <summary>How the audience sees the speakers when nothing is shared (T-854); null until a producer chooses.</summary>
    private StageChoice? _speakerLayout;

    private ref StageChoice? LayoutSlot(string layout) => ref Signals.SpeakerLayouts.Contains(layout) ? ref _speakerLayout : ref _stageLayout;
    /// <summary>On an edge: the origin's call is being recorded.</summary>
    private bool _remoteRecording;
    private readonly ConcurrentDictionary<string, MediaState> _states = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _lastReaction = new(StringComparer.Ordinal);

    // Marks on a shared screen (T-366): whose screen takes them, and the strokes so far (oldest first, at most MaxMarks).
    private const int MaxMarks = 500;
    private readonly object _marksSync = new();
    private string? _annotating;
    private int _rtt;
    private readonly ConcurrentDictionary<string, long> _lastRttText = new(StringComparer.Ordinal);
    private readonly List<(string Participant, Signals.Mark Mark)> _marks = [];
    private readonly ConcurrentDictionary<string, (long Since, int Count)> _markRate = new(StringComparer.Ordinal);
    private string? _lastSpeaker;
    private string _lastSharing = "";
    private readonly SharedScreens _screens = new();

    // A town hall's attendee chat (T-647): the last comments (oldest first, at most Signals.MaxComments), numbered by the origin, and
    // when each person last wrote (one comment a second each). It lives with the room: "Chat isn't available before or after the event".
    private readonly object _commentsSync = new();
    private readonly List<CommentEntry> _comments = [];
    private long _commentNumber;
    private readonly ConcurrentDictionary<string, long> _lastComment = new(StringComparer.Ordinal);

    // Origin (docs/00 D62): the edges this call's streams go to.
    private readonly ConcurrentDictionary<string, RelayTap> _relays = new(StringComparer.Ordinal);

    // Edge: the origin this room's audience watches, and what it says about the people there.
    private RelayUpstream? _upstream;
    private readonly object _remoteSync = new();
    private readonly HashSet<string> _remoteIds = new(StringComparer.Ordinal);
    private IReadOnlyList<RosterEntry> _remoteRoster = [];
    private IReadOnlyList<string> _remoteHands = [];
    private IReadOnlyList<MediaState> _remoteStates = [];
    private readonly ConcurrentDictionary<string, string> _remoteLayers = new(StringComparer.Ordinal);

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
            else if (receiver.Id == RecordingTap.AudienceId)
            {
                _rewind?.OnVideo(slot, packet);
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

    /// <summary>Who is connected now (their participant ids, N format: a second device has its own, T-718).</summary>
    public IReadOnlyList<string> ParticipantIds => [.. _members.Keys];

    /// <summary>The people connected now (user ids, N format), each once however many devices they use (T-718).</summary>
    public IReadOnlyList<string> UserIds => [.. _members.Values.Select(m => m.Session.UserId is "" ? m.Session.Participant.Id : m.Session.UserId).Distinct()];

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
        channel.Send(Signals.Hands(AllHands()));
        channel.Send(Signals.States(AllStates()));
        if (Volatile.Read(ref _spotlights) is { Count: > 0 } spotlights)
        {
            channel.Send(Signals.Spotlight(spotlights));
        }

        if (Volatile.Read(ref _onScreen) is { } shown)
        {
            channel.Send(Signals.OnScreen(shown));
        }

        if (Volatile.Read(ref _stageLayout) is { } stageLayout)
        {
            channel.Send(Signals.StageLayout(stageLayout));
        }

        if (Volatile.Read(ref _speakerLayout) is { } speakerLayout)
        {
            channel.Send(Signals.StageLayout(speakerLayout));
        }

        // Screens already being shared show at once, not only when the next one starts or stops.
        if (_screens.Shown is { Count: > 0 } sharing)
        {
            SendScreens(_members[session.Participant.Id], sharing);
        }

        if (_tap is not null || Volatile.Read(ref _remoteRecording))
        {
            channel.Send(Signals.Recording(true));
        }

        if (Volatile.Read(ref _rtt) == 1)
        {
            channel.Send(Signals.Rtt(true));
        }

        lock (_marksSync)
        {
            if (_annotating is not null)
            {
                channel.Send(Signals.Annotation(_annotating));
                channel.Send(Signals.Marks([.. _marks]));
            }
        }

        lock (_commentsSync)
        {
            if (_comments.Count > 0)
            {
                channel.Send(Signals.Comments(_comments, session.Participant));
            }
        }
    }

    internal void Remove(CallSession session)
    {
        if (_members.TryGetValue(session.Participant.Id, out var member) && member.Session == session && _members.TryRemove(session.Participant.Id, out _))
        {
            session.Dispose();
            Room.Leave(session.Participant.Id);
            foreach (var relay in _relays.Values)
            {
                relay.Leave(session.Participant.Id);
            }

            BroadcastRoster();
            _tap?.Refresh();
            _states.TryRemove(session.Participant.Id, out _);
            SetHand(session.Participant.Id, false); // someone who left has no hand up
            SetSpotlights(now => [.. now.Where(id => id != session.Participant.Id)]); // nor the spotlight

            StopAnnotating(session.Participant.Id); // nor marks on a screen they no longer share
        }
    }

    /// <summary>
    /// The person sharing a screen lets everyone who may react mark it, or stops (T-366; Microsoft Support "What's new in Microsoft Teams",
    /// March 2026, read 2026-12-14: others can annotate a single shared window). Stopping, like the share ending, clears the marks.
    /// </summary>
    internal void Annotate(CallSession session, bool on)
    {
        if (Upstream is not null)
        {
            return; // an edge's audience watches; the origin decides
        }

        var id = session.Participant.Id;
        if (on)
        {
            if (!Room.Sharing().Contains(id) || !session.Participant.Permissions.HasFlag(CallPermissions.Annotate))
            {
                return;
            }

            lock (_marksSync)
            {
                if (_annotating == id)
                {
                    return;
                }

                _annotating = id;
                _marks.Clear();
            }

            Broadcast(Signals.Annotation(id));
            Broadcast(Signals.Marks([]));
            foreach (var relay in _relays.Values)
            {
                relay.Annotation(id);
            }
        }
        else
        {
            StopAnnotating(id);
        }
    }

    private void StopAnnotating(string sharer)
    {
        lock (_marksSync)
        {
            if (_annotating != sharer)
            {
                return;
            }

            _annotating = null;
            _marks.Clear();
        }

        Broadcast(Signals.Annotation(null));
        Broadcast(Signals.Marks([]));
        foreach (var relay in _relays.Values)
        {
            relay.Annotation(null);
        }
    }

    /// <summary>One stroke from someone who may react, while a screen takes marks; at most 30 strokes a second each, the oldest
    /// dropping out past <see cref="MaxMarks"/>.</summary>
    internal void AddMark(CallSession session, Signals.Mark mark)
    {
        var id = session.Participant.Id;
        if (Upstream is not null || !session.Participant.Permissions.HasFlag(CallPermissions.React | CallPermissions.Annotate))
        {
            return;
        }

        var now = Clock.GetTimestamp();
        var rate = _markRate.AddOrUpdate(id, _ => (now, 1),
            (_, seen) => Clock.GetElapsedTime(seen.Since, now) < TimeSpan.FromSeconds(1) ? (seen.Since, seen.Count + 1) : (now, 1));
        if (rate.Count > 30)
        {
            return;
        }

        lock (_marksSync)
        {
            if (_annotating is null)
            {
                return;
            }

            _marks.Add((id, mark));
            if (_marks.Count > MaxMarks)
            {
                _marks.RemoveAt(0);
            }
        }

        Broadcast(Signals.MarkAdded(id, mark));
        foreach (var relay in _relays.Values)
        {
            relay.Mark(id, mark);
        }
    }

    private readonly ConcurrentDictionary<string, (long Since, int Count)> _pointerRate = new(StringComparer.Ordinal);

    /// <summary>The laser pointer (T-789; Microsoft Support "Laser point or draw on PowerPoint slides in Microsoft Teams meetings"): whoever may
    /// mark the shared screen points at it; passed on at most 30 times a second each, never kept.</summary>
    internal void Point(CallSession session, Signals.Mark laser)
    {
        var id = session.Participant.Id;
        if (Upstream is not null || !session.Participant.Permissions.HasFlag(CallPermissions.React | CallPermissions.Annotate))
        {
            return;
        }

        var now = Clock.GetTimestamp();
        var rate = _pointerRate.AddOrUpdate(id, _ => (now, 1),
            (_, seen) => Clock.GetElapsedTime(seen.Since, now) < TimeSpan.FromSeconds(1) ? (seen.Since, seen.Count + 1) : (now, 1));
        lock (_marksSync)
        {
            if (_annotating is null || (rate.Count > 30 && laser.Points.Count != 0))
            {
                return;
            }
        }

        Broadcast(Signals.Laser(id, laser.Points, laser.Color));
        foreach (var relay in _relays.Values)
        {
            relay.Laser(id, laser);
        }
    }

    /// <summary>The person sharing, or an organiser, wipes the screen's marks.</summary>
    internal void ClearMarks(CallSession session)
    {
        lock (_marksSync)
        {
            if (Upstream is not null || _annotating is null
                || (_annotating != session.Participant.Id && !session.Participant.Permissions.HasFlag(CallPermissions.Moderate)))
            {
                return;
            }

            _marks.Clear();
        }

        Broadcast(Signals.Marks([]));
        foreach (var relay in _relays.Values)
        {
            relay.Marks([]);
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
        if (!_keyFrames.GetOrAdd(ssrc, _ => new KeyFrameRequests(Clock)).Due())
        {
            return;
        }

        if (_members.TryGetValue(senderId, out var sender))
        {
            sender.Session.SendPli(ssrc);
        }
        else if (IsRemote(senderId))
        {
            _upstream?.Send(new RelayProtocol.Message(RelayProtocol.Version, "keyframe", Ssrc: ssrc)); // the origin asks the sender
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
            // Organisers and presenters lower others' hands (T-154): presenting is the right to share, which attendees lack.
            if (up || !LowersHands(session.Participant.Permissions))
            {
                return;
            }

            SetHand(participant, false);
            return;
        }

        // A meeting that doesn't allow raised hands (T-704): an attendee's hand stays down.
        if (up && session.Participant.Permissions.HasFlag(CallPermissions.NoHand))
        {
            return;
        }

        SetHand(session.Participant.Id, up);
    }

    /// <summary>Organisers, and presenters unless their organisation limits them (T-665).</summary>
    private static bool LowersHands(CallPermissions permissions) =>
        permissions.HasFlag(CallPermissions.Moderate) || (permissions.HasFlag(CallPermissions.ScreenShare) && !permissions.HasFlag(CallPermissions.HandsOff));

    /// <summary>Lowers everyone's hand at once (T-377): organisers and presenters, as for one other person's hand.</summary>
    internal void LowerHands(CallSession session)
    {
        if (!LowersHands(session.Participant.Permissions))
        {
            return;
        }

        lock (_hands)
        {
            if (_hands.Count == 0)
            {
                return;
            }

            _hands.Clear();
        }

        foreach (var relay in _relays.Values)
        {
            relay.Hands([]);
        }

        Broadcast(Signals.Hands(AllHands()));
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

        foreach (var relay in _relays.Values)
        {
            relay.Hands(hands);
        }

        Broadcast(Signals.Hands(AllHands()));
    }

    /// <summary>
    /// Puts someone in the room in the spotlight for everyone beside those already there, or takes them out (T-162, T-1024; Microsoft Support
    /// "Spotlight someone's video in Microsoft Teams meetings", read 2026-12-28: "you can choose up to seven people's video feeds (including your
    /// own)"). No participant ends every spotlight ("Stop all spotlights"). One more than fits changes nothing.
    /// </summary>
    internal void Spotlight(CallSession session, string? participant, bool on)
    {
        // Organisers and presenters spotlight anyone (T-720); the one in the spotlight may leave it themselves (T-680, Microsoft Support "Use video in
        // Microsoft Teams", read 2026-12-15: "People can also exit the spotlight themselves by selecting Exit spotlight").
        var leavingIt = participant == session.Participant.Id && !on;
        if (((session.Participant.Permissions & (CallPermissions.Moderate | CallPermissions.Spotlight)) == 0 && !leavingIt)
            || (participant is not null && on && !_members.ContainsKey(participant)))
        {
            return;
        }

        SetSpotlights(now => participant is null ? []
            : !on ? [.. now.Where(id => id != participant)]
            : now.Contains(participant) || now.Count >= Signals.MaxSpotlights ? now
            : [.. now, participant]);
    }

    /// <summary>Changes who is in the spotlight and tells everyone when it did; one change at a time, so the last word sent is the last one made.</summary>
    private void SetSpotlights(Func<IReadOnlyList<string>, IReadOnlyList<string>> change)
    {
        lock (_spotlightGate)
        {
            var next = change(_spotlights);
            if (next.SequenceEqual(_spotlights))
            {
                return;
            }

            Volatile.Write(ref _spotlights, next);
            Broadcast(Signals.Spotlight(next));
            foreach (var relay in _relays.Values)
            {
                relay.Spotlight(next);
            }
        }
    }

    /// <summary>
    /// Chooses who a town hall's view-only audience sees (T-334; Microsoft Support "Manage what attendees see in Microsoft Teams", read
    /// 2026-12-13): organisers and those given production control. Off screen is not muted ("their mics won't be muted automatically"):
    /// only the audience's roster, and so their tiles, change. Null shows everyone on stage again.
    /// </summary>
    internal void OnScreen(CallSession session, IReadOnlyList<string>? participants)
    {
        if ((session.Participant.Permissions & (CallPermissions.Moderate | CallPermissions.Produce)) == 0)
        {
            return;
        }

        SetOnScreen(participants);
        foreach (var relay in _relays.Values)
        {
            relay.OnScreen(participants);
        }
    }

    /// <summary>How the audience sees shared content (T-502): organisers and producers, like who is on screen.</summary>
    internal void StageLayout(CallSession session, string layout)
    {
        if ((session.Participant.Permissions & (CallPermissions.Moderate | CallPermissions.Produce)) == 0)
        {
            return;
        }

        var choice = new StageChoice(layout, session.DisplayName);
        if (Interlocked.Exchange(ref LayoutSlot(layout), choice) != choice)
        {
            Broadcast(Signals.StageLayout(choice));
            foreach (var relay in _relays.Values)
            {
                relay.StageLayout(choice);
            }
        }
    }

    private void SetOnScreen(IReadOnlyList<string>? participants)
    {
        Volatile.Write(ref _onScreen, participants);
        Broadcast(Signals.OnScreen(participants));
        BroadcastRoster();
        var sharing = _screens.Shown;
        _rewind?.OnScreens(sharing.ToList());
        foreach (var member in _members.Values)
        {
            SendScreens(member, sharing);
        }
    }

    /// <summary>
    /// Who is sharing a screen, as this member may see it: a view-only audience sees a shared screen only once a producer brought it on
    /// screen (<c>screen:&lt;id&gt;</c>, T-334: "Shared screens first appear in Manage screen as a preview").
    /// </summary>
    private void SendScreens(Member member, IReadOnlyList<string> sharing)
    {
        var shown = Volatile.Read(ref _onScreen);
        member.Channel.Send(Signals.Screens(shown is null || CanSend(member.Session.Participant)
            ? sharing
            : [.. sharing.Where(id => shown.Contains("screen:" + id))]));
    }

    /// <summary>A reaction for everyone's screen (T-155): with the right to react, at most one every 300 ms per person.</summary>
    /// <summary>
    /// Turns real-time text on (T-639; Microsoft Support "Real-Time Text (RTT) In Microsoft Teams", read 2026-12-15: "When RTT is turned on,
    /// it'll be turned on for everyone in the meeting. It can't be turned off unless everyone leaves the meeting and rejoins"): it stays
    /// on until the room empties. Not for a cascaded audience ("RTT is currently unavailable in Teams webinars and town halls").
    /// </summary>
    internal void RealTimeText(CallSession session)
    {
        if (Upstream is not null || !session.Participant.Permissions.HasFlag(CallPermissions.RealTimeText)
            || Interlocked.CompareExchange(ref _rtt, 1, 0) != 0)
        {
            return;
        }

        Broadcast(Signals.Rtt(true));
    }

    /// <summary>What someone types, "character by character as it's typed, without needing to press send"; at most 20 updates a second
    /// each, but always the one that ends a message.</summary>
    internal void RealTimeTextTyped(CallSession session, string text, bool done)
    {
        var now = Clock.GetTimestamp();
        var id = session.Participant.Id;
        if (Volatile.Read(ref _rtt) != 1 || !session.Participant.Permissions.HasFlag(CallPermissions.RealTimeText)
            || (!done && _lastRttText.TryGetValue(id, out var last) && Clock.GetElapsedTime(last, now) < TimeSpan.FromMilliseconds(50)))
        {
            return;
        }

        _lastRttText[id] = now;
        Broadcast(Signals.RttText(id, text, done));
    }

    /// <summary>A comment for a town hall's attendee chat (T-647): with the right to comment, at most one a second each. An edge passes it to
    /// the origin, which numbers it and sends it to everyone.</summary>
    internal void Comment(CallSession session, string text)
    {
        var id = session.Participant.Id;
        if (!session.Participant.Permissions.HasFlag(CallPermissions.Comment) || !MayComment(id))
        {
            return;
        }

        var masked = session.Participant.Permissions.HasFlag(CallPermissions.Masked) ? true : (bool?)null;
        if (Upstream is { } upstream)
        {
            upstream.Send(new RelayProtocol.Message(RelayProtocol.Version, "comment", Comment: new CommentEntry(0, id, session.DisplayName, text, 0, masked)));
            return;
        }

        AddComment(id, session.DisplayName, text, masked);
    }

    /// <summary>A comment from an edge's audience (origin side).</summary>
    internal void RelayedComment(string participantId, string name, string text, bool masked)
    {
        if (MayComment(participantId))
        {
            AddComment(participantId, name, text, masked ? true : null);
        }
    }

    private bool MayComment(string participantId)
    {
        var now = Clock.GetTimestamp();
        if (_lastComment.TryGetValue(participantId, out var last) && Clock.GetElapsedTime(last, now) < TimeSpan.FromSeconds(1))
        {
            return false;
        }

        _lastComment[participantId] = now;
        return true;
    }

    private void AddComment(string participantId, string name, string text, bool? masked)
    {
        CommentEntry entry;
        lock (_commentsSync)
        {
            entry = new CommentEntry(++_commentNumber, participantId, name, text, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), masked);
            KeepComment(entry);
        }

        SendComment(entry);
        foreach (var relay in _relays.Values)
        {
            relay.Comment(entry);
        }
    }

    private void KeepComment(CommentEntry entry)
    {
        _comments.Add(entry);
        if (_comments.Count > Signals.MaxComments)
        {
            _comments.RemoveRange(0, _comments.Count - Signals.MaxComments);
        }
    }

    private void SendComment(CommentEntry entry)
    {
        foreach (var member in _members.Values)
        {
            member.Channel.Send(Signals.Comment(entry, member.Session.Participant));
        }
    }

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
        foreach (var relay in _relays.Values)
        {
            relay.Reaction(id, reaction);
        }

        _upstream?.Send(new RelayProtocol.Message(RelayProtocol.Version, "reaction", id, Reaction: reaction));
    }

    /// <summary>A reaction from an edge's audience: everyone here and at the other edges sees it (BlueChat's set or a branded one, one per 300 ms each).</summary>
    internal void RelayedReaction(RelayTap from, string participantId, string reaction)
    {
        var now = Clock.GetTimestamp();
        if (!Signals.IsReaction(reaction)
            || (_lastReaction.TryGetValue(participantId, out var last) && Clock.GetElapsedTime(last, now) < TimeSpan.FromMilliseconds(300)))
        {
            return;
        }

        _lastReaction[participantId] = now;
        Broadcast(Signals.Reaction(participantId, reaction));
        foreach (var relay in _relays.Values.Where(r => r != from))
        {
            relay.Reaction(participantId, reaction);
        }
    }

    /// <summary>My microphone and camera as I say (T-157); the list goes to everyone when it changes.</summary>
    internal void State(CallSession session, bool mic, bool camera, bool beside = false, string? side = null, int? size = null)
    {
        // Beside the content (T-503) only means something with a camera on and a screen shared, and only from someone allowed to share;
        // its side and size (T-717) only with it.
        var shows = beside && camera && session.Participant.Permissions.HasFlag(CallPermissions.ScreenShare);
        var state = new MediaState(session.Participant.Id, mic, camera, shows ? true : null, shows ? side : null, shows ? size : null);
        if (_states.TryGetValue(state.Id, out var previous) && previous == state)
        {
            return;
        }

        _states[state.Id] = state;
        var local = _states.Values.OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
        foreach (var relay in _relays.Values)
        {
            relay.States(local);
        }

        Broadcast(Signals.States(AllStates()));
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

            _tap.OnScreens(_screens.Shown.ToList());
            AnnounceRecording(true);
            return true;
        }
    }

    /// <summary>Starts sending what the audience gets to the recorder that keeps it for rewinding (T-1020), beside any recording; false when one does already.</summary>
    internal bool StartRewind(Action<byte[]> send, Action<string> sendText, Action closed)
    {
        lock (_hands)
        {
            if (_rewind is not null)
            {
                return false;
            }

            _rewindClosed = closed;
            _rewind = new RecordingTap(this, send, sendText, asAudience: true);
            if (_lastSpeaker is { } speaker)
            {
                _rewind.OnSpeaker(speaker);
            }

            _rewind.OnScreens(_screens.Shown.ToList());
            return true;
        }
    }

    internal void StopRewind()
    {
        lock (_hands)
        {
            _rewind?.Stop();
            _rewind = null;
            _rewindClosed = null;
        }
    }

    /// <summary>The audience has this person's camera on screen: on stage, and chosen when producers chose who shows (T-334).</summary>
    internal bool AudienceSees(string participantId) => OnStage(participantId) && (Volatile.Read(ref _onScreen) is not { } shown || shown.Contains(participantId));

    /// <summary>The audience has this person's shared screen (T-334: once producers choose, only a screen they brought on).</summary>
    internal bool AudienceSeesScreen(string participantId) => OnStage(participantId)
        && (Volatile.Read(ref _onScreen) is not { } shown || shown.Contains("screen:" + participantId));

    private bool OnStage(string participantId) => _members.TryGetValue(participantId, out var member) && CanSend(member.Session.Participant);

    internal void StopRecording()
    {
        lock (_hands)
        {
            var was = _tap;
            _tap?.Stop();
            _tap = null;
            _recordingClosed = null;
            if (was is not null)
            {
                AnnounceRecording(false);
            }
        }
    }

    /// <summary>Everyone here and every edge learns the recording started or stopped (BUG-118: guests have no other way).</summary>
    private void AnnounceRecording(bool on)
    {
        Broadcast(Signals.Recording(on));
        foreach (var relay in _relays.Values)
        {
            relay.Recording(on);
        }
    }

    /// <summary>A recorder is connected to this call (spec §6.7).</summary>
    public bool Recording => _tap is not null;

    /// <summary>
    /// A packet from someone in this room, in the room's form: the recorder gets every speaker's audio (not only the loudest),
    /// each edge gets what it may forward (docs/00 D62), then the room's receivers. True when a key frame is wanted from it.
    /// </summary>
    internal bool Ingress(string participantId, uint ssrc, ReadOnlySpan<byte> packet, bool keyFrame, bool video, int level)
    {
        if (!video)
        {
            _tap?.OnAudio(participantId, packet);
            // Off screen is still heard (T-334), but only what everyone may hear: not someone muted by an organiser.
            if (_rewind is { } rewind && OnStage(participantId) && Room.Forwardable(participantId, ssrc))
            {
                rewind.OnAudio(participantId, packet);
            }

        }

        if (!_relays.IsEmpty && Room.Forwardable(participantId, ssrc))
        {
            foreach (var relay in _relays.Values)
            {
                relay.OnPacket(participantId, ssrc, packet, keyFrame, video, level);
            }
        }

        return Room.OnRtp(participantId, packet, keyFrame, video, level, DeliverDelegate);
    }

    /// <summary>An edge connected (docs/00 D62): it learns who is here, their hands, states and the spotlight.</summary>
    internal void AddRelay(RelayTap relay)
    {
        // One tap per Relay ticket: the edge reconnecting with it replaces the half-open old one (closed, not left mute).
        if (_relays.TryRemove(relay.Id, out var previous))
        {
            previous.Close();
        }

        _relays[relay.Id] = relay;
        relay.Roster(LocalRoster());
        lock (_hands)
        {
            relay.Hands([.. _hands]);
        }

        relay.States([.. _states.Values.OrderBy(s => s.Id, StringComparer.Ordinal)]);
        if (Volatile.Read(ref _spotlights) is { Count: > 0 } spotlights)
        {
            relay.Spotlight(spotlights);
        }

        if (Volatile.Read(ref _onScreen) is { } shown)
        {
            relay.OnScreen(shown);
        }

        if (Volatile.Read(ref _stageLayout) is { } stageLayout)
        {
            relay.StageLayout(stageLayout);
        }

        if (Volatile.Read(ref _speakerLayout) is { } speakerLayout)
        {
            relay.StageLayout(speakerLayout);
        }

        if (_tap is not null)
        {
            relay.Recording(true);
        }

        lock (_marksSync)
        {
            if (_annotating is not null)
            {
                relay.Annotation(_annotating);
                relay.Marks([.. _marks]);
            }
        }

        lock (_commentsSync)
        {
            if (_comments.Count > 0)
            {
                relay.Comments([.. _comments]);
            }
        }
    }

    internal void RemoveRelay(RelayTap relay) => _relays.TryRemove(new KeyValuePair<string, RelayTap>(relay.Id, relay));

    /// <summary>Edges connected to this call now.</summary>
    public IReadOnlyCollection<RelayTap> Relays => _relays.Values.ToList();

    /// <summary>The origin this room's audience watches (null: this node hosts the call).</summary>
    public RelayUpstream? Upstream => Volatile.Read(ref _upstream);

    /// <summary>
    /// A viewer's ticket names the call's origin (docs/00 D62): the first one opens the relay to it, later ones renew its ticket.
    /// </summary>
    internal void UseUpstream(string url, string ticket, UpstreamConnector connector, ILogger? log)
    {
        lock (_remoteSync)
        {
            if (_disposed)
            {
                return;
            }

            if (_upstream is { } existing)
            {
                existing.Renew(url, ticket);
                return;
            }

            _upstream = new RelayUpstream(this, url, ticket, connector, log);
        }
    }

    private bool _disposed;

    private bool IsRemote(string participantId)
    {
        lock (_remoteSync)
        {
            return _remoteIds.Contains(participantId);
        }
    }

    /// <summary>What the origin says (edge side).</summary>
    internal void OnUpstreamMessage(RelayProtocol.Message message)
    {
        switch (message.Type)
        {
            case "publish" when message is { Participant: { Length: 32 } who, Ssrc: { } ssrc, Kind: "audio" or "video" }:
                lock (_remoteSync)
                {
                    if (_remoteIds.Add(who))
                    {
                        // What the origin forwards it has allowed already.
                        Room.Join(who, CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare);
                    }
                }

                Room.Publish(who, ssrc, message.Kind == "audio" ? MediaKind.Audio : MediaKind.Video, message.Screen == true, message.Layer ?? -1);
                break;
            case "leave" when message.Participant is { } who:
                bool known;
                lock (_remoteSync)
                {
                    known = _remoteIds.Remove(who);
                }

                if (known)
                {
                    Room.Leave(who);
                    _remoteLayers.TryRemove(who, out _);
                }

                break;
            case "roster":
                lock (_remoteSync)
                {
                    _remoteRoster = message.People ?? [];
                }

                BroadcastRoster();
                break;
            case "hands":
                lock (_remoteSync)
                {
                    _remoteHands = message.Hands ?? [];
                }

                Broadcast(Signals.Hands(AllHands()));
                break;
            case "states":
                lock (_remoteSync)
                {
                    _remoteStates = message.States ?? [];
                }

                Broadcast(Signals.States(AllStates()));
                break;
            case "onscreen":
                SetOnScreen(message.On == true ? message.Shown ?? [] : null);
                break;
            case "stagelayout" when message.Layout is { } layout && Signals.StageLayouts.Contains(layout):
                var chosen = new StageChoice(layout, message.By ?? "");
                Volatile.Write(ref LayoutSlot(layout), chosen);
                Broadcast(Signals.StageLayout(chosen));
                break;
            case "spotlight":
                SetSpotlights(_ => message.Shown ?? []);
                break;
            case "recording":
                Volatile.Write(ref _remoteRecording, message.On == true);
                Broadcast(Signals.Recording(message.On == true));
                break;
            case "reaction" when message is { Participant: { } who, Reaction: { } reaction }:
                Broadcast(Signals.Reaction(who, reaction));
                break;
            // The origin's attendee chat (T-647): one comment, or all of them when this edge connects.
            case "comment" when message.Comment is { } comment:
                lock (_commentsSync)
                {
                    KeepComment(comment);
                }

                SendComment(comment);
                break;
            case "comments" when message.Comments is { } comments:
                lock (_commentsSync)
                {
                    _comments.Clear();
                    foreach (var comment in comments.TakeLast(Signals.MaxComments))
                    {
                        _comments.Add(comment);
                    }
                }

                foreach (var member in _members.Values)
                {
                    lock (_commentsSync)
                    {
                        member.Channel.Send(Signals.Comments(_comments, member.Session.Participant));
                    }
                }

                break;
            case "annotation":
                lock (_marksSync)
                {
                    _annotating = message.Participant;
                    _marks.Clear();
                }

                Broadcast(Signals.Annotation(message.Participant));
                Broadcast(Signals.Marks([]));
                break;
            case "pointer" when message is { Participant: { } pointing, Mark: { } laser }:
                Broadcast(Signals.Laser(pointing, laser.Points, laser.Color));
                break;
            case "mark" when message is { Participant: { } who, Mark: { } mark }:
                lock (_marksSync)
                {
                    if (_annotating is null)
                    {
                        break;
                    }

                    _marks.Add((who, mark));
                    if (_marks.Count > MaxMarks)
                    {
                        _marks.RemoveAt(0);
                    }
                }

                Broadcast(Signals.MarkAdded(who, mark));
                break;
            case "marks":
                List<(string, Signals.Mark)> all = [.. (message.Marks ?? []).TakeLast(MaxMarks).Select(m => (m.Participant, m.Mark))];
                lock (_marksSync)
                {
                    _marks.Clear();
                    _marks.AddRange(all);
                }

                Broadcast(Signals.Marks(all));
                break;
        }
    }

    /// <summary>A packet from the origin (edge side): forwarded here like any sender's.</summary>
    internal void OnUpstreamPacket(ReadOnlySpan<byte> message)
    {
        if (!RelayProtocol.TryReadPacket(message, out var who, out var keyFrame, out var video, out var level, out var offset) || !IsRemote(who))
        {
            return;
        }

        var rtp = message[offset..];
        if (Room.OnRtp(who, rtp, keyFrame, video, level, DeliverDelegate))
        {
            KeyFrameFromSender(who, RelayProtocol.SsrcOf(rtp));
        }
    }

    /// <summary>The relay dropped (edge side): the origin's people go until it is back.</summary>
    internal void UpstreamLost()
    {
        List<string> gone;
        lock (_remoteSync)
        {
            gone = [.. _remoteIds];
            _remoteIds.Clear();
            _remoteRoster = [];
            _remoteHands = [];
            _remoteStates = [];
        }

        foreach (var who in gone)
        {
            Room.Leave(who);
        }

        _remoteLayers.Clear();
        BroadcastRoster();
        Broadcast(Signals.Hands(AllHands()));
        Broadcast(Signals.States(AllStates()));
        bool marking;
        lock (_marksSync)
        {
            marking = _annotating is not null;
            _annotating = null;
            _marks.Clear();
        }

        if (marking)
        {
            Broadcast(Signals.Annotation(null)); // the origin says again once the relay is back
            Broadcast(Signals.Marks([]));
        }
    }

    private string[] AllHands()
    {
        lock (_hands)
        {
            lock (_remoteSync)
            {
                return [.. _remoteHands, .. _hands.Where(h => !_remoteHands.Contains(h))];
            }
        }
    }

    private MediaState[] AllStates()
    {
        lock (_remoteSync)
        {
            return [.. _remoteStates.Concat(_states.Values).DistinctBy(s => s.Id).OrderBy(s => s.Id, StringComparer.Ordinal)];
        }
    }

    private List<RosterEntry> LocalRoster() => _members.Values.Select(m => new RosterEntry(m.Session.Participant.Id, m.Session.DisplayName,
        m.Session.Participant.Permissions.HasFlag(CallPermissions.Masked) ? true : null)).ToList();

    /// <summary>The recorder waits for a key frame of someone's camera or screen (its PLI, docs/00 D45).</summary>
    internal void RecorderWantsKeyFrame(bool screen, string participantId, bool asAudience = false) => (asAudience ? _rewind : _tap)?.KeyFrameFor(screen, participantId);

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

        if (command is { Action: NodeAction.Caption, Text: { } caption, Sequence: { } sequence })
        {
            Broadcast(Signals.Caption(sequence, caption));
            return;
        }

        if (command.Participant is not { } person)
        {
            return;
        }

        // Every device of the person (T-718): removed, muted or given new rights on each of them.
        foreach (var target in _members.Values.Where(m => m.Session.Participant.Id == person || m.Session.UserId == person).ToList())
        {
            Apply(command, target);
        }
    }

    private void Apply(NodeCommand command, Member target)
    {
        var id = target.Session.Participant.Id;
        switch (command.Action)
        {
            case NodeAction.Mute:
                Room.ForceMute(id);
                target.Channel.Send(Signals.Muted());
                break;
            case NodeAction.Permissions:
                var wasMasked = target.Session.Participant.Permissions.HasFlag(CallPermissions.Masked);
                Room.SetPermissions(id, command.Permissions!.Value);
                target.Channel.Send(Signals.Permissions(command.Permissions.Value));
                // Raised hands turned off while the meeting is on (T-704): an attendee's raised hand comes down.
                if (command.Permissions.Value.HasFlag(CallPermissions.NoHand))
                {
                    SetHand(id, false);
                }
                // Made a presenter in a meeting that hides attendee names (T-507): their name shows, and they see everyone's.
                if (wasMasked != command.Permissions.Value.HasFlag(CallPermissions.Masked))
                {
                    BroadcastRoster();
                }

                _rewind?.Refresh(); // on stage or off it now
                _rewind?.OnScreens(_screens.Shown.ToList());
                break;
            case NodeAction.Remove:
                Disconnect(target, "removed");
                break;
            case NodeAction.Restart:
                Disconnect(target, "restarting");
                break;
            case NodeAction.Rename when command.Name is { } name && name != target.Session.DisplayName:
                target.Session.DisplayName = name;
                BroadcastRoster();
                break;
        }
    }

    /// <summary>Media stops at once; the socket closes with the reason the browser shows.</summary>
    /// <summary>
    /// "Leave on all my devices" (T-718; Microsoft Support "Join a Microsoft Teams meeting on a second device", read 2026-12-16:
    /// "Ensure your privacy by leaving your meeting from all the devices you joined on with one tap."): every connection of this person.
    /// </summary>
    internal void LeaveEverywhere(CallSession session)
    {
        var user = session.UserId is "" ? session.Participant.Id : session.UserId;
        foreach (var member in _members.Values.Where(m => (m.Session.UserId is "" ? m.Session.Participant.Id : m.Session.UserId) == user).ToList())
        {
            Disconnect(member, "leftall");
        }
    }

    private void Disconnect(Member member, string reason)
    {
        Remove(member.Session);
        member.Channel.Close(reason);
    }

    internal void Watch(CallSession session, IReadOnlyList<string> participants, IReadOnlyList<int>? layers = null)
    {
        // Voices only (T-592): no video slot and no shared screen, whatever the browser asks for.
        if (session.Participant.Permissions.HasFlag(CallPermissions.AudioOnly))
        {
            participants = [];
            layers = null;
        }

        // No video either way (T-671): shared screens only.
        if (session.Participant.Permissions.HasFlag(CallPermissions.NoVideo))
        {
            var kept = participants.Select((tile, i) => (tile, i)).Where(t => t.tile.StartsWith(Room.ScreenPrefix, StringComparison.Ordinal)).ToList();
            layers = layers is null ? null : kept.Where(t => t.i < layers.Count).Select(t => layers[t.i]).ToList();
            participants = kept.Select(t => t.tile).ToList();
        }

        Room.Subscribe(session.Participant.Id, participants, layers);
        SendSlots(session.Participant.Id, force: true);
    }

    private long _ticks;

    /// <summary>The person starts or stops sharing a screen (T-959): starting again a moment after stopping is a new share, not the old one going on.</summary>
    internal void Share(CallSession session, bool on) => _screens.Told(session.Participant.Id, on);

    private void OnTick()
    {
        if (Room.RefreshAudio() && Room.Speakers.Dominant is { } speaker && speaker != _lastSpeaker)
        {
            _lastSpeaker = speaker;
            _tap?.OnSpeaker(speaker);
            _rewind?.OnSpeaker(speaker);
            foreach (var member in _members.Values)
            {
                member.Channel.Send(Signals.Speaker(speaker));
            }
        }

        // An edge shows what its origin lets through: only the origin knows what each presenter may do.
        var stop = _screens.Update(Room.Sharing(), id => Upstream is not null || !_members.TryGetValue(id, out var sharer)
            || sharer.Session.Participant.Permissions.HasFlag(CallPermissions.ShareTogether));
        var sharing = _screens.Shown;
        foreach (var id in stop)
        {
            if (_members.TryGetValue(id, out var member))
            {
                member.Channel.Send(Signals.StopShare(sharing[^1]));
            }
        }

        if (string.Join(",", sharing) is var sharingKey && sharingKey != _lastSharing)
        {
            _lastSharing = sharingKey;
            if (Upstream is null && Volatile.Read(ref _annotating) is { } annotating && !sharing.Contains(annotating))
            {
                StopAnnotating(annotating); // the shared screen went: so do its marks
            }

            _tap?.Refresh(); // a screen started or stopped: the recorder watches it too
            _tap?.OnScreens(sharing.ToList());
            _rewind?.Refresh();
            _rewind?.OnScreens(sharing.ToList());
            foreach (var member in _members.Values)
            {
                SendScreens(member, sharing);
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
                // The layers an edge's viewers use count too (docs/00 D62).
                foreach (var relay in _relays.Values)
                {
                    if (relay.Watched(id) is { } far)
                    {
                        for (var layer = 0; layer < watched.Length && layer < far.Length; layer++)
                        {
                            watched[layer] |= far[layer];
                        }
                    }
                }

                var key = string.Concat(watched.Select(w => w ? '1' : '0'));
                if (watched.Length > 0 && key != member.LastLayers)
                {
                    member.LastLayers = key;
                    member.Channel.Send(Signals.Layers(watched));
                }
            }

            // Edge: the origin learns which layers of its people this audience uses.
            if (Volatile.Read(ref _upstream) is { } upstream)
            {
                List<string> remote;
                lock (_remoteSync)
                {
                    remote = [.. _remoteIds];
                }

                foreach (var id in remote)
                {
                    var watched = Room.WatchedLayers(id);
                    var key = string.Concat(watched.Select(w => w ? '1' : '0'));
                    if (watched.Length > 0 && _remoteLayers.GetValueOrDefault(id) != key)
                    {
                        _remoteLayers[id] = key;
                        upstream.Send(new RelayProtocol.Message(RelayProtocol.Version, "layers", id, Watched: watched));
                    }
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
        var local = LocalRoster();
        foreach (var relay in _relays.Values)
        {
            relay.Roster(local);
        }

        List<RosterEntry> roster;
        lock (_remoteSync)
        {
            roster = [.. _remoteRoster.Where(r => local.All(l => l.Id != r.Id)), .. local];
        }

        // A view-only audience (no microphone, camera or screen) sees the stage and themselves, not each other (town halls, D61):
        // one roster for all of them plus their own line, instead of everyone's name to everyone.
        var stage = roster.Where(r => _members.TryGetValue(r.Id, out var m) ? CanSend(m.Session.Participant) : true).ToList();
        // Producers chose who is on screen (T-334): the audience sees only them.
        if (Volatile.Read(ref _onScreen) is { } shown)
        {
            stage = [.. stage.Where(r => shown.Contains(r.Id))];
        }

        var fullMessage = Signals.Roster(roster);
        foreach (var member in _members.Values)
        {
            var participant = member.Session.Participant;
            var seen = CanSend(participant) ? roster : [.. stage, .. roster.Where(r => r.Id == participant.Id && !stage.Contains(r))];
            // Hidden attendee names (T-507): an attendee gets no name for the other hidden attendees.
            member.Channel.Send(participant.Permissions.HasFlag(CallPermissions.Masked) ? Signals.Roster([.. seen.Select(r => r.For(participant))])
                : ReferenceEquals(seen, roster) ? fullMessage : Signals.Roster(seen));
        }

        _rewind?.Refresh(); // who the audience sees changed
    }

    private static bool CanSend(Participant participant) =>
        (participant.Permissions & (CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare)) != 0;

    public void Dispose()
    {
        RelayUpstream? upstream;
        lock (_remoteSync)
        {
            _disposed = true;
            upstream = _upstream;
            _upstream = null;
        }

        upstream?.Dispose();
        foreach (var relay in _relays.Values)
        {
            relay.Close();
        }

        _recordingClosed?.Invoke();
        StopRecording();
        _rewindClosed?.Invoke();
        StopRewind();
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
