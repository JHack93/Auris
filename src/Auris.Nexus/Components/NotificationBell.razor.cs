using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components;

public partial class NotificationBell
{
    private int _unread;
    private NotificationTone? _tone;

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
        _tone = Notifications.ActiveTone;
    }

    private string? ActiveClass => _tone switch
    {
        null => null,
        NotificationTone.Danger => "bell-danger",
        NotificationTone.Warning => "bell-warning",
        NotificationTone.Success => "bell-success",
        _ => "bell-info",
    };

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
