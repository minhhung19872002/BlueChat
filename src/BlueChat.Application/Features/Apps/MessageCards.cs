using System.Text.Json;
using System.Text.Json.Nodes;
using BlueChat.Infrastructure.Common;

namespace BlueChat.Application.Features.Apps;

/// <summary>
/// A connector-style MessageCard turned into the Adaptive Card subset BlueChat shows (T-731; Microsoft Learn "Create an Incoming Webhook",
/// updated 2026-10-28, read 2026-12-16: "Workflows webhooks support Adaptive Card and MessageCard payloads."; MessageCards "render content
/// but don't support interactive HTTP POST action buttons"). Title, text, sections with their activity line, facts and images, and
/// OpenUri actions come across; HttpPOST and other actions are left out.
/// </summary>
public static class MessageCards
{
    public const string ContentType = "application/vnd.microsoft.teams.card.o365connector";

    /// <summary>Whether a webhook's whole body is a MessageCard (<c>"@type": "MessageCard"</c>).</summary>
    public static bool IsMessageCard(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("@type", out var type) && type.ValueKind == JsonValueKind.String
        && string.Equals(type.GetString(), "MessageCard", StringComparison.OrdinalIgnoreCase);

    public static JsonElement ToAdaptiveCard(JsonElement card)
    {
        if (card.ValueKind != JsonValueKind.Object)
        {
            throw AppException.BadRequest("webhook_payload_invalid");
        }

        var body = new JsonArray();
        if (String(card, "title") is { } title)
        {
            body.Add(Text(title, bold: true, large: true));
        }

        if (String(card, "text") is { } text)
        {
            body.Add(Text(text));
        }

        if (card.TryGetProperty("sections", out var sections) && sections.ValueKind == JsonValueKind.Array)
        {
            foreach (var section in sections.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object).Take(10))
            {
                var items = new JsonArray();
                if (String(section, "activityImage") is { } image && Uri.TryCreate(image, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps)
                {
                    items.Add(new JsonObject { ["type"] = "Image", ["url"] = image, ["size"] = "small" });
                }

                foreach (var (name, bold, subtle) in new[] { ("title", true, false), ("activityTitle", true, false), ("activitySubtitle", false, true),
                    ("activityText", false, false), ("text", false, false) })
                {
                    if (String(section, name) is { } line)
                    {
                        items.Add(Text(line, bold, subtle: subtle));
                    }
                }

                if (section.TryGetProperty("facts", out var facts) && facts.ValueKind == JsonValueKind.Array)
                {
                    var list = new JsonArray();
                    foreach (var fact in facts.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.Object).Take(50))
                    {
                        list.Add(new JsonObject { ["title"] = String(fact, "name") ?? "", ["value"] = String(fact, "value") ?? "" });
                    }

                    if (list.Count > 0)
                    {
                        items.Add(new JsonObject { ["type"] = "FactSet", ["facts"] = list });
                    }
                }

                if (items.Count > 0)
                {
                    body.Add(new JsonObject { ["type"] = "Container", ["items"] = items });
                }
            }
        }

        var actions = new JsonArray();
        if (card.TryGetProperty("potentialAction", out var potential) && potential.ValueKind == JsonValueKind.Array)
        {
            foreach (var action in potential.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object).Take(6))
            {
                if (!string.Equals(String(action, "@type"), "OpenUri", StringComparison.OrdinalIgnoreCase)
                    || !action.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var uri = targets.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.Object)
                    .OrderBy(t => String(t, "os") is "default" or null ? 0 : 1).Select(t => String(t, "uri")).FirstOrDefault(u => u is not null);
                if (uri is not null)
                {
                    actions.Add(new JsonObject { ["type"] = "Action.OpenUrl", ["title"] = String(action, "name") ?? uri, ["url"] = uri });
                }
            }
        }

        if (body.Count == 0 && String(card, "summary") is { } summary)
        {
            body.Add(Text(summary));
        }

        if (body.Count == 0)
        {
            throw AppException.BadRequest("webhook_payload_invalid");
        }

        var adaptive = new JsonObject { ["type"] = "AdaptiveCard", ["version"] = "1.4", ["body"] = body };
        if (actions.Count > 0)
        {
            adaptive["actions"] = actions;
        }

        return JsonSerializer.SerializeToElement(adaptive);
    }

    private static JsonObject Text(string text, bool bold = false, bool large = false, bool subtle = false)
    {
        var block = new JsonObject { ["type"] = "TextBlock", ["text"] = text, ["wrap"] = true };
        if (bold)
        {
            block["weight"] = "bolder";
        }

        if (large)
        {
            block["size"] = "medium";
        }

        if (subtle)
        {
            block["isSubtle"] = true;
        }

        return block;
    }

    private static string? String(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()!.Trim() is { Length: > 0 } s ? s : null;
}
