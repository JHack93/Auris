using System.Collections.Concurrent;
using Auris.Contracts.Pipe;
using Auris.Nexus.Components;
using Auris.Nexus.State;

namespace Auris.Nexus.Firmware;

/// <summary>
/// Each Pod's firmware update as it runs (docs/nexus/11-updates.md §11), one <see cref="INotificationOperation"/> per Pod:
/// the Firmware tab draws it, and the "Firmware X is available" notification carries it, so both show the same progress
/// from the same place. Nexus's own part comes from <see cref="FirmwareUpdateCoordinator"/>, Service's from its pushes.
/// </summary>
public sealed class FirmwareProgress : IDisposable
{
    private readonly NexusState _state;
    private readonly FirmwareUpdateCoordinator _coordinator;
    private readonly ConcurrentDictionary<string, PodOperation> _operations = new(StringComparer.OrdinalIgnoreCase);

    public FirmwareProgress(NexusState state, FirmwareUpdateCoordinator coordinator)
    {
        _state = state;
        _coordinator = coordinator;
        _state.Changed += Refresh;
        _coordinator.Changed += Refresh;
    }

    /// <summary>The operation of the Pod with this serial: always the same object, running or not.</summary>
    public INotificationOperation For(string serial) => _operations.GetOrAdd(serial, s =>
    {
        var operation = new PodOperation();
        operation.Set(Compute(s));
        return operation;
    });

    private void Refresh()
    {
        foreach (var (serial, operation) in _operations)
        {
            operation.Set(Compute(serial));
        }
    }

    /// <summary>
    /// What is running right now, in order: Nexus's own part, then Service's as it last reported it, then the Pod's
    /// status alone — for a Service too old to list its running updates on a reconnect, until its next push.
    /// </summary>
    private OperationProgress? Compute(string serial)
    {
        var job = _coordinator.JobFor(serial);
        switch (job?.Stage)
        {
            case FirmwareJobStage.Downloading:
                return new OperationProgress(new NotificationText("Firmware_PhaseDownloading", job.Version));
            case FirmwareJobStage.Verifying:
                return new OperationProgress(new NotificationText("Firmware_PhaseChecking"));
            case FirmwareJobStage.Starting:
                return new OperationProgress(new NotificationText("Firmware_PhaseStarting"));
        }

        if (_state.FindFirmwareUpdate(serial) is { } u && u.Phase is not (FirmwareUpdatePhase.Done or FirmwareUpdatePhase.Failed or FirmwareUpdatePhase.Cancelled))
        {
            var label = u.Phase switch
            {
                FirmwareUpdatePhase.WaitingForLoader => new NotificationText("Firmware_PhaseWaitingForLoader"),
                FirmwareUpdatePhase.EnteringLoader => new NotificationText("Firmware_PhaseEnteringLoader"),
                FirmwareUpdatePhase.Writing => new NotificationText("Firmware_PhaseWriting", u.Version),
                FirmwareUpdatePhase.Verifying => new NotificationText("Firmware_PhaseVerifying"),
                _ => new NotificationText("Firmware_PhaseRestarting"),
            };
            return new OperationProgress(label, u.Phase is FirmwareUpdatePhase.Writing or FirmwareUpdatePhase.Verifying ? u.Percent : null);
        }

        return _state.FindPod(serial) is { Status: PodStatus.Updating or PodStatus.WaitingForLoader } pod
            ? new OperationProgress(new NotificationText(StatusPresentation.For(pod.Status).LabelKey))
            : null;
    }

    public void Dispose()
    {
        _state.Changed -= Refresh;
        _coordinator.Changed -= Refresh;
    }

    private sealed class PodOperation : INotificationOperation
    {
        private OperationProgress? _current;

        public OperationProgress? Current => Volatile.Read(ref _current);

        public event Action? Changed;

        public void Set(OperationProgress? progress)
        {
            if (Interlocked.Exchange(ref _current, progress) != progress)
            {
                Changed?.Invoke();
            }
        }
    }
}
