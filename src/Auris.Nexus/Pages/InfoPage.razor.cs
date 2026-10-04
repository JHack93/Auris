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
    private object? _buildFor;
    private string? _serviceBuild;

    [Inject]
    private NexusClient Client { get; set; } = default!;

    [Inject]
    private UiLanguageService Language { get; set; } = default!;

    [Inject]
    private ILogger<InfoPage> Logger { get; set; } = default!;

    [Inject]
    private Updates.UpdateChecker Checker { get; set; } = default!;

    [Inject]
    private Updates.UpdateInstaller Installer { get; set; } = default!;

    /// <summary>One line for where updates stand: checking, a failure, a sign-in, something available, or when it was last looked.</summary>
    private string UpdateStatus => Checker.State switch
    {
        Updates.UpdateCheckState.Checking => T["Info_UpdateChecking"],
        Updates.UpdateCheckState.Failed => T["Info_UpdateFailed"],
        Updates.UpdateCheckState.SignInRequired => T["Info_UpdateSignIn"],
        _ when Checker.AppUpdate is not null || Checker.PackageUpdates.Count > 0 => T["Info_UpdateAvailable"],
        _ when Checker.LastChecked is { } last => T["Info_UpToDate", last.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture)],
        _ => T["Info_UpdateNotChecked"],
    };

    private Task CheckAsync() => Checker.CheckNowAsync();

    /// <summary>
    /// Service's own version, only while connected: a version remembered from an earlier session could be stale. Without
    /// the "+commit" suffix, as Nexus's own (<see cref="ProductInfo.Version"/>).
    /// </summary>
    private string? ServiceVersion => Connected ? State.ServiceStatus?.ServiceVersion.Split('+')[0] : null;

    private ushort? ProtocolVersion => Connected ? State.ServiceStatus?.ProtocolVersion : null;

    /// <summary>
    /// Service's build variant, from <c>describe-environment</c>, only while connected. Null until the first answer
    /// arrives, and if the question fails; the version rows then compare by version alone.
    /// </summary>
    private string? ServiceBuild => Connected && ReferenceEquals(_buildFor, State.ServiceStatus) ? _serviceBuild : null;

    /// <summary>
    /// Nexus and Service ship together, so normally one version and one build describe both. Two lines appear only
    /// when they differ (a stale Service after an update, a Debug Nexus against an installed Service) or when there
    /// is no Service to compare with.
    /// </summary>
    private bool ServiceMatches =>
        ServiceVersion == ProductInfo.Version && (ServiceBuild is null || ServiceBuild == ProductInfo.BuildVariant);

    private bool Connected => State.ConnectionState == NexusConnectionState.Connected;

    protected override void OnInitialized()
    {
        Subscribe(h => State.Changed += h, h => State.Changed -= h);
        Subscribe(h => Checker.Changed += h, h => Checker.Changed -= h);
        Subscribe(h => Installer.Changed += h, h => Installer.Changed -= h);
    }

    protected override void OnParametersSet()
    {
        // A new status object means a new connection, possibly to a different Service: ask again.
        if (Connected && State.ServiceStatus is { } status && !ReferenceEquals(_buildFor, status))
        {
            _buildFor = status;
            _serviceBuild = null;
            _ = LoadServiceBuildAsync(status);
        }
    }

    private async Task LoadServiceBuildAsync(object status)
    {
        try
        {
            var environment = await Client.DescribeEnvironmentAsync();
            if (ReferenceEquals(_buildFor, status))
            {
                _serviceBuild = environment.BuildVariant;
                await InvokeAsync(StateHasChanged);
            }
        }
        catch (Exception ex) when (ex is NexusCommandException or NexusConnectionLostException or InvalidOperationException)
        {
            Logger.LogDebug(ex, "Could not read Auris Service's build variant");
        }
    }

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
                ? $"Auris Service {version} ({ServiceBuild ?? "build unknown"}), protocol {ProtocolVersion}"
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
