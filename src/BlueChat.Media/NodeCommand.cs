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

    /// <summary>
    /// Serve part of this call's audience by relaying from the node hosting it (docs/00 D62): its relay socket and a Relay
    /// ticket for it. Sent again with a fresh ticket whenever another viewer is placed here.
    /// </summary>
    Upstream,

    /// <summary>Disconnect the participant because the event restarts (T-658): they go back to the join screen and wait for its start.</summary>
    Restart,

    /// <summary>The participant edited their display name for this meeting (T-664): everyone's roster shows <c>name</c> from now on.</summary>
    Rename,

    /// <summary>A CART caption (T-1038) for everyone in the call here, guests too: <c>text</c>, and <c>sequence</c> in the captioner's order.</summary>
    Caption,
}

/// <summary>
/// One command over Valkey pub/sub, channel <c>bc:media:control:{nodeId}</c> (docs/00 D38), version 1:
/// <c>{"v":1,"call":"&lt;id&gt;","action":"Mute|Permissions|Remove|End","participant":"&lt;user id, N format&gt;","permissions":3}</c>.
/// The API publishes, the node named in the channel applies; a node that hosts no such call ignores it. Valkey is internal and
/// authenticated: the same trust the API already gives the nodes' registrations there.
/// </summary>
public sealed record NodeCommand(Guid CallId, NodeAction Action, string? Participant = null, CallPermissions? Permissions = null,
    string? Upstream = null, string? Ticket = null, string? Name = null, string? Text = null, long? Sequence = null)
{
    public const int Version = 1;

    /// <summary>The longest display name a Rename carries.</summary>
    public const int MaxName = 100;

    /// <summary>The longest text a Caption carries (as the API takes them).</summary>
    public const int MaxCaption = 1000;
    public const int MaxBytes = 8192;

    /// <summary>Every permission a command may carry: a person's <see cref="CallPermissions"/> (BUG-152: a fixed 0–63 dropped Produce, Masked,
    /// AudioOnly and RealTimeText changes on the node).</summary>
    private static readonly int KnownPermissions = Enum.GetValues<CallPermissions>().Aggregate(0, (all, flag) => all | (int)flag)
        & ~(int)(CallPermissions.Record | CallPermissions.Relay | CallPermissions.AsAudience); // a recorder's or node's ticket only, never handed out by a command

    public static string ChannelFor(string nodeId) => "bc:media:control:" + nodeId;

    public string Write() => JsonSerializer.Serialize(new
    {
        v = Version, call = CallId.ToString("N"), action = Action.ToString(), participant = Participant, permissions = (int?)Permissions,
        upstream = Upstream, ticket = Ticket, name = Name, text = Text, sequence = Sequence,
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
                if (!perm.TryGetInt32(out var bits) || bits < 0 || (bits & ~KnownPermissions) != 0)
                {
                    return null;
                }

                permissions = (CallPermissions)bits;
            }

            string? upstream = null, ticket = null;
            if (action == NodeAction.Upstream)
            {
                if (!root.TryGetProperty("upstream", out var u) || u.ValueKind != JsonValueKind.String
                    || !Uri.TryCreate(u.GetString(), UriKind.Absolute, out var url) || url.Scheme is not ("ws" or "wss")
                    || !root.TryGetProperty("ticket", out var t) || t.ValueKind != JsonValueKind.String || t.GetString() is not { Length: > 0 and <= 4096 })
                {
                    return null;
                }

                (upstream, ticket) = (u.GetString(), t.GetString());
            }

            string? name = null;
            if (action == NodeAction.Rename)
            {
                if (!root.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String
                    || n.GetString() is not { Length: > 0 and <= MaxName } text || text.Trim().Length == 0 || text.Any(char.IsControl))
                {
                    return null;
                }

                name = text;
            }

            string? caption = null;
            long? sequence = null;
            if (action == NodeAction.Caption)
            {
                if (!root.TryGetProperty("text", out var c) || c.ValueKind != JsonValueKind.String || c.GetString() is not { Length: > 0 and <= MaxCaption } said
                    || !root.TryGetProperty("sequence", out var s) || !s.TryGetInt64(out var number))
                {
                    return null;
                }

                (caption, sequence) = (said, number);
            }

            // Everything but End, Upstream and Caption names someone; Permissions also says what they may do now.
            if ((action is not NodeAction.End and not NodeAction.Upstream and not NodeAction.Caption && participant is null) || (action == NodeAction.Permissions && permissions is null))
            {
                return null;
            }

            return new NodeCommand(callId, action, participant, permissions, upstream, ticket, name, caption, sequence);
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
