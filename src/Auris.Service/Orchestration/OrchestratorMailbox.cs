using System.Threading.Channels;
using Auris.Contracts.Pipe;
using Auris.Service.Commands;

namespace Auris.Service.Orchestration;

/// <summary>
/// The Orchestrator's mailbox, split from the Orchestrator so producers (watchers, PodLinks, pairs, pipe sessions)
/// depend only on the write side and DI has no cycle.
/// </summary>
public sealed class OrchestratorMailbox : IOrchestratorInbox, ICommandDispatcher
{
    private readonly Channel<OrchestratorMessage> _channel =
        Channel.CreateUnbounded<OrchestratorMessage>(new UnboundedChannelOptions { SingleReader = true });

    public ChannelReader<OrchestratorMessage> Reader => _channel.Reader;

    public bool Post(OrchestratorMessage message) => _channel.Writer.TryWrite(message);

    public Task<CommandResult> DispatchAsync(ParsedCommand command, ICommandCaller caller, CancellationToken cancellationToken)
    {
        var reply = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Post(new CommandReceived(command, caller, reply)))
        {
            reply.TrySetResult(CommandResult.Error(CommandStatus.ShuttingDown, "Auris Service is shutting down."));
        }

        return reply.Task.WaitAsync(cancellationToken);
    }

    public void Complete() => _channel.Writer.TryComplete();
}

/// <summary>Rendezvous for the independent bootstrap reads (docs/service/07-startup.md §7 step 1) and the resulting ready signal.</summary>
public sealed class BootstrapCoordinator
{
    private readonly TaskCompletionSource _podDiscovery = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _audioDiscovery = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task DiscoveryEnumerated => Task.WhenAll(_podDiscovery.Task, _audioDiscovery.Task);

    /// <summary>Completes when the Orchestrator has reconciled and entered steady state.</summary>
    public Task Ready => _ready.Task;

    public void MarkPodDiscoveryEnumerated() => _podDiscovery.TrySetResult();

    public void MarkAudioDiscoveryEnumerated() => _audioDiscovery.TrySetResult();

    public void MarkReady() => _ready.TrySetResult();
}
