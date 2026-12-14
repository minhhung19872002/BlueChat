using System.Net;
using System.Text.RegularExpressions;

namespace BlueChat.Infrastructure.Chat;

/// <summary>
/// Hidden attendee names (T-508, T-509): a mention of someone whose name a reader does not get is rewritten to name only "@Attendee",
/// under their stand-in id, in the message's HTML, and the name it showed is replaced in its plain text.
/// </summary>
public static class MentionMasking
{
    /// <summary>The plain text <paramref name="reader"/> gets of a message: mentions of people whose names they do not get name an attendee.</summary>
    public static async Task<string> TextForAsync(IEnumerable<ISenderMask> masks, Guid conversationId, string text, string html, string? mentions,
        Guid reader, string label, CancellationToken ct)
    {
        foreach (var named in MessageViews.ReadMentions(mentions).Select(mention => mention.UserId).OfType<Guid>().Distinct())
        {
            foreach (var mask in masks)
            {
                if (await mask.ForAsync(conversationId, named, ct) is { } seenAs && seenAs(reader) is var standIn && standIn != named)
                {
                    (html, text) = Hide(html, text, named, standIn, label);
                    break;
                }
            }
        }

        return text;
    }

    public static (string Html, string Text) Hide(string html, string text, Guid userId, Guid standIn, string label)
    {
        var shownLabel = "@" + label;
        var masked = Regex.Replace(html, "(<span[^>]*data-id=\")" + Regex.Escape(userId.ToString()) + "(\"[^>]*>)([^<]*)(</span>)", match =>
        {
            var shown = WebUtility.HtmlDecode(match.Groups[3].Value);
            if (shown.Length > 0)
            {
                text = text.Replace(shown, shownLabel, StringComparison.Ordinal);
            }

            return match.Groups[1].Value + standIn + match.Groups[2].Value + WebUtility.HtmlEncode(shownLabel) + match.Groups[4].Value;
        }, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        return (masked, text);
    }
}
