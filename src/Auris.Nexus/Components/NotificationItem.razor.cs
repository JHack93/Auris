using Auris.Nexus.Components.Icons;
using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components;

public partial class NotificationItem
{
    private bool _running;

    [Parameter, EditorRequired] public Notification Item { get; set; } = default!;

    /// <summary>Drawn as a toast: it gets a dismiss control and reports hover, which pauses its timer.</summary>
    [Parameter] public bool Toast { get; set; }

    [Parameter] public EventCallback Dismiss { get; set; }

    [Parameter] public EventCallback<bool> Hover { get; set; }

    /// <summary>A resolved condition reads as good news, whatever tone it was raised with.</summary>
    private NotificationTone Tone => Item.ResolvedAt is null ? Item.Tone : NotificationTone.Success;

    private string ToneClass => Tone switch
    {
        NotificationTone.Success => "tone-success",
        NotificationTone.Warning => "tone-warning",
        NotificationTone.Danger => "tone-danger",
        _ => "tone-info",
    };

    /// <summary>An active condition's border, in the tone it was raised with: an info condition must not read as an error.</summary>
    private string? ActiveClass => Item.IsActive ? $"{ToneClass}-border" : null;

    private IconName IconFor => Tone switch
    {
        NotificationTone.Success => IconName.StatusOk,
        NotificationTone.Warning => IconName.Warning,
        NotificationTone.Danger => IconName.Error,
        _ => IconName.Info,
    };

    private string Text(NotificationText text) => T[text.Key, text.Args];

    private static string Time(DateTimeOffset at) => at.ToLocalTime().ToString("t");

    private async Task RunAsync(NotificationAction action)
    {
        _running = true;
        try
        {
            await action.Run();
        }
        finally
        {
            _running = false;
        }
    }
}
