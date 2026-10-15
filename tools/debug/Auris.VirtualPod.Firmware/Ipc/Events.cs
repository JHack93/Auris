using Auris.Contracts.Protocol;

namespace Auris.VirtualPod.Firmware.Ipc;

// src/Auris.Pod/src/ipc/events.h and pod_state.h's enums: the cross-core shapes. Records rather than byte-copied structs,
// since nothing here crosses a real core boundary; the rings and mailboxes keep the same ownership rules.

/// <summary><c>pod_link_state_t</c>.</summary>
public enum PodLinkState : byte
{
    WaitingHandshake = 0,
    Active = 1,
    Rejected = 2,
    ServiceUnavailable = 3,
    Updating = 4,
}

/// <summary><c>pod_sync_state_t</c> (docs/pod/02-usb-transport.md §2.8).</summary>
public enum PodSyncState : byte
{
    Confirmed = 0,
    Pending = 1,
    Unanswered = 2,
}

/// <summary><c>pod_render_state_event_t</c>: the Service-confirmed mirror, Core 0 → Core 1 through the latest-wins mailbox.</summary>
public sealed record RenderState
{
    public ushort Volume { get; init; }
    public bool Muted { get; init; }
    public PodLinkState LinkState { get; init; }
    public StateSyncFlags Flags { get; init; }
    public bool FlagsKnown { get; init; }
    public bool Controllable { get; init; }
    public bool BusSuspended { get; init; }
    public bool TransferBusy { get; init; }

    /// <summary>Only meaningful while <see cref="LinkState"/> is Rejected: Service expects an older protocol, so the PC software is out of date.</summary>
    public bool PcOutdated { get; init; }

    public PodSyncState SyncState { get; init; }
    public uint ConfirmSeq { get; init; }

    /// <summary>Bumped when a mid-bracket sync delivered only the volume (docs/pod/02-usb-transport.md §2.7); not a confirmation.</summary>
    public uint VolumeSeq { get; init; }

    /// <summary>The same for mute.</summary>
    public uint MutedSeq { get; init; }

    public AudioNameFlow AudioFlow { get; init; } = AudioNameFlow.Capture;
    public bool AudioIdentityKnown { get; init; }
    public string AudioAlias { get; init; } = "";
    public string PodName { get; init; } = "";

    /// <summary>What <c>pod_state_mailbox_read</c> yields before the first publish: zeroed.</summary>
    public static readonly RenderState Zero = new() { AudioFlow = 0 };
}

/// <summary><c>control_link.c</c>'s <c>resync_phase_t</c>.</summary>
public enum ResyncPhase : byte
{
    Idle = 0,
    WaitResync = 1,
    WaitAnswer = 2,
}

/// <summary>
/// <c>pod_diag_event_t</c>: Core 0's telemetry for the dev-tools page, published only when something moved, only by a dev
/// build, and only while recording.
/// </summary>
public sealed record DiagState
{
    public uint RxCount { get; init; }
    public long LastRxMs { get; init; }
    public uint TxDropped { get; init; }
    public uint TxDroppedSession { get; init; }
    public uint TxStallMs { get; init; }
    public int IntentUsed { get; init; }
    public int InjectUsed { get; init; }
    public int RingCapacity { get; init; }
    public int IntentPeak { get; init; }
    public int InjectPeak { get; init; }
    public int RingDropped { get; init; }

    // GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8): intents Core 0 took and threw away, by
    // reason, and the ChangeStarts it handed to the link.
    public int ChangesSent { get; init; }
    public int DiscardedLink { get; init; }
    public int DiscardedSuspended { get; init; }
    public int DiscardedTransfer { get; init; }
    public int DiscardedUnanswered { get; init; }
    public int DiscardedSwallowed { get; init; }

    public ControlMessageId? LastRxId { get; init; }
    public int TxPending { get; init; }
    public bool BracketOpen { get; init; }
    public ResyncPhase ResyncPhase { get; init; }
}

public enum InjectKind : byte
{
    Volume = 0,
    Mute = 1,
}

/// <summary><c>pod_inject_event_t</c>, Core 0 → Core 1.</summary>
public readonly record struct InjectEvent(InjectKind Kind, ushort Value);

/// <summary><c>pod_bracket_kind_t</c>: what a bracket edits, carried as <see cref="IntentKind.ChangeStart"/>'s value; never on the wire.</summary>
public enum BracketKind : ushort
{
    /// <summary>Treated as editing both: every value of a mid-bracket sync is dropped.</summary>
    Unknown = 0,
    Volume = 1,
    Mute = 2,
}

/// <summary><c>pod_intent_kind_t</c>.</summary>
public enum IntentKind : byte
{
    ChangeStart = 0,
    VolumeDelta = 1,
    MuteDelta = 2,
    ChangeEnd = 3,
    ResyncRequest = 4,
    LoaderReady = 5,
    /// <summary>A tap on the no-service view; Core 0 decides whether it asks for a fresh session (docs/pod/02-usb-transport.md §2.7).</summary>
    ReconnectRequest = 6,
}

/// <summary><c>pod_intent_event_t</c>, Core 1 → Core 0.</summary>
public readonly record struct IntentEvent(IntentKind Kind, ushort Value = 0);
