using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components;

public partial class NotificationBell
{
    private int _unread;
    private bool _active;

    [Inject] private NotificationCenter Notifications { get; set; } = default!;

    [Inject] private UiState Ui { get; set; } = default!;

    private string Label => _unread > 0 ? $"{T["Notify_Title"]} · {T["Notify_UnreadCount", _unread]}" : T["Notify_Title"];

    protected override void OnInitialized()
    {
        Subscribe(h => Notifications.Changed += h, h => Notifications.Changed -= h);
        Subscribe(h => Ui.Changed += h, h => Ui.Changed -= h);
    }

    protected override void OnParametersSet()
    {
        _unread = Notifications.UnreadCount;
        _active = Notifications.HasActive;
    }

    private void Toggle()
    {
        var open = !Ui.NotificationsOpen;
        Ui.NotificationsOpen = open;
        if (open)
        {
            Notifications.DismissAllToasts();
            Notifications.MarkAllRead();
        }
    }
}
