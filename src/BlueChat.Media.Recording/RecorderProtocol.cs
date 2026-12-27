using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlueChat.Media.Recording;

/// <summary>
/// The API ↔ recorder contract (docs/00 D43), JSON version 1 over Valkey, like the node's control channel (D38).
/// API → recorder on <c>bc:recorder:control:{recorderId}</c>: start (where to connect, with a Record ticket) or stop.
/// Recorder → API on <c>bc:recorder:events</c>: ready (the files are in the bucket, with the manifest) or failed.
/// Recorders announce themselves like media nodes: <c>bc:recorders</c> (set) and <c>bc:recorder:{id}</c> (15 s).
/// </summary>
public static class RecorderProtocol
{
    public const int Version = 1;
    public const string Registry = "bc:recorders";
    public const string EventsChannel = "bc:recorder:events";

    /// <summary>What the recorders said and the API has not dealt with yet (recording id → event): a word said while the API restarts is not lost.</summary>
    public const string Reports = "bc:recorder:reports";

    public static string KeyFor(string recorderId) => "bc:recorder:" + recorderId;

    public static string ControlChannelFor(string recorderId) => "bc:recorder:control:" + recorderId;

    /// <summary>Where a finished recording's files go: one folder per recording, under its tenant.</summary>
    /// <summary>The recorder's request to the node for a key frame of a camera or screen (docs/00 D45).</summary>
    public static string KeyFrameRequest(string kind, string participant) =>
        JsonSerializer.Serialize(new { v = 1, type = "keyframe", kind, participant });

    public static string ObjectKey(Guid tenantId, Guid recordingId, string file) => $"{tenantId:N}/{recordingId:N}/{file}";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };
}

/// <summary>A recorder's liveness record (what it writes every 5 s). <paramref name="Ids"/>: the recordings it is making or storing, so one
/// that no recorder has any more is not waited for (BUG-233).</summary>
public sealed record RecorderInfo(string Id, int Recordings, int Capacity, DateTimeOffset ReportedAt, IReadOnlyList<Guid>? Ids = null);

public enum RecorderAction
{
    Start,
    Stop,
}

/// <summary>API → recorder. Start carries the node's recorder socket and a Record ticket for it (2-minute lifetime).</summary>
/// <summary><paramref name="PartSeconds"/>: more than 0 keeps a town hall for its audience to rewind (T-1020), in parts of this length, until it ends.</summary>
/// <summary><paramref name="AudioOnly"/>: "Choose what to record" set to audio only (T-885): the recorder keeps the audio and drops video.</summary>
public sealed record RecorderCommand(int V, RecorderAction Action, Guid RecordingId, Guid TenantId, Guid CallId, string? Url = null, string? Ticket = null,
    bool AudioOnly = false, int PartSeconds = 0);

/// <summary>One part of what is kept for rewinding: its files are under <c>part-{Number}/</c>, and it begins <paramref name="StartMs"/> into what is kept.</summary>
public sealed record RewindPart(int Number, long StartMs, long DurationMs);

/// <summary>What can be rewound to now (T-1020): the parts stored so far, in order.</summary>
public sealed record RewindIndex(int Version, DateTimeOffset StartedAt, IReadOnlyList<RewindPart> Parts)
{
    public const string File = "index.json";
}

public enum RecordingOutcome
{
    Ready,
    Failed,
}

/// <summary>Recorder → API: the recording is in the bucket (with its manifest), or it could not be made. <paramref name="Continues"/>: it ended
/// while the call went on (its length limit, T-662; a broken connection or a recorder that is restarting, BUG-232), so a new recording
/// takes over.</summary>
public sealed record RecorderEvent(int V, RecordingOutcome Outcome, Guid RecordingId, Guid TenantId, long DurationMs = 0, string? Manifest = null,
    string? Error = null, bool Continues = false);

/// <summary>
/// How long one recording runs (T-662; Microsoft Learn "Meetings and events feature comparison", updated 2026-09-17, read 2026-12-15:
/// recording maximum length "Four hours or 1.5 GB. When this limit is reached, the recording ends and automatically restarts").
/// </summary>
public sealed record RecordingLimits(TimeSpan MaxLength, long MaxBytes)
{
    public static readonly RecordingLimits Default = new(TimeSpan.FromHours(4), 1_500_000_000);
}
