#if AURIS_DEV_TOOLS
using Auris.Contracts.Firmware;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Dev;

public partial class PodSetupFromFile
{
    /// <summary>The file picked so far, shown in place of the label.</summary>
    [Parameter] public string? FileName { get; set; }

    /// <summary>A picked file and the version read from its image — the parser Service then checks it with.</summary>
    [Parameter] public EventCallback<(string Path, string Version)> OnPicked { get; set; }

    [Inject] private ILogger<PodSetupFromFile> Logger { get; set; } = default!;

    /// <summary>The system's own file dialog, owned by the main window, on the WPF dispatcher (as FirmwareFromFile).</summary>
    private async Task PickAsync()
    {
        var path = System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = $"{T["Dev_FirmwareFileFilter"]}|*.uf2", CheckFileExists = true };
            return dialog.ShowDialog(System.Windows.Application.Current.MainWindow) == true ? dialog.FileName : null;
        });
        if (path is null)
        {
            return;
        }

        try
        {
            await OnPicked.InvokeAsync((path, FirmwareImage.ReadVersion(path)));
        }
        catch (FirmwareImageException ex)
        {
            Logger.LogWarning(ex, "Not a usable firmware file: {Path}", path);
        }
    }
}
#endif
