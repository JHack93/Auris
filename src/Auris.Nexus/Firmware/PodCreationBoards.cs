namespace Auris.Nexus.Firmware;

/// <summary>
/// The boards in this Nexus's open Create Pod session (docs/nexus/11-updates.md §11): every one detected, and the one being created.
/// A known Pod among them sits in its loader on purpose — about to be erased — so it is offered no update meanwhile
/// (<see cref="FirmwareUpdateNotifier"/>), even when it last reported an older version; every other Pod is offered as
/// usual. Empty once the dialog closes, when such an offer comes back.
/// </summary>
public sealed class PodCreationBoards
{
    private readonly Lock _gate = new();
    private HashSet<string> _serials = new(StringComparer.OrdinalIgnoreCase);

    public event Action? Changed;

    public bool Contains(string serial)
    {
        lock (_gate)
        {
            return _serials.Contains(serial);
        }
    }

    public void Set(IEnumerable<string> serials)
    {
        var next = new HashSet<string>(serials, StringComparer.OrdinalIgnoreCase);
        lock (_gate)
        {
            if (next.SetEquals(_serials))
            {
                return;
            }

            _serials = next;
        }

        Changed?.Invoke();
    }

    public void Clear() => Set([]);
}
