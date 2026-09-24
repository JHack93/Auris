using Auris.Nexus.Client;
using Auris.Nexus.Components.Settings;
using Auris.Nexus.Pages;
using Auris.Nexus.Resources;
using Auris.Nexus.Settings;
using Auris.Nexus.Startup;
using Auris.Nexus.State;
using Auris.Nexus.Theming;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Localization;
using Microsoft.JSInterop;

namespace Auris.Nexus.Components;

public partial class ConfirmDialog
{
    private readonly string _titleId = $"dlg-{Guid.NewGuid():N}";
    private ElementReference _confirmButton;
    private bool _wasVisible;

    [Parameter] public bool Visible { get; set; }

    [Parameter] public string Title { get; set; } = "";

    [Parameter] public string Body { get; set; } = "";

    [Parameter] public string ConfirmLabel { get; set; } = "";

    /// <summary>Red confirm button rather than accent — for the actions that delete or tear something down.</summary>
    [Parameter] public bool Destructive { get; set; }

    /// <summary>Replaces the Cancel label — "Later" for a prompt that can be answered again.</summary>
    [Parameter] public string? CancelLabel { get; set; }

    /// <summary>False for a prompt that only informs: nothing to confirm, and the cancel button closes it.</summary>
    [Parameter] public bool ShowConfirm { get; set; } = true;

    [Parameter] public EventCallback OnConfirmed { get; set; }

    [Parameter] public EventCallback OnCancelled { get; set; }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // Focus lands on the dialog as it opens, so Escape and Enter work without a click first.
        if (Visible && !_wasVisible)
        {
            _wasVisible = true;
            if (ShowConfirm)
            {
                await _confirmButton.FocusAsync();
            }
        }
        else if (!Visible)
        {
            _wasVisible = false;
        }
    }

    private Task OnConfirm() => OnConfirmed.InvokeAsync();

    private Task OnCancel() => OnCancelled.InvokeAsync();

    private Task OnKeyDown(KeyboardEventArgs e) => e.Key == "Escape" ? OnCancel() : Task.CompletedTask;
}
