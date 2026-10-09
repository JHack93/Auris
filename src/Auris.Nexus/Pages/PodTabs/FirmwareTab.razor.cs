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

    private PodRelease? _offer;

    /// <summary>The offer is the recovery for a Pod in its loader, not a newer version: the button says Reinstall.</summary>
    private bool _reinstall;
    private bool _upToDate;

    /// <summary>The offer would take the Pod off Dev-Release firmware (docs/nexus/11-updates.md §11): said before the button.</summary>
    private bool _leavesDevBuild;
    private Progress? _progress;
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
    }

    protected override void OnParametersSet()
    {
        var job = Updates.JobFor(Pod.Serial);
        var update = State.FindFirmwareUpdate(Pod.Serial);
        _progress = ProgressOf(job, update);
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

    /// <summary>
    /// What is running right now, in order: Nexus's own part, then Service's as it last reported it, then the Pod's
    /// status alone — for a Service too old to list its running updates on a reconnect, until its next push.
    /// </summary>
    private Progress? ProgressOf(FirmwareJob? job, FirmwareUpdateInfo? update)
    {
        switch (job?.Stage)
        {
            case FirmwareJobStage.Downloading:
                return new Progress(T["Firmware_PhaseDownloading", job.Version], null);
            case FirmwareJobStage.Verifying:
                return new Progress(T["Firmware_PhaseChecking"], null);
            case FirmwareJobStage.Starting:
                return new Progress(T["Firmware_PhaseStarting"], null);
        }

        if (update is { } u && u.Phase is not (FirmwareUpdatePhase.Done or FirmwareUpdatePhase.Failed or FirmwareUpdatePhase.Cancelled))
        {
            var label = u.Phase switch
            {
                FirmwareUpdatePhase.WaitingForLoader => T["Firmware_PhaseWaitingForLoader"],
                FirmwareUpdatePhase.EnteringLoader => T["Firmware_PhaseEnteringLoader"],
                FirmwareUpdatePhase.Writing => T["Firmware_PhaseWriting", u.Version],
                FirmwareUpdatePhase.Verifying => T["Firmware_PhaseVerifying"],
                _ => T["Firmware_PhaseRestarting"],
            };
            return new Progress(label, u.Phase is FirmwareUpdatePhase.Writing or FirmwareUpdatePhase.Verifying ? u.Percent : null);
        }

        return Pod.Status is PodStatus.Updating or PodStatus.WaitingForLoader
            ? new Progress(T[StatusPresentation.For(Pod.Status).LabelKey], null)
            : null;
    }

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

    private sealed record Progress(string Label, int? Percent);

    /// <param name="Detail">The technical reason, for <see cref="Components.DevDetail"/>; never part of <paramref name="Text"/>.</param>
    private sealed record Outcome(string Tone, IconName Icon, string Text, bool CanRetry, string? Detail = null);
}
