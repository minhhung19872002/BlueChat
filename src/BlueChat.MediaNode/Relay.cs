using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using BlueChat.Media;

namespace BlueChat.MediaNode;

/// <summary>
/// Cascading between media nodes (docs/00 D62): the node hosting a call (origin) sends its streams to another node (edge) that
/// serves part of the audience, over one WebSocket the edge opens to the origin's relay socket with a Relay ticket.
/// Packets are the room's own form (decrypted, header extensions blanked, audio payload types normalised), so the edge's room
/// forwards them like any sender's. Binary, version 1: [1][flags: 1 key frame, 2 video][audio level, 0xFF none][participant:
/// 16 octets][RTP packet]. Text: JSON <c>{"v":1,"type":…}</c> — origin to edge: publish (a stream, before its first packet),
/// leave, roster, hands, states, spotlight, stagelayout (T-502), reaction, annotation, mark, marks (T-366); edge to origin: keyframe (merged per stream), layers (the simulcast
/// layers the edge's viewers use of someone), reaction (from the edge's audience).
/// </summary>
public static class RelayProtocol
{
    public const byte Version = 1;
    public const int HeaderLength = 1 + 1 + 1 + 16;
    private const byte KeyFrame = 1;
    private const byte Video = 2;

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public sealed record Message(
        [property: JsonPropertyName("v")] int V,
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("participant")] string? Participant = null,
        [property: JsonPropertyName("ssrc")] uint? Ssrc = null,
        [property: JsonPropertyName("kind")] string? Kind = null,
        [property: JsonPropertyName("screen")] bool? Screen = null,
        [property: JsonPropertyName("layer")] int? Layer = null,
        [property: JsonPropertyName("people")] IReadOnlyList<RosterEntry>? People = null,
        [property: JsonPropertyName("hands")] IReadOnlyList<string>? Hands = null,
        [property: JsonPropertyName("states")] IReadOnlyList<MediaState>? States = null,
        [property: JsonPropertyName("watched")] IReadOnlyList<bool>? Watched = null,
        [property: JsonPropertyName("reaction")] string? Reaction = null,
        [property: JsonPropertyName("on")] bool? On = null,
        [property: JsonPropertyName("shown")] IReadOnlyList<string>? Shown = null,
        [property: JsonPropertyName("mark")] Signals.Mark? Mark = null,
        [property: JsonPropertyName("marks")] IReadOnlyList<MarkEntry>? Marks = null,
        [property: JsonPropertyName("layout")] string? Layout = null,
        [property: JsonPropertyName("by")] string? By = null,
        [property: JsonPropertyName("comment")] CommentEntry? Comment = null,
        [property: JsonPropertyName("comments")] IReadOnlyList<CommentEntry>? Comments = null);

    /// <summary>A stroke on the shared screen and who drew it (T-366).</summary>
    public sealed record MarkEntry([property: JsonPropertyName("participant")] string Participant, [property: JsonPropertyName("mark")] Signals.Mark Mark);

    public static string Write(Message message) => JsonSerializer.Serialize(message, Json);

    public static Message? Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            return JsonSerializer.Deserialize<Message>(json, Json) is { V: Version, Type.Length: > 0 } message ? message : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static byte[] Packet(string participantId, ReadOnlySpan<byte> rtp, bool keyFrame, bool video, int level)
    {
        var message = new byte[HeaderLength + rtp.Length];
        message[0] = Version;
        message[1] = (byte)((keyFrame ? KeyFrame : 0) | (video ? Video : 0));
        message[2] = level is >= 0 and <= 127 ? (byte)level : (byte)0xFF;
        Guid.ParseExact(participantId, "N").TryWriteBytes(message.AsSpan(3), bigEndian: true, out _);
        rtp.CopyTo(message.AsSpan(HeaderLength));
        return message;
    }

    /// <summary>A packet from the origin; false when it is not one.</summary>
    public static bool TryReadPacket(ReadOnlySpan<byte> message, out string participantId, out bool keyFrame, out bool video, out int level, out int rtpOffset)
    {
        participantId = "";
        keyFrame = video = false;
        level = -1;
        rtpOffset = HeaderLength;
        if (message.Length < HeaderLength + 12 || message[0] != Version)
        {
            return false;
        }

        keyFrame = (message[1] & KeyFrame) != 0;
        video = (message[1] & Video) != 0;
        level = message[2] == 0xFF ? -1 : message[2];
        participantId = new Guid(message.Slice(3, 16), bigEndian: true).ToString("N");
        return true;
    }

    public static uint SsrcOf(ReadOnlySpan<byte> rtp) => BinaryPrimitives.ReadUInt32BigEndian(rtp[8..]);
}

/// <summary>
/// The origin's side of one edge (docs/00 D62): what the room's senders send goes out once each stream is announced; video
/// layers the edge said none of its viewers use are held back. Everyone's hands, states, the spotlight and reactions follow.
/// </summary>
public sealed class RelayTap
{
    private readonly CallRoom _room;
    private readonly Action<byte[]> _send;
    private readonly Action<string> _sendText;
    private readonly Action _close;
    private readonly object _sync = new();
    private readonly Dictionary<uint, Publication> _announced = [];
    private readonly Dictionary<string, bool[]> _watched = new(StringComparer.Ordinal);

    public RelayTap(string id, CallRoom room, Action<byte[]> send, Action<string> sendText, Action close)
    {
        Id = id;
        _room = room;
        _send = send;
        _sendText = sendText;
        _close = close;
    }

    /// <summary>The call's room went away here: the edge's socket closes (it reconnects when the room is back).</summary>
    public void Close() => _close();

    /// <summary>The edge's ticket id: one tap per edge connection.</summary>
    public string Id { get; }

    public long Packets { get; private set; }

    public void OnPacket(string participantId, uint ssrc, ReadOnlySpan<byte> packet, bool keyFrame, bool video, int level)
    {
        lock (_sync)
        {
            if (!_announced.TryGetValue(ssrc, out var publication))
            {
                if (_room.Room.PublicationOf(ssrc) is not { } declared || declared.Participant != participantId)
                {
                    return;
                }

                publication = declared;
                _announced[ssrc] = publication;
                _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "publish", participantId, ssrc,
                    publication.Kind == MediaKind.Audio ? "audio" : "video", publication.IsScreen, publication.Layer)));
            }

            // A simulcast layer none of the edge's viewers can use stays here (until the edge asks for it).
            if (video && publication.Layer >= 0 && _watched.TryGetValue(participantId, out var watched)
                && publication.Layer < watched.Length && !watched[publication.Layer])
            {
                return;
            }

            Packets++;
        }

        _send(RelayProtocol.Packet(participantId, packet, keyFrame, video, level));
    }

    /// <summary>Someone left the origin: the edge drops them; their streams are announced again if they come back.</summary>
    public void Leave(string participantId)
    {
        lock (_sync)
        {
            foreach (var ssrc in _announced.Where(kv => kv.Value.Participant == participantId).Select(kv => kv.Key).ToList())
            {
                _announced.Remove(ssrc);
            }

            _watched.Remove(participantId);
        }

        _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "leave", participantId)));
    }

    public void Roster(IReadOnlyList<RosterEntry> people) => _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "roster", People: people)));

    public void Hands(IReadOnlyList<string> hands) => _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "hands", Hands: hands)));

    public void States(IReadOnlyList<MediaState> states) => _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "states", States: states)));

    /// <summary>Who the audience sees (T-334): the edge filters its viewers' stage the same way; null shows everyone.</summary>
    public void OnScreen(IReadOnlyList<string>? shown) =>
        _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "onscreen", Shown: shown, On: shown is not null)));

    /// <summary>How the audience sees shared content (T-502): the edge's viewers get the same.</summary>
    public void StageLayout(StageChoice choice) =>
        _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "stagelayout", Layout: choice.Layout, By: choice.By)));

    /// <summary>Everyone in the spotlight (T-1024), or nobody.</summary>
    public void Spotlight(IReadOnlyList<string> participants) =>
        _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "spotlight", Shown: participants)));

    /// <summary>The origin's call is being recorded, or no longer: the edge tells its viewers.</summary>
    public void Recording(bool on) => _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "recording", On: on)));

    /// <summary>Whose shared screen takes marks (T-366), or nobody's: the edge's audience sees the marks too.</summary>
    public void Annotation(string? participantId) => _sendText(JsonSerializer.Serialize(new { v = RelayProtocol.Version, type = "annotation", participant = participantId }));

    public void Mark(string participantId, Signals.Mark mark) =>
        _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "mark", participantId, Mark: mark)));

    /// <summary>The laser pointer (T-789), to the edge's people.</summary>
    public void Laser(string participantId, Signals.Mark laser) =>
        _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "pointer", participantId, Mark: laser)));

    public void Marks(IReadOnlyList<(string Participant, Signals.Mark Mark)> marks) =>
        _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "marks", Marks: [.. marks.Select(m => new RelayProtocol.MarkEntry(m.Participant, m.Mark))])));

    /// <summary>A comment of the town hall's attendee chat (T-647), and all of them when the edge connects.</summary>
    public void Comment(CommentEntry entry) => _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "comment", Comment: entry)));

    public void Comments(IReadOnlyList<CommentEntry> entries) =>
        _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "comments", Comments: entries)));

    public void Reaction(string participantId, string reaction) =>
        _sendText(RelayProtocol.Write(new RelayProtocol.Message(RelayProtocol.Version, "reaction", participantId, Reaction: reaction)));

    /// <summary>The layers of someone's camera the edge's viewers use (null: not said yet, so all of them flow).</summary>
    public bool[]? Watched(string participantId)
    {
        lock (_sync)
        {
            return _watched.GetValueOrDefault(participantId);
        }
    }

    /// <summary>What the edge says: a key frame wanted, the layers it uses, a reaction from its audience.</summary>
    public void OnMessage(ReadOnlySpan<byte> json)
    {
        if (RelayProtocol.Parse(json) is not { } message)
        {
            return;
        }

        switch (message.Type)
        {
            case "keyframe" when message.Ssrc is { } ssrc && _room.Room.PublicationOf(ssrc) is { } publication:
                _room.KeyFrameFromSender(publication.Participant, ssrc);
                break;
            // Only for someone publishing here, so the edge cannot grow this map with made-up ids.
            case "layers" when message is { Participant: { Length: 32 } who, Watched: { Count: > 0 and <= 8 } watched }
                && _room.Room.ParticipantIds().Contains(who):
                lock (_sync)
                {
                    _watched[who] = [.. watched];
                }

                break;
            case "reaction" when message is { Participant: { Length: 32 } who, Reaction: { Length: > 0 and <= 32 } reaction }:
                _room.RelayedReaction(this, who, reaction);
                break;
            // A comment from the edge's audience (it checked their right to comment); the origin numbers it and sends it to everyone.
            case "comment" when message.Comment is { Participant: { Length: 32 } who, Name: { Length: <= 256 } name, Text: { } text }
                && Signals.CleanComment(text) is { } clean:
                _room.RelayedComment(who, name, clean, message.Comment.Masked == true);
                break;
        }
    }
}

/// <summary>Opens a WebSocket to another node (the default: a real client; tests connect in-process).</summary>
public sealed record UpstreamConnector(Func<Uri, CancellationToken, Task<WebSocket>> Connect)
{
    public static readonly UpstreamConnector Default = new(async (uri, ct) =>
    {
        var client = new ClientWebSocket();
        client.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
        await client.ConnectAsync(uri, ct);
        return client;
    });
}

/// <summary>
/// The edge's side (docs/00 D62): one connection to the origin per call, opened when the first viewer with an upstream ticket
/// arrives and kept (reconnecting with the newest ticket a viewer brought) until the room closes.
/// </summary>
public sealed class RelayUpstream : IDisposable
{
    private static readonly TimeSpan[] Backoff = [TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    private readonly CallRoom _room;
    private readonly UpstreamConnector _connector;
    private readonly ILogger? _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<string> _outgoing = Channel.CreateBounded<string>(new BoundedChannelOptions(1024) { FullMode = BoundedChannelFullMode.DropOldest });
    private string _url;
    private string _ticket;
    private readonly Task _loop;

    public RelayUpstream(CallRoom room, string url, string ticket, UpstreamConnector connector, ILogger? log)
    {
        _room = room;
        _url = url;
        _ticket = ticket;
        _connector = connector;
        _log = log;
        _loop = Task.Run(RunAsync);
    }

    public string Url => Volatile.Read(ref _url);

    public bool Connected { get; private set; }

    public long Packets { get; private set; }

    /// <summary>A newer ticket (each viewer brings one): the next reconnect uses it.</summary>
    public void Renew(string url, string ticket)
    {
        Volatile.Write(ref _url, url);
        Volatile.Write(ref _ticket, ticket);
    }

    public void Send(RelayProtocol.Message message) => _outgoing.Writer.TryWrite(RelayProtocol.Write(message));

    private async Task RunAsync()
    {
        var attempt = 0;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var uri = new Uri($"{Volatile.Read(ref _url)}?ticket={Uri.EscapeDataString(Volatile.Read(ref _ticket))}");
                using var socket = await _connector.Connect(uri, _stop.Token);
                Connected = true;
                attempt = 0;
                using var session = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                var writer = WriteAsync(socket, session.Token);
                try
                {
                    await ReadAsync(socket, session.Token);
                }
                finally
                {
                    await session.CancelAsync();
                    await writer;
                }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException or HttpRequestException or InvalidOperationException)
            {
                if (!_stop.IsCancellationRequested)
                {
                    _log?.LogInformation("Relay to {Url} lost: {Error}", Volatile.Read(ref _url), e.Message);
                }
            }
            finally
            {
                if (Connected)
                {
                    Connected = false;
                    _room.UpstreamLost();
                }
            }

            try
            {
                await Task.Delay(Backoff[Math.Min(attempt++, Backoff.Length - 1)], _stop.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ReadAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        while (socket.State == WebSocketState.Open)
        {
            var length = 0;
            ValueWebSocketReceiveResult result;
            do
            {
                if (length == buffer.Length)
                {
                    return; // larger than any packet or message the origin sends
                }

                result = await socket.ReceiveAsync(buffer.AsMemory(length), ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                length += result.Count;
            }
            while (!result.EndOfMessage);

            if (result.MessageType == WebSocketMessageType.Binary)
            {
                Packets++;
                _room.OnUpstreamPacket(buffer.AsSpan(0, length));
            }
            else if (RelayProtocol.Parse(buffer.AsSpan(0, length)) is { } message)
            {
                _room.OnUpstreamMessage(message);
            }
        }
    }

    private async Task WriteAsync(WebSocket socket, CancellationToken ct)
    {
        try
        {
            await foreach (var json in _outgoing.Reader.ReadAllAsync(ct))
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            // The read side notices and reconnects.
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _outgoing.Writer.TryComplete();
        try
        {
            _loop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        _stop.Dispose();
    }
}
