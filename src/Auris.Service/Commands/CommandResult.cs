using Auris.Contracts.Pipe;

namespace Auris.Service.Commands;

public sealed record CommandResult(CommandStatus Status, string? Message = null, object? Data = null)
{
    public bool IsOk => Status == CommandStatus.Ok;

    public static CommandResult Ok(object? data = null, string? message = null) => new(CommandStatus.Ok, message, data);

    public static CommandResult Error(CommandStatus status, string message) => new(status, message);
}

/// <summary>Who issued a command. Elevation is checked per invocation, never cached per connection (src/Auris.Service/CLAUDE.md §4, §10.2).</summary>
public interface ICommandCaller
{
    string Description { get; }

    bool IsElevated();
}

/// <summary>Entry point used by UI Pipe Sessions to hand a parsed command to the Orchestrator's mailbox.</summary>
public interface ICommandDispatcher
{
    Task<CommandResult> DispatchAsync(ParsedCommand command, ICommandCaller caller, CancellationToken cancellationToken);
}
