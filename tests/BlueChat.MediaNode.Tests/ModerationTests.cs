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
/// signalling WebSocket with a Chromium offer: mute, new rights, removal, the end of the call.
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

    private async Task<Person> JoinAsync(Guid call, string name, CallPermissions permissions = CallPermissions.Microphone | CallPermissions.Camera)
    {
        var user = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var ticket = CallTicket.Sign(new CallTicketClaims(call, Guid.NewGuid(), user, name, permissions, NodeId, now.ToUnixTimeSeconds(),
            now.Add(CallTicket.Lifetime).ToUnixTimeSeconds(), Guid.NewGuid().ToString("N")), _key, KeyId);
        var socket = await _app.GetTestServer().CreateWebSocketClient()
            .ConnectAsync(new Uri($"ws://localhost{MediaNodeHost.SignalPath}?ticket={Uri.EscapeDataString(ticket)}"), CancellationToken.None);
        var sdp = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Corpus", "chromium-audio-video.sdp"));
        await SendAsync(socket, new { v = 1, type = "offer", sdp });
        (await NextAsync(socket, "answer")).GetProperty("sdp").GetString().Should().StartWith("v=0");
        return new Person(socket, user.ToString("N"));
    }

    private static Task SendAsync(WebSocket socket, object message) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>The next message of this type (others — roster, slots, speaker — are skipped), or the close if it comes first.</summary>
    private static async Task<JsonElement> NextAsync(WebSocket socket, string type)
    {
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

        Host.Apply(new NodeCommand(call, NodeAction.End));
        (await NextAsync(lan.Socket, "never")).GetProperty("reason").GetString().Should().Be("ended");
        await EventuallyAsync(() => Host.Rooms.All(r => r.CallId != call));
        Host.Rooms.Single().CallId.Should().Be(other, "another call on the node goes on");
        elsewhere.Socket.State.Should().Be(WebSocketState.Open);
    }
}
