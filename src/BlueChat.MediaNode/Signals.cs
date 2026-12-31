using System.Text.Json;
using System.Text.Json.Serialization;
using BlueChat.Media;

namespace BlueChat.MediaNode;

/// <summary>Where a call room sends signalling messages for one participant (the WebSocket, serialised).</summary>
public interface ISignalChannel
{
    void Send(string json);

    void Close(string reason);
}

public sealed record SlotInfo([property: JsonPropertyName("ssrc")] uint Ssrc, [property: JsonPropertyName("participant")] string? Participant);

/// <summary>Someone's microphone and camera (T-157); <c>beside</c>: while sharing, they show their video beside the content (T-503),
/// on the <c>side</c> they chose ("left" or "right") at <c>size</c> percent of the width (T-717; Microsoft Support "Presenter modes in Microsoft
/// Teams", read 2026-12-16: "In Position, select where you want your video to appear relative to the shared content."; "Move the Size slider to
/// change the relative sizes of your shared content and video."; "Your audience will see your changes in real time.").</summary>
public sealed record MediaState([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("mic")] bool Mic,
    [property: JsonPropertyName("camera")] bool Camera, [property: JsonPropertyName("beside")] bool? Beside = null,
    [property: JsonPropertyName("side")] string? Side = null, [property: JsonPropertyName("size")] int? Size = null)
{
    /// <summary>The presenter's video takes 10–50 % of the width beside the content (T-717).</summary>
    public const int MinSize = 10, MaxSize = 50;
}

/// <summary>A town hall's layout for shared content (T-502) and the name of the producer who chose it (T-506).</summary>
public sealed record StageChoice(string Layout, string By);

/// <summary>Someone in the call; <c>masked</c>: an attendee whose name other attendees do not get (T-507).</summary>
/// <summary>A comment of a town hall's attendee chat (T-647): its number in the event, who wrote it and when (Unix milliseconds).</summary>
public sealed record CommentEntry([property: JsonPropertyName("id")] long Id, [property: JsonPropertyName("participant")] string Participant,
    [property: JsonPropertyName("name")] string Name, [property: JsonPropertyName("text")] string Text, [property: JsonPropertyName("at")] long At,
    [property: JsonPropertyName("masked")] bool? Masked = null)
{
    /// <summary>The comment as <paramref name="viewer"/> may see it, as for the roster (T-507).</summary>
    public CommentEntry For(Participant viewer) =>
        Masked == true && Participant != viewer.Id && viewer.Permissions.HasFlag(CallPermissions.Masked) ? this with { Name = "" } : this;
}

public sealed record RosterEntry([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("masked")] bool? Masked = null)
{
    /// <summary>The entry as <paramref name="viewer"/> may see it: an attendee hidden from another hidden attendee has no name.</summary>
    public RosterEntry For(Participant viewer) =>
        Masked == true && Id != viewer.Id && viewer.Permissions.HasFlag(CallPermissions.Masked) ? this with { Name = "" } : this;
}

/// <summary>
/// Media signalling, version 1 (spec §6.5: "giao thức JSON riêng có phiên bản, mọi thông điệp có kiểm lược đồ"). One JSON
/// object per WebSocket text message, at most <see cref="MaxMessageBytes"/>.
/// Client → node: <c>{"v":1,"type":"offer","sdp":"…"}</c> (first join, more tiles, ICE restart);
/// <c>{"v":1,"type":"offer","sdp":"…","screen":"4"}</c> names the screen section; <c>{"v":1,"type":"hold","on":true}</c>;
/// <c>{"v":1,"type":"watch","participants":["…","screen:…"],"layers":[0]}</c> (visible tiles in order; layers optional, 0 smallest … 2 full);
/// <c>{"v":1,"type":"unmute"}</c> (after an organiser muted me); <c>{"v":1,"type":"hand","up":true}</c> (organisers and presenters
/// may add <c>"participant"</c> to lower someone else's); <c>{"v":1,"type":"react","reaction":"like"}</c>;
/// <c>{"v":1,"type":"state","mic":true,"camera":false}</c> (optional <c>"beside":true</c>: my video beside my shared content, T-503); <c>{"v":1,"type":"stagelayout","layout":"content"}</c> (how a town hall's audience sees shared content: speakers, content or
/// contentOnly; organisers and producers, T-502; the node adds <c>"by"</c>, the name of who chose it, T-506); <c>{"v":1,"type":"spotlight","participant":"…","on":true}</c> (false takes
/// them out, no participant ends every spotlight; at most <see cref="MaxSpotlights"/>; organisers and presenters, T-1024); <c>{"v":1,"type":"onscreen","participants":["…"]}</c> (who a view-only audience sees, at most
/// <see cref="MaxOnScreen"/>; null shows everyone on stage; organisers and producers, T-334); <c>{"v":1,"type":"annotate","on":true}</c>
/// (the person sharing a screen lets others mark it, T-366); <c>{"v":1,"type":"mark","id":"…","color":0,"points":[x,y,…]}</c> (one stroke,
/// coordinates 0–<see cref="MarkScale"/> across the shared screen); <c>{"v":1,"type":"clearmarks"}</c>; <c>{"v":1,"type":"pointer","points":[x,y],"color":0}</c> (the laser pointer, T-789; [] puts it away); <c>{"v":1,"type":"lowerhands"}</c>;
/// <c>{"v":1,"type":"share","on":true}</c> (I start, or with false stop, sharing my screen, T-959: the packets alone tell it seconds later)
/// (organisers and presenters lower everyone's hand at once, T-377); <c>{"v":1,"type":"rtt"}</c> turns real-time text on for everyone
/// and <c>{"v":1,"type":"rtttext","text":"…","done":false}</c> is what I am typing, whole, at most <see cref="MaxRttText"/> characters
/// (T-639; node → client <c>rtt</c> {on} and <c>rtttext</c> {participant,text,done}).
/// Node → client: <c>answer</c> {sdp}, <c>roster</c> {participants:[{id,name}]}, <c>slots</c> {audio,video:[{ssrc,participant}]},
/// <c>speaker</c> {participant}, <c>muted</c> (an organiser muted me), <c>permissions</c> {permissions} (what I may send now),
/// <c>hands</c> {participants} (raised, in the order raised), <c>reaction</c> {participant,reaction}, <c>states</c>
/// {participants:[{id,mic,camera}]}, <c>spotlight</c> {participant|null}, <c>annotation</c> {participant|null} (whose shared screen
/// takes marks), <c>mark</c> {participant,id,color,points}, <c>marks</c> {marks:[…]} (all of them: on joining, or [] when cleared), <c>error</c> {code}; the socket closes with reason <c>removed</c> or <c>ended</c> when the meeting's organiser says so.
/// </summary>
public static class Signals
{
    public const int Version = 1;
    // A large gallery of 49 tiles (T-730) means about 55 video sections; Chromium writes about 4 KB for each (T-375).
    public const int MaxMessageBytes = 360 * 1024;
    public const int MaxSdpLength = 320 * 1024;

    /// <summary>The largest page of the grid and a shared screen (T-730, BUG-273).</summary>
    public const int MaxWatching = 50;

    /// <summary>"RTT messages have a 2,000-character limit" (T-639).</summary>
    public const int MaxRttText = 2000;

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>A validated client message, or an error code (<c>bad_message</c>, <c>bad_version</c>, <c>unknown_type</c>).</summary>
    public sealed record ClientMessage(string Type, string? Sdp, IReadOnlyList<string>? Participants, IReadOnlyList<int>? Layers = null,
        string? ScreenMid = null, bool? On = null, string? Participant = null, string? Reaction = null, bool? Camera = null, Mark? Mark = null,
        string? Layout = null, bool? Beside = null, string? Text = null, string? Side = null, int? Size = null);

    /// <summary>One stroke on a shared screen (T-366): an id the drawer chose, one of <see cref="MarkColors"/> colours, and x,y pairs
    /// from 0 to <see cref="MarkScale"/> across the screen.</summary>
    public sealed record Mark([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("color")] int Color,
        [property: JsonPropertyName("points")] IReadOnlyList<int> Points);

    /// <summary>A mark's points are fractions of the shared screen, in ten-thousandths.</summary>
    public const int MarkScale = 10_000;

    /// <summary>The pens: the clients draw them in their theme's colours.</summary>
    public const int MarkColors = 5;

    /// <summary>At most this many points (x and y pairs) in one stroke; a longer one is sent in pieces.</summary>
    public const int MaxMarkPoints = 256;

    /// <summary>The reactions BlueChat offers (its own set and pictures, T-155).</summary>
    public static readonly IReadOnlySet<string> Reactions = new HashSet<string>(StringComparer.Ordinal) { "like", "love", "applause", "laugh", "wow" };

    /// <summary>One of BlueChat's reactions, or an organisation's branded one by its id (T-341: 32 lower-case hex digits; the clients show
    /// only the ones of their organisation, so the node needs no list).</summary>
    public static bool IsReaction(string value) =>
        Reactions.Contains(value) || (value.Length == 32 && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')));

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
                case "hold" or "share":
                    if (!root.TryGetProperty("on", out var on) || on.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = "bad_message";
                        return null;
                    }

                    return new ClientMessage(type.GetString()!, null, null, null, null, on.GetBoolean());
                case "unmute":
                    return new ClientMessage("unmute", null, null);
                case "hand":
                {
                    if (!root.TryGetProperty("up", out var up) || up.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = "bad_message";
                        return null;
                    }

                    string? whose = null;
                    if (root.TryGetProperty("participant", out var who))
                    {
                        if (who.ValueKind != JsonValueKind.String || who.GetString()!.Length is 0 or > 64)
                        {
                            error = "bad_message";
                            return null;
                        }

                        whose = who.GetString();
                    }

                    return new ClientMessage("hand", null, null, null, null, up.GetBoolean(), whose);
                }

                case "react":
                    if (!root.TryGetProperty("reaction", out var reaction) || reaction.ValueKind != JsonValueKind.String || !IsReaction(reaction.GetString()!))
                    {
                        error = "bad_message";
                        return null;
                    }

                    return new ClientMessage("react", null, null, Reaction: reaction.GetString());
                case "onscreen":
                {
                    if (!root.TryGetProperty("participants", out var shown)
                        || (shown.ValueKind != JsonValueKind.Null && (shown.ValueKind != JsonValueKind.Array || shown.GetArrayLength() > MaxOnScreen
                            || shown.EnumerateArray().Any(p => p.ValueKind != JsonValueKind.String || p.GetString()!.Length is 0 or > 64))))
                    {
                        error = "bad_message";
                        return null;
                    }

                    return new ClientMessage("onscreen", null, shown.ValueKind == JsonValueKind.Null ? null : shown.EnumerateArray().Select(p => p.GetString()!).Distinct().ToList());
                }

                case "stagelayout":
                    if (!root.TryGetProperty("layout", out var stage) || stage.ValueKind != JsonValueKind.String || !StageLayouts.Contains(stage.GetString()!))
                    {
                        error = "bad_message";
                        return null;
                    }

                    return new ClientMessage("stagelayout", null, null, Layout: stage.GetString());
                case "spotlight":
                {
                    if (!root.TryGetProperty("participant", out var spot)
                        || (spot.ValueKind != JsonValueKind.Null && (spot.ValueKind != JsonValueKind.String || spot.GetString()!.Length is 0 or > 64)))
                    {
                        error = "bad_message";
                        return null;
                    }

                    if (spot.ValueKind == JsonValueKind.Null)
                    {
                        return new ClientMessage("spotlight", null, null);
                    }

                    if (!root.TryGetProperty("on", out var lit) || lit.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = "bad_message";
                        return null;
                    }

                    return new ClientMessage("spotlight", null, null, On: lit.GetBoolean(), Participant: spot.GetString());
                }

                case "annotate":
                    if (!root.TryGetProperty("on", out var annotate) || annotate.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = "bad_message";
                        return null;
                    }

                    return new ClientMessage("annotate", null, null, On: annotate.GetBoolean());
                case "clearmarks":
                    return new ClientMessage("clearmarks", null, null);
                case "pointer":
                {
                    // The laser pointer (T-789): where it is on the shared screen, or [] when it is put away. Never kept.
                    if (!root.TryGetProperty("points", out var at) || at.ValueKind != JsonValueKind.Array || at.GetArrayLength() is not (0 or 2)
                        || at.EnumerateArray().Any(p => !p.TryGetInt32(out var value) || value is < 0 or > MarkScale)
                        || (root.TryGetProperty("color", out var laserColor) && (!laserColor.TryGetInt32(out var shade) || shade is < 0 or >= MarkColors)))
                    {
                        error = "bad_message";
                        return null;
                    }

                    var hue = root.TryGetProperty("color", out var given) ? given.GetInt32() : 0;
                    return new ClientMessage("pointer", null, null, Mark: new Mark("laser", hue, at.EnumerateArray().Select(p => p.GetInt32()).ToList()));
                }
                case "leaveall":
                    return new ClientMessage("leaveall", null, null);
                case "rtt":
                    return new ClientMessage("rtt", null, null);
                case "comment":
                    if (!root.TryGetProperty("text", out var commentText) || commentText.ValueKind != JsonValueKind.String
                        || CleanComment(commentText.GetString()!) is not { } comment)
                    {
                        error = "bad_message";
                        return null;
                    }

                    return new ClientMessage("comment", null, null, Text: comment);
                case "rtttext":
                    if (!root.TryGetProperty("text", out var rttText) || rttText.ValueKind != JsonValueKind.String || rttText.GetString()!.Length > MaxRttText
                        || !root.TryGetProperty("done", out var rttDone) || rttDone.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = "bad_message";
                        return null;
                    }

                    return new ClientMessage("rtttext", null, null, On: rttDone.GetBoolean(), Text: rttText.GetString());
                case "lowerhands":
                    return new ClientMessage("lowerhands", null, null);
                case "mark":
                {
                    if (!root.TryGetProperty("id", out var markId) || markId.ValueKind != JsonValueKind.String || markId.GetString()!.Length is 0 or > 32
                        || !root.TryGetProperty("color", out var color) || !color.TryGetInt32(out var pen) || pen is < 0 or >= MarkColors
                        || !root.TryGetProperty("points", out var points) || points.ValueKind != JsonValueKind.Array
                        || points.GetArrayLength() is < 2 or > MaxMarkPoints * 2 || points.GetArrayLength() % 2 != 0
                        || points.EnumerateArray().Any(p => !p.TryGetInt32(out var at) || at is < 0 or > MarkScale))
                    {
                        error = "bad_message";
                        return null;
                    }

                    return new ClientMessage("mark", null, null, Mark: new Mark(markId.GetString()!, pen, points.EnumerateArray().Select(p => p.GetInt32()).ToList()));
                }

                case "state":
                    if (!root.TryGetProperty("mic", out var mic) || mic.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                        || !root.TryGetProperty("camera", out var camera) || camera.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        error = "bad_message";
                        return null;
                    }

                    // "beside" (T-503) is optional: true while the person sharing shows their video beside the content.
                    var beside = root.TryGetProperty("beside", out var side) ? side : default;
                    if (beside.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.True or JsonValueKind.False))
                    {
                        error = "bad_message";
                        return null;
                    }

                    // Where and how large beside the content (T-717), both optional: "side" left or right, "size" 10–50 (% of the width).
                    var where = root.TryGetProperty("side", out var sideOf) ? sideOf : default;
                    var large = root.TryGetProperty("size", out var sizeOf) ? sizeOf : default;
                    if ((where.ValueKind != JsonValueKind.Undefined && (where.ValueKind != JsonValueKind.String || where.GetString() is not ("left" or "right")))
                        || (large.ValueKind != JsonValueKind.Undefined && (large.ValueKind != JsonValueKind.Number || !large.TryGetInt32(out var percent)
                            || percent is < MediaState.MinSize or > MediaState.MaxSize)))
                    {
                        error = "bad_message";
                        return null;
                    }

                    return new ClientMessage("state", null, null, On: mic.GetBoolean(), Camera: camera.GetBoolean(),
                        Beside: beside.ValueKind == JsonValueKind.True, Side: where.ValueKind == JsonValueKind.String ? where.GetString() : null,
                        Size: large.ValueKind == JsonValueKind.Number ? large.GetInt32() : null);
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

    /// <summary>To someone sharing: stop, <c>by</c> shares now and the meeting shows no more screens at once (T-959).</summary>
    public static string StopShare(string by) => Write(new { v = Version, type = "stopshare", by });

    public static string Screens(IReadOnlyList<string> participants) => Write(new { v = Version, type = "screens", participants });

    /// <summary>An organiser muted me (T-164): my microphone is not forwarded until I unmute.</summary>
    public static string Muted() => Write(new { v = Version, type = "muted" });

    /// <summary>What I may send now (a role change or new meeting options, T-152, T-164).</summary>
    public static string Permissions(BlueChat.Media.CallPermissions permissions) => Write(new { v = Version, type = "permissions", permissions = (int)permissions });

    /// <summary>Raised hands, first raised first (T-154).</summary>
    public static string Hands(IReadOnlyList<string> participants) => Write(new { v = Version, type = "hands", participants });

    public static string Reaction(string participant, string reaction) => Write(new { v = Version, type = "reaction", participant, reaction });

    /// <summary>A CART caption (T-1038), numbered in the captioner's order.</summary>
    public static string Caption(long sequence, string text) => JsonSerializer.Serialize(new { v = Version, type = "caption", sequence, text });

    /// <summary>Whose shared screen takes marks now (T-366), or nobody's.</summary>
    public static string Annotation(string? participant) => JsonSerializer.Serialize(new { v = Version, type = "annotation", participant });

    /// <summary>One new stroke, by whom.</summary>
    public static string MarkAdded(string participant, Mark mark) =>
        Write(new { v = Version, type = "mark", participant, id = mark.Id, color = mark.Color, points = mark.Points });

    /// <summary>The laser pointer of someone (T-789): where on the shared screen, or null once put away.</summary>
    public static string Laser(string participant, IReadOnlyList<int> at, int color = 0) =>
        Write(new { v = Version, type = "pointer", participant, color, x = at.Count == 2 ? at[0] : (int?)null, y = at.Count == 2 ? at[1] : (int?)null });

    /// <summary>Every stroke now (someone joining), or none (cleared).</summary>
    public static string Marks(IReadOnlyList<(string Participant, Mark Mark)> marks) =>
        Write(new { v = Version, type = "marks", marks = marks.Select(item => new { participant = item.Participant, id = item.Mark.Id, color = item.Mark.Color, points = item.Mark.Points }) });

    /// <summary>Everyone's microphone and camera as they say (T-157); the node still forwards only what the rights allow.</summary>
    public static string States(IReadOnlyList<MediaState> participants) => Write(new { v = Version, type = "states", participants });

    /// <summary>At most this many people in the spotlight at once (Microsoft Support "Spotlight someone's video": "up to seven people's video feeds").</summary>
    public const int MaxSpotlights = 7;

    /// <summary>Who is in the spotlight for everyone (T-162, T-1024), first come first; nobody when empty.</summary>
    public static string Spotlight(IReadOnlyList<string> participants) => JsonSerializer.Serialize(new { v = Version, type = "spotlight", participants });

    /// <summary>At most this many presenters on a town hall's screen at once (Microsoft Support "Customize your town hall": "Teams displays up
    /// to seven presenters at a time").</summary>
    public const int MaxOnScreen = 7;

    /// <summary>
    /// How a town hall's audience sees shared content (T-502; Microsoft Support "Manage what attendees see in Microsoft Teams", read
    /// 2026-12-14, "Focus on content"): the presenters emphasised, the content larger than the presenters, or the content only.
    /// </summary>
    public static readonly IReadOnlySet<string> StageLayouts = new HashSet<string>(StringComparer.Ordinal)
    {
        "speakers", "content", "contentOnly", "classic", "dynamic",
    };

    /// <summary>The town hall's speaker layouts (T-854), chosen apart from the shared-content ones: Classic and Dynamic (Panelist needs background removal, T-302).</summary>
    public static readonly IReadOnlySet<string> SpeakerLayouts = new HashSet<string>(StringComparer.Ordinal) { "classic", "dynamic" };

    /// <summary>The layout a producer chose for the audience (T-502), and who chose it last (T-506, "Last updated by").</summary>
    public static string StageLayout(StageChoice choice) => JsonSerializer.Serialize(new { v = Version, type = "stagelayout", layout = choice.Layout, by = choice.By });

    /// <summary>Who the view-only audience sees (T-334); null: everyone on stage.</summary>
    public static string OnScreen(IReadOnlyList<string>? participants) => JsonSerializer.Serialize(new { v = Version, type = "onscreen", participants });

    /// <summary>The call is being recorded, or no longer (T-174): everyone in it is told, guests too (BUG-118).</summary>
    public static string Recording(bool on) => JsonSerializer.Serialize(new { v = Version, type = "recording", on });

    /// <summary>Real-time text is on for everyone in the call (T-639).</summary>
    public static string Rtt(bool on) => JsonSerializer.Serialize(new { v = Version, type = "rtt", on });

    /// <summary>What someone is typing in real-time text, whole; <paramref name="done"/>: they stopped, it joins the feed.</summary>
    public static string RttText(string participant, string text, bool done) => Write(new { v = Version, type = "rtttext", participant, text, done });

    /// <summary>Microsoft Learn "Manage chat for Teams events" (T-647): "Attendees can only send up to 200 characters of text and emojis".</summary>
    public const int MaxCommentLength = 200;

    /// <summary>"only the last 200 messages" are seen during the event.</summary>
    public const int MaxComments = 200;

    /// <summary>A comment as sent: trimmed, one line, 1 to <see cref="MaxCommentLength"/> characters (counted as text elements); else null.</summary>
    public static string? CleanComment(string text)
    {
        var line = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Trim();
        return line.Length == 0 || new System.Globalization.StringInfo(line).LengthInTextElements > MaxCommentLength ? null : line;
    }

    /// <summary>A comment of a town hall's attendee chat (T-647) as <paramref name="viewer"/> may see it: a hidden attendee's name only goes
    /// to those who see names.</summary>
    public static string Comment(CommentEntry entry, Participant viewer) =>
        Write(new { v = Version, type = "comment", id = entry.Id, participant = entry.Participant, name = entry.For(viewer).Name, text = entry.Text, at = entry.At });

    public static string Comments(IEnumerable<CommentEntry> entries, Participant viewer) =>
        Write(new { v = Version, type = "comments", comments = entries.Select(e => new { id = e.Id, participant = e.Participant, name = e.For(viewer).Name, text = e.Text, at = e.At }) });

    public static string Error(string code) => Write(new { v = Version, type = "error", code });

    private static string Write<T>(T value) => JsonSerializer.Serialize(value, Json);
}
