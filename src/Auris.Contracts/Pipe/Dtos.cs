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
    string? PairedEndpointId,
    double? Volume,
    bool? Muted);

public sealed record AudioInfo(
    string EndpointId,
    string FriendlyName,
    string? Name,
    AudioFlow Flow,
    AudioStatus Status,
    bool Present,
    IReadOnlyList<string> PairedSerials);

public sealed record PairStateInfo(
    string Serial,
    string EndpointId,
    PairChannelState ChannelState,
    bool IsChangeInProgress,
    double? Volume,
    bool? Muted);

public sealed record SettingInfo(string Key, string Value, string Description, IReadOnlyList<string> AllowedValues, bool RequiresElevation);

public sealed record CommandInfo(string Verb, string Synopsis, bool Privileged);

public sealed record RemovedInfo(string Id);
