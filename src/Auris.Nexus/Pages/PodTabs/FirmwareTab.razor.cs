using Auris.Contracts.Pipe;
using Auris.Nexus.Components;
using Auris.Nexus.Components.Icons;
using Auris.Nexus.Firmware;
using Auris.Nexus.State;
using Microsoft.AspNetCore.Components;

namespace Auris.Nexus.Pages.PodTabs;

public partial class FirmwareTab
{
    [Parameter, EditorRequired] public PodInfo Pod { get; set; } = default!;

    [Inject] private NexusState State { get; set; } = default!;

    [Inject] private FirmwareCatalog Catalog { get; set; } = default!;

    [Inject] private FirmwareUpdateCoordinator Updates { get; set; } = default!;

    [Inject] private FirmwareProgress Progress { get; set; } = default!;

    private PodRelease? _offer;

    /// <summary>The offer is the recovery for a Pod in its loader, not a newer version: the button says Reinstall.</summary>
    private bool _reinstall;
    private bool _upToDate;

    /// <summary>The offer would take the Pod off Dev-Release firmware (docs/nexus/11-updates.md §11): said before the button.</summary>
    private bool _leavesDevBuild;
    private OperationProgress? _progress;
    private Outcome? _outcome;

#if AURIS_DEV_TOOLS
    private RenderFragment DevTools => builder =>
    {
        builder.OpenComponent<FirmwareFromFile>(0);
        builder.AddComponentParameter(1, nameof(FirmwareFromFile.Pod), Pod);
        builder.CloseComponent();
    };
#else
    // Absent, not refused (docs/nexus/07-release-variants.md §7.1): a normal release installs published firmware only.
    private static RenderFragment DevTools => _ => { };
#endif

    protected override void OnInitialized()
    {
        Subscribe(h => State.Changed += h, h => State.Changed -= h);
        Subscribe(h => Catalog.Changed += h, h => Catalog.Changed -= h);
        Subscribe(h => Updates.Changed += h, h => Updates.Changed -= h);
        var operation = Progress.For(Pod.Serial);
        Subscribe(h => operation.Changed += h, h => operation.Changed -= h);
    }

    protected override void OnParametersSet()
    {
        var job = Updates.JobFor(Pod.Serial);
        var update = State.FindFirmwareUpdate(Pod.Serial);
        _progress = Progress.For(Pod.Serial).Current;
        _outcome = _progress is null ? OutcomeOf(job, update) : null;

        // Nothing is offered while an update runs; a Pod sitting in its loader is offered its reinstall here, and only here.
        var newer = Catalog.OfferFor(Pod);
        _offer = _progress is null && Pod.Status is not (PodStatus.Updating or PodStatus.WaitingForLoader)
            ? newer ?? Catalog.RecoveryFor(Pod)
            : null;
        _reinstall = _offer is not null && newer is null;
        _leavesDevBuild = _offer is not null && Catalog.LeavesDevBuild(Pod);
        _upToDate = Catalog.LatestFor(Pod) is { } latest
            && Pod.Status != PodStatus.InLoader
            && FirmwareVersion.TryParse(Pod.FirmwareVersion, out var running)
            && running >= latest.Version;
    }

    private Task CheckAsync() => Catalog.CheckAsync();

    private Task UpdateAsync() => Updates.UpdateAsync(Pod.Serial);

    /// <summary>How the last attempt ended: Nexus's own failure first, since it is the more recent of the two.</summary>
    private Outcome? OutcomeOf(FirmwareJob? job, FirmwareUpdateInfo? update)
    {
        if (job is { Stage: FirmwareJobStage.Failed, ErrorKey: { } key })
        {
            return new Outcome("tone-danger", IconName.Error, T[key], CanRetry: true, job.ErrorDetail);
        }

        return update?.Phase switch
        {
            FirmwareUpdatePhase.Done => new Outcome("tone-success", IconName.StatusOk, T["Firmware_Done", update.Version], CanRetry: false),
            FirmwareUpdatePhase.Failed => new Outcome("tone-danger", IconName.Error, T["Firmware_Failed"], CanRetry: true, update.Error),
            FirmwareUpdatePhase.Cancelled => new Outcome("tone-neutral", IconName.StatusIdle, T["Firmware_Cancelled"], CanRetry: false),
            _ => null,
        };
    }

    /// <param name="Detail">The technical reason, for <see cref="Components.DevDetail"/>; never part of <paramref name="Text"/>.</param>
    private sealed record Outcome(string Tone, IconName Icon, string Text, bool CanRetry, string? Detail = null);
}
