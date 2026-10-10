namespace Auris.Nexus.State;

/// <summary>Where a running operation stands: what it is doing, and how far along when that is known.</summary>
public sealed record OperationProgress(NotificationText Label, int? Percent = null);

/// <summary>
/// The live channel between a notification and the process it is about (docs/nexus/05-screens.md §5.9). The notification
/// holds it, never a copy of its state: whoever draws the notification reads <see cref="Current"/> and redraws on
/// <see cref="Changed"/>, so the process can report as often as it likes without the notification being raised again.
/// While <see cref="Current"/> is not null the operation is running and is shown in place of the notification's action.
/// </summary>
public interface INotificationOperation
{
    /// <summary>The operation's progress while it runs; null when nothing is running.</summary>
    OperationProgress? Current { get; }

    /// <summary>Raised whenever <see cref="Current"/> changes, from any thread.</summary>
    event Action? Changed;
}
