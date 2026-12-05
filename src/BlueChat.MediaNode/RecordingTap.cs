using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using BlueChat.Media;

namespace BlueChat.MediaNode;

/// <summary>
/// The recorder's view of a call (spec §6.7, docs/00 D41): decrypted RTP copies of every stream, sent over the recorder's
/// own authenticated WebSocket. Video comes through the SFU like for any receiver — a virtual participant watching every
/// camera and shared screen at the full layer, so the slot forwarders switch layers only at key frames and keep each
/// stream continuous; audio is copied per speaker (all of them, not the three loudest).
/// Binary message, version 1: [1][kind: 0 audio, 1 camera, 2 screen][participant: 16 octets][arrival: 8 octets, µs on the
/// node's clock][RTP packet]. The first message is text: <c>{"v":1,"type":"hello","opus":111,"red":63}</c> (payload types);
/// later text messages are the call's events on the same clock: <c>{"v":1,"type":"speaker","participant":…,"at":µs}</c> when
/// the most prominent voice changes, <c>{"v":1,"type":"screens","participants":[…],"at":µs}</c> when screens start or stop.
/// The recorder sends <c>{"v":1,"type":"keyframe","kind":"camera"|"screen","participant":…}</c> when it waits for a key frame.
/// </summary>
public sealed class RecordingTap
{
    public const string ParticipantId = "recorder";
    public const byte Version = 1;
    public const byte Audio = 0;
    public const byte Camera = 1;
    public const byte Screen = 2;

    private readonly CallRoom _room;
    private readonly Action<byte[]> _send;
    private readonly Action<string> _sendText;
    private readonly long _start = Stopwatch.GetTimestamp();
    private IReadOnlyList<string> _watching = [];

    public RecordingTap(CallRoom room, Action<byte[]> send, Action<string> sendText)
    {
        _room = room;
        _send = send;
        _sendText = sendText;
        room.Room.Join(ParticipantId, CallPermissions.None);
        sendText(JsonSerializer.Serialize(new { v = 1, type = "hello", opus = CallSession.RoomOpusPt, red = CallSession.RoomRedPt }));
        Refresh();
    }

    public long Packets { get; private set; }

    /// <summary>Watches every camera and shared screen at the full layer; new people and screens are added at the end, so the
    /// slots already carrying someone keep carrying them.</summary>
    public void Refresh()
    {
        var people = _room.Sessions.Select(s => s.Participant.Id).Where(id => id != ParticipantId).Order(StringComparer.Ordinal).ToList();
        var wanted = people.Concat(_room.Room.Sharing().Select(id => Room.ScreenPrefix + id)).ToList();
        var list = _watching.Where(wanted.Contains).Concat(wanted.Where(w => !_watching.Contains(w))).ToList();
        _watching = list;
        _room.Room.EnsureVideoSlots(ParticipantId, list.Count);
        _room.Room.Subscribe(ParticipantId, list, list.Select(_ => Room.MaxLayer).ToList());
    }

    public void OnVideo(SlotForwarder slot, ReadOnlySpan<byte> packet)
    {
        var index = _room.Room.EnsureVideoSlots(ParticipantId, 0).ToList().IndexOf(slot);
        if (index < 0 || index >= _watching.Count)
        {
            return;
        }

        var tile = _watching[index];
        var screen = tile.StartsWith(Room.ScreenPrefix, StringComparison.Ordinal);
        Send(screen ? Screen : Camera, screen ? tile[Room.ScreenPrefix.Length..] : tile, packet);
    }

    public void OnAudio(string participantId, ReadOnlySpan<byte> packet) => Send(Audio, participantId, packet);

    /// <summary>The recorder lost a packet of this camera or screen and waits for a key frame: ask its sender (merged).</summary>
    public void KeyFrameFor(bool screen, string participantId)
    {
        var index = _watching.ToList().IndexOf(screen ? Room.ScreenPrefix + participantId : participantId);
        var slots = _room.Room.EnsureVideoSlots(ParticipantId, 0).ToList();
        if (index >= 0 && index < slots.Count)
        {
            _room.KeyFrameForSlot(slots[index]);
        }
    }

    /// <summary>The most prominent voice is now <paramref name="participantId"/>.</summary>
    public void OnSpeaker(string participantId) =>
        _sendText(JsonSerializer.Serialize(new { v = 1, type = "speaker", participant = participantId, at = Now() }));

    /// <summary>These people are sharing their screen now (empty: nobody).</summary>
    public void OnScreens(IReadOnlyList<string> participantIds) =>
        _sendText(JsonSerializer.Serialize(new { v = 1, type = "screens", participants = participantIds, at = Now() }));

    private long Now() => (long)Stopwatch.GetElapsedTime(_start).TotalMicroseconds;

    public void Stop() => _room.Room.Leave(ParticipantId);

    private void Send(byte kind, string participantId, ReadOnlySpan<byte> packet)
    {
        if (!Guid.TryParseExact(participantId, "N", out var participant))
        {
            return;
        }

        var message = new byte[1 + 1 + 16 + 8 + packet.Length];
        message[0] = Version;
        message[1] = kind;
        participant.TryWriteBytes(message.AsSpan(2), bigEndian: true, out _);
        BinaryPrimitives.WriteInt64BigEndian(message.AsSpan(18), Now());
        packet.CopyTo(message.AsSpan(26));
        Packets++;
        _send(message);
    }
}
