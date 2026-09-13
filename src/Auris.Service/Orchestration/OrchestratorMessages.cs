using Auris.Contracts.Protocol;
using Auris.Service.Audio;
using Auris.Service.Commands;
using Auris.Service.Persistence;
using Auris.Service.Pods;

namespace Auris.Service.Orchestration;

/// <summary>
/// Everything that enters the Orchestrator's single serialized mailbox (src/Auris.Service/CLAUDE.md §3.1, §4).
/// Payloads are immutable values or one-way handoffs (a transport, a reply slot) — never shared mutable state (§4.1).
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
    string? Detail) : OrchestratorMessage;

public sealed record AudioEndpointArrived(AudioEndpointInfo Endpoint) : OrchestratorMessage;

public sealed record AudioEndpointDeparted(string EndpointId) : OrchestratorMessage;

public sealed record PairStateReported(string Serial, bool Operational, AudioState? Audio) : OrchestratorMessage;

public sealed record CommandReceived(ParsedCommand Command, ICommandCaller Caller, TaskCompletionSource<CommandResult> Reply)
    : OrchestratorMessage;

public sealed record BootstrapInputsReady(PersistedState State) : OrchestratorMessage;

public sealed record ShutdownRequested(TaskCompletionSource Completion) : OrchestratorMessage;

/// <summary>Write side of the Orchestrator mailbox, injectable without depending on the Orchestrator itself.</summary>
public interface IOrchestratorInbox
{
    /// <summary>Returns false once the Orchestrator has shut down.</summary>
    bool Post(OrchestratorMessage message);
}
