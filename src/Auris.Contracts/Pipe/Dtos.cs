namespace Auris.Contracts.Pipe;

// Immutable query results / event payloads (src/Auris.Service/CLAUDE.md §4.1).

public enum ServicePhase
{
    Initializing,
    Ready,
    ShuttingDown,
}

/// <summary>
/// Pod states as surfaced to clients — the canonical names of src/Auris.Service/CLAUDE.md §6.2. "Removed" has no value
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
}

/// <summary>Audio endpoint states as surfaced to clients (src/Auris.Service/CLAUDE.md §6.3).</summary>
public enum AudioStatus
{
    /// <summary>Present, with no live subscription: unpaired, or paired to a Pod that is not currently live.</summary>
    Idle,

    /// <summary>Present, paired, and the paired Pod is live.</summary>
    Active,

    /// <summary>Absent, but kept because a Pod is paired to it (§6.1).</summary>
    Disconnected,
}

/// <summary>State of the channel an AurisPair owns between its two links (src/Auris.Service/CLAUDE.md §6.6).</summary>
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

public sealed record PodInfo(
    string Serial,
    string? Name,
    PodStatus Status,
    bool Connected,
    ushort? ProtocolVersion,
    string? FirmwareVersion,
    string? PairedAudioId,
    double? Volume,
    bool? Muted);

/// <summary>
/// One audio entity. <c>Id</c> is the Service-generated identity that survives reconnects and renames
/// (src/Auris.Service/CLAUDE.md §17); <c>EndpointId</c> is the raw Core Audio endpoint it currently resolves to, only while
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

public sealed record PairStateInfo(
    string Serial,
    string AudioId,
    PairChannelState ChannelState,
    bool IsChangeInProgress,
    double? Volume,
    bool? Muted);

/// <summary>
/// Groups settings for display, shared across every component that has a settings UI (root CLAUDE.md §5.2) — not a
/// free string, so two independently-authored components can never invent overlapping-but-differently-spelled
/// category names that fail to merge in a UI. Declaration order is the canonical display order everywhere.
/// </summary>
public enum SettingCategory
{
    Logging,
    Protocol,
    Security,
}

/// <summary>
/// Which component owns and persists a setting (root CLAUDE.md §5.2). Every <see cref="SettingInfo"/> Auris Service
/// returns is <see cref="Service"/>; a client (e.g. Auris Nexus) merging its own local settings into the same list for
/// display tags them <see cref="Nexus"/> so it knows how to apply a change to the right one — never through Service's
/// pipe, which owns and mutates real-world state only (root §4.2), not another component's own local preferences.
/// </summary>
public enum SettingOwner
{
    Service,
    Nexus,
}

/// <summary>
/// One self-describing setting (src/Auris.Service/CLAUDE.md §3.8.1) — key, current value, default, description, type
/// and its constraint (allowed values or numeric range), and whether changing it needs a restart. A client builds its
/// settings UI from this instead of hard-coding anything about a specific setting.
///
/// There is no "requires elevation" here, and deliberately no "is a developer setting" either (§18.1): a setting only
/// a developer may change is simply absent from the catalog a normal release returns, so a flag saying so would be
/// true of everything a client ever saw it on.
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
    bool RequiresRestart);

/// <summary>
/// One overridable Pod timing value, for one Pod (src/Auris.Service/CLAUDE.md §19). <c>Value</c> is null when nothing
/// has been saved for this Pod, which is the normal case: the Pod then runs on <c>PodDefault</c>, its own compiled-in
/// figure, and Service sends it nothing at all (§18.2). <c>Delivered</c> says whether what is saved has actually
/// reached the Pod — false wherever the Bulk data channel that would carry it is still unimplemented.
/// </summary>
public sealed record PodTunableInfo(
    string Serial,
    string Key,
    string? Value,
    string PodDefault,
    string Description,
    double Min,
    double Max,
    bool Delivered);

/// <summary>One option a command declares (src/Auris.Service/CLAUDE.md §5), for a client to build validation/forms from.</summary>
public sealed record CommandOptionInfo(string Name, bool Required, string Type, IReadOnlyList<string>? Choices, double? Min, double? Max);

/// <summary>
/// One command a client may send (src/Auris.Service/CLAUDE.md §5). Nothing here marks a command as restricted:
/// the catalog a normal release reports is the whole of what it can do (§18.1).
/// </summary>
public sealed record CommandInfo(string Verb, string Synopsis, IReadOnlyList<CommandOptionInfo> Options);

public sealed record RemovedInfo(string Id);
