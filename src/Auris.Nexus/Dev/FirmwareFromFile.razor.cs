#if AURIS_DEV_TOOLS
using Auris.Contracts.Pipe;
using Auris.Nexus.Firmware;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Pages.PodTabs;

public partial class FirmwareFromFile
{
    [Parameter, EditorRequired] public PodInfo Pod { get; set; } = default!;

    [Inject] private FirmwareUpdateCoordinator Updates { get; set; } = default!;

    /// <summary>
    /// The system's own file dialog, owned by the main window. It runs on the WPF dispatcher, which Blazor Hybrid's
    /// renderer is not guaranteed to be on (as for the clipboard on the Info page).
    /// </summary>
    private async Task PickAsync()
    {
        var path = System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            var owner = System.Windows.Application.Current.MainWindow;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = $"{T["Dev_FirmwareFileFilter"]}|*.uf2",
                CheckFileExists = true,
            };
            return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
        });

        if (path is not null)
        {
            await Updates.InstallFileAsync(Pod.Serial, path);
        }
    }
}
#endif
