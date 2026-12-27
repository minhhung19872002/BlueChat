using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using BlueChat.Media;
using BlueChat.Media.Ice;
using BlueChat.Media.Sdp;
using BlueChat.Media.Transport;

namespace BlueChat.MediaNode;

/// <summary>Configuration of a media node from BC_MEDIA_* variables.</summary>
public sealed record MediaNodeSettings
{
    /// <summary>Name in call tickets ("node" claim) and in Valkey registration.</summary>
    public required string NodeId { get; init; }

    public required IPAddress AdvertisedAddress { get; init; }

    public int UdpPort { get; init; } = 50000;

    public int TcpPort { get; init; } = 50000;

    /// <summary>Where the API publishes the call ticket keys (JWKS), e.g. http://api:8080/api/v1/calls/ticket-keys.</summary>
    public string? TicketKeysUrl { get; init; }

    /// <summary>Origin allowed to open the signalling WebSocket (the web app), e.g. https://chat.example.com.</summary>
    public string? WebOrigin { get; init; }

    /// <summary>What browsers connect to for signalling, e.g. wss://media1.chat.example.com/media/ws.</summary>
    public string SignalUrl { get; init; } = "";

    /// <summary>People this node takes before the API sends new calls elsewhere.</summary>
    public int Capacity { get; init; } = 300;

    /// <summary>The node's address inside the deployment, e.g. http://media:8080 (recorders connect there, docs/00 D41).</summary>
    public string? InternalUrl { get; init; }

    /// <summary>Valkey for registration (null: not registered, e.g. a lab node).</summary>
    public string? Valkey { get; init; }

    public static MediaNodeSettings Load(IConfiguration config)
    {
        string Required(string key) => string.IsNullOrWhiteSpace(config[key])
            ? throw new InvalidOperationException($"Required environment variable {key} is not set. See deploy/.env.example.")
            : config[key]!;

        int Port(string key, int fallback) => int.TryParse(config[key], NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : fallback;
        return new MediaNodeSettings
        {
            NodeId = Required("BC_MEDIA_NODE_ID"),
            AdvertisedAddress = IPAddress.Parse(Required("BC_MEDIA_PUBLIC_IP")),
            UdpPort = Port("BC_MEDIA_UDP_PORT", 50000),
            TcpPort = Port("BC_MEDIA_TCP_PORT", 50000),
            TicketKeysUrl = Required("BC_MEDIA_TICKET_KEYS_URL"),
            WebOrigin = config["BC_WEB_URL"]?.TrimEnd('/'),
            SignalUrl = Required("BC_MEDIA_SIGNAL_URL"),
            Capacity = Port("BC_MEDIA_CAPACITY", 300),
            Valkey = string.IsNullOrWhiteSpace(config["BC_VALKEY"]) ? null : config["BC_VALKEY"],
            InternalUrl = string.IsNullOrWhiteSpace(config["BC_MEDIA_INTERNAL_URL"]) ? null : config["BC_MEDIA_INTERNAL_URL"]!.Replace("http", "ws", StringComparison.Ordinal),
        };
    }
}

/// <summary>The public keys call tickets are checked with.</summary>
public interface ITicketKeys
{
    /// <summary>Current keys by id; <paramref name="refresh"/> after an unknown key id (rotation).</summary>
    Task<IReadOnlyDictionary<string, ECDsa>> GetAsync(bool refresh, CancellationToken ct);
}

/// <summary>Keys from the API's JWKS (RFC 7517, EC P-256), cached five minutes, refetched on an unknown kid at most every 10 s.</summary>
public sealed class HttpTicketKeys(HttpClient http, string url, TimeProvider clock) : ITicketKeys, IDisposable
{
    public void Dispose() => _lock.Dispose();

    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MinRefresh = TimeSpan.FromSeconds(10);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private IReadOnlyDictionary<string, ECDsa> _keys = new Dictionary<string, ECDsa>();
    private DateTimeOffset _fetched = DateTimeOffset.MinValue;

    public async Task<IReadOnlyDictionary<string, ECDsa>> GetAsync(bool refresh, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (now - _fetched < (refresh ? MinRefresh : CacheFor))
        {
            return _keys;
        }

        await _lock.WaitAsync(ct);
        try
        {
            if (clock.GetUtcNow() - _fetched < (refresh ? MinRefresh : CacheFor))
            {
                return _keys;
            }

            using var doc = JsonDocument.Parse(await http.GetStringAsync(url, ct));
            var keys = new Dictionary<string, ECDsa>(StringComparer.Ordinal);
            foreach (var key in doc.RootElement.GetProperty("keys").EnumerateArray())
            {
                if (key.GetProperty("kty").GetString() != "EC" || key.GetProperty("crv").GetString() != "P-256")
                {
                    continue;
                }

                keys[key.GetProperty("kid").GetString()!] = ECDsa.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint
                    {
                        X = System.Buffers.Text.Base64Url.DecodeFromChars(key.GetProperty("x").GetString()),
                        Y = System.Buffers.Text.Base64Url.DecodeFromChars(key.GetProperty("y").GetString()),
                    },
                });
            }

            _keys = keys;
            _fetched = clock.GetUtcNow();
            return _keys;
        }
        finally
        {
            _lock.Release();
        }
    }
}

/// <summary>Holds the media node, its call rooms and the signalling endpoint.</summary>
public sealed class MediaNodeHost(MediaNodeSettings settings, BlueChat.Media.Transport.MediaNode node, ITicketKeys keys, TimeProvider clock, ILogger<MediaNodeHost> log,
    UpstreamConnector? connector = null)
{
    private readonly UpstreamConnector _connector = connector ?? UpstreamConnector.Default;

    public const string SignalPath = "/media/ws";

    private readonly ConcurrentDictionary<Guid, CallRoom> _rooms = new();

    public BlueChat.Media.Transport.MediaNode Node => node;

    public MediaNodeSettings Settings => settings;

    public int RoomCount => _rooms.Count;

    public int ParticipantCount => _rooms.Values.Sum(r => r.Count);

    public IReadOnlyCollection<CallRoom> Rooms => _rooms.Values.ToList();

    /// <summary>The room of a call, null when nobody is in it here.</summary>
    public CallRoom? RoomOf(Guid callId) => _rooms.GetValueOrDefault(callId);

    /// <summary>Somebody connected to a call here or left it (BUG-225): who is in it is told at once, not at the next report.</summary>
    public event Action<Guid>? PeopleChanged;

    // Calls whose audience this node serves by relaying (docs/00 D62): where from, with the newest Relay ticket.
    private readonly ConcurrentDictionary<Guid, (string Url, string Ticket, DateTimeOffset Until)> _upstreams = new();

    /// <summary>A command from the API for one of this node's calls (docs/00 D38); other calls' commands are ignored.</summary>
    public void Apply(NodeCommand command)
    {
        if (command is { Action: NodeAction.Upstream, Upstream: { } url, Ticket: { } ticket })
        {
            // Kept for a room not open yet (the viewer connects right after); old entries go.
            var now = clock.GetUtcNow();
            _upstreams[command.CallId] = (url, ticket, now.Add(CallTicket.RelayLifetime));
            foreach (var stale in _upstreams.Where(kv => kv.Value.Until < now).Select(kv => kv.Key).ToList())
            {
                _upstreams.TryRemove(stale, out _);
            }

            if (_rooms.TryGetValue(command.CallId, out var relaying))
            {
                relaying.UseUpstream(url, ticket, _connector, log);
            }

            return;
        }

        if (_rooms.TryGetValue(command.CallId, out var room))
        {
            room.Apply(command);
        }
    }

    public const string RecordPath = "/media/record";

    /// <summary>
    /// GET /media/record?ticket=… upgraded to a WebSocket: the recorder of a call in progress here (spec §6.7, docs/00 D41).
    /// The ticket must carry the Record right; the socket then carries copies of the call's streams (see
    /// <see cref="RecordingTap"/>) until the recorder closes it or the call's room goes away.
    /// </summary>
    /// <summary>{"v":1,"type":"keyframe","kind":"camera"|"screen","participant":…}; null for anything else.</summary>
    internal static (bool Screen, string Participant)? RecorderKeyFrame(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new System.Text.Json.Utf8JsonReader(json);
            using var doc = System.Text.Json.JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            return root.TryGetProperty("v", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number && v.GetInt32() == 1
                && root.TryGetProperty("type", out var type) && type.GetString() == "keyframe"
                && root.TryGetProperty("kind", out var kind) && kind.GetString() is "camera" or "screen"
                && root.TryGetProperty("participant", out var who) && who.GetString() is { Length: > 0 } participant
                ? (kind.GetString() == "screen", participant)
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public const string RelayPath = "/media/relay";

    /// <summary>
    /// GET /media/relay?ticket=… upgraded to a WebSocket: another node serving part of this call's audience (docs/00 D62). The
    /// ticket must carry the Relay right; the socket carries the call's streams (<see cref="RelayTap"/>) until either side closes
    /// or the call's room goes away here.
    /// </summary>
    public async Task HandleRelayAsync(HttpContext http)
    {
        if (!http.WebSockets.IsWebSocketRequest)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var claims = await VerifyAsync(http.Request.Query["ticket"].FirstOrDefault() ?? "", http.RequestAborted);
        if (claims is null || !claims.Permissions.HasFlag(CallPermissions.Relay))
        {
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!_rooms.TryGetValue(claims.CallId, out var room) || room.Upstream is not null)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound; // not hosted here (yet): the edge tries again
            return;
        }

        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        // Packets are dropped first when the edge cannot keep up (like a congested link), never the order of what gets through.
        var queue = Channel.CreateBounded<(byte[] Data, WebSocketMessageType Type)>(new BoundedChannelOptions(16384) { FullMode = BoundedChannelFullMode.DropOldest });
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        var tap = new RelayTap(claims.Id, room, data => queue.Writer.TryWrite((data, WebSocketMessageType.Binary)),
            text => queue.Writer.TryWrite((Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text)), () => queue.Writer.TryComplete());
        room.AddRelay(tap);
        var reader = Task.Run(async () =>
        {
            var buffer = new byte[4096];
            try
            {
                while (socket.State == WebSocketState.Open)
                {
                    var result = await socket.ReceiveAsync(buffer, closed.Token);
                    if (result.CloseStatus.HasValue)
                    {
                        break;
                    }

                    if (result.MessageType == WebSocketMessageType.Text && result.EndOfMessage)
                    {
                        tap.OnMessage(buffer.AsSpan(0, result.Count));
                    }
                }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException)
            {
            }
            finally
            {
                queue.Writer.TryComplete();
            }
        });
        try
        {
            await foreach (var (data, type) in queue.Reader.ReadAllAsync(http.RequestAborted))
            {
                await socket.SendAsync(data, type, true, http.RequestAborted);
            }

            if (socket.State == WebSocketState.Open)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "room_closed", http.RequestAborted);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            // The edge went away.
        }
        finally
        {
            room.RemoveRelay(tap);
            await closed.CancelAsync();
            await reader;
        }
    }

    private async Task<CallTicketClaims?> VerifyAsync(string ticket, CancellationToken ct)
    {
        var claims = CallTicket.Verify(ticket, await keys.GetAsync(false, ct), settings.NodeId, clock.GetUtcNow(), out var error);
        if (claims is null && error == "bad_signature")
        {
            claims = CallTicket.Verify(ticket, await keys.GetAsync(true, ct), settings.NodeId, clock.GetUtcNow(), out error);
        }

        if (claims is null)
        {
            log.LogInformation("Refused a ticket: {Error}", error);
        }

        return claims;
    }

    public async Task HandleRecordAsync(HttpContext http)
    {
        if (!http.WebSockets.IsWebSocketRequest)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var ticket = http.Request.Query["ticket"].FirstOrDefault() ?? "";
        var claims = CallTicket.Verify(ticket, await keys.GetAsync(false, http.RequestAborted), settings.NodeId, clock.GetUtcNow(), out var error);
        if (claims is null && error == "bad_signature")
        {
            claims = CallTicket.Verify(ticket, await keys.GetAsync(true, http.RequestAborted), settings.NodeId, clock.GetUtcNow(), out error);
        }

        if (claims is null || !claims.Permissions.HasFlag(CallPermissions.Record))
        {
            log.LogInformation("Refused a recorder ticket: {Error}", error ?? "no record right");
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        if (!_rooms.TryGetValue(claims.CallId, out var room))
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        var queue = Channel.CreateBounded<(byte[] Data, WebSocketMessageType Type)>(new BoundedChannelOptions(8192) { FullMode = BoundedChannelFullMode.DropOldest });
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        var asAudience = claims.Permissions.HasFlag(CallPermissions.AsAudience);
        Func<Action<byte[]>, Action<string>, Action, bool> start = asAudience ? room.StartRewind : room.StartRecording;
        if (!start(data => queue.Writer.TryWrite((data, WebSocketMessageType.Binary)),
                text => queue.Writer.TryWrite((Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text)), () => queue.Writer.TryComplete()))
        {
            await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "already_recording", http.RequestAborted);
            return;
        }

        var reader = Task.Run(async () =>
        {
            // The recorder sends only key frame requests (docs/00 D45); its close ends the recording.
            var buffer = new byte[1024];
            try
            {
                while (socket.State == WebSocketState.Open)
                {
                    var result = await socket.ReceiveAsync(buffer, closed.Token);
                    if (result.CloseStatus.HasValue)
                    {
                        break;
                    }

                    if (result.MessageType == WebSocketMessageType.Text && result.EndOfMessage
                        && RecorderKeyFrame(buffer.AsSpan(0, result.Count)) is var (screen, participant))
                    {
                        room.RecorderWantsKeyFrame(screen, participant, asAudience);
                    }
                }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException)
            {
            }
            finally
            {
                queue.Writer.TryComplete();
            }
        });
        try
        {
            await foreach (var (data, type) in queue.Reader.ReadAllAsync(http.RequestAborted))
            {
                await socket.SendAsync(data, type, true, http.RequestAborted);
            }

            if (socket.State == WebSocketState.Open)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "call_ended", http.RequestAborted);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            // The recorder went away.
        }
        finally
        {
            if (asAudience)
            {
                room.StopRewind();
            }
            else
            {
                room.StopRecording();
            }
            await closed.CancelAsync();
            await reader;
        }
    }

    /// <summary>GET /media/ws?ticket=… upgraded to a WebSocket: one participant's signalling for the whole call.</summary>
    public async Task HandleAsync(HttpContext http)
    {
        if (!http.WebSockets.IsWebSocketRequest)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (settings.WebOrigin is { } allowed && http.Request.Headers.Origin.FirstOrDefault() is { } origin
            && !string.Equals(origin.TrimEnd('/'), allowed, StringComparison.OrdinalIgnoreCase))
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var ticket = http.Request.Query["ticket"].FirstOrDefault() ?? "";
        var claims = CallTicket.Verify(ticket, await keys.GetAsync(false, http.RequestAborted), settings.NodeId, clock.GetUtcNow(), out var error);
        if (claims is null && error == "bad_signature")
        {
            claims = CallTicket.Verify(ticket, await keys.GetAsync(true, http.RequestAborted), settings.NodeId, clock.GetUtcNow(), out error);
        }

        if (claims is null)
        {
            log.LogInformation("Refused a call ticket: {Error}", error);
            http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        var channel = new SocketChannel(socket);
        var room = _rooms.GetOrAdd(claims.CallId, id => new CallRoom(id, clock));
        // Part of the audience of a call hosted elsewhere (docs/00 D62): this room relays from the origin.
        if (_upstreams.TryGetValue(claims.CallId, out var upstream))
        {
            room.UseUpstream(upstream.Url, upstream.Ticket, _connector, log);
        }

        CallSession? session = null;
        var sender = channel.PumpAsync(http.RequestAborted);
        try
        {
            var buffer = new byte[Signals.MaxMessageBytes];
            while (socket.State == WebSocketState.Open)
            {
                var (length, kind) = await ReceiveAsync(socket, buffer, http.RequestAborted);
                if (kind == WebSocketMessageType.Close || length < 0)
                {
                    break;
                }

                var message = Signals.Parse(buffer.AsSpan(0, length), out var parseError);
                if (message is null)
                {
                    channel.Send(Signals.Error(parseError!));
                    continue;
                }

                if (message.Type == "offer")
                {
                    session = Offer(room, claims, session, message.Sdp!, message.ScreenMid, channel);
                }
                else if (message.Type == "hold" && session is not null)
                {
                    room.Hold(session, message.On == true);
                }
                else if (message.Type == "unmute" && session is not null)
                {
                    room.Unmute(session);
                }
                else if (message.Type == "hand" && session is not null)
                {
                    room.Hand(session, message.On == true, message.Participant);
                }
                else if (message.Type == "react" && session is not null)
                {
                    room.React(session, message.Reaction!);
                }
                else if (message.Type == "annotate" && session is not null)
                {
                    room.Annotate(session, message.On == true);
                }
                else if (message.Type == "mark" && session is not null)
                {
                    room.AddMark(session, message.Mark!);
                }
                else if (message.Type == "pointer" && session is not null)
                {
                    room.Point(session, message.Mark!);
                }
                else if (message.Type == "comment" && session is not null)
                {
                    room.Comment(session, message.Text!);
                }
                else if (message.Type == "rtt" && session is not null)
                {
                    room.RealTimeText(session);
                }
                else if (message.Type == "rtttext" && session is not null)
                {
                    room.RealTimeTextTyped(session, message.Text!, message.On == true);
                }
                else if (message.Type == "share" && session is not null)
                {
                    room.Share(session, message.On == true);
                }
                else if (message.Type == "clearmarks" && session is not null)
                {
                    room.ClearMarks(session);
                }
                else if (message.Type == "lowerhands" && session is not null)
                {
                    room.LowerHands(session);
                }
                else if (message.Type == "leaveall" && session is not null)
                {
                    room.LeaveEverywhere(session);
                }
                else if (message.Type == "onscreen" && session is not null)
                {
                    room.OnScreen(session, message.Participants);
                }
                else if (message.Type == "stagelayout" && session is not null)
                {
                    room.StageLayout(session, message.Layout!);
                }
                else if (message.Type == "spotlight" && session is not null)
                {
                    room.Spotlight(session, message.Participant, message.On == true);
                }
                else if (message.Type == "state" && session is not null)
                {
                    room.State(session, message.On == true, message.Camera == true, message.Beside == true, message.Side, message.Size);
                }
                else if (message.Type == "watch" && session is not null)
                {
                    room.Watch(session, message.Participants!, message.Layers);
                }
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException)
        {
            // The browser went away: same as a close.
        }
        finally
        {
            if (session is not null)
            {
                room.Remove(session);
            }

            if (room.Count == 0 && _rooms.TryRemove(room.CallId, out var empty))
            {
                empty.Dispose();
            }

            if (session is not null)
            {
                PeopleChanged?.Invoke(room.CallId);
            }

            channel.Complete();
            await sender;
        }
    }

    /// <summary>The largest page's offer (50 slots and my own sections) is about 190 KB in 7 000 lines, above the parser's defaults (BUG-273).</summary>
    private static readonly SdpLimits OfferLimits = new() { MaxBytes = Signals.MaxSdpLength, MaxLines = 12_288 };

    private CallSession? Offer(CallRoom room, CallTicketClaims claims, CallSession? session, string sdp, string? screenMid, SocketChannel channel)
    {
        SdpSession offer;
        try
        {
            offer = SdpParser.Parse(sdp, OfferLimits);
        }
        catch (SdpParseException)
        {
            channel.Send(Signals.Error("bad_sdp"));
            return session;
        }

        var first = offer.Media.FirstOrDefault(m => !m.IsRejected);
        var ufrag = first?.IceUfrag ?? offer.IceUfrag;
        var pwd = first?.IcePwd ?? offer.IcePwd;
        var fingerprint = first?.Fingerprint ?? offer.Fingerprint;
        if (ufrag is null || pwd is null || fingerprint is null || fingerprint.HashFunction != "sha-256")
        {
            channel.Send(Signals.Error("bad_sdp"));
            return session;
        }

        var remoteIce = new IceCredentials(ufrag, pwd);
        IceCredentials localIce;
        if (session is null)
        {
            // A second device joins under its own participant id (T-718); the first one stays in.
            var participant = room.Room.Join((claims.Device ?? claims.UserId).ToString("N"), claims.Permissions);
            var transport = node.CreateTransport(remoteIce, fingerprint.Value);
            session = new CallSession(room, participant, transport, claims.DisplayName) { UserId = claims.UserId.ToString("N") };
            room.Add(session, channel);
            PeopleChanged?.Invoke(room.CallId);
            localIce = transport.LocalIce;
        }
        else
        {
            // Same connection: more tiles keep its ICE credentials (BUG-274); new ones from the browser are an ICE restart after a
            // network change (RFC 8445 §9).
            localIce = session.Transport.RemoteIce == remoteIce ? session.Transport.LocalIce : session.Transport.RestartIce(remoteIce);
        }

        try
        {
            var candidates = node.Candidates.Select(c => SdpParser.ParseCandidate(c)).ToList();
            channel.Send(Signals.Answer(session.Answer(offer, localIce, this, candidates, screenMid).Write()));
        }
        catch (SdpNegotiationException e)
        {
            channel.Send(Signals.Error(e.Code));
        }

        return session;
    }

    private static async Task<(int Length, WebSocketMessageType Kind)> ReceiveAsync(WebSocket socket, byte[] buffer, CancellationToken ct)
    {
        var length = 0;
        while (true)
        {
            if (length == buffer.Length)
            {
                await socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "too big", ct);
                return (-1, WebSocketMessageType.Close);
            }

            var result = await socket.ReceiveAsync(buffer.AsMemory(length), ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return (0, WebSocketMessageType.Close);
            }

            length += result.Count;
            if (result.EndOfMessage)
            {
                return result.MessageType == WebSocketMessageType.Text ? (length, WebSocketMessageType.Text) : (-1, WebSocketMessageType.Close);
            }
        }
    }

    /// <summary>Messages to one browser go through a queue: one writer at a time on the socket.</summary>
    private sealed class SocketChannel(WebSocket socket) : ISignalChannel
    {
        private readonly Channel<string> _queue = Channel.CreateBounded<string>(new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest });
        private string? _closeReason;

        public void Send(string json) => _queue.Writer.TryWrite(json);

        public void Close(string reason)
        {
            _closeReason = reason;
            _queue.Writer.TryComplete();
        }

        public void Complete() => _queue.Writer.TryComplete();

        public async Task PumpAsync(CancellationToken ct)
        {
            try
            {
                await foreach (var json in _queue.Reader.ReadAllAsync(ct))
                {
                    await socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);
                }

                if (_closeReason is not null && socket.State == WebSocketState.Open)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, _closeReason, ct);
                }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException)
            {
                // Closed under us.
            }
        }
    }

    public static IPAddress PrimaryAddress()
    {
        using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        s.Connect("192.0.2.1", 9); // no packet is sent
        return ((IPEndPoint)s.LocalEndPoint!).Address;
    }
}
