using Auris.Contracts.Protocol;

namespace Auris.Contracts.Pipe;

// Immutable query results / event payloads (docs/service/04-concurrency.md §4.1).

public enum ServicePhase
{
    Initializing,
    Ready,
    ShuttingDown,
}

/// <summary>
/// Pod states as surfaced to clients — the canonical names of docs/service/06-entity-lifecycle.md §6.2. "Removed" has no value
/// here: an explicitly forgotten Pod is announced with a <c>pod-removed</c> event and simply stops being listed.
/// </summary>
public enum PodStatus
{
    Handshaking,
    Orphaned,
    Incompatible,
    Paired,
    PairedAudioUnavailable,
    Warning,
    Disconnected,

    /// <summary>
    /// A firmware update is waiting for the user to put the Pod into its USB loader by hand — BOOT + RESET, or BOOT
    /// held while replugging (docs/service/23-pod-firmware-update.md §23.4). The Pod may have left USB; that is expected, not a
    /// disconnect.
    /// </summary>
    WaitingForLoader,

    /// <summary>A firmware update is running: the Pod is in its loader or restarting, and not an Auris device (docs/service/23-pod-firmware-update.md §23.6).</summary>
    Updating,

    /// <summary>A known Pod is in its USB loader with no update running — a failed update, or the button pressed (docs/service/23-pod-firmware-update.md §23.4).</summary>
    InLoader,
}

/// <summary>Where a firmware update is (docs/service/23-pod-firmware-update.md §23.1); carried by <c>firmware-update-changed</c>.</summary>
public enum FirmwareUpdatePhase
{
    /// <summary>Waiting for the user to put the Pod into its loader (BOOT + RESET).</summary>
    WaitingForLoader,

    /// <summary>The Pod was asked to enter its loader and is showing its updating screen.</summary>
    EnteringLoader,

    /// <summary>
    /// Pod setup only: erasing the whole flash before the install (docs/root/05-interoperability.md §5.8);
    /// <see cref="FirmwareUpdateInfo.Percent"/> moves.
    /// </summary>
    Erasing,

    /// <summary>Writing the image into the Pod's flash; <see cref="FirmwareUpdateInfo.Percent"/> moves.</summary>
    Writing,

    /// <summary>Reading the image back to check it.</summary>
    Verifying,

    /// <summary>The Pod is restarting into the new firmware, which must start and answer.</summary>
    Restarting,

    /// <summary>The new firmware answered with the version that was asked for.</summary>
    Done,

    /// <summary>The update stopped; <see cref="FirmwareUpdateInfo.Error"/> says why.</summary>
    Failed,

    /// <summary>Cancelled while waiting for the loader; nothing on the Pod changed.</summary>
    Cancelled,
}

/// <summary>
/// One firmware update's state. <c>Percent</c> covers erasing, writing and verifying (0–100), null in the other phases;
/// <c>Error</c> is prose for a human, set only when <c>Phase</c> is <see cref="FirmwareUpdatePhase.Failed"/>.
/// </summary>
public sealed record FirmwareUpdateInfo(
    string Serial,
    FirmwareUpdatePhase Phase,
    string Version,
    int? Percent,
    string? Error);

/// <summary>
/// Where a Pod-setup session is (docs/root/05-interoperability.md §5.8). Every state but <see cref="Ended"/> means the
/// session — the lock that lets one pipe connection at a time set up a Pod — is held; detection is only the window in
/// which arriving loaders become candidates.
/// </summary>
public enum PodDetectionState
{
    /// <summary>Loaders that arrive are checked and listed.</summary>
    Detecting,

    /// <summary>The detection window closed: no new candidates, departures still remove them, the session stays held.</summary>
    TimedOut,

    /// <summary>A setup is running on a picked candidate; progress arrives through <c>firmware-update-changed</c>. Its end ends the session.</summary>
    SettingUp,

    /// <summary>The session is over and its lock released: the owner stopped it, its connection dropped, or its setup ended.</summary>
    Ended,
}

/// <summary>
/// A board found in its USB loader during detection. <c>FlashSizeBytes</c> is null when the board could not be read —
/// typically <c>InUse</c>, held by another program. No chip ID: the loader's serial is the chip's unique ID already.
/// <c>IsAurisPod</c>: its flash holds an Auris image, whether or not this PC has seen it — not that its serial is saved
/// (docs/root/05-interoperability.md §5.8); <c>FirmwareVersion</c> is that image's, when it declares one, and <c>BuildType</c> its build
/// (Release when it declares none), null when the board holds no Auris image.
/// </summary>
public sealed record PodCandidate(
    string Serial,
    long? FlashSizeBytes,
    bool IsAurisPod,
    string? FirmwareVersion,
    bool InUse,
    PodBuildType? BuildType = null);

/// <summary>A whole Pod-setup session snapshot; carried by <c>pod-detection-changed</c>.</summary>
public sealed record PodDetectionInfo(
    PodDetectionState State,
    IReadOnlyList<PodCandidate> Candidates);

/// <summary>Audio endpoint states as surfaced to clients (docs/service/06-entity-lifecycle.md §6.3).</summary>
public enum AudioStatus
{
    /// <summary>Present, with no live subscription: unpaired, or paired to a Pod that is not currently live.</summary>
    Idle,

    /// <summary>Present, paired, and the paired Pod is live.</summary>
    Active,

    /// <summary>Absent, but kept because a Pod is paired to it (docs/service/06-entity-lifecycle.md §6.1).</summary>
    Disconnected,
}

/// <summary>State of the channel an AurisPair owns between its two links (docs/service/06-entity-lifecycle.md §6.6).</summary>
public enum PairChannelState
{
    Suspended,
    Operational,
}

public enum AudioFlow
{
    Render,
    Capture,
}

public sealed record ServiceStatusInfo(
    ServicePhase Phase,
    string ServiceVersion,
    ushort ProtocolVersion,
    int PodCount,
    int AudioCount,
    int PairCount);

/// <summary>
/// One Pod. <c>StatusDetail</c> is the reason behind a <see cref="PodStatus"/> that has one — why a handshake was
/// rejected, what arrived malformed, what deadline expired — and is null for the states that need no explanation
/// (docs/service/21-pipe-surface-audit.md §21). It is prose for a human, not something to branch on. <c>BuildType</c>: the build of
/// the firmware last seen on it, null until seen this run; Nexus reads null as Release (docs/root/05-interoperability.md §5.7).
/// </summary>
public sealed record PodInfo(
    string Serial,
    string? Name,
    PodStatus Status,
    bool Connected,
    ushort? ProtocolVersion,
    string? FirmwareVersion,
    string? PairedAudioId,
    double? Volume,
    bool? Muted,
    string? StatusDetail,
    PodBuildType? BuildType = null);

/// <summary>
/// One audio entity. <c>Id</c> is the Service-generated identity that survives reconnects and renames
/// (docs/service/17-audio-endpoint-identity.md §17); <c>EndpointId</c> is the raw Core Audio endpoint it currently resolves to, only while
/// present. Names, for display: <c>FriendlyName</c> is Windows' composed name, <c>EndpointName</c> its user-editable half
/// ("Headset G635"), <c>AdapterName</c> the product half, <c>Name</c> a name saved in Auris. The remaining fields are the
/// identity metadata it was last seen with, surfaced for diagnostics.
/// </summary>
public sealed record AudioInfo(
    string Id,
    string? EndpointId,
    string FriendlyName,
    string? EndpointName,
    string? AdapterName,
    string? Name,
    AudioFlow Flow,
    AudioStatus Status,
    bool Present,
    IReadOnlyList<string> PairedSerials,
    string? HardwareInstanceId,
    string? ContainerId,
    string? Slot,
    uint? FormFactor);

/// <summary>
/// One AurisPair's live state (docs/service/06-entity-lifecycle.md §6.6). <c>PodLive</c> and <c>AudioPresent</c> are the two
/// halves behind a suspended channel, reported separately so a client can say *which* side is missing rather than only
/// that the pair is down. <c>SwallowingStaleInput</c> is docs/service/03-macro-architecture.md §3.15: this pair replaced a previous association and is
/// discarding the old one's in-flight frames until the Pod shows a bracket boundary — a state that is otherwise
/// invisible, and in which a Pod that looks connected appears to do nothing.
/// </summary>
public sealed record PairStateInfo(
    string Serial,
    string AudioId,
    PairChannelState ChannelState,
    bool IsChangeInProgress,
    double? Volume,
    bool? Muted,
    bool PodLive,
    bool AudioPresent,
    bool SwallowingStaleInput);

/// <summary>
/// Groups settings for display, shared across every component that has a settings UI (docs/root/05-interoperability.md §5.2) — not a
/// free string, so two independently-authored components can never invent overlapping-but-differently-spelled
/// category names that fail to merge in a UI. Declaration order is the canonical display order everywhere.
/// </summary>
public enum SettingCategory
{
    /// <summary>
    /// How the app itself looks and speaks — theme, language. First, because it is what a user opening Settings
    /// most often came for. Added 2026-09-24; the wire carries names, not numbers, so inserting it first changed no
    /// existing value.
    /// </summary>
    General,

    Logging,

    /// <summary>
    /// Developer settings that belong to no user topic — protocol and architectural values a developer tunes and a
    /// user is never asked about (docs/root/05-interoperability.md §5.2). Either component may return settings under it: Service's
    /// echo-suppression timeout and console-session check, Nexus's connection timings. A developer setting that does
    /// belong to a user topic stays in that topic's category, flagged <see cref="SettingInfo.IsDeveloperTool"/>.
    /// Last in declaration order, so it sorts to the bottom of a settings screen that has one at all.
    /// Replaced the Protocol and Security categories (2026-09-24), each of which only ever held one developer setting.
    /// </summary>
    Developer,
}

/// <summary>
/// Which component owns and persists a setting (docs/root/05-interoperability.md §5.2). Every <see cref="SettingInfo"/> Auris Service
/// returns is <see cref="Service"/>; a client (e.g. Auris Nexus) merging its own local settings into the same list for
/// display tags them <see cref="Nexus"/> so it knows how to apply a change to the right one — never through Service's
/// pipe, which owns and mutates real-world state only (root CLAUDE.md §4.2), not another component's own local preferences.
/// </summary>
public enum SettingOwner
{
    Service,
    Nexus,
}

/// <summary>
/// What part of the ecosystem a developer setting tunes (docs/root/05-interoperability.md §5.2) — the sub-heading it is shown under
/// inside the <see cref="SettingCategory.Developer"/> category. A display fact, like the category itself, and
/// deliberately separate from <see cref="SettingOwner"/>: the owner is who persists a value, the scope is what the
/// value is about (Nexus owns its pipe timings, but they tune the Nexus ↔ Service link). Declaration order is the
/// display order. Added 2026-09-24 (backlog D4); only Developer settings carry one for now.
/// </summary>
public enum SettingScope
{
    /// <summary>Auris Nexus on its own — nothing another component takes part in.</summary>
    Nexus,

    /// <summary>Auris Service on its own: its shutdown budgets, its audio discovery, its diagnostics.</summary>
    Service,

    /// <summary>Auris Pod on its own. Empty until Pod settings travel the Data channel (docs/root/05-interoperability.md §5.3).</summary>
    Pod,

    /// <summary>The Pod ↔ Service link: USB queues and drains, echo suppression.</summary>
    PodService,

    /// <summary>The Nexus ↔ Service link: the pipe, its sessions, and who may connect to it.</summary>
    NexusService,
}

/// <summary>
/// One self-describing setting (docs/service/03-macro-architecture.md §3.8.1) — key, current value, default, description, type
/// and its constraint (allowed values or numeric range), and whether changing it needs a restart. A client builds its
/// settings UI from this instead of hard-coding anything about a specific setting.
///
/// There is no "requires elevation" here. <see cref="IsDeveloperTool"/> is **not an access control** (docs/service/18-release-variants.md §18.1 still
/// holds: a setting only a developer may change is simply absent from the catalog a normal release returns). It is a
/// display fact, added 2026-09-23: a developer setting may sit inside a user-facing category — the log file size beside
/// the log level, both under Logging — and a client styles it as developer information there, which it cannot do
/// without being told. Last and defaulted, so a payload from before it existed reads as <c>false</c>.
///
/// <see cref="RunningValue"/> (added 2026-09-24) belongs to a <see cref="RequiresRestart"/> setting: the owning
/// component reads such a setting once at startup and keeps running on that value until it restarts, so a saved change
/// never takes effect half-way. <see cref="Value"/> is always what is saved; <see cref="RunningValue"/> is what is in
/// use, and is null whenever the two are the same — so a non-null one means "a restart is pending", for every client
/// and across a client being reopened.
///
/// <see cref="Scope"/> (added 2026-09-24) sub-groups the Developer category; null outside it, and on a payload from
/// before it existed.
/// </summary>
public sealed record SettingInfo(
    string Key,
    string Value,
    string Default,
    string Description,
    SettingCategory Category,
    SettingOwner Owner,
    string Type,
    IReadOnlyList<string>? AllowedValues,
    double? Min,
    double? Max,
    bool RequiresRestart,
    bool IsDeveloperTool = false,
    string? RunningValue = null,
    SettingScope? Scope = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsRestartPending => RunningValue is not null;
}

/// <summary>
/// One Pod tunable, for one Pod (docs/service/19-per-pod-overrides.md §19). <c>Value</c> is what is saved — null when nothing is, which is the
/// normal case: the Pod then runs on <c>PodDefault</c>. <c>Min</c>/<c>Max</c>/<c>PodDefault</c> are the contract's
/// (docs/root/05-interoperability.md §5.4). <c>Adopted</c> is what the Pod reported running on in its last echo this session — clamped where the
/// saved value was out of its range — and null when no echo has come. <c>Delivered</c>: the last transfer was answered
/// and nothing was saved since. <c>Group</c> is the firmware group (<c>link</c>, <c>input</c>); <c>Detail</c> says why
/// the last transfer did not deliver.
/// </summary>
public sealed record PodTunableInfo(
    string Serial,
    string Key,
    string? Value,
    string PodDefault,
    string Description,
    double Min,
    double Max,
    bool Delivered,
    string? Adopted = null,
    string? Group = null,
    string? Detail = null);

/// <summary>One option a command declares (docs/service/05-command-surface.md §5), for a client to build validation/forms from.</summary>
public sealed record CommandOptionInfo(string Name, bool Required, string Type, IReadOnlyList<string>? Choices, double? Min, double? Max);

/// <summary>
/// One command a client may send (docs/service/05-command-surface.md §5). Nothing here marks a command as restricted:
/// the catalog a normal release reports is the whole of what it can do (docs/service/18-release-variants.md §18.1).
/// </summary>
public sealed record CommandInfo(string Verb, string Synopsis, IReadOnlyList<CommandOptionInfo> Options);

public sealed record RemovedInfo(string Id);

// ---------------------------------------------------------------- diagnostics (docs/service/21-pipe-surface-audit.md §21)

public enum DiscoverySourceKind
{
    Pod,
    Audio,
}

/// <summary>Why a USB device was seen and not surfaced as a Pod.</summary>
public enum RejectionCategory
{
    /// <summary>The device interface could not be opened at all.</summary>
    OpenFailed,

    /// <summary>
    /// The device is present but another process already holds it open. WinUSB access is exclusive, so this is what a
    /// second Service sees for a Pod the first one owns — typically a development Service beside the installed one
    /// (docs/service/03-macro-architecture.md §3.2). Distinct from <see cref="OpenFailed"/> because it is not a fault of the
    /// device and needs a different action: free it, then re-enumerate.
    /// </summary>
    InUse,

    /// <summary>Opened, but its descriptors say it is not an Auris Pod (VID/PID).</summary>
    NotAPod,

    /// <summary>An Auris Pod with no usable Interrupt IN/OUT pair — nothing to talk over.</summary>
    NoControlChannel,
}

/// <summary>
/// One discovery source and whether it is actually running (docs/service/21-pipe-surface-audit.md §21). A source that fails to
/// start, or dies later, would otherwise be logged and then never mentioned again, so a service with no USB or no Core
/// Audio still reports <c>ready</c>; this is what makes that visible. <paramref name="Error"/> says why when
/// <paramref name="State"/> is not <see cref="DiscoverySourceState.Running"/>; <paramref name="SinceUtc"/> is when the
/// source entered its current state.
/// </summary>
public sealed record DiscoverySourceInfo(
    string Name,
    DiscoverySourceKind Kind,
    DiscoverySourceState State,
    string? Error,
    DateTimeOffset SinceUtc);

public enum DiscoverySourceState
{
    Running,

    /// <summary><c>StartAsync</c> threw; nothing from this source has ever been reported.</summary>
    FailedToStart,

    /// <summary>It started, then stopped reporting on its own. A <c>re-enumerate</c> restarts it.</summary>
    Died,
}

/// <summary>
/// What happened to <c>state.json</c> at load. <c>Quarantined</c> is the one that matters: a corrupt file is moved
/// aside and the service starts empty, which is otherwise indistinguishable from a fresh install (docs/service/03-macro-architecture.md §3.7).
/// </summary>
public sealed record PersistenceInfo(
    string SchemaVersion,
    string? FileSchemaVersion,
    bool StateFileExists,
    bool Quarantined,
    string? QuarantinePath,
    bool HasUnsavedChanges);

public enum ReenumerateOutcome
{
    /// <summary>The source repeated its enumeration; anything it reported was an idempotent upsert.</summary>
    Reenumerated,

    /// <summary>The source had failed to start and has now started — the recovery that otherwise needed a restart.</summary>
    Restarted,

    /// <summary>The source is running but cannot repeat an enumeration on demand.</summary>
    NotSupported,

    Failed,
}

/// <summary>What <c>re-enumerate</c> did to one discovery source (docs/service/21-pipe-surface-audit.md §21).</summary>
public sealed record ReenumerateResultInfo(string Name, DiscoverySourceKind Kind, ReenumerateOutcome Outcome, string? Error);

/// <summary>Service health beyond the phase <see cref="ServiceStatusInfo"/> reports (docs/service/21-pipe-surface-audit.md §21).</summary>
public sealed record HealthInfo(
    IReadOnlyList<DiscoverySourceInfo> Sources,
    bool EventLogSinkRegistered,
    PersistenceInfo Persistence);

/// <summary>
/// A USB device that was looked at and refused (docs/service/21-pipe-surface-audit.md §21). Without this, "I plugged it in and nothing happened" leaves no
/// trace anywhere a client can reach: the device is disposed and the reason goes to the log file only.
/// </summary>
public sealed record RejectedDeviceInfo(
    string Path,
    RejectionCategory Category,
    string Reason,
    DateTimeOffset FirstSeenUtc,
    DateTimeOffset LastSeenUtc,
    int Count);

// ---------------------------------------------------------------- AurisPair trace (docs/service/20-trace-stream.md §20)

/// <summary>
/// How much of an AurisPair's work is streamed (docs/service/20-trace-stream.md §20.2). The axis is granularity, not interestingness:
/// <see cref="Semantic"/> reports what the user did, <see cref="Frames"/> reports what actually crossed the links.
/// </summary>
public enum TraceLevel
{
    Off,

    /// <summary>One event per semantic occurrence: a whole change bracket becomes a single summary.</summary>
    Semantic,

    /// <summary>Every frame as it is handled, plus the summary on bracket close.</summary>
    Frames,
}

/// <summary>Why a change bracket ended — the distinction a bare "volume changed" would hide (docs/service/20-trace-stream.md §20.2).</summary>
public enum BracketOutcome
{
    /// <summary>The Pod closed it with a ChangeEnd, as it should.</summary>
    Completed,

    /// <summary>The sliding change-timeout expired without a ChangeEnd: a Pod that stopped talking mid-gesture.</summary>
    TimedOut,

    /// <summary>Swallowed as residue from a previous pairing (docs/service/03-macro-architecture.md §3.15), or dropped because the pair was not operational.</summary>
    Discarded,
}

public enum TraceOrigin
{
    /// <summary>The Pod's own touch input.</summary>
    Pod,

    /// <summary>Core Audio told us the endpoint changed — the Windows mixer, or another application.</summary>
    Audio,

    /// <summary>A command over this pipe.</summary>
    Command,

    /// <summary>The pair itself: availability, suspension, a forced resync.</summary>
    Pair,
}

/// <summary>
/// One traced frame or decision (docs/service/20-trace-stream.md §20.3). <c>Bracket</c> is the grouping key a viewer opens a provisional group on,
/// and is null for occurrences that are already atomic and will never get a summary. <c>Seq</c> is per pair and
/// monotonic for that pair's lifetime.
/// </summary>
public sealed record TraceFrameInfo(
    string Serial,
    long Seq,
    DateTimeOffset Ts,
    long? Bracket,
    TraceOrigin Origin,
    string Event,
    string? Detail,
    double? Volume,
    bool? Muted);

/// <summary>
/// One semantic occurrence (docs/service/20-trace-stream.md §20.2). Carries the span it covers — <c>FirstTs</c>, <c>LastTs</c>, <c>FrameCount</c> —
/// so it is unmistakably retrospective even when it arrives after frames from another pair, and so a viewer can tell
/// it received fewer frames than the summary counts. <c>Partial</c> means tracing was armed mid-bracket, and the
/// counters missed what had already gone by (docs/service/20-trace-stream.md §20.5).
/// </summary>
public sealed record TraceSummaryInfo(
    string Serial,
    long Seq,
    DateTimeOffset Ts,
    long? Bracket,
    TraceOrigin Origin,
    string Event,
    BracketOutcome Outcome,
    string? Detail,
    double? FromVolume,
    double? ToVolume,
    bool? FromMuted,
    bool? ToMuted,
    DateTimeOffset FirstTs,
    DateTimeOffset LastTs,
    int FrameCount,
    bool Partial);

/// <summary>What a session's <c>trace</c> subscription now covers (docs/service/20-trace-stream.md §20.4).</summary>
public sealed record TraceSubscriptionInfo(string Target, TraceLevel Level, IReadOnlyList<string> TracedPairs);

/// <summary>How many trace lines this session missed because it could not keep up (docs/service/20-trace-stream.md §20.6).</summary>
public sealed record TraceDroppedInfo(int Count);

/// <summary>
/// Which service a client is actually talking to (docs/service/21-pipe-surface-audit.md §21): where its files are, which build variant it is, and which
/// backends are live. A client could not previously tell a simulated backend from real hardware.
/// </summary>
public sealed record EnvironmentInfo(
    string BuildVariant,
    bool DevToolsAvailable,
    bool DebugBridgeCompiledIn,
    bool DebugBridgeEnabled,
    string PipeName,
    string DataDirectory,
    string StateFile,
    string SettingsFile,
    string LogsDirectory,
    bool UsbEnabled,
    bool CoreAudioEnabled,
    bool SimulationEnabled);

/// <summary>Why Service refused a pipe connection (docs/service/10-security.md §10.1).</summary>
public enum ConnectionRejectionReason
{
    /// <summary>The client runs in a session other than the one at this PC's console (Remote Desktop, a switched-away user).</summary>
    NotActiveConsoleSession,

    /// <summary>Service could not tell which session the client runs in.</summary>
    UnknownSession,
}

/// <summary>Carried by <c>connection-rejected</c>: a reason a client can act on, and a sentence for a human at a raw connection.</summary>
public sealed record ConnectionRejectedInfo(ConnectionRejectionReason Reason, string Message);
