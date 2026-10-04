using System.Globalization;
using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Components;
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

namespace Auris.Nexus.Components.Settings;

public partial class SettingRow
{
    [Parameter, EditorRequired] public SettingInfo Setting { get; set; } = default!;

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback<(SettingInfo Setting, string Value)> OnChanged { get; set; }

    [Parameter] public EventCallback<SettingInfo> OnReset { get; set; }

    private string _value = "";

    private bool IsOn => _value is "true" or "on" or "1" or "True";

    /// <summary>
    /// A setting's label. Service's catalog carries a description but no separate display name, so the key is
    /// turned into one — and a localized override is preferred when the resources happen to carry a key for it,
    /// which is how Nexus's own settings get a translated name while Service's get a readable fallback.
    /// </summary>
    private string Label
    {
        get
        {
            var localized = T["Setting_" + ResourceSuffix];
            return localized.ResourceNotFound ? Humanize(Setting.Key) : localized.Value;
        }
    }

    /// <summary>
    /// A setting's description: a localized <c>SettingDesc_*</c> string when the resources carry one, otherwise the
    /// catalog's own English text. Only the user settings have one (docs/nexus/09-localization.md §9); developer settings stay in English.
    /// </summary>
    private string Description
    {
        get
        {
            var localized = T["SettingDesc_" + ResourceSuffix];
            return localized.ResourceNotFound ? Setting.Description : localized.Value;
        }
    }

    private string ResourceSuffix => Setting.Key.Replace('.', '_').Replace('-', '_');

    private ControlKind Kind => Setting.Type.ToLowerInvariant() switch
    {
        // Service's catalog has no bool type: a flag arrives as a choice of exactly "true"/"false". That is a
        // toggle by shape, not a two-button segmented control reading "True | False".
        "choice" or "enum" when IsBooleanChoice => ControlKind.Toggle,
        "choice" or "enum" when Setting.AllowedValues is { Count: > 0 and <= 3 } => ControlKind.Segmented,
        "choice" or "enum" when Setting.AllowedValues is { Count: > 0 } => ControlKind.Dropdown,

        // A choice whose list is open-ended (the installed languages): a dropdown however few options there are
        // today, so the control does not change shape the day one more is installed.
        "select" when Setting.AllowedValues is { Count: > 0 } => ControlKind.Dropdown,
        "bool" or "boolean" or "flag" => ControlKind.Toggle,

        // A range only becomes a slider when it is small enough to aim at. A "1 to 600000 ms" timeout on a slider
        // is a control you cannot hit a value with; it stays a number field.
        "number" or "int" or "integer" or "double" when Setting is { Min: { } min, Max: { } max } && max - min <= 100
            => ControlKind.Slider,
        "number" or "int" or "integer" or "double" => ControlKind.Number,

        _ => ControlKind.Text,
    };

    private bool IsBooleanChoice =>
        Setting.AllowedValues is { Count: 2 } values
        && values.Contains("true", StringComparer.OrdinalIgnoreCase)
        && values.Contains("false", StringComparer.OrdinalIgnoreCase);

    protected override void OnParametersSet() => _value = Setting.Value;

    /// <summary>A toggle carries its value as text like every other setting — Service's catalog has no bool type.</summary>
    private Task ToggleAsync() => CommitAsync(IsOn ? "false" : "true");

    private async Task CommitAsync(string value)
    {
        if (value == _value)
        {
            return;
        }

        _value = value;
        await OnChanged.InvokeAsync((Setting, value));
    }

    private string OptionLabel(string option)
    {
        // Same fallback shape as the label: a translated option name if one exists, otherwise the raw value
        // tidied up. Never a hard-coded mapping for a specific setting's options.
        if (SettingOptionLabels.For(Setting.Key, option) is { } registered)
        {
            return registered;
        }

        var localized = T["SettingOption_" + option.Replace('-', '_')];
        return localized.ResourceNotFound ? Humanize(option) : localized.Value;
    }

    private static string Humanize(string raw)
    {
        var text = raw;

        // Drop a component prefix ("nexus.dev.connect-timeout-ms" → "connect-timeout-ms"): it groups keys in the
        // file, and repeating it on every row tells the reader nothing the category heading has not.
        var lastDot = text.LastIndexOf('.');
        if (lastDot >= 0 && lastDot < text.Length - 1)
        {
            text = text[(lastDot + 1)..];
        }

        text = text.Replace('-', ' ').Replace('_', ' ');
        return text.Length == 0 ? raw : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
    }

    private enum ControlKind
    {
        Segmented,
        Dropdown,
        Toggle,
        Slider,
        Number,
        Text,
    }
}
