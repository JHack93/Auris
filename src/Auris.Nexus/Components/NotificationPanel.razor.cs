using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Auris.Nexus.Components;

public partial class NotificationPanel
{
    private IReadOnlyList<Notification> _active = [];
    private IReadOnlyList<Notification> _history = [];
    private ElementReference _panel;
    private bool _wasOpen;

    [Inject] private NotificationCenter Notifications { get; set; } = default!;

    [Inject] private UiState Ui { get; set; } = default!;

    protected override void OnInitialized()
    {
        Subscribe(h => Notifications.Changed += h, h => Notifications.Changed -= h);
        Subscribe(h => Ui.Changed += h, h => Ui.Changed -= h);
    }

    protected override void OnParametersSet()
    {
        _active = Notifications.Active;
        _history = Notifications.History;

        // While it is open, whatever arrives is on screen here: seen, and with no toast of its own on top of the panel.
        if (Ui.NotificationsOpen)
        {
            Notifications.DismissAllToasts();
            Notifications.MarkAllRead();
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // Focus on opening, so Esc reaches the panel without a click into it first.
        if (Ui.NotificationsOpen && !_wasOpen)
        {
            await _panel.FocusAsync();
        }

        _wasOpen = Ui.NotificationsOpen;
    }

    private void OnKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
        {
            Close();
        }
    }

    private void Close() => Ui.NotificationsOpen = false;
}
