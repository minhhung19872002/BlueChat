using System.Text.Json;

namespace BlueChat.Media;

/// <summary>What the API tells a media node to do to a call it hosts (meeting moderation, T-164, T-165).</summary>
public enum NodeAction
{
    /// <summary>Stop forwarding the participant's microphone until they unmute themselves (they keep the right to).</summary>
    Mute,

    /// <summary>Replace the participant's rights (a role change or new meeting options): what they lose is no longer forwarded.</summary>
    Permissions,

    /// <summary>Disconnect the participant (removed from the meeting).</summary>
    Remove,

    /// <summary>Disconnect everyone (the organiser ended the meeting).</summary>
    End,
}

/// <summary>
/// One command over Valkey pub/sub, channel <c>bc:media:control:{nodeId}</c> (docs/00 D38), version 1:
/// <c>{"v":1,"call":"&lt;id&gt;","action":"Mute|Permissions|Remove|End","participant":"&lt;user id, N format&gt;","permissions":3}</c>.
/// The API publishes, the node named in the channel applies; a node that hosts no such call ignores it. Valkey is internal and
/// authenticated: the same trust the API already gives the nodes' registrations there.
/// </summary>
public sealed record NodeCommand(Guid CallId, NodeAction Action, string? Participant = null, CallPermissions? Permissions = null)
{
    public const int Version = 1;
    public const int MaxBytes = 1024;

    public static string ChannelFor(string nodeId) => "bc:media:control:" + nodeId;

    public string Write() => JsonSerializer.Serialize(new
    {
        v = Version, call = CallId.ToString("N"), action = Action.ToString(), participant = Participant, permissions = (int?)Permissions,
    });

    /// <summary>The command, or null when it is not a valid version 1 command (wrong shape, unknown action, missing fields).</summary>
    public static NodeCommand? Parse(string json)
    {
        if (json.Length > MaxBytes)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 2 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("v", out var v) || !v.TryGetInt32(out var version) || version != Version
                || !root.TryGetProperty("call", out var call) || call.ValueKind != JsonValueKind.String || !Guid.TryParseExact(call.GetString(), "N", out var callId)
                || !root.TryGetProperty("action", out var actionText) || actionText.ValueKind != JsonValueKind.String
                || !Enum.TryParse<NodeAction>(actionText.GetString(), ignoreCase: false, out var action) || !Enum.IsDefined(action)
                || int.TryParse(actionText.GetString(), out _))
            {
                return null;
            }

            string? participant = null;
            if (root.TryGetProperty("participant", out var p) && p.ValueKind != JsonValueKind.Null)
            {
                if (p.ValueKind != JsonValueKind.String || !Guid.TryParseExact(p.GetString(), "N", out _))
                {
                    return null;
                }

                participant = p.GetString();
            }

            CallPermissions? permissions = null;
            if (root.TryGetProperty("permissions", out var perm) && perm.ValueKind != JsonValueKind.Null)
            {
                if (!perm.TryGetInt32(out var bits) || bits is < 0 or > 31)
                {
                    return null;
                }

                permissions = (CallPermissions)bits;
            }

            // Everything but End names someone; Permissions also says what they may do now.
            if ((action != NodeAction.End && participant is null) || (action == NodeAction.Permissions && permissions is null))
            {
                return null;
            }

            return new NodeCommand(callId, action, participant, permissions);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null; // a value of the wrong JSON kind (e.g. "v":"1")
        }
    }
}
