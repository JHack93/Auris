using Auris.Nexus.Settings;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Auris.Nexus.Components;

public partial class LanguageScope
{
    [Inject] private UiLanguageService Language { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter, EditorRequired] public RenderFragment ChildContent { get; set; } = default!;

    private string? _appliedLang;

    protected override void OnInitialized()
    {
        Language.Changed += OnLanguageChanged;
    }

    private void OnLanguageChanged() => _ = InvokeAsync(StateHasChanged);

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        var lang = Language.Current.Name is { Length: > 0 } name ? name : "en";
        if (lang == _appliedLang)
        {
            return;
        }

        _appliedLang = lang;
        try
        {
            await JS.InvokeVoidAsync("aurisLanguage.apply", lang);
        }
        catch (JSDisconnectedException)
        {
            // The window closed while it redrew; nothing left to label.
        }
    }

    protected override void OnDisposing() => Language.Changed -= OnLanguageChanged;
}
