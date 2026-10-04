using Auris.Contracts.Pipe;

namespace Auris.Service.Commands;

public sealed record CommandResult(CommandStatus Status, string? Message = null, object? Data = null)
{
    public bool IsOk => Status == CommandStatus.Ok;

    public static CommandResult Ok(object? data = null, string? message = null) => new(CommandStatus.Ok, message, data);

    public static CommandResult Error(CommandStatus status, string message) => new(status, message);
}

/// <summary>
/// Who issued a command — for logging and diagnostics only. There is deliberately nothing here to authorize
/// against: no command is gated on the caller's token (docs/service/10-security.md §10.2, docs/service/18-release-variants.md §18.1). What a caller
/// may do is decided by which build they are talking to, and the pipe's own DACL decides whether they may talk
/// to it at all (docs/service/10-security.md §10.1).
/// </summary>
public interface ICommandCaller
{
    string Description { get; }

    /// <summary>
    /// Identifies the connection a command arrived on. Not an authorization token — nothing is decided from it (docs/service/10-security.md §10.2)
    /// — but a session-scoped command such as <c>trace</c> (docs/service/20-trace-stream.md §20.4) has to know which session it is subscribing.
    /// </summary>
    Guid Id { get; }
}

/// <summary>Entry point used by UI Pipe Sessions to hand a parsed command to the Orchestrator's mailbox.</summary>
public interface ICommandDispatcher
{
    Task<CommandResult> DispatchAsync(ParsedCommand command, ICommandCaller caller, CancellationToken cancellationToken);
}
