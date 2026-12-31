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
/// The node applies the API's moderation commands (docs/00 D38, T-152, T-164, T-165) to people connected through its real
/// signalling WebSocket with a Chromium offer: mute, new rights, removal, the end of the call; and carries what happens in a
/// meeting between them: hands in the order raised, reactions, microphone and camera states (T-154, T-155, T-157).
/// </summary>
public sealed class ModerationTests : IAsyncLifetime
{
    private const string NodeId = "node-test";
    private const string KeyId = "k1";
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private WebApplication _app = null!;

    public async Task InitializeAsync()
    {
        _app = MediaNodeApp.Build([], builder =>
        {
            builder.WebHost.UseTestServer();
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["BC_MEDIA_NODE_ID"] = NodeId,
                ["BC_MEDIA_PUBLIC_IP"] = "127.0.0.1",
                ["BC_MEDIA_UDP_PORT"] = "0",
                ["BC_MEDIA_TCP_PORT"] = "0",
                ["BC_MEDIA_TICKET_KEYS_URL"] = "http://unused.invalid/",
                ["BC_MEDIA_SIGNAL_URL"] = "ws://localhost/media/ws",
            });
            builder.Services.AddSingleton(new TicketKeysOverride(new Keys(new Dictionary<string, ECDsa> { [KeyId] = _key })));
        });
        await _app.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _key.Dispose();
    }

    private MediaNodeHost Host => _app.Services.GetRequiredService<MediaNodeHost>();

    private sealed class Keys(IReadOnlyDictionary<string, ECDsa> keys) : ITicketKeys
    {
        public Task<IReadOnlyDictionary<string, ECDsa>> GetAsync(bool refresh, CancellationToken ct) => Task.FromResult(keys);
    }

    private sealed record Person(WebSocket Socket, string Id);

    private async Task<Person> JoinAsync(Guid call, string name, CallPermissions permissions = CallPermissions.Microphone | CallPermissions.Camera,
        Guid? user = null, Guid? device = null)
    {
        user ??= Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var ticket = CallTicket.Sign(new CallTicketClaims(call, Guid.NewGuid(), user.Value, name, permissions, NodeId, now.ToUnixTimeSeconds(),
            now.Add(CallTicket.Lifetime).ToUnixTimeSeconds(), Guid.NewGuid().ToString("N"), device), _key, KeyId);
        var socket = await _app.GetTestServer().CreateWebSocketClient()
            .ConnectAsync(new Uri($"ws://localhost{MediaNodeHost.SignalPath}?ticket={Uri.EscapeDataString(ticket)}"), CancellationToken.None);
        var sdp = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Corpus", "chromium-audio-video.sdp"));
        await SendAsync(socket, new { v = 1, type = "offer", sdp });
        (await NextAsync(socket, "answer")).GetProperty("sdp").GetString().Should().StartWith("v=0");
        return new Person(socket, (device ?? user.Value).ToString("N"));
    }

    private static Task SendAsync(WebSocket socket, object message) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>Messages read while waiting for another type, kept for a later wait on them (in the order they came).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<WebSocket, List<JsonElement>> Skipped = new();

    /// <summary>The next message of this type (others are kept for later waits), or the close if it comes first.</summary>
    private static async Task<JsonElement> NextAsync(WebSocket socket, string type)
    {
        var skipped = Skipped.GetOrCreateValue(socket);
        var index = skipped.FindIndex(m => m.GetProperty("type").GetString() == type);
        if (index >= 0)
        {
            var kept = skipped[index];
            skipped.RemoveAt(index);
            return kept;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var buffer = new byte[256 * 1024];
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

            if (result.MessageType == WebSocketMessageType.Close)
            {
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                return JsonSerializer.SerializeToElement(new { type = "closed", reason = result.CloseStatusDescription });
            }

            var message = JsonDocument.Parse(Encoding.UTF8.GetString(buffer, 0, length)).RootElement.Clone();
            if (message.GetProperty("type").GetString() == type)
            {
                return message;
            }

            skipped.Add(message);
        }
    }

    private Participant ParticipantOf(Guid call, Person person) =>
        Host.Rooms.Single(r => r.CallId == call).Sessions.Single(s => s.Participant.Id == person.Id).Participant;

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        condition().Should().BeTrue();
    }

    [Fact]
    public async Task A_page_of_sixteen_tiles_offers_again_with_twenty_video_sections_and_gets_a_slot_for_each()
    {
        // T-375: the client grows from four tiles to sixteen and offers again; Chromium writes about 4 KB per video section, so
        // the offer is far above the 32 KB the node once took.
        var call = Guid.NewGuid();
        var ann = await JoinAsync(call, "Ann");
        var offer = await OfferAsync(20);
        Encoding.UTF8.GetByteCount(offer).Should().BeGreaterThan(64 * 1024);

        await SendAsync(ann.Socket, new { v = 1, type = "offer", sdp = offer });
        var answer = (await NextAsync(ann.Socket, "answer")).GetProperty("sdp").GetString()!;
        answer.Split("\r\n").Count(l => l.StartsWith("m=video", StringComparison.Ordinal) && !l.StartsWith("m=video 0 ", StringComparison.Ordinal))
            .Should().Be(20);
    }

    /// <summary>Chromium's offer with this many video sections, all but the first receive-only.</summary>
    private static async Task<string> OfferAsync(int videoSections)
    {
        var sdp = (await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Corpus", "chromium-audio-video.sdp"))).ReplaceLineEndings("\r\n");
        var lines = sdp.Split("\r\n").ToList();
        var start = lines.FindIndex(l => l.StartsWith("m=video", StringComparison.Ordinal));
        var end = lines.FindIndex(start, l => l.StartsWith("a=ssrc", StringComparison.Ordinal));
        var section = lines.GetRange(start, end - start).Where(l => !l.StartsWith("a=msid:", StringComparison.Ordinal)).ToList();
        var more = Enumerable.Range(2, videoSections - 1).SelectMany(mid => section.Select(l =>
            l == "a=mid:1" ? $"a=mid:{mid}" : l == "a=sendrecv" ? "a=recvonly" : l));
        return string.Join("\r\n", lines.Where(l => l.Length > 0)
            .Select(l => l == "a=group:BUNDLE 0 1" ? "a=group:BUNDLE " + string.Join(' ', Enumerable.Range(0, videoSections + 1)) : l)
            .Concat(more)) + "\r\n";
    }

    private static string IceUfrag(string sdp) =>
        sdp.Split("\r\n").First(l => l.StartsWith("a=ice-ufrag:", StringComparison.Ordinal))["a=ice-ufrag:".Length..];

    [Fact]
    public async Task The_largest_page_with_a_shared_screen_gets_fifty_slots_and_may_watch_them_all()
    {
        // BUG-273: this offer was above the SDP parser's limits, so the large gallery never got its slots.
        var call = Guid.NewGuid();
        var ann = await JoinAsync(call, "Ann");
        await SendAsync(ann.Socket, new { v = 1, type = "offer", sdp = await OfferAsync(50) });
        await NextAsync(ann.Socket, "answer");
        ParticipantOf(call, ann).VideoSlotList.Should().HaveCount(50);

        var room = Host.Rooms.Single(r => r.CallId == call).Room;
        var people = Enumerable.Range(0, 49).Select(_ => Guid.NewGuid().ToString("N")).ToList();
        foreach (var id in people)
        {
            room.Join(id, CallPermissions.Camera | CallPermissions.ScreenShare);
        }

        await SendAsync(ann.Socket, new { v = 1, type = "watch", participants = people.Prepend("screen:" + people[0]), layers = Enumerable.Repeat(0, 50) });
        await EventuallyAsync(() => ParticipantOf(call, ann).Watching.Count == 50);
    }

    [Fact]
    public void Forty_nine_people_and_a_shared_screen_are_one_watch_message()
    {
        // BUG-273: fifty tiles; the node took 49 and refused the whole message.
        static byte[] Watch(int tiles) => JsonSerializer.SerializeToUtf8Bytes(new { v = 1, type = "watch",
            participants = Enumerable.Range(0, tiles).Select(_ => Guid.NewGuid().ToString("N")), layers = Enumerable.Repeat(0, tiles) });
        Signals.Parse(Watch(50), out var error)!.Participants.Should().HaveCount(50);
        error.Should().BeNull();
        Signals.Parse(Watch(51), out error).Should().BeNull();
        error.Should().Be("bad_message");
    }

    [Fact]
    public async Task Asking_for_more_slots_keeps_the_connection_and_only_new_credentials_restart_ice()
    {
        // BUG-274: an offer for more tiles got new ICE credentials every time, so the media path was set up again for each bigger page.
        var call = Guid.NewGuid();
        var ann = await JoinAsync(call, "Ann");
        var offer = await OfferAsync(10);
        await SendAsync(ann.Socket, new { v = 1, type = "offer", sdp = offer });
        var before = IceUfrag((await NextAsync(ann.Socket, "answer")).GetProperty("sdp").GetString()!);
        var more = await OfferAsync(17);
        await SendAsync(ann.Socket, new { v = 1, type = "offer", sdp = more });
        IceUfrag((await NextAsync(ann.Socket, "answer")).GetProperty("sdp").GetString()!).Should().Be(before);

        await SendAsync(ann.Socket, new { v = 1, type = "offer", sdp = more.Replace("a=ice-ufrag:" + IceUfrag(more), "a=ice-ufrag:abcd", StringComparison.Ordinal) });
        IceUfrag((await NextAsync(ann.Socket, "answer")).GetProperty("sdp").GetString()!).Should().NotBe(before, "a real ICE restart (RFC 8445 §9)");
    }

    [Fact]
    public async Task Muted_people_are_told_and_may_unmute_only_while_they_keep_the_microphone()
    {
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call, "Lan");
        var minh = await JoinAsync(call, "Minh");

        Host.Apply(new NodeCommand(call, NodeAction.Mute, minh.Id));
        await NextAsync(minh.Socket, "muted");
        ParticipantOf(call, minh).ForceMuted.Should().BeTrue();
        await SendAsync(minh.Socket, new { v = 1, type = "unmute" });
        await EventuallyAsync(() => !ParticipantOf(call, minh).ForceMuted);

        // Now an attendee with the camera only: muted again, unmuting does nothing.
        Host.Apply(new NodeCommand(call, NodeAction.Permissions, minh.Id, CallPermissions.Camera));
        (await NextAsync(minh.Socket, "permissions")).GetProperty("permissions").GetInt32().Should().Be((int)CallPermissions.Camera);
        ParticipantOf(call, minh).Permissions.Should().Be(CallPermissions.Camera);
        Host.Apply(new NodeCommand(call, NodeAction.Mute, minh.Id));
        await NextAsync(minh.Socket, "muted");
        await SendAsync(minh.Socket, new { v = 1, type = "unmute" });
        await SendAsync(minh.Socket, new { v = 1, type = "hold", on = false }); // processed after the unmute: a marker
        await Task.Delay(100);
        ParticipantOf(call, minh).ForceMuted.Should().BeTrue();
        ParticipantOf(call, lan).ForceMuted.Should().BeFalse("nobody else was touched");
    }

    [Fact]
    public async Task Someone_arriving_or_leaving_is_told_at_once_and_the_last_one_leaves_no_room_behind()
    {
        var call = Guid.NewGuid();
        var told = System.Threading.Channels.Channel.CreateUnbounded<int>();
        Host.PeopleChanged += id => told.Writer.TryWrite(id == call ? Host.RoomOf(call)?.Count ?? 0 : -1);
        async Task<int> Next() => await told.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        var lan = await JoinAsync(call, "Lan");
        (await Next()).Should().Be(1);
        var minh = await JoinAsync(call, "Minh");
        (await Next()).Should().Be(2);
        await minh.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        (await Next()).Should().Be(1);
        await lan.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        (await Next()).Should().Be(0);
    }

    [Fact]
    public async Task Removed_people_are_disconnected_and_ending_the_call_disconnects_everyone()
    {
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call, "Lan");
        var minh = await JoinAsync(call, "Minh");
        var other = Guid.NewGuid();
        var elsewhere = await JoinAsync(other, "Elsewhere");

        Host.Apply(new NodeCommand(call, NodeAction.Remove, minh.Id));
        (await NextAsync(minh.Socket, "never")).GetProperty("reason").GetString().Should().Be("removed");
        var roster = await NextAsync(lan.Socket, "roster");
        while (roster.GetProperty("participants").GetArrayLength() != 1)
        {
            roster = await NextAsync(lan.Socket, "roster");
        }

        roster.GetProperty("participants")[0].GetProperty("id").GetString().Should().Be(lan.Id);

        // Someone edits their display name for the meeting (T-664): everyone's roster shows it at once.
        Host.Apply(new NodeCommand(call, NodeAction.Rename, lan.Id, Name: "Lan (Sales)"));
        roster = await NextAsync(lan.Socket, "roster");
        while (roster.GetProperty("participants")[0].GetProperty("name").GetString() != "Lan (Sales)")
        {
            roster = await NextAsync(lan.Socket, "roster");
        }

        // A caption (T-1038) reaches everyone in this call, and nobody in another.
        Host.Apply(new NodeCommand(call, NodeAction.Caption, Text: "Xin chào", Sequence: 7));
        var caption = await NextAsync(lan.Socket, "caption");
        (caption.GetProperty("sequence").GetInt64(), caption.GetProperty("text").GetString()).Should().Be((7L, "Xin chào"));

        // A restarting event (T-658) sends its audience back to the join screen with its own reason.
        var hoa = await JoinAsync(call, "Hoa");
        Host.Apply(new NodeCommand(call, NodeAction.Restart, hoa.Id));
        (await NextAsync(hoa.Socket, "never")).GetProperty("reason").GetString().Should().Be("restarting");

        Host.Apply(new NodeCommand(call, NodeAction.End));
        (await NextAsync(lan.Socket, "never")).GetProperty("reason").GetString().Should().Be("ended");
        await EventuallyAsync(() => Host.Rooms.All(r => r.CallId != call));
        Host.Rooms.Single().CallId.Should().Be(other, "another call on the node goes on");
        elsewhere.Socket.State.Should().Be(WebSocketState.Open);
    }

    [Fact]
    public async Task Hands_keep_the_order_they_went_up_in_and_only_organisers_and_presenters_lower_someone_elses()
    {
        var call = Guid.NewGuid();
        var org = await JoinAsync(call, "Organiser", CallPermissions.Microphone | CallPermissions.Moderate);
        var lan = await JoinAsync(call, "Lan");
        var minh = await JoinAsync(call, "Minh");

        await SendAsync(minh.Socket, new { v = 1, type = "hand", up = true });
        await HandsAsync(org.Socket, minh.Id);
        await SendAsync(lan.Socket, new { v = 1, type = "hand", up = true });
        await HandsAsync(org.Socket, minh.Id, lan.Id);

        // Lan cannot lower Minh's hand; the organiser can. Someone arriving sees the hands still up.
        await SendAsync(lan.Socket, new { v = 1, type = "hand", up = false, participant = minh.Id });
        await SendAsync(org.Socket, new { v = 1, type = "hand", up = false, participant = minh.Id });
        await HandsAsync(lan.Socket, lan.Id);
        var late = await JoinAsync(call, "Late");
        await HandsAsync(late.Socket, lan.Id);

        // A presenter (who may share) lowers an attendee's hand too.
        var presenter = await JoinAsync(call, "Presenter", CallPermissions.Microphone | CallPermissions.ScreenShare);
        await SendAsync(late.Socket, new { v = 1, type = "hand", up = true });
        await HandsAsync(org.Socket, lan.Id, late.Id);
        await SendAsync(presenter.Socket, new { v = 1, type = "hand", up = false, participant = late.Id });
        await HandsAsync(org.Socket, lan.Id);

        // Leaving lowers the hand.
        await lan.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await HandsAsync(org.Socket);
    }

    [Fact]
    public async Task An_attendee_raises_no_hand_where_the_meeting_does_not_allow_it_and_a_raised_one_comes_down_when_it_is_turned_off()
    {
        // T-704 ("Allow raise hands" off): the node ignores an attendee's hand going up; organisers still raise theirs.
        var call = Guid.NewGuid();
        var org = await JoinAsync(call, "Organiser", CallPermissions.Microphone | CallPermissions.Moderate);
        var lan = await JoinAsync(call, "Lan", CallPermissions.Microphone | CallPermissions.NoHand);
        var minh = await JoinAsync(call, "Minh");

        await SendAsync(lan.Socket, new { v = 1, type = "hand", up = true });
        await Task.Delay(500);
        await SendAsync(minh.Socket, new { v = 1, type = "hand", up = true });
        await HandsAsync(org.Socket, minh.Id);
        await SendAsync(org.Socket, new { v = 1, type = "hand", up = true });
        await HandsAsync(org.Socket, minh.Id, org.Id);

        // Turned off while Minh's hand is up: it comes down; the organiser's stays.
        Host.Apply(new NodeCommand(call, NodeAction.Permissions, minh.Id, CallPermissions.Microphone | CallPermissions.NoHand));
        await HandsAsync(org.Socket, org.Id);
    }

    [Fact]
    public async Task Organisers_and_presenters_lower_every_hand_at_once_and_attendees_cannot()
    {
        // T-377 (Microsoft Support "Raise your hand in a Teams meeting", read 2026-12-14: presenters or organizers "lower everyone's hand at once").
        var call = Guid.NewGuid();
        var org = await JoinAsync(call, "Organiser", CallPermissions.Microphone | CallPermissions.Moderate);
        var lan = await JoinAsync(call, "Lan");
        var minh = await JoinAsync(call, "Minh");
        // One after the other: two sockets sending at once reach the node in either order, and hands keep the order they went up.
        await SendAsync(minh.Socket, new { v = 1, type = "hand", up = true });
        await HandsAsync(org.Socket, minh.Id);
        await SendAsync(lan.Socket, new { v = 1, type = "hand", up = true });
        await HandsAsync(org.Socket, minh.Id, lan.Id);

        // An attendee's request changes nothing: after it, Minh lowers his own and Lan's is still up.
        await SendAsync(lan.Socket, new { v = 1, type = "lowerhands" });
        await SendAsync(minh.Socket, new { v = 1, type = "hand", up = false });
        await HandsAsync(org.Socket, lan.Id);
        await SendAsync(minh.Socket, new { v = 1, type = "hand", up = true });
        await HandsAsync(org.Socket, lan.Id, minh.Id);
        await SendAsync(org.Socket, new { v = 1, type = "lowerhands" });
        // Always read where every change so far was read: the others still hold the empty list they got on joining.
        await HandsAsync(org.Socket);

        var presenter = await JoinAsync(call, "Presenter", CallPermissions.Microphone | CallPermissions.ScreenShare);
        await SendAsync(minh.Socket, new { v = 1, type = "hand", up = true });
        await HandsAsync(org.Socket, minh.Id);
        await SendAsync(presenter.Socket, new { v = 1, type = "lowerhands" });
        await HandsAsync(org.Socket);

        // A presenter whose organisation limits presenters (T-665: "Lower hands | Yes | No") lowers neither one hand nor all; only their own.
        var limited = await JoinAsync(call, "Limited", CallPermissions.Microphone | CallPermissions.ScreenShare | CallPermissions.HandsOff);
        await SendAsync(minh.Socket, new { v = 1, type = "hand", up = true });
        await HandsAsync(org.Socket, minh.Id);
        await SendAsync(limited.Socket, new { v = 1, type = "hand", up = true });
        await HandsAsync(org.Socket, minh.Id, limited.Id);
        await SendAsync(limited.Socket, new { v = 1, type = "lowerhands" });
        await SendAsync(limited.Socket, new { v = 1, type = "hand", up = false, participant = minh.Id });
        await SendAsync(limited.Socket, new { v = 1, type = "hand", up = false });
        await HandsAsync(org.Socket, minh.Id);
    }

    private static async Task HandsAsync(WebSocket socket, params string[] expected)
    {
        var hands = await NextAsync(socket, "hands");
        while (!hands.GetProperty("participants").EnumerateArray().Select(p => p.GetString()).SequenceEqual(expected))
        {
            hands = await NextAsync(socket, "hands");
        }
    }

    [Fact]
    public async Task Real_time_text_turned_on_by_someone_allowed_stays_on_for_everyone_and_carries_what_they_type()
    {
        // T-639: on for everyone, also those who come later; only those allowed turn it on and type; at most 2,000 characters.
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call, "Lan", CallPermissions.Microphone | CallPermissions.RealTimeText);
        var off = await JoinAsync(call, "NoRtt", CallPermissions.Microphone);

        await SendAsync(off.Socket, new { v = 1, type = "rtt" });
        await SendAsync(lan.Socket, new { v = 1, type = "rtttext", text = "too early", done = false });
        await SendAsync(lan.Socket, new { v = 1, type = "rtt" });
        (await NextAsync(off.Socket, "rtt")).GetProperty("on").GetBoolean().Should().BeTrue();

        await SendAsync(off.Socket, new { v = 1, type = "rtttext", text = "not mine to send", done = true });
        await SendAsync(lan.Socket, new { v = 1, type = "rtttext", text = "Hel", done = false });
        var typed = await NextAsync(off.Socket, "rtttext");
        (typed.GetProperty("participant").GetString(), typed.GetProperty("text").GetString(), typed.GetProperty("done").GetBoolean())
            .Should().Be((lan.Id, "Hel", false), "nothing came before it was on, nor from someone without the right");
        await SendAsync(lan.Socket, new { v = 1, type = "rtttext", text = "Hello", done = true });
        (await NextAsync(off.Socket, "rtttext")).GetProperty("done").GetBoolean().Should().BeTrue("the end of a message always goes");

        await SendAsync(lan.Socket, new { v = 1, type = "rtttext", text = new string('x', 2001), done = false });
        (await NextAsync(lan.Socket, "error")).GetProperty("code").GetString().Should().Be("bad_message");

        var late = await JoinAsync(call, "Late", CallPermissions.Microphone);
        (await NextAsync(late.Socket, "rtt")).GetProperty("on").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Reactions_go_to_everyone_from_people_allowed_to_react_and_not_faster_than_the_limit()
    {
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call, "Lan", CallPermissions.Microphone | CallPermissions.React);
        var mute = await JoinAsync(call, "NoReactions", CallPermissions.Microphone);

        await SendAsync(mute.Socket, new { v = 1, type = "react", reaction = "like" });
        await SendAsync(lan.Socket, new { v = 1, type = "react", reaction = "applause" });
        await SendAsync(lan.Socket, new { v = 1, type = "react", reaction = "love" }); // within 300 ms: dropped
        await SendAsync(lan.Socket, new { v = 1, type = "react", reaction = "fireworks" }); // not one of ours
        (await NextAsync(lan.Socket, "error")).GetProperty("code").GetString().Should().Be("bad_message");
        var first = await NextAsync(mute.Socket, "reaction");
        first.GetProperty("participant").GetString().Should().Be(lan.Id, "someone without the right does not react");
        first.GetProperty("reaction").GetString().Should().Be("applause");

        await Task.Delay(350);
        await SendAsync(lan.Socket, new { v = 1, type = "react", reaction = "laugh" });
        (await NextAsync(mute.Socket, "reaction")).GetProperty("reaction").GetString().Should().Be("laugh", "the one in between was dropped");

        // An organisation's branded reaction travels as its id (T-341); anything else of that length is refused.
        await Task.Delay(350);
        var branded = Guid.NewGuid().ToString("N");
        await SendAsync(lan.Socket, new { v = 1, type = "react", reaction = "NOT-AN-ID-" + new string('x', 22) });
        (await NextAsync(lan.Socket, "error")).GetProperty("code").GetString().Should().Be("bad_message");
        await SendAsync(lan.Socket, new { v = 1, type = "react", reaction = branded });
        (await NextAsync(mute.Socket, "reaction")).GetProperty("reaction").GetString().Should().Be(branded);
    }

    [Fact]
    public async Task Everyone_learns_each_others_microphone_and_camera()
    {
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call, "Lan");
        var minh = await JoinAsync(call, "Minh");
        await SendAsync(minh.Socket, new { v = 1, type = "state", mic = false, camera = true });
        var states = await NextAsync(lan.Socket, "states");
        while (states.GetProperty("participants").GetArrayLength() == 0)
        {
            states = await NextAsync(lan.Socket, "states");
        }

        var entry = states.GetProperty("participants").EnumerateArray().Single();
        entry.GetProperty("id").GetString().Should().Be(minh.Id);
        entry.GetProperty("mic").GetBoolean().Should().BeFalse();
        entry.GetProperty("camera").GetBoolean().Should().BeTrue();
        entry.TryGetProperty("beside", out _).Should().BeFalse("only someone showing their video beside their content says so");
    }

    [Fact]
    public async Task Someone_joining_with_voices_only_watches_no_video_whatever_they_ask_for()
    {
        // T-592: a meeting that prevents screen captures, joined from an app that cannot keep them out.
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call, "Lan", CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare);
        var ann = await JoinAsync(call, "Ann", CallPermissions.Microphone | CallPermissions.AudioOnly);
        var bob = await JoinAsync(call, "Bob", CallPermissions.Microphone | CallPermissions.Camera);
        await SendAsync(ann.Socket, new { v = 1, type = "watch", participants = new[] { lan.Id, "screen:" + lan.Id } });
        await SendAsync(bob.Socket, new { v = 1, type = "watch", participants = new[] { lan.Id } });
        await EventuallyAsync(() => ParticipantOf(call, bob).Watching.Count == 1);
        ParticipantOf(call, ann).Watching.Should().BeEmpty();
    }

    [Fact]
    public async Task Someone_whose_policy_turns_video_off_watches_shared_screens_but_no_cameras()
    {
        // T-671 IPVideoMode "DISABLED to prohibit outgoing and incoming video in the meeting".
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call, "Lan", CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare);
        var ann = await JoinAsync(call, "Ann", CallPermissions.Microphone | CallPermissions.NoVideo);
        await SendAsync(ann.Socket, new { v = 1, type = "watch", participants = new[] { lan.Id, "screen:" + lan.Id } });
        await EventuallyAsync(() => ParticipantOf(call, ann).Watching.Count == 1);
        ParticipantOf(call, ann).Watching.Should().Equal("screen:" + lan.Id);
    }

    [Fact]
    public async Task Attendees_of_a_meeting_hiding_their_names_get_none_for_each_other_and_a_presenter_s_shows()
    {
        // T-507 (Microsoft Support "Hide attendee names in Microsoft Teams meetings and webinars", read 2026-12-14).
        var call = Guid.NewGuid();
        const CallPermissions attendee = CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.Masked;
        var host = await JoinAsync(call, "Host", CallPermissions.Microphone | CallPermissions.Moderate);
        var ann = await JoinAsync(call, "Ann", attendee);
        var bob = await JoinAsync(call, "Bob", attendee);
        static async Task<Dictionary<string, string>> NamesAsync(WebSocket socket, int count)
        {
            var roster = await NextAsync(socket, "roster");
            while (roster.GetProperty("participants").GetArrayLength() != count)
            {
                roster = await NextAsync(socket, "roster");
            }

            return roster.GetProperty("participants").EnumerateArray().ToDictionary(e => e.GetProperty("id").GetString()!, e => e.GetProperty("name").GetString()!);
        }

        var annSees = await NamesAsync(ann.Socket, 3);
        annSees[bob.Id].Should().BeEmpty("another attendee's name is hidden");
        annSees[ann.Id].Should().Be("Ann", "her own name is hers");
        annSees[host.Id].Should().Be("Host", "organisers and presenters keep their names");
        (await NamesAsync(host.Socket, 3))[bob.Id].Should().Be("Bob", "the organiser sees attendees' names");

        // Bob made a presenter: his name shows to Ann, and he sees hers.
        Host.Apply(new NodeCommand(call, NodeAction.Permissions, bob.Id, CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare));
        static async Task UntilAsync(WebSocket socket, string id, string name)
        {
            while ((await NamesAsync(socket, 3)).GetValueOrDefault(id) != name)
            {
            }
        }

        await UntilAsync(ann.Socket, bob.Id, "Bob");
        await UntilAsync(bob.Socket, ann.Id, "Ann");
    }

    [Fact]
    public async Task Someone_sharing_shows_their_video_beside_the_content_only_with_the_camera_on_and_the_right_to_share()
    {
        // T-503 (Microsoft Support "Present content in Microsoft Teams meetings", read 2026-12-14: Layout "Side-by-side").
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call, "Lan", CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare);
        var minh = await JoinAsync(call, "Minh");
        await SendAsync(minh.Socket, new { v = 1, type = "state", mic = true, camera = true, beside = true }); // may not share: ignored
        await SendAsync(lan.Socket, new { v = 1, type = "state", mic = true, camera = false, beside = true }); // camera off: ignored
        await SendAsync(lan.Socket, new { v = 1, type = "state", mic = true, camera = true, beside = true });
        static bool Beside(JsonElement states, string id) => states.GetProperty("participants").EnumerateArray()
            .Any(e => e.GetProperty("id").GetString() == id && e.TryGetProperty("beside", out var b) && b.GetBoolean());
        var seen = await NextAsync(minh.Socket, "states");
        while (!Beside(seen, lan.Id))
        {
            seen = await NextAsync(minh.Socket, "states");
        }

        Beside(seen, minh.Id).Should().BeFalse();
        await SendAsync(lan.Socket, new { v = 1, type = "state", mic = true, camera = true, beside = "yes" });
        (await NextAsync(lan.Socket, "error")).GetProperty("code").GetString().Should().Be("bad_message");

        // T-717: where and how large, seen by everyone as it changes; out of range or unknown sides are refused.
        await SendAsync(lan.Socket, new { v = 1, type = "state", mic = true, camera = true, beside = true, side = "left", size = 35 });
        static JsonElement? Of(JsonElement states, string id) => states.GetProperty("participants").EnumerateArray()
            .Where(e => e.GetProperty("id").GetString() == id).Select(e => (JsonElement?)e).FirstOrDefault();
        seen = await NextAsync(minh.Socket, "states");
        while (Of(seen, lan.Id) is not { } placed || !placed.TryGetProperty("side", out _))
        {
            seen = await NextAsync(minh.Socket, "states");
        }

        var lanState = Of(seen, lan.Id)!.Value;
        (lanState.GetProperty("side").GetString(), lanState.GetProperty("size").GetInt32()).Should().Be(("left", 35));
        await SendAsync(lan.Socket, new { v = 1, type = "state", mic = true, camera = true, beside = true, side = "top" });
        (await NextAsync(lan.Socket, "error")).GetProperty("code").GetString().Should().Be("bad_message");
        await SendAsync(lan.Socket, new { v = 1, type = "state", mic = true, camera = true, beside = true, size = 80 });
        (await NextAsync(lan.Socket, "error")).GetProperty("code").GetString().Should().Be("bad_message");
        // Not beside the content: no side or size either.
        await SendAsync(lan.Socket, new { v = 1, type = "state", mic = true, camera = true, side = "right", size = 20 });
        seen = await NextAsync(minh.Socket, "states");
        while (Of(seen, lan.Id) is { } still && still.TryGetProperty("beside", out _))
        {
            seen = await NextAsync(minh.Socket, "states");
        }

        Of(seen, lan.Id)!.Value.TryGetProperty("side", out _).Should().BeFalse();
    }

    [Fact]
    public async Task A_second_device_joins_beside_the_first_is_removed_with_it_and_leaving_on_all_devices_closes_both()
    {
        // T-718 (Microsoft Support "Join a Microsoft Teams meeting on a second device", read 2026-12-16).
        var call = Guid.NewGuid();
        var lanUser = Guid.NewGuid();
        var lan = await JoinAsync(call, "Lan", user: lanUser);
        var lanPhone = await JoinAsync(call, "Lan", user: lanUser, device: Guid.NewGuid());
        var minh = await JoinAsync(call, "Minh");
        var room = Host.Rooms.Single(r => r.CallId == call);
        room.ParticipantIds.Should().Contain([lan.Id, lanPhone.Id]); // both devices stay in
        room.UserIds.Should().BeEquivalentTo([lanUser.ToString("N"), minh.Id]); // one person, counted once

        await SendAsync(lanPhone.Socket, new { v = 1, type = "leaveall" });
        (await NextAsync(lan.Socket, "closed")).GetProperty("reason").GetString().Should().Be("leftall");
        (await NextAsync(lanPhone.Socket, "closed")).GetProperty("reason").GetString().Should().Be("leftall");
        room.UserIds.Should().BeEquivalentTo([minh.Id]);

        // Removed by the organiser: from every device.
        var minhPhone = await JoinAsync(call, "Minh", user: Guid.ParseExact(minh.Id, "N"), device: Guid.NewGuid());
        Host.Apply(new NodeCommand(call, NodeAction.Remove, minh.Id));
        (await NextAsync(minh.Socket, "closed")).GetProperty("reason").GetString().Should().Be("removed");
        (await NextAsync(minhPhone.Socket, "closed")).GetProperty("reason").GetString().Should().Be("removed");
    }

    [Fact]
    public async Task The_organiser_spotlights_someone_for_everyone_and_the_spotlight_ends_when_they_leave()
    {
        var call = Guid.NewGuid();
        var org = await JoinAsync(call, "Organiser", CallPermissions.Microphone | CallPermissions.Moderate);
        var lan = await JoinAsync(call, "Lan");
        var minh = await JoinAsync(call, "Minh");

        await SpotlightAsync(lan.Socket, lan.Id); // not the organiser: nothing
        await SpotlightAsync(org.Socket, minh.Id);
        (await SpotlightsAsync(lan.Socket)).Should().Equal(minh.Id);
        var late = await JoinAsync(call, "Late");
        (await SpotlightsAsync(late.Socket)).Should().Equal([minh.Id], "someone arriving sees it");

        await minh.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        (await SpotlightsAsync(lan.Socket)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_presenter_spotlights_several_people_including_themselves_and_ends_them_one_by_one_or_all_at_once()
    {
        // T-720: "Organizers and presenters can spotlight anyone's video feed, including their own."; T-1024: several beside each other.
        var call = Guid.NewGuid();
        var presenter = await JoinAsync(call, "Presenter", CallPermissions.Microphone | CallPermissions.Spotlight);
        var lan = await JoinAsync(call, "Lan");
        var minh = await JoinAsync(call, "Minh");
        await SpotlightAsync(presenter.Socket, presenter.Id);
        (await SpotlightsAsync(lan.Socket)).Should().Equal(presenter.Id);
        await SpotlightAsync(presenter.Socket, lan.Id);
        (await SpotlightsAsync(lan.Socket)).Should().Equal(presenter.Id, lan.Id);
        await SpotlightAsync(presenter.Socket, lan.Id); // already there: nobody is told again
        await SpotlightAsync(presenter.Socket, minh.Id);
        (await SpotlightsAsync(lan.Socket)).Should().Equal(presenter.Id, lan.Id, minh.Id);
        await SpotlightAsync(presenter.Socket, lan.Id, on: false);
        (await SpotlightsAsync(lan.Socket)).Should().Equal(presenter.Id, minh.Id);
        await SendAsync(presenter.Socket, new { v = 1, type = "spotlight", participant = (string?)null });
        (await SpotlightsAsync(lan.Socket)).Should().BeEmpty();
    }

    [Fact]
    public async Task At_most_seven_people_are_in_the_spotlight()
    {
        // T-1024: "you can choose up to seven people's video feeds (including your own)".
        var call = Guid.NewGuid();
        var org = await JoinAsync(call, "Organiser", CallPermissions.Microphone | CallPermissions.Moderate);
        var people = new List<string>();
        for (var i = 0; i < Signals.MaxSpotlights + 1; i++)
        {
            people.Add((await JoinAsync(call, $"Person {i}")).Id);
        }

        var lit = people.Take(Signals.MaxSpotlights).ToList();
        foreach (var id in people)
        {
            await SpotlightAsync(org.Socket, id);
        }

        for (var i = 1; i <= lit.Count; i++)
        {
            (await SpotlightsAsync(org.Socket)).Should().Equal(lit.Take(i));
        }

        // The eighth changed nothing: the next word is about the first one's end.
        await SpotlightAsync(org.Socket, lit[0], on: false);
        (await SpotlightsAsync(org.Socket)).Should().Equal(lit.Skip(1));
    }

    [Fact]
    public async Task The_one_in_the_spotlight_leaves_it_and_nobody_else_can_end_it()
    {
        var call = Guid.NewGuid();
        var org = await JoinAsync(call, "Organiser", CallPermissions.Microphone | CallPermissions.Moderate);
        var lan = await JoinAsync(call, "Lan");
        var minh = await JoinAsync(call, "Minh");

        await SpotlightAsync(org.Socket, lan.Id);
        (await SpotlightsAsync(minh.Socket)).Should().Equal(lan.Id);
        await SpotlightAsync(minh.Socket, lan.Id, on: false); // not theirs to end
        await SendAsync(minh.Socket, new { v = 1, type = "spotlight", participant = (string?)null }); // nor all of them
        await SendAsync(lan.Socket, new { v = 1, type = "spotlight", participant = (string?)null });
        await SpotlightAsync(org.Socket, minh.Id);
        (await SpotlightsAsync(minh.Socket)).Should().Equal(lan.Id, minh.Id);
        await SpotlightAsync(lan.Socket, lan.Id, on: false);
        (await SpotlightsAsync(minh.Socket)).Should().Equal([minh.Id], "Lan left the spotlight, Minh stays in it");
        await SpotlightAsync(lan.Socket, lan.Id); // leaving is all they may do
        await SpotlightAsync(org.Socket, org.Id);
        (await SpotlightsAsync(minh.Socket)).Should().Equal(minh.Id, org.Id);
    }

    private static Task SpotlightAsync(WebSocket socket, string participant, bool on = true) => SendAsync(socket, new { v = 1, type = "spotlight", participant, on });

    private static async Task<IReadOnlyList<string>> SpotlightsAsync(WebSocket socket) =>
        [.. (await NextAsync(socket, "spotlight")).GetProperty("participants").EnumerateArray().Select(p => p.GetString()!)];

    [Fact]
    public async Task A_producer_chooses_which_presenters_the_audience_sees_and_can_show_everyone_again()
    {
        var call = Guid.NewGuid();
        var producer = await JoinAsync(call, "Producer", CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.Produce);
        var lan = await JoinAsync(call, "Lan");
        var minh = await JoinAsync(call, "Minh");
        var viewer = await JoinAsync(call, "Viewer", CallPermissions.React);

        // A presenter without production control changes nothing; the producer puts Lan alone on the audience's screen (T-334).
        await SendAsync(minh.Socket, new { v = 1, type = "onscreen", participants = new[] { minh.Id } });
        await SendAsync(producer.Socket, new { v = 1, type = "onscreen", participants = new[] { lan.Id } });
        (await NextAsync(lan.Socket, "onscreen")).GetProperty("participants").EnumerateArray().Select(p => p.GetString()).Should().Equal(lan.Id);
        await RosterAsync(viewer.Socket, lan.Id, viewer.Id);
        await RosterAsync(minh.Socket, producer.Id, lan.Id, minh.Id, viewer.Id); // the stage still sees everyone
        var late = await JoinAsync(call, "Late", CallPermissions.React);
        (await NextAsync(late.Socket, "onscreen")).GetProperty("participants").GetArrayLength().Should().Be(1, "someone arriving sees the choice");
        await RosterAsync(late.Socket, lan.Id, late.Id);

        // At most seven at a time; null shows everyone on stage again.
        await SendAsync(producer.Socket, new { v = 1, type = "onscreen", participants = Enumerable.Range(0, 8).Select(i => $"p{i}").ToArray() });
        (await NextAsync(producer.Socket, "error")).GetProperty("code").GetString().Should().Be("bad_message");
        await SendAsync(producer.Socket, new { v = 1, type = "onscreen", participants = (string[]?)null });
        await RosterAsync(viewer.Socket, producer.Id, lan.Id, minh.Id, viewer.Id);

        // How the audience sees shared content (T-502): only production control chooses, everyone hears it, someone arriving too.
        await SendAsync(minh.Socket, new { v = 1, type = "stagelayout", layout = "speakers" });
        await SendAsync(producer.Socket, new { v = 1, type = "stagelayout", layout = "contentOnly" });
        var chosen = await NextAsync(viewer.Socket, "stagelayout");
        chosen.GetProperty("layout").GetString().Should().Be("contentOnly");
        chosen.GetProperty("by").GetString().Should().Be("Producer", "who changed it last shows (T-506)");
        var later = await JoinAsync(call, "Later", CallPermissions.React);
        (await NextAsync(later.Socket, "stagelayout")).GetProperty("layout").GetString().Should().Be("contentOnly", "someone arriving gets the layout");
        // The speaker layout (T-854) is a choice of its own: it does not replace the content layout, and both reach late arrivals.
        await SendAsync(producer.Socket, new { v = 1, type = "stagelayout", layout = "dynamic" });
        (await NextAsync(viewer.Socket, "stagelayout")).GetProperty("layout").GetString().Should().Be("dynamic");
        var last = await JoinAsync(call, "Last", CallPermissions.React);
        (await NextAsync(last.Socket, "stagelayout")).GetProperty("layout").GetString().Should().Be("contentOnly");
        (await NextAsync(last.Socket, "stagelayout")).GetProperty("layout").GetString().Should().Be("dynamic");
        await SendAsync(producer.Socket, new { v = 1, type = "stagelayout", layout = "panelist" });
        (await NextAsync(producer.Socket, "error")).GetProperty("code").GetString().Should().Be("bad_message", "Panelist needs background removal");
        await SendAsync(producer.Socket, new { v = 1, type = "stagelayout", layout = "sideways" });
        (await NextAsync(producer.Socket, "error")).GetProperty("code").GetString().Should().Be("bad_message");
    }

    [Fact]
    public async Task A_shared_screen_reaches_people_arriving_later_and_the_audience_only_once_a_producer_shows_it()
    {
        var call = Guid.NewGuid();
        var producer = await JoinAsync(call, "Producer", CallPermissions.Microphone | CallPermissions.Produce);
        var lan = await JoinAsync(call, "Lan", CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare);
        var room = Host.Rooms.Single(r => r.CallId == call);
        const uint screen = 0x5C5C0001;
        room.Room.Publish(lan.Id, screen, BlueChat.Media.MediaKind.Video, isScreen: true);
        var payload = new byte[] { 0x10, 0x00, 0x9d, 0x01, 0x2a, 0x80, 0x02, 0xe0, 0x01, 0x00, 0x00, 0x00 };
        var packet = new byte[12 + payload.Length];
        packet[0] = 0x80;
        packet[1] = 96 | 0x80;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), screen);
        payload.CopyTo(packet, 12);
        room.Ingress(lan.Id, screen, packet, keyFrame: true, video: true, -1);
        await ScreensAsync(producer.Socket, lan.Id);

        // Someone arriving while Lan shares learns it at once (it was only told when a share started or stopped).
        var viewer = await JoinAsync(call, "Viewer", CallPermissions.React);
        await ScreensAsync(viewer.Socket, lan.Id);

        // Choosing who is on screen hides the share from the audience until it is brought on too (T-334); the stage still sees it.
        await SendAsync(producer.Socket, new { v = 1, type = "onscreen", participants = new[] { lan.Id } });
        await ScreensAsync(viewer.Socket);
        await ScreensAsync(producer.Socket, lan.Id);
        await SendAsync(producer.Socket, new { v = 1, type = "onscreen", participants = new[] { lan.Id, "screen:" + lan.Id } });
        await ScreensAsync(viewer.Socket, lan.Id);
    }

    [Fact]
    public async Task Two_people_share_at_once_a_third_or_a_meeting_that_shows_one_screen_ends_the_one_started_first()
    {
        var call = Guid.NewGuid();
        const CallPermissions Together = CallPermissions.Microphone | CallPermissions.ScreenShare | CallPermissions.ShareTogether;
        var viewer = await JoinAsync(call, "Viewer", CallPermissions.React);
        var lan = await JoinAsync(call, "Lan", Together);
        var minh = await JoinAsync(call, "Minh", Together);
        var quan = await JoinAsync(call, "Quan", Together);
        var room = Host.Rooms.Single(r => r.CallId == call);
        using var stopSending = new CancellationTokenSource();
        var sending = new System.Collections.Concurrent.ConcurrentDictionary<string, uint>();
        async Task FlowAsync()
        {
            for (ushort n = 1; !stopSending.IsCancellationRequested; n++)
            {
                foreach (var (id, ssrc) in sending)
                {
                    room.Ingress(id, ssrc, ScreenPacket(ssrc, n), keyFrame: true, video: true, -1);
                }

                await Task.Delay(100);
            }
        }

        void Share(string id, uint ssrc)
        {
            room.Room.Publish(id, ssrc, BlueChat.Media.MediaKind.Video, isScreen: true);
            sending[id] = ssrc;
        }

        var flow = FlowAsync();
        // In the order they started, whatever their ids.
        Share(minh.Id, 0x5C5C0011);
        await ScreensAsync(viewer.Socket, minh.Id);
        Share(lan.Id, 0x5C5C0012);
        await ScreensAsync(viewer.Socket, minh.Id, lan.Id);

        // The third takes the place of the first, who is told to stop.
        Share(quan.Id, 0x5C5C0013);
        (await NextAsync(minh.Socket, "stopshare")).GetProperty("by").GetString().Should().Be(quan.Id);
        await ScreensAsync(viewer.Socket, lan.Id, quan.Id);
        sending.TryRemove(minh.Id, out _);

        // The organiser turns it off: only the screen started last stays.
        foreach (var person in new[] { lan, minh, quan })
        {
            Host.Apply(new NodeCommand(call, NodeAction.Permissions, person.Id, Together & ~CallPermissions.ShareTogether));
        }

        (await NextAsync(lan.Socket, "stopshare")).GetProperty("by").GetString().Should().Be(quan.Id);
        await ScreensAsync(viewer.Socket, quan.Id);

        // Lan starts again at once, her old packets hardly gone: that is a new share, so it is Quan who makes room.
        await SendAsync(lan.Socket, new { v = 1, type = "share", on = false });
        await SendAsync(lan.Socket, new { v = 1, type = "share", on = true });
        (await NextAsync(quan.Socket, "stopshare")).GetProperty("by").GetString().Should().Be(lan.Id);
        await ScreensAsync(viewer.Socket, lan.Id);

        // Stopping ends it at once, whatever packets are still on their way.
        await SendAsync(lan.Socket, new { v = 1, type = "share", on = false });
        await ScreensAsync(viewer.Socket);
        await stopSending.CancelAsync();
        await flow;
    }

    private static byte[] ScreenPacket(uint ssrc, ushort sequence)
    {
        var payload = new byte[] { 0x10, 0x00, 0x9d, 0x01, 0x2a, 0x80, 0x02, 0xe0, 0x01, 0x00, 0x00, 0x00 };
        var packet = new byte[12 + payload.Length];
        packet[0] = 0x80;
        packet[1] = 96 | 0x80;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), sequence);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), sequence * 9000u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), ssrc);
        payload.CopyTo(packet, 12);
        return packet;
    }

    [Fact]
    public async Task The_person_sharing_lets_others_mark_the_screen_and_the_marks_go_when_they_stop()
    {
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call, "Lan", CallPermissions.Microphone | CallPermissions.ScreenShare | CallPermissions.React | CallPermissions.Annotate);
        var ann = await JoinAsync(call, "Ann", CallPermissions.Microphone | CallPermissions.React | CallPermissions.Annotate);
        // Annotations off by her meeting policy (T-640): she reacts but does not mark.
        var noPen = await JoinAsync(call, "NoPen", CallPermissions.Microphone | CallPermissions.React);
        var room = Host.Rooms.Single(r => r.CallId == call);
        const uint screen = 0x5C5C0002;
        room.Room.Publish(lan.Id, screen, BlueChat.Media.MediaKind.Video, isScreen: true);
        var payload = new byte[] { 0x10, 0x00, 0x9d, 0x01, 0x2a, 0x80, 0x02, 0xe0, 0x01, 0x00, 0x00, 0x00 };
        var packet = new byte[12 + payload.Length];
        packet[0] = 0x80;
        packet[1] = 96 | 0x80;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), screen);
        payload.CopyTo(packet, 12);
        room.Ingress(lan.Id, screen, packet, keyFrame: true, video: true, -1);
        await ScreensAsync(ann.Socket, lan.Id);

        // Only the person sharing turns marking on; a stroke before that goes nowhere.
        await SendAsync(ann.Socket, new { v = 1, type = "annotate", on = true });
        await SendAsync(ann.Socket, new { v = 1, type = "mark", id = "early", color = 0, points = new[] { 1, 1, 2, 2 } });
        // A bad message after them, answered on the same socket: the node has handled the two before it.
        await SendAsync(ann.Socket, new { v = 1, type = "annotate" });
        (await NextAsync(ann.Socket, "error")).GetProperty("code").GetString().Should().Be("bad_message");
        await SendAsync(lan.Socket, new { v = 1, type = "annotate", on = true });
        (await NextAsync(ann.Socket, "annotation")).GetProperty("participant").GetString().Should().Be(lan.Id);
        await SendAsync(ann.Socket, new { v = 1, type = "mark", id = "s1", color = 2, points = new[] { 0, 0, 5000, 5000, 10000, 10000 } });
        var mark = await NextAsync(lan.Socket, "mark");
        mark.GetProperty("participant").GetString().Should().Be(ann.Id);
        mark.GetProperty("id").GetString().Should().Be("s1");
        mark.GetProperty("color").GetInt32().Should().Be(2);
        mark.GetProperty("points").EnumerateArray().Select(p => p.GetInt32()).Should().Equal(0, 0, 5000, 5000, 10000, 10000);

        // A pen outside the set, or a point off the screen, is refused.
        await SendAsync(ann.Socket, new { v = 1, type = "mark", id = "s2", color = 9, points = new[] { 1, 1 } });
        (await NextAsync(ann.Socket, "error")).GetProperty("code").GetString().Should().Be("bad_message");
        await SendAsync(ann.Socket, new { v = 1, type = "mark", id = "s3", color = 1, points = new[] { 1, 10001 } });
        (await NextAsync(ann.Socket, "error")).GetProperty("code").GetString().Should().Be("bad_message");

        await SendAsync(noPen.Socket, new { v = 1, type = "mark", id = "nopen", color = 1, points = new[] { 1, 1, 2, 2 } });
        await SendAsync(noPen.Socket, new { v = 1, type = "annotate" });
        (await NextAsync(noPen.Socket, "error")).GetProperty("code").GetString().Should().Be("bad_message");

        // Someone arriving sees whose screen takes marks and the strokes so far (not the one sent before marking began, nor one from
        // someone without the right).
        var late = await JoinAsync(call, "Late", CallPermissions.React);
        (await NextAsync(late.Socket, "annotation")).GetProperty("participant").GetString().Should().Be(lan.Id);
        (await NextAsync(late.Socket, "marks")).GetProperty("marks").EnumerateArray().Select(m => m.GetProperty("id").GetString()).Should().Equal("s1");

        // The person sharing wipes them; leaving ends marking for everyone.
        await SendAsync(lan.Socket, new { v = 1, type = "clearmarks" });
        while ((await NextAsync(late.Socket, "marks")).GetProperty("marks").GetArrayLength() != 0)
        {
        }

        await lan.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        while ((await NextAsync(ann.Socket, "annotation")).GetProperty("participant").ValueKind != JsonValueKind.Null)
        {
        }
    }

    /// <summary>Waits for a "screens" message naming exactly these sharers.</summary>
    private static async Task ScreensAsync(WebSocket socket, params string[] expected)
    {
        while (true)
        {
            var ids = (await NextAsync(socket, "screens")).GetProperty("participants").EnumerateArray().Select(p => p.GetString()!).ToList();
            if (ids.SequenceEqual(expected))
            {
                return;
            }
        }
    }

    /// <summary>Waits for a roster naming exactly these people, in any order.</summary>
    private static async Task RosterAsync(WebSocket socket, params string[] expected)
    {
        while (true)
        {
            var ids = (await NextAsync(socket, "roster")).GetProperty("participants").EnumerateArray().Select(p => p.GetProperty("id").GetString()!).ToList();
            if (ids.Order().SequenceEqual(expected.Order()))
            {
                return;
            }
        }
    }

    private Task<WebSocket> RecorderAsync(Guid call, CallPermissions permissions = CallPermissions.Record)
    {
        var now = DateTimeOffset.UtcNow;
        var ticket = CallTicket.Sign(new CallTicketClaims(call, Guid.NewGuid(), Guid.NewGuid(), "Recorder", permissions, NodeId, now.ToUnixTimeSeconds(),
            now.Add(CallTicket.Lifetime).ToUnixTimeSeconds(), Guid.NewGuid().ToString("N")), _key, KeyId);
        return _app.GetTestServer().CreateWebSocketClient()
            .ConnectAsync(new Uri($"ws://localhost{MediaNodeHost.RecordPath}?ticket={Uri.EscapeDataString(ticket)}"), CancellationToken.None);
    }

    [Fact]
    public async Task Only_a_recorder_ticket_opens_the_record_socket_of_a_call_here_one_at_a_time_until_the_call_ends()
    {
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call, "Lan");

        // A participant's ticket has no Record right; a call this node does not host has nothing to record.
        await FluentActions.Awaiting(() => RecorderAsync(call, CallPermissions.Microphone | CallPermissions.Camera)).Should().ThrowAsync<Exception>();
        await FluentActions.Awaiting(() => RecorderAsync(Guid.NewGuid())).Should().ThrowAsync<Exception>();

        var recorder = await RecorderAsync(call);
        var hello = await NextAsync(recorder, "hello");
        hello.GetProperty("opus").GetInt32().Should().Be(111);
        hello.GetProperty("red").GetInt32().Should().Be(63);
        await EventuallyAsync(() => Host.Rooms.Single(r => r.CallId == call).Recording);

        // A second recorder is turned away.
        var second = await RecorderAsync(call);
        (await NextAsync(second, "never")).GetProperty("reason").GetString().Should().Be("already_recording");

        // The last person leaves: the room goes and so does the recording.
        await lan.Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        (await NextAsync(recorder, "never")).GetProperty("reason").GetString().Should().Be("call_ended");
    }

    [Fact]
    public async Task A_recording_gets_a_voice_once_as_a_voice_and_never_as_someones_camera()
    {
        // BUG-370: the recorder had a listener's audio slots too, and what they played came marked as camera packets.
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call, "Lan", CallPermissions.Microphone | CallPermissions.Camera);
        var room = Host.Rooms.Single(r => r.CallId == call);
        const uint camera = 3564487751, voice = 3396592526; // the corpus offer's
        await EventuallyAsync(() => room.Room.Forwardable(lan.Id, camera) && room.Room.Forwardable(lan.Id, voice));
        var kinds = new System.Collections.Concurrent.ConcurrentQueue<(byte Kind, int PayloadType)>();
        room.StartRecording(packet => kinds.Enqueue((packet[1], packet[27] & 0x7F)), _ => { }, () => { }).Should().BeTrue();
        for (ushort n = 1; n <= 20; n++)
        {
            room.Ingress(lan.Id, camera, ScreenPacket(camera, n), keyFrame: true, video: true, -1);
            var opus = ScreenPacket(voice, n);
            opus[1] = 111;
            room.Ingress(lan.Id, voice, opus, keyFrame: false, video: false, 20);
            await Task.Delay(50);
        }

        kinds.Where(k => k.Kind == RecordingTap.Camera).Should().NotBeEmpty().And.OnlyContain(k => k.PayloadType == 96);
        kinds.Count(k => k.Kind == RecordingTap.Audio).Should().Be(20);
    }

    [Fact]
    public async Task What_is_kept_for_rewinding_is_what_the_audience_got_and_goes_on_beside_a_recording()
    {
        // T-1020: "Rewind to previous moments during a town hall". Nobody sees more of the past than they would have seen live.
        var call = Guid.NewGuid();
        var producer = await JoinAsync(call, "Producer", CallPermissions.Microphone | CallPermissions.Produce);
        var lan = await JoinAsync(call, "Lan", CallPermissions.Microphone | CallPermissions.Camera | CallPermissions.ScreenShare);
        var viewer = await JoinAsync(call, "Viewer", CallPermissions.React);
        var room = Host.Rooms.Single(r => r.CallId == call);
        const uint camera = 3564487751, voice = 3396592526, screen = 0x5C5C0007; // the corpus offer's camera and microphone
        await EventuallyAsync(() => room.Room.Forwardable(lan.Id, camera) || room.Room.Forwardable(producer.Id, camera));
        const uint lansCamera = 0x5C5C0008, lansVoice = 0x5C5C0009;
        room.Room.Publish(lan.Id, lansCamera, BlueChat.Media.MediaKind.Video);
        room.Room.Publish(lan.Id, lansVoice, BlueChat.Media.MediaKind.Audio);
        room.Room.Publish(lan.Id, screen, BlueChat.Media.MediaKind.Video, isScreen: true);
        var (cameraOf, voiceOf) = (room.Room.Forwardable(lan.Id, camera) ? camera : lansCamera, room.Room.Forwardable(lan.Id, voice) ? voice : lansVoice);

        var recorder = await RecorderAsync(call);
        await NextAsync(recorder, "hello");
        var kept = new System.Collections.Concurrent.ConcurrentQueue<byte>();
        var told = new System.Collections.Concurrent.ConcurrentQueue<string>();
        room.StartRewind(packet => { if (new Guid(packet.AsSpan(2, 16), bigEndian: true).ToString("N") == lan.Id) { kept.Enqueue(packet[1]); } }, told.Enqueue, () => told.Enqueue("closed"))
            .Should().BeTrue("beside the recording");
        room.StartRewind(_ => { }, _ => { }, () => { }).Should().BeFalse("one at a time");
        IReadOnlyList<string> Stage() => [.. JsonDocument.Parse(told.Last(t => t.Contains("\"stage\""))).RootElement.GetProperty("participants").EnumerateArray().Select(p => p.GetString()!)];
        Stage().Should().BeEquivalentTo([producer.Id, lan.Id], "a viewer is nobody's picture");

        ushort n = 0;
        async Task<IReadOnlyList<byte>> SendingAsync()
        {
            await Task.Delay(300); // what was on its way before the change
            kept.Clear();
            for (var i = 0; i < 6; i++)
            {
                n++;
                room.Ingress(lan.Id, cameraOf, ScreenPacket(cameraOf, n), keyFrame: true, video: true, -1);
                room.Ingress(lan.Id, screen, ScreenPacket(screen, n), keyFrame: true, video: true, -1);
                room.Ingress(lan.Id, voiceOf, ScreenPacket(voiceOf, n), keyFrame: false, video: false, 20);
                await Task.Delay(120);
            }

            return [.. kept.Distinct().Order()];
        }

        (await SendingAsync()).Should().Equal(RecordingTap.Audio, RecordingTap.Camera, RecordingTap.Screen);

        await SendAsync(producer.Socket, new { v = 1, type = "onscreen", participants = new[] { producer.Id } });
        await RosterAsync(viewer.Socket, producer.Id, viewer.Id);
        (await SendingAsync()).Should().Equal([RecordingTap.Audio], "off screen is heard, not seen");
        Stage().Should().Equal(producer.Id);

        await SendAsync(producer.Socket, new { v = 1, type = "onscreen", participants = new[] { lan.Id } });
        await RosterAsync(viewer.Socket, lan.Id, viewer.Id);
        (await SendingAsync()).Should().Equal([RecordingTap.Audio, RecordingTap.Camera], "the shared screen is not brought on yet");

        // No longer a presenter: nothing of theirs any more.
        Host.Apply(new NodeCommand(call, NodeAction.Permissions, Participant: lan.Id, Permissions: CallPermissions.React));
        await EventuallyAsync(() => Stage().Count == 0);
        (await SendingAsync()).Should().BeEmpty();
        room.Recording.Should().BeTrue("the recording went on");
    }

    [Fact]
    public async Task Everyone_in_the_call_learns_it_is_being_recorded_guests_too_and_when_it_stops()
    {
        // BUG-118: a guest has no gateway events; the node itself tells everyone in the call.
        var call = Guid.NewGuid();
        var lan = await JoinAsync(call, "Lan");
        var recorder = await RecorderAsync(call);
        await NextAsync(recorder, "hello");
        (await NextAsync(lan.Socket, "recording")).GetProperty("on").GetBoolean().Should().BeTrue();
        var late = await JoinAsync(call, "Late");
        (await NextAsync(late.Socket, "recording")).GetProperty("on").GetBoolean().Should().BeTrue("someone arriving is told at once");

        await recorder.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        (await NextAsync(lan.Socket, "recording")).GetProperty("on").GetBoolean().Should().BeFalse();
    }
}
