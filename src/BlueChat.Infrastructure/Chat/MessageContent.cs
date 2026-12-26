using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using BlueChat.Infrastructure.Localization;
using Ganss.Xss;

namespace BlueChat.Infrastructure.Chat;

/// <summary>A person or everyone in the chat named in a message. <c>UserId</c> is null for everyone.</summary>
/// <summary>A mention in a message: a person (<c>UserId</c>), everyone in a chat, or in a channel post the whole team, the
/// channel or a tag (<c>TargetId</c>: the team, channel or tag).</summary>
public sealed record MessageMention(string Kind, Guid? UserId, Guid? TargetId = null)
{
    public const string User = "user";
    public const string Everyone = "everyone";
    public const string Team = "team";
    public const string Channel = "channel";
    public const string Tag = "tag";
}

/// <summary>Who a message may mention when the conversation's own members are not the audience (a channel post): the
/// people who read it, and the group mentions the author may use, keyed by the <c>data-id</c> a client sends
/// (<c>team</c>, <c>channel</c>, <c>tag:&lt;id&gt;</c>).</summary>
public sealed record MentionScope(IReadOnlyDictionary<Guid, string?> People, IReadOnlyDictionary<string, MentionGroup> Groups);

public sealed record MentionGroup(string Kind, Guid Id, string Label);

/// <summary>A message body as stored: safe HTML, plain text for previews, quotes and search, and the mentions in it.</summary>
public sealed record MessageBody(string Html, string Text, IReadOnlyList<MessageMention> Mentions)
{
    /// <summary>The organisation stickers in it (docs/00 D82): the sender must be allowed stickers and each must exist.</summary>
    public IReadOnlyList<Guid> Stickers { get; init; } = [];
}

/// <summary>A shared note as a mail carries it (<see cref="MessageContent.Excerpt"/>); <c>Cut</c>: there is more of it.</summary>
public sealed record NoteExcerpt(string Html, string Text, bool Cut);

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

    private static readonly HtmlSanitizer Sanitizer = CreateSanitizer(checklists: false);

    /// <summary>The same rules, and checklists besides (T-982): only shared notes have them, never a message.</summary>
    private static readonly HtmlSanitizer NoteSanitizer = CreateSanitizer(checklists: true);

    private const string ChecklistItems = "li[data-type=\"taskItem\"]";

    [GeneratedRegex("^language-[a-z0-9+#-]{1,30}$")]
    private static partial Regex LanguageClass();

    /// <summary>An organisation emoji's key, <c>custom:&lt;guid&gt;</c> (T-062).</summary>
    [GeneratedRegex("^custom:[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")]
    private static partial Regex CustomEmojiKey();

    /// <summary>How it reads as text: <c>:name:</c> with the names the library allows.</summary>
    [GeneratedRegex("^:[a-z0-9_-]{2,32}:$")]
    private static partial Regex CustomEmojiLabel();

    /// <summary>An organisation sticker's key, <c>sticker:&lt;guid&gt;</c> (docs/00 D82).</summary>
    [GeneratedRegex("^sticker:([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})$")]
    private static partial Regex StickerKey();

    public const int MaxStickerName = 40;

    /// <summary>The longest name a shared contact keeps (T-750).</summary>

    private const int MaxContactName = 256;

    [GeneratedRegex(@"^(?:[a-z]{3,20}|#[0-9a-f]{3,8}|rgba?\(\s*\d{1,3}\s*,\s*\d{1,3}\s*,\s*\d{1,3}\s*(?:,\s*(?:0|1|0?\.\d+)\s*)?\))$", RegexOptions.IgnoreCase)]
    private static partial Regex Colour();

    /// <summary>The same rules as the browser layer (web SafeHtml): colours as names, hex or rgb(a); the editor's two font
    /// sizes; plain alignments.</summary>
    private static bool CssValue(string property, string value) => property switch
    {
        "color" or "background-color" => Colour().IsMatch(value),
        "font-size" => value is "12px" or "20px",
        "text-align" => value is "left" or "right" or "center" or "justify" or "start" or "end",
        _ => false,
    };

    public static MessageBody FromPlainText(string text) => new(
        WebUtility.HtmlEncode(text).Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal)
            .Replace("\n", "<br />", StringComparison.Ordinal),
        text,
        []);

    /// <summary>Sanitises <paramref name="html"/>, derives the text and collects the mentions. A mention of someone who
    /// is not in <paramref name="members"/> stays as plain text and is not reported.</summary>
    public static MessageBody FromHtml(string html, IReadOnlySet<Guid> members) =>
        FromHtml(html, members.ToDictionary(id => id, _ => (string?)null));

    /// <summary>As above, with the members' display names: a mention always shows the name of the person it notifies (a
    /// chip reading "@Director" that notifies someone else is not possible), and @everyone shows one of its own labels.</summary>
    public static MessageBody FromHtml(string html, IReadOnlyDictionary<Guid, string?> members) =>
        FromHtml(html, members, null);

    /// <summary>As above. <paramref name="groups"/> null: a chat, where @everyone works. Otherwise a channel post: only those
    /// group mentions (the others, @everyone included, stay as plain text), each showing the group's current name.</summary>
    public static MessageBody FromHtml(string html, IReadOnlyDictionary<Guid, string?> members, IReadOnlyDictionary<string, MentionGroup>? groups) =>
        FromHtml(html, members, groups, Sanitizer);

    /// <summary>
    /// A shared note (T-982): a message's formatting, mentions of <paramref name="people"/> (never of everyone) and checklists, kept as
    /// <c>&lt;ul data-type="taskList"&gt;&lt;li data-type="taskItem" data-checked="true" data-id="…"&gt;</c>. Every item leaves with an id of its
    /// own, by which it is ticked (<see cref="SetChecked"/>).
    /// </summary>
    public static MessageBody FromNoteHtml(string html, IReadOnlyDictionary<Guid, string?> people) =>
        FromHtml(html, people, new Dictionary<string, MentionGroup>(), NoteSanitizer);

    /// <summary>A stored note with one checklist item ticked or cleared; null when the note has no such item.</summary>
    public static MessageBody? SetChecked(string noteHtml, Guid itemId, bool on)
    {
        using var document = NoteSanitizer.SanitizeDom(noteHtml);
        var body = document.Body!;
        var item = body.QuerySelectorAll(ChecklistItems).FirstOrDefault(li => Guid.TryParse(li.GetAttribute("data-id"), out var id) && id == itemId);
        if (item is null)
        {
            return null;
        }

        item.SetAttribute("data-checked", on ? "true" : "false");
        var text = new StringBuilder();
        AppendText(body, text);
        return new MessageBody(body.InnerHtml, text.ToString().Trim(), []);
    }

    /// <summary>The people a stored note mentions, each with the text of the lines naming them, one for every mention.</summary>
    public static IReadOnlyDictionary<Guid, IReadOnlyList<string>> NoteMentions(string noteHtml)
    {
        using var document = NoteSanitizer.SanitizeDom(noteHtml);
        return document.Body!.QuerySelectorAll("span[data-type=\"mention\"]")
            .Select(span => (Known: Guid.TryParse(span.GetAttribute("data-id"), out var id), Id: id, Line: LineOf(span)))
            .Where(mention => mention.Known).GroupBy(mention => mention.Id)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<string>)[.. group.Select(mention => mention.Line)]);
    }

    /// <summary>
    /// A stored note for a mail (T-991), at most about <paramref name="max"/> characters of it: formatting, links and tables stay, while what only
    /// BlueChat can show becomes plain text (a tick is written out, a mention is the name). Whether anything was left out is told too.
    /// </summary>
    public static NoteExcerpt Excerpt(string noteHtml, int max)
    {
        using var document = NoteSanitizer.SanitizeDom(noteHtml);
        var body = document.Body!;
        foreach (var item in body.QuerySelectorAll(ChecklistItems).ToList())
        {
            var line = item.FirstElementChild is { LocalName: "p" } first ? first : item;
            line.InsertBefore(document.CreateTextNode(item.GetAttribute("data-checked") == "true" ? "\u2611 " : "\u2610 "), line.FirstChild);
            item.RemoveAttribute("data-checked");
        }

        foreach (var list in body.QuerySelectorAll("ul[data-type=\"taskList\"]").ToList())
        {
            list.SetAttribute("style", "list-style: none; padding-left: 0");
        }

        foreach (var element in body.QuerySelectorAll("[data-type], [data-id]").ToList())
        {
            element.RemoveAttribute("data-type");
            element.RemoveAttribute("data-id");
        }

        var left = max;
        var cut = Shorten(body, ref left);
        var text = new StringBuilder();
        AppendText(body, text);
        return new NoteExcerpt(body.InnerHtml, BlankLines().Replace(text.ToString().Trim(), "\n\n"), cut);
    }

    [GeneratedRegex(@"\n\s*\n")]
    private static partial Regex BlankLines();

    /// <summary>Takes away what comes after the first <paramref name="left"/> characters; an element counts as one, so empty ones run out too.</summary>
    private static bool Shorten(INode node, ref int left)
    {
        var cut = false;
        foreach (var child in node.ChildNodes.ToList())
        {
            if (left <= 0)
            {
                cut |= !string.IsNullOrWhiteSpace(child.TextContent);
                node.RemoveChild(child);
            }
            else if (child is IText words)
            {
                if (words.Data.Length > left)
                {
                    // At a space if there is one not far back, and never through a character of two halves.
                    var space = words.Data.LastIndexOf(' ', left - 1);
                    var end = space > left / 2 ? space : char.IsHighSurrogate(words.Data[left - 1]) ? left - 1 : left;
                    words.Data = words.Data[..end].TrimEnd() + "\u2026";
                    cut = true;
                }

                left -= words.Data.Length;
                left = cut ? 0 : left;
            }
            else
            {
                left--;
                cut |= Shorten(child, ref left);
            }
        }

        return cut;
    }

    private static string LineOf(IElement span)
    {
        var line = span.Closest("p, h1, h2, h3, td, th, li, pre, blockquote") ?? span;
        return string.Join(' ', line.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Checklists as they are stored: items only inside a checklist, each ticked or not, each with an id no other item has (a
    /// copied item keeps its text and tick but gets a new one).</summary>
    private static void NormaliseChecklists(IElement body)
    {
        foreach (var item in body.QuerySelectorAll("ul[data-type=\"taskList\"] > li"))
        {
            item.SetAttribute("data-type", "taskItem");
        }

        var ids = new HashSet<Guid>();
        foreach (var item in body.QuerySelectorAll("li").ToList())
        {
            if (item.GetAttribute("data-type") != "taskItem" || item.ParentElement?.GetAttribute("data-type") != "taskList")
            {
                item.RemoveAttribute("data-type");
                item.RemoveAttribute("data-checked");
                item.RemoveAttribute("data-id");
                continue;
            }

            item.SetAttribute("data-checked", item.GetAttribute("data-checked") == "true" ? "true" : "false");
            if (!Guid.TryParse(item.GetAttribute("data-id"), out var id) || id == Guid.Empty || !ids.Add(id))
            {
                id = Guid.CreateVersion7();
                ids.Add(id);
            }

            item.SetAttribute("data-id", id.ToString());
        }
    }

    private static MessageBody FromHtml(string html, IReadOnlyDictionary<Guid, string?> members, IReadOnlyDictionary<string, MentionGroup>? groups,
        HtmlSanitizer sanitizer)
    {
        using var document = sanitizer.SanitizeDom(html);
        var body = document.Body!;
        NormaliseChecklists(body);
        var mentions = new List<MessageMention>();
        var stickers = new List<Guid>();
        // Either marker alone is checked too: a span with a stray data-id and no data-type keeps neither.
        foreach (var span in body.QuerySelectorAll("span[data-type], span[data-id]").ToList())
        {
            var id = span.GetAttribute("data-id");
            // An organisation emoji (T-062): <span data-type="emoji" data-id="custom:<guid>">:name:</span>; readers show its image.
            if (span.GetAttribute("data-type") == "emoji")
            {
                if (id is not null && CustomEmojiKey().IsMatch(id))
                {
                    var label = span.TextContent.Trim();
                    span.TextContent = CustomEmojiLabel().IsMatch(label) ? label : ":emoji:";
                    continue;
                }

                span.RemoveAttribute("data-type");
                span.RemoveAttribute("data-id");
                continue;
            }

            // A shared contact (T-750): <span data-type="contact" data-id="<guid>">Name</span>, a link to the person's card that, unlike a
            // mention, notifies no one. Readers look the person up in their own organisation; the name is only what the sender saw.
            if (span.GetAttribute("data-type") == "contact")
            {
                if (Guid.TryParse(id, out var contact) && contact != Guid.Empty)
                {
                    span.SetAttribute("data-id", contact.ToString());
                    var name = span.TextContent.Trim();
                    span.TextContent = name.Length is > 0 and <= MaxContactName ? name : "contact";
                    continue;
                }

                span.RemoveAttribute("data-type");
                span.RemoveAttribute("data-id");
                continue;
            }

            // An organisation sticker (docs/00 D82): <span data-type="sticker" data-id="sticker:<guid>">name</span>; readers show its image.
            // One a message: a second one is left as its name.
            if (span.GetAttribute("data-type") == "sticker")
            {
                if (id is not null && StickerKey().Match(id) is { Success: true } key && stickers.Count == 0)
                {
                    stickers.Add(Guid.Parse(key.Groups[1].Value));
                    var name = span.TextContent.Trim();
                    span.TextContent = name.Length is > 0 and <= MaxStickerName ? name : "sticker";
                    continue;
                }

                span.RemoveAttribute("data-type");
                span.RemoveAttribute("data-id");
                continue;
            }

            var group = id is not null && groups is not null && groups.TryGetValue(id, out var found) ? found : null;
            MessageMention? mention = group is not null ? new MessageMention(group.Kind, null, group.Id)
                : id == MessageMention.Everyone && groups is null ? new MessageMention(MessageMention.Everyone, null)
                : Guid.TryParse(id, out var userId) && members.ContainsKey(userId) ? new MessageMention(MessageMention.User, userId)
                : null;
            if (span.GetAttribute("data-type") != "mention" || mention is null)
            {
                span.RemoveAttribute("data-type");
                span.RemoveAttribute("data-id");
                continue;
            }

            if (group is not null)
            {
                span.TextContent = "@" + group.Label;
            }
            else if (mention.UserId is { } person && members[person] is { } name)
            {
                span.TextContent = "@" + name;
            }
            else if (mention.UserId is null && !EveryoneLabels.Value.Contains(span.TextContent.Trim()))
            {
                span.TextContent = "@" + JsonStringLocalizerFactory.Table("en")["chat.mention.everyone"];
            }

            if (!mentions.Contains(mention))
            {
                mentions.Add(mention);
            }
        }

        var text = new StringBuilder();
        AppendText(body, text);
        return new MessageBody(body.InnerHtml, text.ToString().Trim(), mentions) { Stickers = stickers };
    }

    /// <summary>"@everyone" in every language BlueChat speaks (server resources, key chat.mention.everyone).</summary>
    private static readonly Lazy<HashSet<string>> EveryoneLabels = new(() =>
        JsonStringLocalizerFactory.Languages.Select(language => "@" + JsonStringLocalizerFactory.Table(language)["chat.mention.everyone"])
            .ToHashSet(StringComparer.Ordinal));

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

                // A checklist item reads with its tick in plain text too (T-982); messages have none.
                if (element.GetAttribute("data-type") == "taskItem")
                {
                    text.Append(element.GetAttribute("data-checked") == "true" ? "\u2611 " : "\u2610 ");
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

    private static HtmlSanitizer CreateSanitizer(bool checklists)
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Clear();
        sanitizer.AllowedTags.UnionWith(Tags);
        sanitizer.AllowedAttributes.Clear();
        sanitizer.AllowedAttributes.UnionWith(["href", "class", "style", "data-type", "data-id", "colspan", "rowspan", "start"]);
        if (checklists)
        {
            sanitizer.AllowedAttributes.Add("data-checked");
        }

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

            // Only the values the editor produces: a font size of 9999px or 100vw would cover the whole thread.
            if (element.GetAttribute("style") is { } style)
            {
                var kept = style.Split(';')
                    .Select(declaration => declaration.Split(':', 2))
                    .Where(parts => parts.Length == 2 && CssValue(parts[0].Trim().ToLowerInvariant(), parts[1].Trim()))
                    .Select(parts => $"{parts[0].Trim().ToLowerInvariant()}: {parts[1].Trim()}")
                    .ToList();
                if (kept.Count == 0)
                {
                    element.RemoveAttribute("style");
                }
                else
                {
                    element.SetAttribute("style", string.Join("; ", kept));
                }
            }

            if (element.LocalName != "li")
            {
                element.RemoveAttribute("data-checked");
            }

            // Mention markers live on spans only (links included: they are not mentions); a note's checklists have their own.
            if (element.LocalName == "ul" && checklists && element.GetAttribute("data-type") == "taskList")
            {
                element.RemoveAttribute("data-id");
            }
            else if (element.LocalName != "span" && !(element.LocalName == "li" && checklists))
            {
                element.RemoveAttribute("data-type");
                element.RemoveAttribute("data-id");
            }
        };
        return sanitizer;
    }
}
