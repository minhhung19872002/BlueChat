using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlueChat.Media;

/// <summary>What a participant may send in a call (spec §6.5: a locked mic or camera is not forwarded at all).</summary>
[Flags]
public enum CallPermissions
{
    None = 0,
    Microphone = 1,
    Camera = 2,
    ScreenShare = 4,

    /// <summary>Mute others, lock their mic/camera, remove them (organiser, spec §6.5).</summary>
    Moderate = 8,

    /// <summary>Send reactions that fly over everyone's screen (T-155); a meeting's options can turn them off.</summary>
    React = 16,

    /// <summary>The recorder's ticket (spec §6.7): receives copies of every stream of the call, sends nothing.</summary>
    Record = 32,

    /// <summary>Another media node's ticket to this one (cascading, docs/00 D62): receives the call's streams to serve its audience.</summary>
    Relay = 64,

    /// <summary>Controls a town hall's production (T-334): chooses which presenters attendees see ("Manage what attendees see").</summary>
    Produce = 128,

    /// <summary>
    /// An attendee of a meeting that hides attendee names (T-507; Microsoft Support "Hide attendee names in Microsoft Teams meetings and
    /// webinars", read 2026-12-14: "Attendees can't see names and details of other attendees"): other such attendees get no name for
    /// them; organisers and presenters, who carry no such mark, still do.
    /// </summary>
    Masked = 256,

    /// <summary>
    /// Voices only (T-592; Microsoft Support "Prevent screen captures in Microsoft Teams meetings", read 2026-12-15: on clients that cannot prevent captures "Attendees will join an audio-only
    /// experience"): the node forwards them no video and no shared screens, and they send neither.
    /// </summary>
    AudioOnly = 512,

    /// <summary>
    /// Real-time text (T-639; Learn "Manage real-time text (RTT) in Teams", updated 2026-07-09: "RTT displays each character while
    /// participants type"): turn it on for the call and type in it. Everyone sees it once it is on.
    /// </summary>
    RealTimeText = 1024,

    /// <summary>
    /// Annotations on shared screens (T-640; Set-CsTeamsMeetingPolicy "AllowAnnotations": "choose which users will be able to use the
    /// Annotation feature"): let others mark my shared screen, and mark one (with <see cref="React"/>, T-366).
    /// </summary>
    Annotate = 2048,

    /// <summary>
    /// Writing in a town hall's attendee chat (T-647; Microsoft Learn "Manage chat for Teams events", updated 2026-11-07, read 2026-12-15:
    /// organizers "can turn on Meeting chat in their Meeting options to allow attendees to send and view chat messages").
    /// </summary>
    Comment = 4096,

    /// <summary>
    /// A presenter whose organisation limits presenters (T-665; Microsoft Learn "Limit presenter role permissions for your org", updated 2026-07-09, read 2026-12-15): "Lower hands | Yes | No" — they lower only their own hand.
    /// Not given where the meeting manages what attendees see: "presenters can still lower raised hands" there.
    /// </summary>
    HandsOff = 8192,

    /// <summary>
    /// No video either way (T-671; Learn Set-CsTeamsMeetingPolicy IPVideoMode, updated 2026-12-11, read 2026-12-15: "Set this to DISABLED to
    /// prohibit outgoing and incoming video in the meeting."): the node forwards them no one's camera; shared screens still come.
    /// </summary>
    NoVideo = 16384,

    /// <summary>
    /// No audio either way (T-672; Learn Set-CsTeamsMeetingPolicy IPAudioMode, updated 2026-12-11, read 2026-12-15: "Set this to DISABLED to
    /// prohibit outgoing and incoming audio in the meeting."): the node forwards them no one's voice.
    /// </summary>
    NoAudio = 32768,

    /// <summary>
    /// An attendee of a meeting whose options turn raised hands off (T-704; Microsoft Support "Attend a town hall in Microsoft Teams", read
    /// 2026-12-16: "In Participation, turn the Allow raise hands toggle off."): the node ignores their hand going up.
    /// </summary>
    NoHand = 65536,

    /// <summary>
    /// Spotlights anyone for everyone (T-720; Microsoft Support "Use video in Microsoft Teams", read 2026-12-16: "Organizers and presenters can
    /// spotlight anyone's video feed, including their own."): presenters, who do not moderate; organisers spotlight through Moderate.
    /// </summary>
    Spotlight = 131072,

    /// <summary>
    /// Shares a screen beside someone else's (T-959; mc.merill.net MC1528014, updated 2026-12-08, read 2026-12-25: "Starting February 2027, Microsoft Teams
    /// will allow two presenters to share screens simultaneously in meetings"). Without it a screen started ends the one shared before.
    /// </summary>
    ShareTogether = 262144,

    /// <summary>
    /// With <see cref="Record"/>: copies of what a town hall's audience gets, nothing else of the call (T-1020; Microsoft Support "Attend a town hall in
    /// Microsoft Teams", read 2026-12-27: "Rewind to previous moments during a town hall"). It goes on beside a recording.
    /// </summary>
    AsAudience = 524288,
}

/// <summary>The claims of a call ticket (docs/00 D33): short-lived, for one call session on one media node.</summary>
public sealed record CallTicketClaims(
    [property: JsonPropertyName("call")] Guid CallId,
    [property: JsonPropertyName("tid")] Guid TenantId,
    [property: JsonPropertyName("sub")] Guid UserId,
    [property: JsonPropertyName("name")] string DisplayName,
    [property: JsonPropertyName("perm")] CallPermissions Permissions,
    [property: JsonPropertyName("node")] string Node,
    [property: JsonPropertyName("iat")] long IssuedAt,
    [property: JsonPropertyName("exp")] long Expires,
    [property: JsonPropertyName("jti")] string Id,
    // A second device of the same person (T-718): its own participant id in the call, the person stays "sub".
    [property: JsonPropertyName("dev")] Guid? Device = null);

/// <summary>
/// Call tickets: a compact JWS (RFC 7515) signed with ES256 (RFC 7518 §3.4) by the API, checked by the media node with the
/// API's public key. Written on the BCL (spec: crypto only from .NET), typ <c>bluechat-call+jwt</c> so it can never be taken
/// for any other token. The node checks signature, type, algorithm, key id, lifetime and that it is the named node.
/// </summary>
public static class CallTicket
{
    public const string Type = "bluechat-call+jwt";
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    /// <summary>
    /// A Relay ticket (cascading, docs/00 D62) goes from the API to the edge node over Valkey only — never to a browser — and is
    /// used again whenever the relay reconnects, so it lives as long as a long event.
    /// </summary>
    public static readonly TimeSpan RelayLifetime = TimeSpan.FromHours(12);
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    private sealed record Header(
        [property: JsonPropertyName("alg")] string Alg,
        [property: JsonPropertyName("typ")] string Typ,
        [property: JsonPropertyName("kid")] string Kid);

    public static string Sign(CallTicketClaims claims, ECDsa key, string keyId)
    {
        if (key.KeySize != 256)
        {
            throw new ArgumentException("ES256 needs a P-256 key", nameof(key));
        }

        var head = Encode(JsonSerializer.SerializeToUtf8Bytes(new Header("ES256", Type, keyId), Json));
        var body = Encode(JsonSerializer.SerializeToUtf8Bytes(claims, Json));
        var input = head + "." + body;
        // RFC 7518 §3.4: R || S, 64 bytes (IEEE P1363), not DER.
        var signature = key.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return input + "." + Encode(signature);
    }

    /// <summary>The claims when the ticket is valid for <paramref name="node"/> at <paramref name="now"/>; otherwise null and why.</summary>
    public static CallTicketClaims? Verify(string ticket, IReadOnlyDictionary<string, ECDsa> keys, string node, DateTimeOffset now, out string? error)
    {
        error = null;
        var parts = ticket.Split('.');
        if (parts.Length != 3 || ticket.Length > 4096)
        {
            error = "malformed";
            return null;
        }

        Header? header;
        CallTicketClaims? claims;
        byte[] signature;
        try
        {
            header = JsonSerializer.Deserialize<Header>(Decode(parts[0]), Json);
            claims = JsonSerializer.Deserialize<CallTicketClaims>(Decode(parts[1]), Json);
            signature = Decode(parts[2]);
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            error = "malformed";
            return null;
        }

        if (header is null || claims is null || header.Alg != "ES256" || header.Typ != Type)
        {
            error = "wrong_type";
            return null;
        }

        if (!keys.TryGetValue(header.Kid ?? "", out var key)
            || !key.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
        {
            error = "bad_signature";
            return null;
        }

        var nowSeconds = now.ToUnixTimeSeconds();
        if (claims.Expires + (long)ClockSkew.TotalSeconds < nowSeconds || claims.IssuedAt - (long)ClockSkew.TotalSeconds > nowSeconds
            || claims.Expires - claims.IssuedAt > (long)(claims.Permissions.HasFlag(CallPermissions.Relay) ? RelayLifetime : Lifetime).TotalSeconds)
        {
            error = "expired";
            return null;
        }

        if (!string.Equals(claims.Node, node, StringComparison.Ordinal))
        {
            error = "wrong_node";
            return null;
        }

        return claims;
    }

    private static string Encode(ReadOnlySpan<byte> data) => Base64Url.EncodeToString(data);

    private static byte[] Decode(string text) => Base64Url.DecodeFromChars(text);
}
