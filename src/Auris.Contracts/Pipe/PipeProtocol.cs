using System.Text.Json;
using System.Text.Json.Serialization;

namespace Auris.Contracts.Pipe;

/// <summary>
/// Shape of the single Auris Service named pipe (docs/root/05-interoperability.md §5.2, docs/service/05-command-surface.md §5).
/// Newline-delimited; in JSON mode every line is one envelope discriminated by <c>type</c>.
/// </summary>
public static class PipeProtocol
{
    public const string DefaultPipeName = "Auris.Service";

    /// <summary>
    /// The pipe a Development-environment Service listens on (<c>appsettings.Development.json</c>) — distinct from
    /// <see cref="DefaultPipeName"/> so a Service and Nexus under development run beside an installed release instead
    /// of colliding with it (docs/service/07-startup.md §7, docs/nexus/03-lifecycle.md §3.6). A Debug Nexus connects
    /// here by default. Defined once, here, so the two sides cannot drift apart.
    /// </summary>
    public const string DevelopmentPipeName = "Auris.Service.Dev";

    /// <summary>Upper bound for a single inbound line, in bytes (docs/service/10-security.md §10.4).</summary>
    public const int MaxLineBytes = 8192;

    public static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}

public static class PipeMessageTypes
{
    public const string Request = "request";
    public const string Response = "response";
    public const string Event = "event";
}

public enum PipeOutputMode
{
    Text,
    Json,
}

public enum CommandStatus
{
    Ok,
    InvalidArguments,
    UnknownCommand,
    NotFound,
    Conflict,
    Unauthorized,
    Initializing,
    ShuttingDown,
    Failed,
}

/// <summary>JSON-mode request. <see cref="Command"/> uses the same verb-first syntax as text mode.</summary>
public sealed record PipeRequest(string? Id, string Command)
{
    [JsonPropertyOrder(-1)]
    public string Type => PipeMessageTypes.Request;
}

public sealed record PipeResponse(string? Id, CommandStatus Status, string? Message, object? Data)
{
    [JsonPropertyOrder(-1)]
    public string Type => PipeMessageTypes.Response;
}

public sealed record PipeEvent(string Event, object? Data)
{
    [JsonPropertyOrder(-1)]
    public string Type => PipeMessageTypes.Event;
}

public static class PipeEventNames
{
    public const string ServiceStatusChanged = "service-status-changed";
    public const string ServiceStopping = "service-stopping";
    public const string PodChanged = "pod-changed";
    public const string PodRemoved = "pod-removed";

    /// <summary>
    /// One AurisPair's live state changed (docs/service/21-pipe-surface-audit.md §21). Pair state used to be readable only by
    /// asking for it, which made a client poll for the one thing root CLAUDE.md §4.1 forbids polling for.
    /// </summary>
    public const string PairChanged = "pair-changed";
    public const string AudioChanged = "audio-changed";
    public const string AudioRemoved = "audio-removed";
    public const string SettingChanged = "setting-changed";

    /// <summary>
    /// One discovery source changed state — started, failed to start, died, or was restarted (src/Auris.Service/CLAUDE.md
    /// §21). Carries the source's <see cref="DiscoverySourceInfo"/>, the same shape <c>health</c> lists.
    /// </summary>
    public const string SourceHealthChanged = "source-health-changed";

    /// <summary>
    /// The refused USB devices changed — one was refused, refused again, or opened after all
    /// (docs/service/21-pipe-surface-audit.md §21). Carries the whole list, the same shape <c>list-rejected</c> answers.
    /// </summary>
    public const string RejectedChanged = "rejected-changed";

    /// <summary>
    /// A Pod firmware update moved (docs/service/23-pod-firmware-update.md §23): a phase change, or progress while writing and
    /// verifying. Carries a <see cref="FirmwareUpdateInfo"/>; the last one of an update is Done, Failed or Cancelled.
    /// </summary>
    public const string FirmwareUpdateChanged = "firmware-update-changed";

    /// <summary>
    /// The Pod-setup session moved (docs/root/05-interoperability.md §5.8): a state change, or a candidate came, went or
    /// changed. Carries a full <see cref="PodDetectionInfo"/> snapshot, sent only to the connection holding the session; the last one
    /// is Ended.
    /// </summary>
    public const string PodDetectionChanged = "pod-detection-changed";

    /// <summary>
    /// The connection was refused and is about to be closed (docs/service/10-security.md §10.1). The one line Service
    /// writes to a rejected client, before any <c>mode</c> was negotiated, so it is always JSON. Carries a
    /// <see cref="ConnectionRejectedInfo"/>.
    /// </summary>
    public const string ConnectionRejected = "connection-rejected";

    /// <summary>
    /// One frame or decision an AurisPair handled (docs/service/20-trace-stream.md §20). Dev builds only, and only to a
    /// session that asked for level <c>frames</c>.
    /// </summary>
    public const string TraceFrame = "trace-frame";

    /// <summary>
    /// One semantic occurrence — a whole change bracket collapsed into what the user did (docs/service/20-trace-stream.md §20.2). A distinct name from
    /// <see cref="TraceFrame"/> on purpose: a viewer must never mistake a retrospective summary for a later event.
    /// </summary>
    public const string TraceSummary = "trace-summary";

    /// <summary>
    /// Trace lines this session could not be handed because its outbound queue was full (docs/service/20-trace-stream.md §20.6). Delivered before the
    /// next trace line that fits, so a gap is visible rather than silent.
    /// </summary>
    public const string TraceDropped = "trace-dropped";
}
