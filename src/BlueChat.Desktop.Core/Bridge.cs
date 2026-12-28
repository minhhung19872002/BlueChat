using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlueChat.Desktop.Core;

/// <summary>
/// Messages between the web app and its desktop host (docs/00 D69), JSON over the web view's message channel. Web to host:
/// <c>notify</c> (a notification: title, body, the page to open when clicked; <c>chat</c> when it can be answered in place, T-902), <c>badge</c> (unread count),
/// <c>mic</c> (<c>on</c>: a call the person may speak in, and its microphone) and <c>micEnd</c> (no longer in it, T-1026), <c>keepOnTop</c> (Ctrl+Shift+T: the window on top of
/// others, or no longer, T-410), <c>keepOnTopState</c> (ask for <c>keptOnTop</c>), <c>language</c> (the language the
/// person chose, for the app's own words), <c>banners</c> (<c>corner</c> and <c>on</c> for compact: how notifications show, T-903). Host to web: <c>toggleMute</c>, <c>mic</c> (<c>on</c>: as chosen on the taskbar), <c>navigate</c>
/// (a path on the server, from a <c>bluechat:</c> link or a clicked notification), <c>keptOnTop</c> (<c>on</c>: whether the window
/// is pinned on top, T-469), <c>screenLocked</c> (Windows was locked, T-681), <c>reply</c> (<c>chat</c>, <c>body</c>: what the person
/// wrote in a message's notification, T-902). An incoming call (T-945): <c>ring</c> (<c>title</c>, <c>body</c>, <c>call</c>, <c>buttons</c>: the words for
/// declining, answering with sound and, for a video call, with video) and <c>ringEnd</c> from the web; <c>ringAnswer</c> back, <c>body</c> being one of
/// <see cref="RingAnswers"/>. With <c>replies</c> (T-1036: the button's words, then the ready-made ones) it can also be declined with a message:
/// <c>ringReply</c> back, <c>body</c> being the words. A call goes on in a small window on top (T-1034): <c>windowHidden</c> (<c>on</c>) tells the page that its window went out of
/// sight or is back, <c>showWindow</c> asks for it back.
/// </summary>
public sealed record BridgeMessage(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("body")] string? Body = null,
    [property: JsonPropertyName("path")] string? Path = null,
    [property: JsonPropertyName("count")] int? Count = null,
    [property: JsonPropertyName("on")] bool? On = null,
    [property: JsonPropertyName("language")] string? Language = null,
    [property: JsonPropertyName("chat")] string? Chat = null,
    [property: JsonPropertyName("corner")] string? Corner = null,
    [property: JsonPropertyName("call")] string? Call = null,
    [property: JsonPropertyName("buttons")] IReadOnlyList<string>? Buttons = null,
    [property: JsonPropertyName("replies")] IReadOnlyList<string>? Replies = null)
{
    public const int MaxTitle = 120;
    public const int MaxBody = 400;

    /// <summary>The longest answer written in a notification.</summary>
    public const int MaxReply = 4000;

    private const int MaxButton = 40;

    /// <summary>What each of an incoming call's buttons answers, in their order.</summary>
    public static IReadOnlyList<string> RingAnswers { get; } = ["decline", "audio", "video"];

    public static BridgeMessage? Parse(string json)
    {
        try
        {
            var message = JsonSerializer.Deserialize<BridgeMessage>(json);
            return message is null ? null : message with
            {
                Title = Clip(message.Title, MaxTitle),
                Body = Clip(message.Body, MaxBody),
                Chat = Guid.TryParse(message.Chat, out var chat) ? chat.ToString() : null,
                Call = Guid.TryParse(message.Call, out var call) ? call.ToString() : null,
                Buttons = message.Buttons is { Count: 2 or 3 } buttons && buttons.All(b => !string.IsNullOrWhiteSpace(b))
                    ? [.. buttons.Select(b => Clip(b, MaxButton)!)] : null,
                Replies = message.Replies is { Count: >= 2 and <= 6 } replies && replies.All(r => !string.IsNullOrWhiteSpace(r))
                    ? [.. replies.Select((r, i) => Clip(r, i == 0 ? MaxButton : MaxBody)!)] : null,
                // Only a path on the same server: never a full URL a page could slip in.
                Path = message.Path is { } p && p.StartsWith('/') && !p.StartsWith("//", StringComparison.Ordinal) && !p.Contains('\\') ? p : null,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private static string? Clip(string? text, int max) => text is null ? null : text.Length <= max ? text : text[..max];
}
