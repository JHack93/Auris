using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Audio;
using Auris.Service.Commands;
using Auris.Service.Persistence;
using Auris.Service.Pods;

namespace Auris.Service.Orchestration;

/// <summary>
/// Everything that enters the Orchestrator's single serialized mailbox (docs/service/03-macro-architecture.md §3.1, docs/service/04-concurrency.md §4).
/// Payloads are immutable values or one-way handoffs (a transport, a reply slot) — never shared mutable state (docs/service/04-concurrency.md §4.1).
/// </summary>
public abstract record OrchestratorMessage;

public sealed record PodArrived(string Serial, IPodTransport Transport) : OrchestratorMessage;

public sealed record PodDeparted(string Serial, IPodTransport Transport) : OrchestratorMessage;

public sealed record PodSessionChanged(
    string Serial,
    int SessionId,
    PodSessionState State,
    bool IsLive,
    ushort? ProtocolVersion,
    FirmwareVersion? FirmwareVersion,
    PodBuildType? BuildType,
    string? Detail) : OrchestratorMessage;

/// <summary>
/// A tunables transfer to a Pod ended (docs/root/05-interoperability.md §5.3). <paramref name="Echo"/> is the Pod's whole adopted
/// table when it answered, with <paramref name="Status"/> its verdict on the set; null when it did not, and
/// <paramref name="Detail"/> says why.
/// </summary>
public sealed record PodTunablesTransferred(string Serial, int SessionId, BulkStatus? Status, TunablesEcho? Echo, string? Detail)
    : OrchestratorMessage;

/// <summary>A Pod answered <c>EnterLoader</c> (docs/service/23-pod-firmware-update.md §23.1): its update state starts here.</summary>
public sealed record PodLoaderAcknowledged(string Serial, int SessionId) : OrchestratorMessage;

/// <summary>A Pod sent <c>ReconnectRequest</c> (docs/service/16-pod-protocol.md §16.5): it concluded Service was gone and asks for a fresh session.</summary>
public sealed record PodReconnectRequested(string Serial, int SessionId) : OrchestratorMessage;

/// <summary>A boot ROM loader appeared (docs/service/23-pod-firmware-update.md §23.2). <paramref name="Composite"/>: entered by the button, its drive still on.</summary>
public sealed record LoaderArrived(string Serial, string Path, bool Composite) : OrchestratorMessage;

public sealed record LoaderDeparted(string Path) : OrchestratorMessage;

/// <summary>A firmware update moved; posted by the update's own task, applied and announced on the Orchestrator's thread.</summary>
public sealed record FirmwareUpdateReported(FirmwareUpdateInfo Info) : OrchestratorMessage;

/// <summary>A Pod-setup detection window's timeout fired (docs/root/05-interoperability.md §5.8); stale when <paramref name="Window"/> was since reopened.</summary>
public sealed record PodDetectionTimedOut(int Window) : OrchestratorMessage;

/// <summary>A loader was read off the Orchestrator's thread (<see cref="LoaderInspector"/>): what it holds, for a known Pod and for Pod setup alike.</summary>
public sealed record LoaderInspected(string Serial, string Path, LoaderReport Report) : OrchestratorMessage;

/// <summary>A pipe connection went away, closed or killed: whatever it held for itself — a Pod-setup session — is released.</summary>
public sealed record PipeClientDisconnected(Guid ClientId) : OrchestratorMessage;

public sealed record AudioEndpointArrived(AudioEndpointInfo Endpoint) : OrchestratorMessage;

public sealed record AudioEndpointDeparted(string EndpointId) : OrchestratorMessage;

/// <summary>
/// An AurisPair's loop reporting itself. <paramref name="Audio"/> is cached on the Pod entry for queries; the full
/// <paramref name="State"/> snapshot is what becomes a <c>pair-changed</c> event (docs/service/21-pipe-surface-audit.md §21), so a client no longer has to
/// ask <c>pair-status</c> on a timer to notice the channel suspending or a bracket opening.
/// </summary>
public sealed record PairStateReported(string Serial, AudioState? Audio, PairStateInfo State) : OrchestratorMessage;

/// <summary>A discovery source changed state (docs/service/21-pipe-surface-audit.md §21); becomes a <c>source-health-changed</c> event.</summary>
public sealed record SourceHealthChanged(DiscoverySourceInfo Source) : OrchestratorMessage;

/// <summary>The refused-devices list changed (docs/service/21-pipe-surface-audit.md §21); becomes a <c>rejected-changed</c> event carrying the whole list.</summary>
public sealed record RejectedDevicesChanged(IReadOnlyList<RejectedDeviceInfo> Devices) : OrchestratorMessage;

public sealed record CommandReceived(ParsedCommand Command, ICommandCaller Caller, TaskCompletionSource<CommandResult> Reply)
    : OrchestratorMessage;

public sealed record BootstrapInputsReady(PersistedState State) : OrchestratorMessage;

/// <summary>
/// A trace subscription changed, so every pair may need re-telling (docs/service/20-trace-stream.md §20.4). Routed through the mailbox rather than
/// applied where the subscription changed, because the pairs are the Orchestrator's to reach.
/// </summary>
public sealed record TraceLevelsChanged : OrchestratorMessage;

#if AURIS_DEV_TOOLS
/// <summary>
/// docs/service/21-pipe-surface-audit.md §21 <c>drop-pod</c>: detach a live Pod as though it had departed. Carries the reply slot rather than being answered
/// by the router, because the detach itself belongs to the Orchestrator (docs/service/03-macro-architecture.md §3.1) — the same hand-off ForwardToPair uses.
/// </summary>
public sealed record PodDropRequested(string Serial, TaskCompletionSource<CommandResult> Reply) : OrchestratorMessage;

/// <summary>docs/service/21-pipe-surface-audit.md §21 <c>reload-state</c>: re-read state.json and reconcile as bootstrap does.</summary>
public sealed record StateReloadRequested(TaskCompletionSource<CommandResult> Reply) : OrchestratorMessage;
#endif

public sealed record ShutdownRequested(TaskCompletionSource Completion) : OrchestratorMessage;

/// <summary>Write side of the Orchestrator mailbox, injectable without depending on the Orchestrator itself.</summary>
public interface IOrchestratorInbox
{
    /// <summary>Returns false once the Orchestrator has shut down.</summary>
    bool Post(OrchestratorMessage message);
}
