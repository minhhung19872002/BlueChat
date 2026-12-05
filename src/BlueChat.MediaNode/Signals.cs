using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlueChat.MediaNode;

/// <summary>Where a call room sends signalling messages for one participant (the WebSocket, serialised).</summary>
public interface ISignalChannel
{
    void Send(string json);

    void Close(string reason);
}

public sealed record SlotInfo([property: JsonPropertyName("ssrc")] uint Ssrc, [property: JsonPropertyName("participant")] string? Participant);

public sealed record RosterEntry([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("name")] string Name);

/// <summary>
/// Media signalling, version 1 (spec §6.5: "giao thức JSON riêng có phiên bản, mọi thông điệp có kiểm lược đồ"). One JSON
/// object per WebSocket text message, at most <see cref="MaxMessageBytes"/>.
/// Client → node: <c>{"v":1,"type":"offer","sdp":"…"}</c> (first join, more tiles, ICE restart);
/// <c>{"v":1,"type":"offer","sdp":"…","screen":"4"}</c> names the screen section; <c>{"v":1,"type":"hold","on":true}</c>;
/// <c>{"v":1,"type":"watch","participants":["…","screen:…"],"layers":[0]}</c> (visible tiles in order; layers optional, 0 smallest … 2 full);
/// <c>{"v":1,"type":"unmute"}</c> (after an organiser muted me).
/// Node → client: <c>answer</c> {sdp}, <c>roster</c> {participants:[{id,name}]}, <c>slots</c> {audio,video:[{ssrc,participant}]},
/// <c>speaker</c> {participant}, <c>muted</c> (an organiser muted me), <c>permissions</c> {permissions} (what I may send now),
/// <c>error</c> {code}; the socket closes with reason <c>removed</c> or <c>ended</c> when the meeting's organiser says so.
/// </summary>
public static class Signals
{
    public const int Version = 1;
    public const int MaxMessageBytes = 64 * 1024;
    public const int MaxSdpLength = 32 * 1024;
    public const int MaxWatching = 49;

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>A validated client message, or an error code (<c>bad_message</c>, <c>bad_version</c>, <c>unknown_type</c>).</summary>
    public sealed record ClientMessage(string Type, string? Sdp, IReadOnlyList<string>? Participants, IReadOnlyList<int>? Layers = null,
        string? ScreenMid = null, bool? On = null);

    public static ClientMessage? Parse(ReadOnlySpan<byte> utf8, out string? error)
    {
        error = null;
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(utf8.ToArray(), new JsonDocumentOptions { MaxDepth = 4 });
        }
        catch (JsonException)
        {
            error = "bad_message";
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.String)
            {
                error = "bad_message";
                return null;
            }

            if (!root.TryGetProperty("v", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != Version)
            {
                error = "bad_version";
                return null;
            }

            switch (type.GetString())
            {
                case "offer":
                    if (!root.TryGetProperty("sdp", out var sdp) || sdp.ValueKind != JsonValueKind.String || sdp.GetString()!.Length is 0 or > MaxSdpLength)
                    {
                        error = "bad_message";
                        return null;
                    }

                    // Optional: the mid of the section that carries a shared screen (spec §6.5, its own track).
                    string? screen = null;
                    if (root.TryGetProperty("screen", out var screenMid))
                    {
                        if (screenMid.ValueKind != JsonValueKind.String || screenMid.GetString()!.Length is 0 or > 16)
                        {
                            error = "bad_message";
                            return null;
                        }

                        screen = screenMid.GetString();
                    }

                    return new ClientMessage("offer", sdp.GetString(), null, null, screen);
                case "watch":
                    if (!root.TryGetProperty("participants", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxWatching
                        || list.EnumerateArray().Any(p => p.ValueKind != JsonValueKind.String || p.GetString()!.Length is 0 or > 64))
                    {
                        error = "bad_message";
                        return null;
                    }

                    // Optional: the simulcast layer each tile wants (0 smallest … 2 full), one per participant.
                    IReadOnlyList<int>? layers = null;
                    if (root.TryGetProperty("layers", out var layerList))
                    {
                        if (layerList.ValueKind != JsonValueKind.Array || layerList.GetArrayLength() != list.GetArrayLength()
                            || layerList.EnumerateArray().Any(l => l.ValueKind != JsonValueKind.Number || !l.TryGetInt32(out var n) || n is < 0 or > 2))
                        {
                            error = "bad_message";
                            return null;
                        }

                        layers = layerList.EnumerateArray().Select(l => l.GetInt32()).ToList();
                    }

                    return new ClientMessage("watch", null, list.EnumerateArray().Select(p => p.GetString()!).ToList(), layers);
                case "hold":
                    if (!root.TryGetProperty("on", out var on) || on.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = "bad_message";
                        return null;
                    }

                    return new ClientMessage("hold", null, null, null, null, on.GetBoolean());
                case "unmute":
                    return new ClientMessage("unmute", null, null);
                default:
                    error = "unknown_type";
                    return null;
            }
        }
    }

    public static string Answer(string sdp) => Write(new { v = Version, type = "answer", sdp });

    public static string Roster(IReadOnlyList<RosterEntry> participants) => Write(new { v = Version, type = "roster", participants });

    public static string Slots(IReadOnlyList<SlotInfo> audio, IReadOnlyList<SlotInfo> video) => Write(new { v = Version, type = "slots", audio, video });

    public static string Speaker(string participant) => Write(new { v = Version, type = "speaker", participant });

    /// <summary>Who shares a screen now; watch "screen:&lt;id&gt;" to see it.</summary>
    /// <summary>Who has put the call on hold (T-137).</summary>
    public static string Held(IReadOnlyList<string> participants) => Write(new { v = Version, type = "held", participants });

    /// <summary>To a sender: which of their simulcast layers (smallest first) anyone watches; the others can stop sending.</summary>
    public static string Layers(IReadOnlyList<bool> active) => Write(new { v = Version, type = "layers", active });

    public static string Screens(IReadOnlyList<string> participants) => Write(new { v = Version, type = "screens", participants });

    /// <summary>An organiser muted me (T-164): my microphone is not forwarded until I unmute.</summary>
    public static string Muted() => Write(new { v = Version, type = "muted" });

    /// <summary>What I may send now (a role change or new meeting options, T-152, T-164).</summary>
    public static string Permissions(BlueChat.Media.CallPermissions permissions) => Write(new { v = Version, type = "permissions", permissions = (int)permissions });

    public static string Error(string code) => Write(new { v = Version, type = "error", code });

    private static string Write<T>(T value) => JsonSerializer.Serialize(value, Json);
}
