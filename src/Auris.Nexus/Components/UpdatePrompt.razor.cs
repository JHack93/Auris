using Auris.Nexus.Hosting;
using Auris.Nexus.Updates;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Components;

public partial class UpdatePrompt
{
    [Inject] private UpdateChecker Checker { get; set; } = default!;

    [Inject] private UpdateInstaller Installer { get; set; } = default!;

    private bool _open;

    protected override void OnInitialized()
    {
        Subscribe(h => Checker.Changed += h, h => Checker.Changed -= h);
        Subscribe(h => Installer.Changed += h, h => Installer.Changed -= h);
        Installer.PromptRequested += Open;
    }

    /// <summary>Raised from whichever thread ran the notification's action, so the change is marshalled to the renderer.</summary>
    private void Open() => InvokeAsync(() =>
    {
        _open = true;
        StateHasChanged();
    });

    private async Task InstallAsync(bool quick)
    {
        Installer.Dismiss();
        await Installer.InstallAppAsync(quick);
    }

    private void Close()
    {
        Installer.Dismiss();
        _open = false;
    }

    private void CloseIfIdle()
    {
        if (Installer.Job?.Stage is not (UpdateJobStage.Downloading or UpdateJobStage.Installing))
        {
            Close();
        }
    }

    /// <summary>The new version's section of the changelog, through the anchor every release carries (docs/nexus/05-screens.md §5.8).</summary>
    private static string Changelog(AppRelease release) => $"{ProductInfo.Repository}/blob/main/CHANGELOG.md#v{release.Version}";

    protected override void OnDisposing() => Installer.PromptRequested -= Open;
}
