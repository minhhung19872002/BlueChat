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
/// Action.OpenUrl, Action.ShowCard, Action.ToggleVisibility (what Teams supports in webhook cards). A bot's card (T-212) may also hold
/// inputs (Input.Text, Input.Number, Input.Date, Input.Toggle, Input.ChoiceSet) and Action.Execute / Action.Submit, which send the
/// inputs and the action's data back to the bot (Learn "Card actions", updated 2026-12-04, read 2026-12-08: "For Adaptive Cards in
/// Incoming Webhooks, all native Adaptive Card schema elements, except Action.Submit, are fully supported"; with no bot behind a
/// webhook, BlueChat keeps both actions to bots). Version up to 1.6. An element or action outside the subset is refused with its
/// path, unless it names a <c>fallback</c> of "drop" (Adaptive Cards' own rule for unknown elements).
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

    public static Checked Check(JsonElement card, bool fromBot = false)
    {
        var state = new State { Bot = fromBot };
        var result = Card(card, "card", state, 0);
        var text = state.Text.ToString().Trim();
        return new Checked(result.ToJsonString(), text.Length > 4000 ? text[..4000] : text);
    }

    private sealed class State
    {
        public int Elements;
        public bool Bot;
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
            case "Input.Text" or "Input.Number" or "Input.Date" or "Input.Toggle" or "Input.ChoiceSet" when state.Bot:
                Input(item, output, type, path, state);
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
                case "Action.Execute" or "Action.Submit" when state.Bot:
                    if (type == "Action.Execute")
                    {
                        CopyString(action, output, "verb", 100);
                    }

                    if (action.TryGetProperty("data", out var data) && data.ValueKind != JsonValueKind.Null)
                    {
                        var raw = data.GetRawText();
                        output["data"] = raw.Length <= MaxData ? JsonNode.Parse(raw) : throw Invalid($"{at}.data", $"at most {MaxData} characters");
                    }

                    CopyEnum(action, output, "associatedInputs", ["auto", "none"]);
                    CopyString(action, output, "id", 100);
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

    /// <summary>The largest action <c>data</c> a bot puts on a card (and gets back), as JSON text.</summary>
    public const int MaxData = 8000;

    private static readonly string[] ChoiceStyles = ["compact", "expanded"];

    /// <summary>An input of a bot's card: its id names the value sent back to the bot.</summary>
    private static void Input(JsonElement item, JsonObject output, string type, string path, State state)
    {
        output["id"] = String(item, "id") is { Length: > 0 and <= 100 } id ? id : throw Invalid($"{path}.id", "an input needs an id (1-100 characters)");
        CopyString(item, output, "label", 200);
        CopyString(item, output, "placeholder", 200);
        CopyBool(item, output, "isRequired");
        CopyString(item, output, "errorMessage", 200);
        if (String(item, "label") is { } label)
        {
            state.Text.AppendLine(label);
        }

        switch (type)
        {
            case "Input.Text":
                CopyString(item, output, "value", 5000);
                CopyBool(item, output, "isMultiline");
                CopyInt(item, output, "maxLength", 1, 5000);
                break;
            case "Input.Number":
                foreach (var name in new[] { "value", "min", "max" })
                {
                    if (item.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number)
                    {
                        output[name] = n.GetDouble();
                    }
                }

                break;
            case "Input.Date":
                if (String(item, "value") is { } date && DateOnly.TryParseExact(date, "yyyy-MM-dd", out _))
                {
                    output["value"] = date;
                }

                break;
            case "Input.Toggle":
                var title = String(item, "title") ?? throw Invalid($"{path}.title", "required");
                output["title"] = Limit(title, 200);
                state.Text.AppendLine(title);
                CopyString(item, output, "value", 100);
                CopyString(item, output, "valueOn", 100);
                CopyString(item, output, "valueOff", 100);
                break;
            case "Input.ChoiceSet":
                var choices = new JsonArray();
                if (item.TryGetProperty("choices", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var choice in list.EnumerateArray().Take(100))
                    {
                        if (choice.ValueKind == JsonValueKind.Object && String(choice, "title") is { } t && String(choice, "value") is { } v)
                        {
                            choices.Add(new JsonObject { ["title"] = Limit(t, 200), ["value"] = Limit(v, 200) });
                        }
                    }
                }

                output["choices"] = choices;
                CopyBool(item, output, "isMultiSelect");
                CopyEnum(item, output, "style", ChoiceStyles);
                CopyString(item, output, "value", 2000);
                break;
        }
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
