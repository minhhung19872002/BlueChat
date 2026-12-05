using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentValidation;
using FluentValidation.Results;

namespace BlueChat.Application.Features.Apps;

/// <summary>
/// The Adaptive Cards subset BlueChat shows (spec §8.1, docs/00 D48), checked and rebuilt on the server: only the elements,
/// actions and properties listed here pass, everything else in the input is dropped, so a stored card holds nothing the
/// web renderer does not know. Elements: TextBlock, Image, Container, ColumnSet/Column, FactSet, ActionSet. Actions:
/// Action.OpenUrl, Action.ShowCard, Action.ToggleVisibility (what Teams supports in webhook cards; Action.Submit and
/// Action.Execute need a bot, Phase 10). Version up to 1.6. An element or action outside the subset is refused with its path,
/// unless it names a <c>fallback</c> of "drop" (Adaptive Cards' own rule for unknown elements).
/// </summary>
public static class AdaptiveCards
{
    public const string ContentType = "application/vnd.microsoft.card.adaptive";
    public const int MaxDepth = 8;
    public const int MaxElements = 200;
    private static readonly string[] Sizes = ["default", "small", "medium", "large", "extraLarge"];
    private static readonly string[] Weights = ["default", "lighter", "bolder"];
    private static readonly string[] Colors = ["default", "dark", "light", "accent", "good", "warning", "attention"];
    private static readonly string[] Alignments = ["left", "center", "right"];
    private static readonly string[] Spacings = ["default", "none", "small", "medium", "large", "extraLarge", "padding"];
    private static readonly string[] ImageSizes = ["auto", "stretch", "small", "medium", "large"];
    private static readonly string[] Styles = ["default", "emphasis", "good", "attention", "warning", "accent"];

    /// <summary>The card rebuilt from the subset, and its words as plain text (search, notifications, quotes).</summary>
    public sealed record Checked(string Json, string Text);

    public static Checked Check(JsonElement card)
    {
        var state = new State();
        var result = Card(card, "card", state, 0);
        var text = state.Text.ToString().Trim();
        return new Checked(result.ToJsonString(), text.Length > 4000 ? text[..4000] : text);
    }

    private sealed class State
    {
        public int Elements;
        public readonly StringBuilder Text = new();
    }

    /// <summary>A 400 validation problem naming where in the card it went wrong.</summary>
    private static ValidationException Invalid(string path, string what) =>
        new([new ValidationFailure(path, what) { ErrorCode = "card_invalid" }]);

    private static JsonObject Card(JsonElement card, string path, State state, int depth)
    {
        if (card.ValueKind != JsonValueKind.Object || String(card, "type") != "AdaptiveCard")
        {
            throw Invalid(path, "type must be AdaptiveCard");
        }

        var version = String(card, "version") ?? "1.0";
        if (!Version.TryParse(version, out var v) || v > new Version(1, 6))
        {
            throw Invalid($"{path}.version", "versions up to 1.6 are supported");
        }

        var output = new JsonObject { ["type"] = "AdaptiveCard", ["version"] = version };
        output["body"] = Elements(card, "body", $"{path}.body", state, depth);
        if (card.TryGetProperty("actions", out _))
        {
            output["actions"] = Actions(card, "actions", $"{path}.actions", state, depth);
        }

        CopyString(card, output, "fallbackText", 2000);
        if (String(card, "fallbackText") is { } fallback && state.Text.Length == 0)
        {
            state.Text.AppendLine(fallback);
        }

        return output;
    }

    private static JsonArray Elements(JsonElement parent, string name, string path, State state, int depth)
    {
        var list = new JsonArray();
        if (!parent.TryGetProperty(name, out var items))
        {
            return list;
        }

        if (items.ValueKind != JsonValueKind.Array)
        {
            throw Invalid(path, "must be an array");
        }

        var index = 0;
        foreach (var item in items.EnumerateArray())
        {
            if (Element(item, $"{path}[{index++}]", state, depth + 1) is { } element)
            {
                list.Add(element);
            }
        }

        return list;
    }

    private static JsonObject? Element(JsonElement item, string path, State state, int depth)
    {
        if (depth > MaxDepth || ++state.Elements > MaxElements)
        {
            throw Invalid(path, "the card is too deep or too large");
        }

        if (item.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(path, "must be an object");
        }

        var type = String(item, "type");
        var output = new JsonObject { ["type"] = type };
        switch (type)
        {
            case "TextBlock":
                var text = String(item, "text") ?? throw Invalid($"{path}.text", "required");
                output["text"] = Limit(text, 4000);
                state.Text.AppendLine(text);
                CopyEnum(item, output, "size", Sizes);
                CopyEnum(item, output, "weight", Weights);
                CopyEnum(item, output, "color", Colors);
                CopyEnum(item, output, "horizontalAlignment", Alignments);
                CopyBool(item, output, "isSubtle");
                CopyBool(item, output, "wrap");
                CopyInt(item, output, "maxLines", 1, 100);
                break;
            case "Image":
                output["url"] = ImageUrl(String(item, "url"), $"{path}.url");
                CopyString(item, output, "altText", 500);
                CopyEnum(item, output, "size", ImageSizes);
                CopyEnum(item, output, "horizontalAlignment", Alignments);
                break;
            case "Container":
                output["items"] = Elements(item, "items", $"{path}.items", state, depth);
                CopyEnum(item, output, "style", Styles);
                break;
            case "ColumnSet":
                var columns = new JsonArray();
                if (item.TryGetProperty("columns", out var cols) && cols.ValueKind == JsonValueKind.Array)
                {
                    var i = 0;
                    foreach (var column in cols.EnumerateArray())
                    {
                        var at = $"{path}.columns[{i++}]";
                        if (column.ValueKind != JsonValueKind.Object || (String(column, "type") ?? "Column") != "Column")
                        {
                            throw Invalid(at, "must be a Column");
                        }

                        var c = new JsonObject { ["type"] = "Column", ["items"] = Elements(column, "items", $"{at}.items", state, depth + 1) };
                        if (column.TryGetProperty("width", out var width))
                        {
                            c["width"] = width.ValueKind == JsonValueKind.Number ? JsonValue.Create(Math.Clamp(width.GetDouble(), 1, 100))
                                : width.GetString() is "auto" or "stretch" ? width.GetString() : null;
                        }

                        CopyEnum(column, c, "style", Styles);
                        columns.Add(c);
                    }
                }

                output["columns"] = columns;
                break;
            case "FactSet":
                var facts = new JsonArray();
                if (item.TryGetProperty("facts", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var fact in list.EnumerateArray().Take(50))
                    {
                        var title = fact.ValueKind == JsonValueKind.Object ? String(fact, "title") ?? "" : "";
                        var value = fact.ValueKind == JsonValueKind.Object ? String(fact, "value") ?? "" : "";
                        facts.Add(new JsonObject { ["title"] = Limit(title, 200), ["value"] = Limit(value, 1000) });
                        state.Text.Append(title).Append(' ').AppendLine(value);
                    }
                }

                output["facts"] = facts;
                break;
            case "ActionSet":
                output["actions"] = Actions(item, "actions", $"{path}.actions", state, depth);
                break;
            default:
                return String(item, "fallback") == "drop" ? null : throw Invalid(path, $"{type ?? "an element without a type"} is not supported");
        }

        CopyString(item, output, "id", 100);
        CopyBool(item, output, "isVisible");
        CopyBool(item, output, "separator");
        CopyEnum(item, output, "spacing", Spacings);
        return output;
    }

    private static JsonArray Actions(JsonElement parent, string name, string path, State state, int depth)
    {
        var list = new JsonArray();
        if (!parent.TryGetProperty(name, out var actions))
        {
            return list;
        }

        if (actions.ValueKind != JsonValueKind.Array)
        {
            throw Invalid(path, "must be an array");
        }

        var index = 0;
        foreach (var action in actions.EnumerateArray())
        {
            var at = $"{path}[{index++}]";
            if (index > 6)
            {
                throw Invalid(at, "at most 6 actions");
            }

            if (action.ValueKind != JsonValueKind.Object)
            {
                throw Invalid(at, "must be an object");
            }

            var type = String(action, "type");
            var output = new JsonObject { ["type"] = type, ["title"] = Limit(String(action, "title") ?? "", 100) };
            switch (type)
            {
                case "Action.OpenUrl":
                    output["url"] = LinkUrl(String(action, "url"), $"{at}.url");
                    break;
                case "Action.ShowCard":
                    output["card"] = action.TryGetProperty("card", out var card) ? Card(card, $"{at}.card", state, depth + 1)
                        : throw Invalid($"{at}.card", "required");
                    break;
                case "Action.ToggleVisibility":
                    var targets = new JsonArray();
                    if (action.TryGetProperty("targetElements", out var elements) && elements.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var target in elements.EnumerateArray().Take(50))
                        {
                            if (target.ValueKind == JsonValueKind.String)
                            {
                                targets.Add(Limit(target.GetString()!, 100));
                            }
                            else if (target.ValueKind == JsonValueKind.Object && String(target, "elementId") is { } id)
                            {
                                var t = new JsonObject { ["elementId"] = Limit(id, 100) };
                                CopyBool(target, t, "isVisible");
                                targets.Add(t);
                            }
                        }
                    }

                    output["targetElements"] = targets;
                    break;
                default:
                    if (String(action, "fallback") == "drop")
                    {
                        continue;
                    }

                    throw Invalid(at, $"{type ?? "an action without a type"} is not supported");
            }

            list.Add(output);
        }

        return list;
    }

    /// <summary>Links open in a new tab: http(s) only.</summary>
    private static string LinkUrl(string? url, string path) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && url!.Length <= 2048
            ? uri.AbsoluteUri : throw Invalid(path, "an http(s) URL is required");

    /// <summary>Images: https, or a PNG/JPEG/GIF data URL (Teams' webhook sample sends Base64 images).</summary>
    private static string ImageUrl(string? url, string path)
    {
        if (url is not null && url.StartsWith("data:", StringComparison.Ordinal))
        {
            return url.Length <= 24_000 && (url.StartsWith("data:image/png;base64,", StringComparison.Ordinal)
                    || url.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal) || url.StartsWith("data:image/gif;base64,", StringComparison.Ordinal))
                ? url : throw Invalid(path, "data URLs must be PNG, JPEG or GIF in Base64");
        }

        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && url!.Length <= 2048
            ? uri.AbsoluteUri : throw Invalid(path, "an https URL is required");
    }

    private static string? String(JsonElement e, string name) =>
        e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Limit(string s, int max) => s.Length <= max ? s : s[..max];

    private static void CopyString(JsonElement from, JsonObject to, string name, int max)
    {
        if (String(from, name) is { } value)
        {
            to[name] = Limit(value, max);
        }
    }

    private static void CopyEnum(JsonElement from, JsonObject to, string name, string[] allowed)
    {
        if (String(from, name) is { } value && allowed.FirstOrDefault(a => a.Equals(value, StringComparison.OrdinalIgnoreCase)) is { } match)
        {
            to[name] = match;
        }
    }

    private static void CopyBool(JsonElement from, JsonObject to, string name)
    {
        if (from.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            to[name] = value.GetBoolean();
        }
    }

    private static void CopyInt(JsonElement from, JsonObject to, string name, int min, int max)
    {
        if (from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n))
        {
            to[name] = Math.Clamp(n, min, max);
        }
    }
}
