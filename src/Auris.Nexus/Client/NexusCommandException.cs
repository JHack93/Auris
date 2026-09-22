using Auris.Contracts.Pipe;

namespace Auris.Nexus.Client;

/// <summary>A command Service answered with anything other than <see cref="CommandStatus.Ok"/>.</summary>
public sealed class NexusCommandException(string command, CommandStatus status, string? message)
    : Exception($"'{command}' failed ({status}): {message ?? "no detail"}")
{
    public string Command { get; } = command;

    public CommandStatus Status { get; } = status;

    public string? ServiceMessage { get; } = message;
}
