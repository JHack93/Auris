using System.Globalization;
using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Components.Icons;
using Auris.Nexus.Firmware;
using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using PodBuildType = Auris.Contracts.Protocol.PodBuildType;
using PodBuildTypes = Auris.Contracts.Protocol.PodBuildTypes;
using UpdateCheckState = Auris.Nexus.Updates.UpdateCheckState;

namespace Auris.Nexus.Components;

/// <summary>Where the Create Pod flow is (docs/nexus/11-updates.md §11).</summary>
public enum SetupStep
{
    Opening,

    /// <summary>Another connection holds Service's Pod-creation session.</summary>
    InUse,
    Board,
    Firmware,
    Ready,
    Creating,
    Outcome,
}

public partial class PodSetupDialog
{
    [Parameter] public bool Visible { get; set; }

    /// <summary>The dialog is done — closed, cancelled or finished; the page hides it.</summary>
    [Parameter] public EventCallback OnClosed { get; set; }

    [Inject] private NexusClient Client { get; set; } = default!;

    [Inject] private NexusState State { get; set; } = default!;

    [Inject] private FirmwareCatalog Catalog { get; set; } = default!;

    [Inject] private FirmwareUpdateCoordinator Updates { get; set; } = default!;

    [Inject] private PodCreationBoards Boards { get; set; } = default!;

    [Inject] private ILogger<PodSetupDialog> Logger { get; set; } = default!;

    private SetupStep _step = SetupStep.Opening;
    private bool _wasVisible;
    private bool _holding;
    private PodDetectionInfo? _detection;

    /// <summary>Counts pushed snapshots, so a start's answer never replaces one that arrived while it was awaited.</summary>
    private int _pushes;
    private List<PodCandidate> _visible = [];
    private bool _showPods;
    private string? _picked;
    private bool _pickedPod;
    private string _pickedTitle = "";
    private IReadOnlyList<PodRelease> _releases = [];
    private PodRelease? _release;
    private string? _file;
    private string? _fileVersion;
    private bool _showOlder;

    /// <summary>
    /// The build to install (docs/root/05-interoperability.md §5.7): a Dev-Release Nexus chooses, Dev-Release first; a normal one has the normal build only.
    /// </summary>
    private bool _devBuild;
    private List<Phase> _phases = [];
    private Outcome? _outcome;

    private bool PickedIsPod => _pickedPod;

    private string ChosenVersion => _file is not null ? $"{_fileVersion} ({Path.GetFileName(_file)})" : _release is { } release ? release.Version + BuildSuffix(_devBuild) : "";

    protected override void OnInitialized()
    {
        Client.PodDetectionChanged += OnDetectionChanged;
        Subscribe(h => State.Changed += h, h => State.Changed -= h);
        Subscribe(h => Catalog.Changed += h, h => Catalog.Changed -= h);
        Subscribe(h => Updates.Changed += h, h => Updates.Changed -= h);
    }

    protected override void OnDisposing()
    {
        Client.PodDetectionChanged -= OnDetectionChanged;
        Boards.Clear();
        if (_holding)
        {
            _ = StopAsync(); // the page went away with the dialog open: give the session back
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        if (Visible && !_wasVisible)
        {
            _wasVisible = true;
            await OpenAsync();
        }
        else if (!Visible)
        {
            _wasVisible = false;
        }
    }

    /// <summary>Re-derives what the current step shows from the session, the catalog and the creation's progress.</summary>
    protected override void OnParametersSet()
    {
        _releases = Catalog.CheckState == UpdateCheckState.Ready ? Catalog.Creatable(_devBuild) : []; // read this run, so downloadable
        if (_release is not null && !_releases.Contains(_release))
        {
            _release = null;
        }

        if (_step == SetupStep.Firmware && _release is null && _file is null)
        {
            _release = _releases.FirstOrDefault(); // the latest, until the user picks another
        }

        if (_step == SetupStep.Creating && _picked is { } serial)
        {
            Track(serial);
        }

        // A lost connection takes the session with it (Service releases it), so nothing here can carry on.
        if (_step is SetupStep.Board or SetupStep.Firmware or SetupStep.Ready or SetupStep.Creating
            && State.ConnectionState != NexusConnectionState.Connected)
        {
            _holding = false;
            _outcome = new Outcome(false, T["PodSetup_FailedTitle"], [T["PodSetup_ConnectionLost"]]);
            _step = SetupStep.Outcome;
        }
    }

    private async Task OpenAsync()
    {
        _step = SetupStep.Opening;
        _detection = null;
        _visible = [];
        _picked = null;
        _release = null;
        _file = null;
        _fileVersion = null;
        _showOlder = false;
        _showPods = false;
        _devBuild = Catalog.HasDevChannel;
        _outcome = null;
        StateHasChanged();

        try
        {
            await StartDetectionAsync();
            _holding = true;
            _step = SetupStep.Board;
            Derive();
        }
        catch (NexusCommandException ex) when (ex.Status == CommandStatus.Conflict)
        {
            _step = SetupStep.InUse;
        }
        catch (Exception ex) when (ex is NexusCommandException or NexusConnectionLostException)
        {
            Logger.LogWarning(ex, "Couldn't start Pod detection");
            _outcome = new Outcome(false, T["PodSetup_FailedTitle"], [T["PodSetup_ConnectionLost"]]);
            _step = SetupStep.Outcome;
        }
    }

    /// <summary>Pushed by Service to this connection only; arrives on the pipe's read loop.</summary>
    private void OnDetectionChanged(PodDetectionInfo info) => InvokeAsync(() =>
    {
        _pushes++;
        _detection = info;
        if (info.State == PodDetectionState.Ended)
        {
            _holding = false; // a creation's end, or Service gave it up; the outcome comes from the creation itself
        }

        Derive();
        StateHasChanged();
    });

    /// <summary>The boards to list: in-use ones stay (disabled), existing Pods only behind the filter; a pick that left is cleared.</summary>
    private void Derive()
    {
        if (_step != SetupStep.Board || _detection is null)
        {
            return;
        }

        // Every board detected, hidden by the filter or not: each one is in its loader on purpose.
        Boards.Set(_detection.Candidates.Select(c => c.Serial).Append(_picked ?? "").Where(s => s.Length > 0));
        _visible = [.. _detection.Candidates.Where(c => _showPods || !c.IsAurisPod)];
        if (_picked is not null && !_visible.Any(c => c.Serial == _picked && !c.InUse))
        {
            _picked = null;
        }
    }

    private void Pick(string serial)
    {
        _picked = serial;
        var candidate = _visible.First(c => c.Serial == serial);
        _pickedPod = candidate.IsAurisPod;
        _pickedTitle = BoardTitle(candidate);
    }

    private void TogglePods()
    {
        _showPods = !_showPods;
        Derive();
    }

    private async Task SearchAgainAsync()
    {
        try
        {
            await StartDetectionAsync();
            Derive();
        }
        catch (Exception ex) when (ex is NexusCommandException or NexusConnectionLostException)
        {
            Logger.LogWarning(ex, "Couldn't restart Pod detection");
        }
    }

    /// <summary>
    /// Starts (or reopens) detection. Its answer is the snapshot taken as it started — empty, since the devices
    /// already present are read a moment later — and the push that lists them can be handled before this resumes:
    /// a pushed snapshot is newer, so the answer counts only when none arrived meanwhile.
    /// </summary>
    private async Task StartDetectionAsync()
    {
        var before = _pushes;
        var answer = await Client.StartPodDetectionAsync();
        if (_pushes == before)
        {
            _detection = answer;
        }
    }

    private async Task ToFirmware()
    {
        _step = SetupStep.Firmware;
        _release = _file is null ? _releases.FirstOrDefault() : null;
        // Only what was read this run is offered, as on the Firmware tab: the cache may list releases this session
        // cannot download — a sign-in that is no longer there. Reaching this step is a user action, like Check now.
        if (Catalog.CheckState is UpdateCheckState.NotChecked or UpdateCheckState.Failed)
        {
            await Catalog.CheckAsync();
        }
    }

    private void ToBoard()
    {
        _step = SetupStep.Board;
        Derive();
    }

    private void Choose(PodRelease release)
    {
        _release = release;
        _file = null;
    }

    private void ToggleOlder() => _showOlder = !_showOlder;

    /// <summary>
    /// The firmware list in its two parts: the latest release, always in view, then — once shown — the older ones, the
    /// only part that scrolls when they don't fit. The "Other versions" toggle sits between the two.
    /// </summary>
    private IReadOnlyList<IEnumerable<PodRelease>> ReleaseGroups =>
        _showOlder ? [_releases.Take(1), _releases.Skip(1)] : [_releases.Take(1)];

    private void ToReady() => _step = SetupStep.Ready;

    private void BackToFirmware() => _step = SetupStep.Firmware;

    private async Task CreateAsync()
    {
        if (_picked is not { } serial)
        {
            return;
        }

        _step = SetupStep.Creating;

        // Started before the first look at the progress: the job it registers straight away is what hides an older
        // update's result for the same serial, which would otherwise read as this creation's end.
        var creating = Task.CompletedTask;
#if AURIS_DEV_TOOLS
        if (_file is { } file)
        {
            creating = Updates.SetupFromFileAsync(serial, file);
        }
#endif
        if (_file is null && _release is { } release)
        {
            creating = Updates.SetupAsync(serial, release);
        }

        Track(serial);
        await creating;
    }

    /// <summary>
    /// The creation's progress: Nexus's own part (download, checksum, handing over) while it runs, then Service's as it
    /// pushes it. A final phase, or Nexus's own failure, becomes the outcome.
    /// </summary>
    private void Track(string serial)
    {
        var job = Updates.JobFor(serial);
        var update = job is null ? State.FindFirmwareUpdate(serial) : null;

        if (job is { Stage: FirmwareJobStage.Failed, ErrorKey: { } key })
        {
            // Nexus's own part failed — download, checksum, or Service refusing the file — so the board was never
            // touched and Service still holds the session: Close gives it back.
            Finish(false, [T[key]], sessionEnded: false, job.ErrorDetail);
            return;
        }

        switch (update?.Phase)
        {
            case FirmwareUpdatePhase.Done:
                Finish(true, [T["PodSetup_DoneDetail", update.Version, serial]], sessionEnded: true);
                return;
            case FirmwareUpdatePhase.Failed or FirmwareUpdatePhase.Cancelled:
                Finish(false, [T["PodSetup_ReplugHint"]], sessionEnded: true, update.Error);
                return;
        }

        // The order the user lives through; everything before the current one is done.
        var current = job is not null ? 0
            : update?.Phase switch
            {
                FirmwareUpdatePhase.Erasing => 1,
                FirmwareUpdatePhase.Writing => 2,
                FirmwareUpdatePhase.Verifying => 3,
                FirmwareUpdatePhase.Restarting => 4,
                _ => 0,
            };
        var percent = update?.Phase is FirmwareUpdatePhase.Erasing or FirmwareUpdatePhase.Writing or FirmwareUpdatePhase.Verifying ? update.Percent : null;
        string[] labels =
        [
            _file is null ? T["PodSetup_PhaseDownloading", ChosenVersion] : T["PodSetup_PhasePreparing"],
            T["PodSetup_PhaseErasing"],
            T["PodSetup_PhaseWriting"],
            T["PodSetup_PhaseVerifying"],
            T["PodSetup_PhaseStarting"],
        ];
        _phases = [.. labels.Select((label, i) =>
            i < current ? new Phase(label, IconName.StatusOk, "done", null)
            : i == current ? new Phase(label, IconName.Handshaking, "now", percent)
            : new Phase(label, IconName.StatusIdle, "next", null))];
    }

    /// <param name="sessionEnded">Service ran the creation, which ends its session whatever the outcome.</param>
    /// <param name="detail">The technical reason, shown only by <see cref="DevDetail"/>.</param>
    private void Finish(bool success, string[] lines, bool sessionEnded, string? detail = null)
    {
        if (sessionEnded)
        {
            _holding = false;
        }

        _outcome = new Outcome(success, success ? T["PodSetup_DoneTitle"] : T["PodSetup_FailedTitle"], [.. lines.Where(l => l.Length > 0)], detail);
        _step = SetupStep.Outcome;
        if (_picked is { } serial)
        {
            Updates.Dismiss(serial);
        }
    }

    private async Task CloseAsync()
    {
        Boards.Clear();
        if (_holding)
        {
            await StopAsync();
        }

        await OnClosed.InvokeAsync();
    }

    private async Task StopAsync()
    {
        _holding = false;
        try
        {
            await Client.StopPodDetectionAsync();
        }
        catch (Exception ex) when (ex is NexusCommandException or NexusConnectionLostException)
        {
            Logger.LogInformation(ex, "Couldn't end Pod detection; the session ends with the connection");
        }
    }

    /// <summary>Escape and a click outside count as Cancel — only before anything is written.</summary>
    private Task OnScrimClick() => Cancellable ? CloseAsync() : Task.CompletedTask;

    private Task OnKeyDown(KeyboardEventArgs e) => e.Key == "Escape" && Cancellable ? CloseAsync() : Task.CompletedTask;

    /// <summary>Not while the session is being taken: closing then would leave it held by a dialog that is gone.</summary>
    private bool Cancellable => _step is SetupStep.InUse or SetupStep.Board or SetupStep.Firmware or SetupStep.Ready;

    /// <summary>
    /// What the board is, as far as Service could read it (docs/root/05-interoperability.md §5.8): an Auris Pod with the version its image
    /// declares, or a plain RP2350 — also when it could not be read, since only what is known is shown.
    /// </summary>
    private string BoardTitle(PodCandidate candidate) =>
        !candidate.IsAurisPod ? T["PodSetup_BoardBlank"]
        : candidate.FirmwareVersion is { } version ? $"{T["PodSetup_BoardPod"]} · {version}{BuildSuffix(PodBuildTypes.HasDevTools(candidate.BuildType ?? PodBuildType.Release))}"
        : T["PodSetup_BoardPod"];

    private string FlashSize(PodCandidate candidate) =>
        candidate.FlashSizeBytes is { } bytes ? T["PodSetup_FlashMb", (bytes / (1024 * 1024)).ToString(CultureInfo.CurrentCulture)] : "";

    /// <summary>The installer-like strip's position: board, firmware, ready, creating; none before and after.</summary>
    private int? StepNumber => _step switch
    {
        SetupStep.Board => 1,
        SetupStep.Firmware => 2,
        SetupStep.Ready => 3,
        SetupStep.Creating => 4,
        _ => null,
    };

#if AURIS_DEV_TOOLS
    /// <summary>Dev-Release only (docs/nexus/11-updates.md §11): a local <c>.uf2</c> instead of a published release.</summary>
    private RenderFragment DevFromFile => builder =>
    {
        builder.OpenComponent<Dev.PodSetupFromFile>(0);
        builder.AddComponentParameter(1, nameof(Dev.PodSetupFromFile.FileName), _file is null ? null : Path.GetFileName(_file));
        builder.AddComponentParameter(2, nameof(Dev.PodSetupFromFile.OnPicked), EventCallback.Factory.Create<(string, string)>(this, OnFilePicked));
        builder.CloseComponent();
    };

    /// <summary>
    /// Dev-Release only (docs/nexus/11-updates.md §11): which build to install — the one place a Pod changes build on purpose, since
    /// updates keep the build it runs.
    /// </summary>
    private RenderFragment DevBuildChoice => builder =>
    {
        builder.OpenComponent<Dev.PodSetupBuildChoice>(0);
        builder.AddComponentParameter(1, nameof(Dev.PodSetupBuildChoice.DevBuild), _devBuild);
        builder.AddComponentParameter(2, nameof(Dev.PodSetupBuildChoice.OnChanged), EventCallback.Factory.Create<bool>(this, OnBuildChosen));
        builder.CloseComponent();
    };

    /// <summary>Another build lists its own versions: its latest is chosen, as on arriving at this step.</summary>
    private void OnBuildChosen(bool devBuild)
    {
        _devBuild = devBuild;
        _file = null;
        _showOlder = false;
        _releases = Catalog.CheckState == UpdateCheckState.Ready ? Catalog.Creatable(_devBuild) : [];
        _release = _releases.FirstOrDefault();
    }

    /// <summary>A Dev-Release Nexus says which build a version or a board's image is; a normal one has one build and says nothing.</summary>
    private string BuildSuffix(bool devBuild) => " · " + (devBuild ? T["Dev_PodBuildDev"] : T["Dev_PodBuildRelease"]);

    private void OnFilePicked((string Path, string Version) file)
    {
        (_file, _fileVersion) = file;
        _release = null;
    }
#else
    private static RenderFragment DevFromFile => _ => { };

    private static RenderFragment DevBuildChoice => _ => { };

    private static string BuildSuffix(bool devBuild) => "";
#endif

    private sealed record Phase(string Label, IconName Icon, string Tone, int? Percent);

    private sealed record Outcome(bool Success, string Title, string[] Lines, string? Detail = null);
}
