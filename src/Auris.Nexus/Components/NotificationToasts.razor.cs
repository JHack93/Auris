using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components;

public partial class NotificationToasts
{
    /// <summary>How long a toast that hides by itself stays on screen, counted again from when the pointer leaves it.</summary>
    private static readonly TimeSpan HideAfter = TimeSpan.FromSeconds(6);

    private readonly Dictionary<Guid, CancellationTokenSource> _timers = [];
    private IReadOnlyList<Notification> _toasts = [];

    [Inject] private NotificationCenter Notifications { get; set; } = default!;

    [Inject] private UiState Ui { get; set; } = default!;

    /// <summary>
    /// Injected only to exist: the producers of notifications are created by being resolved, and this component is on
    /// every main-window page, so it is what brings them to life (docs/nexus/05-screens.md §5.9). The update checker itself starts with the app
    /// (Program.cs), not here: it must check even when this window never shows.
    /// </summary>
    [Inject] private SourceHealthNotifier SourceHealth { get; set; } = default!;

    [Inject] private Firmware.FirmwareUpdateNotifier FirmwareUpdates { get; set; } = default!;

    [Inject] private Updates.UpdateNotifier AppUpdates { get; set; } = default!;

    protected override void OnInitialized()
    {
        _ = SourceHealth;
        _ = FirmwareUpdates;
        _ = AppUpdates;
        Subscribe(h => Notifications.Changed += h, h => Notifications.Changed -= h);
        Subscribe(h => Ui.Changed += h, h => Ui.Changed -= h);
    }

    protected override void OnParametersSet()
    {
        _toasts = Notifications.Toasts;

        // A timer for every auto-hiding toast that has none yet; none for one no longer shown.
        foreach (var toast in _toasts.Where(t => t.AutoHides && !_timers.ContainsKey(t.Id)))
        {
            Arm(toast.Id);
        }

        foreach (var id in _timers.Keys.Where(id => _toasts.All(t => t.Id != id || !t.AutoHides)).ToList())
        {
            Disarm(id);
        }
    }

    private void OnHover(Notification toast, bool hovering)
    {
        if (!toast.AutoHides)
        {
            return;
        }

        if (hovering)
        {
            Disarm(toast.Id);
        }
        else
        {
            Arm(toast.Id);
        }
    }

    private void Arm(Guid id)
    {
        Disarm(id);
        var cts = new CancellationTokenSource();
        _timers[id] = cts;
        _ = HideLaterAsync(id, cts.Token);
    }

    private void Disarm(Guid id)
    {
        if (_timers.Remove(id, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    private async Task HideLaterAsync(Guid id, CancellationToken token)
    {
        try
        {
            await Task.Delay(HideAfter, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await InvokeAsync(() =>
        {
            _timers.Remove(id);
            Notifications.DismissToast(id);
        });
    }

    protected override void OnDisposing()
    {
        foreach (var id in _timers.Keys.ToList())
        {
            Disarm(id);
        }
    }
}
