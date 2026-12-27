using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BlueChat.Media;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BlueChat.MediaNode.Tests;

/// <summary>
/// Cascading (docs/00 D62): two nodes in-process, each with its real signalling WebSocket. A presenter on the origin, a viewer
/// on the edge whose ticket names the origin: the edge opens the relay, learns who is on stage, forwards their streams to the
/// viewer like a local sender's, and sends the viewer's reactions back.
/// </summary>
public sealed class CascadeTests : IAsyncLifetime
{
    private const string KeyId = "k1";
    private const uint PresenterAudio = 3396592526; // the corpus offer's SSRCs
    private const uint PresenterVideo = 3564487751;
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private WebApplication _origin = null!;
    private WebApplication _edge = null!;

    public async Task InitializeAsync()
    {
        _origin = Build("origin", null);
        await _origin.StartAsync();
        _edge = Build("edge", new UpstreamConnector((uri, ct) => _origin.GetTestServer().CreateWebSocketClient().ConnectAsync(uri, ct)));
        await _edge.StartAsync();
    }

    private WebApplication Build(string nodeId, UpstreamConnector? connector) => MediaNodeApp.Build([], builder =>
    {
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BC_MEDIA_NODE_ID"] = nodeId,
            ["BC_MEDIA_PUBLIC_IP"] = "127.0.0.1",
            ["BC_MEDIA_UDP_PORT"] = "0",
            ["BC_MEDIA_TCP_PORT"] = "0",
            ["BC_MEDIA_TICKET_KEYS_URL"] = "http://unused.invalid/",
            ["BC_MEDIA_SIGNAL_URL"] = "ws://localhost/media/ws",
        });
        builder.Services.AddSingleton(new TicketKeysOverride(new Keys(new Dictionary<string, ECDsa> { [KeyId] = _key })));
        if (connector is not null)
        {
            builder.Services.AddSingleton(connector);
        }
    });

    public async Task DisposeAsync()
    {
        await _edge.StopAsync();
        await _edge.DisposeAsync();
        await _origin.StopAsync();
        await _origin.DisposeAsync();
        _key.Dispose();
    }

    private sealed class Keys(IReadOnlyDictionary<string, ECDsa> keys) : ITicketKeys
    {
        public Task<IReadOnlyDictionary<string, ECDsa>> GetAsync(bool refresh, CancellationToken ct) => Task.FromResult(keys);
    }

    private string Ticket(Guid call, Guid user, string name, CallPermissions permissions, string node)
    {
        var now = DateTimeOffset.UtcNow;
        var lifetime = permissions.HasFlag(CallPermissions.Relay) ? CallTicket.RelayLifetime : CallTicket.Lifetime;
        return CallTicket.Sign(new CallTicketClaims(call, Guid.Empty, user, name, permissions, node, now.ToUnixTimeSeconds(),
            now.Add(lifetime).ToUnixTimeSeconds(), Guid.NewGuid().ToString("N")), _key, KeyId);
    }

    private static async Task<WebSocket> JoinAsync(WebApplication node, string ticket)
    {
        var socket = await node.GetTestServer().CreateWebSocketClient()
            .ConnectAsync(new Uri($"ws://localhost{MediaNodeHost.SignalPath}?ticket={Uri.EscapeDataString(ticket)}"), CancellationToken.None);
        var sdp = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Corpus", "chromium-audio-video.sdp"));
        await SendAsync(socket, new { v = 1, type = "offer", sdp });
        (await NextAsync(socket, "answer", _ => true)).GetProperty("sdp").GetString().Should().StartWith("v=0");
        return socket;
    }

    private static Task SendAsync(WebSocket socket, object message) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>Messages read while waiting for something else, kept for later waits (in the order they came).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WebSocket, List<JsonElement>> Kept = new();

    /// <summary>The next message of this type that passes <paramref name="match"/> (others are kept for later waits).</summary>
    private static async Task<JsonElement> NextAsync(WebSocket socket, string type, Func<JsonElement, bool> match)
    {
        var kept = Kept.GetOrCreateValue(socket);
        var index = kept.FindIndex(m => m.GetProperty("type").GetString() == type && match(m));
        if (index >= 0)
        {
            var found = kept[index];
            kept.RemoveAt(index);
            return found;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var length = 0;
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, length, buffer.Length - length), timeout.Token);
                length += result.Count;
            }
            while (!result.EndOfMessage);

            result.MessageType.Should().NotBe(WebSocketMessageType.Close);
            var message = JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, length)).RootElement.Clone();
            if (message.GetProperty("type").GetString() == type && match(message))
            {
                return message;
            }

            kept.Add(message);
        }
    }

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        condition().Should().BeTrue();
    }

    private static CallRoom RoomOf(WebApplication node, Guid call) => node.Services.GetRequiredService<MediaNodeHost>().Rooms.Single(r => r.CallId == call);

    /// <summary>An RTP packet in the room's form: VP8 (a key frame when asked) or Opus.</summary>
    private static byte[] Rtp(uint ssrc, ushort sequence, uint timestamp, bool video, bool keyFrame = false)
    {
        var payload = video ? new byte[] { 0x10, (byte)(keyFrame ? 0x00 : 0x01), 0x9d, 0x01, 0x2a, 0x80, 0x02, 0xe0, 0x01, 0x00, 0x00, 0x00 } : new byte[] { 0xfc, 0xff, 0xfe };
        var packet = new byte[12 + payload.Length];
        packet[0] = 0x80;
        packet[1] = (byte)((video ? 96 : 111) | 0x80);
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), sequence);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), ssrc);
        payload.CopyTo(packet, 12);
        return packet;
    }

    [Fact]
    public async Task A_viewer_on_the_edge_sees_and_hears_the_presenter_on_the_origin_and_reactions_go_back()
    {
        var call = Guid.NewGuid();
        var presenterId = Guid.NewGuid();
        var presenter = await JoinAsync(_origin, Ticket(call, presenterId, "Presenter", CallPermissions.Microphone | CallPermissions.Camera, "origin"));
        var origin = RoomOf(_origin, call);
        // The API tells the edge where to relay from, with a Relay ticket for the origin (over Valkey; never in a browser's ticket).
        _edge.Services.GetRequiredService<MediaNodeHost>().Apply(new NodeCommand(call, NodeAction.Upstream,
            Upstream: $"ws://localhost{MediaNodeHost.RelayPath}", Ticket: Ticket(call, Guid.Empty, "relay", CallPermissions.Relay, "origin")));
        var viewer = await JoinAsync(_edge, Ticket(call, Guid.NewGuid(), "Viewer", CallPermissions.React, "edge"));
        var edge = RoomOf(_edge, call);
        await EventuallyAsync(() => origin.Relays.Count == 1 && edge.Upstream?.Connected == true);

        // The viewer's roster shows who is on stage there.
        var p = presenterId.ToString("N");
        await NextAsync(viewer, "roster", m => m.GetProperty("participants").EnumerateArray().Any(e => e.GetProperty("id").GetString() == p));

        // The presenter's camera and microphone reach the edge; the viewer's tile and audio slot carry them.
        origin.Ingress(p, PresenterVideo, Rtp(PresenterVideo, 1, 1000, video: true, keyFrame: true), true, true, -1).Should().BeFalse();
        origin.Ingress(p, PresenterAudio, Rtp(PresenterAudio, 1, 960, video: false), false, false, 20);
        await EventuallyAsync(() => edge.Upstream!.Packets >= 2);
        await SendAsync(viewer, new { v = 1, type = "watch", participants = new[] { p } });
        // A slot nobody is in has no participant.
        bool Carries(JsonElement slots, string kind) =>
            slots.GetProperty(kind).EnumerateArray().Any(s => s.TryGetProperty("participant", out var who) && who.GetString() == p);
        var slots = await NextAsync(viewer, "slots", m => Carries(m, "video"));
        for (ushort i = 2; i < 6; i++)
        {
            origin.Ingress(p, PresenterAudio, Rtp(PresenterAudio, i, 960u * i, video: false), false, false, 20);
            origin.Ingress(p, PresenterVideo, Rtp(PresenterVideo, i, 1000u * i, video: true, keyFrame: true), true, true, -1);
        }

        // The first audio packet may have taken its slot already; slots are sent again only when they change.
        if (!Carries(slots, "audio"))
        {
            await NextAsync(viewer, "slots", m => Carries(m, "audio"));
        }

        // The edge forwards the relayed camera. Relayed packets arrive on the edge's own task, so the count may lag the audio slot's message.
        var viewerId = edge.Sessions.Single().Participant.Id;
        await EventuallyAsync(() => edge.Room.EnsureVideoSlots(viewerId, 0)[0].Forwarded > 0);

        // A reaction from the edge's audience reaches the stage.
        await SendAsync(viewer, new { v = 1, type = "react", reaction = "like" });
        await NextAsync(presenter, "reaction", m => m.GetProperty("reaction").GetString() == "like");

        // A second viewer: neither sees the other, only the stage and themselves (a view-only audience, D61).
        var second = await JoinAsync(_edge, Ticket(call, Guid.NewGuid(), "Second viewer", CallPermissions.React, "edge"));
        var seen = await NextAsync(second, "roster", m => m.GetProperty("participants").EnumerateArray().Any(e => e.GetProperty("id").GetString() == p));
        seen.GetProperty("participants").EnumerateArray().Select(e => e.GetProperty("name").GetString()).Should().BeEquivalentTo(["Presenter", "Second viewer"]);

        // The presenter is taken off the audience's screen on the origin (T-334): the edge's viewers no longer see them, then do again.
        Kept.Remove(second);
        await SendAsync(presenter, new { v = 1, type = "onscreen", participants = Array.Empty<string>() }); // no production right: nothing
        var producer = await JoinAsync(_origin, Ticket(call, Guid.NewGuid(), "Producer", CallPermissions.Produce, "origin"));
        await SendAsync(producer, new { v = 1, type = "onscreen", participants = Array.Empty<string>() });
        await NextAsync(second, "onscreen", m => m.GetProperty("participants").GetArrayLength() == 0);
        await NextAsync(second, "roster", m => m.GetProperty("participants").EnumerateArray().All(e => e.GetProperty("id").GetString() != p));
        await SendAsync(producer, new { v = 1, type = "onscreen", participants = new[] { p } });
        await NextAsync(second, "roster", m => m.GetProperty("participants").EnumerateArray().Any(e => e.GetProperty("id").GetString() == p));
        // The audience's layout for shared content (T-502) reaches the edge's viewers too.
        await SendAsync(producer, new { v = 1, type = "stagelayout", layout = "speakers" });
        await NextAsync(second, "stagelayout", m => m.GetProperty("layout").GetString() == "speakers" && m.GetProperty("by").GetString() == "Producer");

        // Everyone in the spotlight reaches them, and its end (T-1024).
        var directorUser = Guid.NewGuid();
        var director = await JoinAsync(_origin, Ticket(call, directorUser, "Director", CallPermissions.Moderate, "origin"));
        var directorId = directorUser.ToString("N");
        await SendAsync(director, new { v = 1, type = "spotlight", participant = p, on = true });
        await SendAsync(director, new { v = 1, type = "spotlight", participant = directorId, on = true });
        await NextAsync(second, "spotlight", m => string.Join(",", m.GetProperty("participants").EnumerateArray().Select(e => e.GetString())) == $"{p},{directorId}");
        await SendAsync(director, new { v = 1, type = "spotlight", participant = (string?)null });
        await NextAsync(second, "spotlight", m => m.GetProperty("participants").GetArrayLength() == 0);

        // The presenter leaves: gone from the viewer's roster too.
        Kept.Remove(viewer); // only rosters sent from now on count
        await presenter.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await NextAsync(viewer, "roster", m => m.GetProperty("participants").EnumerateArray().All(e => e.GetProperty("id").GetString() != p));
    }

    [Fact]
    public async Task Marks_on_the_shared_screen_reach_the_edges_audience_who_only_watch_them()
    {
        var call = Guid.NewGuid();
        var presenterId = Guid.NewGuid();
        var p = presenterId.ToString("N");
        var presenter = await JoinAsync(_origin, Ticket(call, presenterId, "Presenter", CallPermissions.Microphone | CallPermissions.ScreenShare | CallPermissions.React
            | CallPermissions.Annotate, "origin"));
        var ann = await JoinAsync(_origin, Ticket(call, Guid.NewGuid(), "Ann", CallPermissions.Microphone | CallPermissions.React | CallPermissions.Annotate, "origin"));
        var origin = RoomOf(_origin, call);
        const uint screen = 0x5C5C0003;
        origin.Room.Publish(p, screen, MediaKind.Video, isScreen: true);
        origin.Ingress(p, screen, Rtp(screen, 1, 1000, video: true, keyFrame: true), true, true, -1);
        await NextAsync(ann, "screens", m => m.GetProperty("participants").EnumerateArray().Any(e => e.GetString() == p));

        _edge.Services.GetRequiredService<MediaNodeHost>().Apply(new NodeCommand(call, NodeAction.Upstream,
            Upstream: $"ws://localhost{MediaNodeHost.RelayPath}", Ticket: Ticket(call, Guid.Empty, "relay", CallPermissions.Relay, "origin")));
        var viewer = await JoinAsync(_edge, Ticket(call, Guid.NewGuid(), "Viewer", CallPermissions.React, "edge"));
        var edge = RoomOf(_edge, call);
        await EventuallyAsync(() => origin.Relays.Count == 1 && edge.Upstream?.Connected == true);

        // The presenter lets others mark; a stroke drawn on the origin reaches the edge's audience.
        await SendAsync(presenter, new { v = 1, type = "annotate", on = true });
        await NextAsync(viewer, "annotation", m => m.GetProperty("participant").GetString() == p);
        await SendAsync(ann, new { v = 1, type = "mark", id = "s1", color = 1, points = new[] { 0, 0, 10000, 10000 } });
        var mark = await NextAsync(viewer, "mark", _ => true);
        (mark.GetProperty("id").GetString(), mark.GetProperty("color").GetInt32()).Should().Be(("s1", 1));
        mark.GetProperty("points").EnumerateArray().Select(x => x.GetInt32()).Should().Equal(0, 0, 10000, 10000);

        // The laser pointer (T-789): passed on to the edge, never kept; put away with [].
        await SendAsync(ann, new { v = 1, type = "pointer", points = new[] { 4000, 6000 }, color = 2 });
        var laser = await NextAsync(viewer, "pointer", _ => true);
        (laser.GetProperty("x").GetInt32(), laser.GetProperty("y").GetInt32(), laser.GetProperty("color").GetInt32()).Should().Be((4000, 6000, 2));
        await SendAsync(ann, new { v = 1, type = "pointer", points = Array.Empty<int>() });
        (await NextAsync(viewer, "pointer", _ => true)).TryGetProperty("x", out _).Should().BeFalse();
        await SendAsync(ann, new { v = 1, type = "pointer", points = new[] { 1, 2, 3 } });
        (await NextAsync(ann, "error", _ => true)).GetProperty("code").GetString().Should().Be("bad_message");

        // The edge's audience watches only: their strokes and clearing go nowhere (answered on the same socket after them).
        await SendAsync(viewer, new { v = 1, type = "mark", id = "edge", color = 0, points = new[] { 1, 1, 2, 2 } });
        await SendAsync(viewer, new { v = 1, type = "clearmarks" });
        await SendAsync(viewer, new { v = 1, type = "annotate" });
        (await NextAsync(viewer, "error", _ => true)).GetProperty("code").GetString().Should().Be("bad_message");
        await SendAsync(ann, new { v = 1, type = "mark", id = "s2", color = 3, points = new[] { 5, 5, 6, 6 } });
        await NextAsync(viewer, "mark", m => m.GetProperty("id").GetString() == "s2");

        // Someone joining the edge later gets the marks there are.
        var second = await JoinAsync(_edge, Ticket(call, Guid.NewGuid(), "Second viewer", CallPermissions.React, "edge"));
        await NextAsync(second, "annotation", m => m.GetProperty("participant").GetString() == p);
        var marks = await NextAsync(second, "marks", _ => true);
        marks.GetProperty("marks").EnumerateArray().Select(m => m.GetProperty("id").GetString()).Should().Equal("s1", "s2");

        // Cleared and stopped on the origin: so on the edge.
        await SendAsync(presenter, new { v = 1, type = "clearmarks" });
        await NextAsync(second, "marks", m => m.GetProperty("marks").GetArrayLength() == 0);
        await SendAsync(presenter, new { v = 1, type = "annotate", on = false });
        await NextAsync(second, "annotation", m => m.GetProperty("participant").ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task The_relay_needs_the_relay_right_and_a_call_hosted_here()
    {
        var call = Guid.NewGuid();
        var client = _origin.GetTestServer().CreateWebSocketClient();
        var withoutRight = Ticket(call, Guid.Empty, "x", CallPermissions.Record, "origin");
        var refused = async () => await client.ConnectAsync(new Uri($"ws://localhost{MediaNodeHost.RelayPath}?ticket={Uri.EscapeDataString(withoutRight)}"), CancellationToken.None);
        (await refused.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("401");
        var notHere = Ticket(call, Guid.Empty, "x", CallPermissions.Relay, "origin");
        var missing = async () => await client.ConnectAsync(new Uri($"ws://localhost{MediaNodeHost.RelayPath}?ticket={Uri.EscapeDataString(notHere)}"), CancellationToken.None);
        (await missing.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("404");
    }

    [Fact]
    public void Relay_packets_keep_who_sent_them_their_flags_and_level()
    {
        var who = Guid.NewGuid().ToString("N");
        var rtp = Rtp(42, 7, 9, video: true, keyFrame: true);
        var message = RelayProtocol.Packet(who, rtp, keyFrame: true, video: true, level: 33);
        RelayProtocol.TryReadPacket(message, out var participant, out var key, out var video, out var level, out var offset).Should().BeTrue();
        (participant, key, video, level).Should().Be((who, true, true, 33));
        message.AsSpan(offset).SequenceEqual(rtp).Should().BeTrue();
        RelayProtocol.SsrcOf(message.AsSpan(offset)).Should().Be(42u);
        RelayProtocol.TryReadPacket(RelayProtocol.Packet(who, rtp, false, false, -1), out _, out _, out _, out var none, out _).Should().BeTrue();
        none.Should().Be(-1);
    }

    [Fact]
    public void The_upstream_command_names_a_websocket_and_carries_a_ticket()
    {
        var call = Guid.NewGuid();
        var command = new NodeCommand(call, NodeAction.Upstream, Upstream: "ws://media-1:8080/media/relay", Ticket: "a.b.c");
        NodeCommand.Parse(command.Write()).Should().Be(command);
        NodeCommand.Parse(new NodeCommand(call, NodeAction.Upstream, Upstream: "http://media-1:8080/media/relay", Ticket: "a.b.c").Write()).Should().BeNull();
        NodeCommand.Parse(new NodeCommand(call, NodeAction.Upstream, Upstream: "ws://media-1:8080/media/relay").Write()).Should().BeNull();
    }

    [Fact]
    public async Task A_town_halls_attendee_chat_reaches_everyone_at_the_origin_and_the_edges_with_hidden_names_kept_hidden()
    {
        // T-647: "Attendees can only send up to 200 characters of text and emojis"; they see "only the last 200 messages".
        var call = Guid.NewGuid();
        var presenter = await JoinAsync(_origin, Ticket(call, Guid.NewGuid(), "Presenter", CallPermissions.Microphone | CallPermissions.Comment, "origin"));
        var origin = RoomOf(_origin, call);
        _edge.Services.GetRequiredService<MediaNodeHost>().Apply(new NodeCommand(call, NodeAction.Upstream,
            Upstream: $"ws://localhost{MediaNodeHost.RelayPath}", Ticket: Ticket(call, Guid.Empty, "relay", CallPermissions.Relay, "origin")));
        var annId = Guid.NewGuid().ToString("N");
        var ann = await JoinAsync(_edge, Ticket(call, Guid.Parse(annId), "Ann", CallPermissions.Comment | CallPermissions.Masked, "edge"));
        var bob = await JoinAsync(_edge, Ticket(call, Guid.NewGuid(), "Bob", CallPermissions.Masked, "edge"));
        var edge = RoomOf(_edge, call);
        await EventuallyAsync(() => origin.Relays.Count == 1 && edge.Upstream?.Connected == true);

        // Bob may not write; Ann's comment, on one line, reaches the presenter with her name and Bob without it (names hidden).
        await SendAsync(bob, new { v = 1, type = "comment", text = "not allowed" });
        await SendAsync(ann, new { v = 1, type = "comment", text = "  Great talk\nthanks 👏  " });
        var atOrigin = await NextAsync(presenter, "comment", _ => true);
        (atOrigin.GetProperty("id").GetInt64(), atOrigin.GetProperty("participant").GetString(), atOrigin.GetProperty("name").GetString(),
            atOrigin.GetProperty("text").GetString()).Should().Be((1L, annId, "Ann", "Great talk thanks 👏"));
        var atBob = await NextAsync(bob, "comment", _ => true);
        (atBob.GetProperty("id").GetInt64(), atBob.GetProperty("name").GetString()).Should().Be((1L, ""));
        (await NextAsync(ann, "comment", _ => true)).GetProperty("name").GetString().Should().Be("Ann");

        // The presenter answers; one a second each, so Ann's second comment at once is dropped; too long is refused.
        await SendAsync(ann, new { v = 1, type = "comment", text = "again" });
        await SendAsync(presenter, new { v = 1, type = "comment", text = new string('x', 201) });
        await SendAsync(presenter, new { v = 1, type = "comment", text = "Thank you" });
        var reply = await NextAsync(bob, "comment", m => m.GetProperty("text").GetString() == "Thank you");
        (reply.GetProperty("id").GetInt64(), reply.GetProperty("name").GetString()).Should().Be((2L, "Presenter"));

        // Someone joining later gets the chat so far.
        var carol = await JoinAsync(_edge, Ticket(call, Guid.NewGuid(), "Carol", CallPermissions.Comment, "edge"));
        var history = await NextAsync(carol, "comments", _ => true);
        history.GetProperty("comments").EnumerateArray().Select(c => (c.GetProperty("name").GetString(), c.GetProperty("text").GetString()))
            .Should().Equal(("Ann", "Great talk thanks 👏"), ("Presenter", "Thank you"));
    }
}
