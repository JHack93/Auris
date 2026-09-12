namespace Auris.Contracts.Pipe;

// Immutable query results / event payloads (src/Auris.Service/CLAUDE.md §4.1).

public enum ServicePhase
{
    Initializing,
    Ready,
    ShuttingDown,
}

/// <summary>Pod states as surfaced to clients (src/Auris.Service/CLAUDE.md §6.2).</summary>
public enum PodStatus
{
    Disconnected,
    Connecting,
    IncompatibleFirmware,
    Warning,
    Orphan,
    Operational,
    PairedAudioUnavailable,
}

/// <summary>Audio endpoint states as surfaced to clients (src/Auris.Service/CLAUDE.md §6.3).</summary>
public enum AudioStatus
{
    PresentIdle,
    PresentPaired,
    AbsentPaired,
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
    ushort? FirmwareProtocolVersion,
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

public sealed record PairStateInfo(string Serial, string EndpointId, bool Operational, bool GestureActive, double? Volume, bool? Muted);

public sealed record SettingInfo(string Key, string Value, string Description, IReadOnlyList<string> AllowedValues, bool RequiresElevation);

public sealed record CommandInfo(string Verb, string Synopsis, bool Privileged);

public sealed record RemovedInfo(string Id);
