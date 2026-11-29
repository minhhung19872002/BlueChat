using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Ganss.Xss;

namespace BlueChat.Infrastructure.Chat;

/// <summary>A person or everyone in the chat named in a message. <c>UserId</c> is null for everyone.</summary>
public sealed record MessageMention(string Kind, Guid? UserId)
{
    public const string User = "user";
    public const string Everyone = "everyone";
}

/// <summary>A message body as stored: safe HTML, plain text for previews, quotes and search, and the mentions in it.</summary>
public sealed record MessageBody(string Html, string Text, IReadOnlyList<MessageMention> Mentions);

/// <summary>Turns what a client sends into a safe body (spec §1: HtmlSanitizer on the server). Rich text keeps a fixed
/// set of formatting: bold, italic, underline, strike-through, colour, size, headings, lists, quotes, tables, links and
/// code blocks with a language class. Mentions are <c>&lt;span data-type="mention" data-id="…"&gt;</c>, where the id is a
/// user id or <c>everyone</c>.</summary>
public static partial class MessageContent
{
    public const int MaxHtmlLength = 100_000;
    public const int MaxTextLength = 20_000;

    private static readonly string[] Tags =
    [
        "p", "br", "strong", "b", "em", "i", "u", "s", "strike", "del", "span", "h1", "h2", "h3", "ul", "ol", "li",
        "blockquote", "pre", "code", "a", "table", "thead", "tbody", "tr", "th", "td", "hr",
    ];

    private static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "h1", "h2", "h3", "li", "blockquote", "pre", "tr", "table", "ul", "ol", "hr",
    };

    /// <summary>Removed together with their content: code, styles and invisible or embedded documents are never text.</summary>
    private static readonly HashSet<string> DropWithContent = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "template", "noscript", "noembed", "noframes", "iframe", "object", "embed", "svg", "math", "title",
        "textarea", "select", "head",
    };

    private static readonly HtmlSanitizer Sanitizer = CreateSanitizer();

    [GeneratedRegex("^language-[a-z0-9+#-]{1,30}$")]
    private static partial Regex LanguageClass();

    public static MessageBody FromPlainText(string text) => new(
        WebUtility.HtmlEncode(text).Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal)
            .Replace("\n", "<br />", StringComparison.Ordinal),
        text,
        []);

    /// <summary>Sanitises <paramref name="html"/>, derives the text and collects the mentions. A mention of someone who
    /// is not in <paramref name="members"/> stays as plain text and is not reported.</summary>
    public static MessageBody FromHtml(string html, IReadOnlySet<Guid> members)
    {
        using var document = Sanitizer.SanitizeDom(html);
        var body = document.Body!;
        var mentions = new List<MessageMention>();
        // Either marker alone is checked too: a span with a stray data-id and no data-type keeps neither.
        foreach (var span in body.QuerySelectorAll("span[data-type], span[data-id]").ToList())
        {
            var id = span.GetAttribute("data-id");
            MessageMention? mention = id == MessageMention.Everyone ? new MessageMention(MessageMention.Everyone, null)
                : Guid.TryParse(id, out var userId) && members.Contains(userId) ? new MessageMention(MessageMention.User, userId)
                : null;
            if (span.GetAttribute("data-type") != "mention" || mention is null)
            {
                span.RemoveAttribute("data-type");
                span.RemoveAttribute("data-id");
                continue;
            }

            if (!mentions.Contains(mention))
            {
                mentions.Add(mention);
            }
        }

        var text = new StringBuilder();
        AppendText(body, text);
        return new MessageBody(body.InnerHtml, text.ToString().Trim(), mentions);
    }

    private static void AppendText(INode node, StringBuilder text)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child is IText textNode)
            {
                text.Append(textNode.Data);
            }
            else if (child is IElement element)
            {
                if (element.LocalName == "br")
                {
                    text.Append('\n');
                    continue;
                }

                AppendText(element, text);
                if (BlockTags.Contains(element.LocalName))
                {
                    text.Append('\n');
                }
                else if (element.LocalName is "td" or "th")
                {
                    text.Append('\t');
                }
            }
        }
    }

    private static HtmlSanitizer CreateSanitizer()
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Clear();
        sanitizer.AllowedTags.UnionWith(Tags);
        sanitizer.AllowedAttributes.Clear();
        sanitizer.AllowedAttributes.UnionWith(["href", "class", "style", "data-type", "data-id", "colspan", "rowspan", "start"]);
        sanitizer.AllowedCssProperties.Clear();
        sanitizer.AllowedCssProperties.UnionWith(["color", "background-color", "font-size", "text-align"]);
        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.UnionWith(["http", "https", "mailto"]);
        sanitizer.AllowedAtRules.Clear();
        sanitizer.AllowDataAttributes = false;
        // Unknown wrappers (div, section, font…) keep their text, as pasted content often uses them.
        sanitizer.KeepChildNodes = true;
        sanitizer.RemovingTag += (_, args) =>
        {
            if (DropWithContent.Contains(args.Tag.LocalName))
            {
                args.Tag.TextContent = string.Empty;
            }
        };
        sanitizer.PostProcessNode += (_, args) =>
        {
            if (args.Node is not IElement element)
            {
                return;
            }

            // Only code blocks carry a class, and only a language name for syntax highlighting.
            if (element.HasAttribute("class"))
            {
                var keep = element.LocalName == "code"
                    ? element.ClassList.Where(name => LanguageClass().IsMatch(name)).Take(1).ToArray()
                    : [];
                element.RemoveAttribute("class");
                if (keep.Length == 1)
                {
                    element.SetAttribute("class", keep[0]);
                }
            }

            if (element.LocalName == "a")
            {
                // Only absolute web or mail links: a relative one would point into BlueChat itself.
                var href = element.GetAttribute("href");
                if (href is not null && !(Uri.TryCreate(href.Trim(), UriKind.Absolute, out var target) && target.Scheme is "http" or "https" or "mailto"))
                {
                    element.RemoveAttribute("href");
                }

                element.SetAttribute("target", "_blank");
                element.SetAttribute("rel", "noopener noreferrer nofollow");
            }

            else
            {
                // A link target belongs to links only.
                element.RemoveAttribute("href");
            }

            // Mention markers live on spans only (links included: they are not mentions).
            if (element.LocalName != "span")
            {
                element.RemoveAttribute("data-type");
                element.RemoveAttribute("data-id");
            }
        };
        return sanitizer;
    }
}
