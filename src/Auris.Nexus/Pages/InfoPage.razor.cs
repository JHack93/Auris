using System.Diagnostics;
using System.Runtime.InteropServices;
using Auris.Nexus.Client;
using Auris.Nexus.Hosting;
using Auris.Nexus.Resources;
using Auris.Nexus.Settings;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Pages;

public partial class InfoPage
{
    private static readonly InfoLink[] Links =
    [
        new(ProductInfo.Changelog, "Info_Changelog"),
        new(ProductInfo.PodChangelog, "Info_PodChangelog"),
        new(ProductInfo.Repository, "Info_Source"),
        new(ProductInfo.Issues, "Info_ReportIssue"),
    ];

    private ThirdPartyNotices.Notice? _openNotice;
    private string _noticeText = "";
    private bool _copied;
    private CancellationTokenSource? _copiedReset;

    [Inject]
    private UiLanguageService Language { get; set; } = default!;

    [Inject]
    private ILogger<InfoPage> Logger { get; set; } = default!;

    /// <summary>
    /// Service's own version, only while connected: a version remembered from an earlier session could be stale. Without
    /// the "+commit" suffix, as Nexus's own (<see cref="ProductInfo.Version"/>).
    /// </summary>
    private string? ServiceVersion => Connected ? State.ServiceStatus?.ServiceVersion.Split('+')[0] : null;

    private ushort? ProtocolVersion => Connected ? State.ServiceStatus?.ProtocolVersion : null;

    private bool Connected => State.ConnectionState == NexusConnectionState.Connected;

    protected override void OnInitialized() => Subscribe(h => State.Changed += h, h => State.Changed -= h);

    private void Toggle(ThirdPartyNotices.Notice notice)
    {
        if (_openNotice == notice)
        {
            _openNotice = null;
            return;
        }

        _openNotice = notice;
        _noticeText = notice.ReadText();
    }

    /// <summary>
    /// Everything a bug report needs about this install, in English whatever the UI language: the text goes to whoever
    /// reads the report, not to the user's screen.
    /// </summary>
    private async Task CopyInfo()
    {
        var text = string.Join(Environment.NewLine,
            $"Auris Nexus {ProductInfo.Version} ({ProductInfo.BuildVariant})",
            ServiceVersion is { } version
                ? $"Auris Service {version}, protocol {ProtocolVersion}"
                : "Auris Service: not connected",
            $"Windows: {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})",
            $".NET: {RuntimeInformation.FrameworkDescription}",
            $"Language: {Language.Current.Name}");

        // The WPF clipboard needs the window's own STA thread, which Blazor Hybrid's renderer is not guaranteed to be on.
        System.Windows.Application.Current.Dispatcher.Invoke(() => System.Windows.Clipboard.SetText(text));

        _copied = true;
        _copiedReset?.Cancel();
        var reset = _copiedReset = new CancellationTokenSource();
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), reset.Token);
            _copied = false;
        }
        catch (OperationCanceledException)
        {
            // A second copy restarted the "Copied" confirmation; it resets itself.
        }
    }

    private void OpenLogs()
    {
        try
        {
            Directory.CreateDirectory(NexusLogging.DefaultLogsDirectory);
            Process.Start(new ProcessStartInfo(NexusLogging.DefaultLogsDirectory) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Logger.LogWarning(ex, "Could not open the logs folder {Folder}", NexusLogging.DefaultLogsDirectory);
        }
    }

    protected override void OnDisposing() => _copiedReset?.Cancel();

    private readonly record struct InfoLink(string Url, string LabelKey);
}
