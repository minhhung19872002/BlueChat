using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlueChat.Desktop.Core;

/// <summary>
/// Messages between the web app and its desktop host (docs/00 D69), JSON over the web view's message channel. Web to host:
/// <c>notify</c> (a notification: title, body, the page to open when clicked; <c>chat</c> when it can be answered in place, T-902), <c>badge</c> (unread count),
/// <c>inCall</c> (whether a call is on, so the mute shortcut means something), <c>keepOnTop</c> (Ctrl+Shift+T: the window on top of
/// others, or no longer, T-410), <c>keepOnTopState</c> (ask for <c>keptOnTop</c>), <c>language</c> (the language the
/// person chose, for the app's own words), <c>banners</c> (<c>corner</c> and <c>on</c> for compact: how notifications show, T-903). Host to web: <c>toggleMute</c>, <c>navigate</c>
/// (a path on the server, from a <c>bluechat:</c> link or a clicked notification), <c>keptOnTop</c> (<c>on</c>: whether the window
/// is pinned on top, T-469), <c>screenLocked</c> (Windows was locked, T-681), <c>reply</c> (<c>chat</c>, <c>body</c>: what the person
/// wrote in a message's notification, T-902).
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
    [property: JsonPropertyName("corner")] string? Corner = null)
{
    public const int MaxTitle = 120;
    public const int MaxBody = 400;

    /// <summary>The longest answer written in a notification.</summary>
    public const int MaxReply = 4000;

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
