using System.Security.Cryptography;
using System.Text;
using Auris.Contracts.Pipe;
using Auris.Nexus.Client;
using Auris.Nexus.Firmware;
using Auris.Nexus.Settings;
using Auris.Nexus.State;
using Auris.Nexus.Tests.Infrastructure;
using Auris.Nexus.Updates;
using PodBuildType = Auris.Contracts.Protocol.PodBuildType;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auris.Nexus.Tests.Firmware;

/// <summary>
/// docs/nexus/11-updates.md §11 end to end on Nexus's side: what is offered to which Pod, the download checked against
/// the published checksums and staged in the connected Service's data directory, <c>update-firmware</c> sent with it,
/// and the notification that offers it all.
/// </summary>
public sealed class FirmwareUpdateFlowTests : IAsyncDisposable
{
    private static readonly string Channel = PodRelease.DevChannel ? "-dev" : "";
    private static readonly string Tag = $"pod-v0.7.0{Channel}-beta.1";
    private static readonly string ImageName = $"Auris.Pod-0.7.0{Channel}-beta.1.uf2";
    private static readonly byte[] Image = Encoding.ASCII.GetBytes("pretend this is a UF2");

    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), $"auris-nexus-fw-{Guid.NewGuid():N}");
    private readonly List<IAsyncDisposable> _disposables = [];
    private readonly List<IDisposable> _disposablesSync = [];

    private sealed record Rig(FakeService Service, NexusClient Client, NexusState State, FirmwareCatalog Catalog,
        FirmwareUpdateCoordinator Coordinator, NotificationCenter Notifications, PodCreationBoards Creating);

    private static PodInfo Pod(string firmware, PodStatus status = PodStatus.Paired, string serial = "POD-1") =>
        Fixtures.Pod(serial, status: status) with { FirmwareVersion = firmware, BuildType = PodRelease.DevChannel ? PodBuildType.DevRelease : PodBuildType.Release };

    private async Task<Rig> StartAsync(FakeGitHub github, params PodInfo[] pods)
    {
        var service = new FakeService()
            .On("status", Fixtures.Ready())
            .On("list-pods", pods)
            .On("list-audio", Array.Empty<AudioInfo>())
            .On("describe-environment", new EnvironmentInfo("Debug", true, true, true, "pipe", _dataDirectory, "", "", "", true, true, false))
            .On("update-firmware", line => new FirmwareUpdateInfo("POD-1", FirmwareUpdatePhase.EnteringLoader, "0.7.0", null, null))
            .On("cancel-firmware-update", (object?)null);
        service.Start();

        var client = Fixtures.Client(service);
        var state = new NexusState(client, NullLogger<NexusState>.Instance);
        var source = github.Source();
        var updates = new UpdateChecker(
            source,
            state,
            new LocalSettingsStore(Path.Combine(_dataDirectory, "settings.json"), NullLogger<LocalSettingsStore>.Instance),
            new UpdateCache(Path.Combine(_dataDirectory, "update-cache.json"), NullLogger<UpdateCache>.Instance),
            new UpdateEnvironment(default, null, PodRelease.DevChannel, () => [], 4),
            TimeProvider.System,
            NullLogger<UpdateChecker>.Instance);
        var catalog = new FirmwareCatalog(updates);
        var coordinator = new FirmwareUpdateCoordinator(client, state, catalog, source, NullLogger<FirmwareUpdateCoordinator>.Instance);
        var notifications = new NotificationCenter();
        var creating = new PodCreationBoards();
        var progress = new FirmwareProgress(state, coordinator);
        var notifier = new FirmwareUpdateNotifier(state, catalog, coordinator, notifications, creating, progress);

        _disposables.Add(service);
        _disposables.Add(client);
        _disposablesSync.AddRange([state, source, updates, catalog, coordinator, progress, notifier]);

        await client.ConnectAsync();
        await catalog.CheckAsync();
        return new Rig(service, client, state, catalog, coordinator, notifications, creating);
    }

    private static FakeGitHub Published(byte[]? sumsFor = null)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(sumsFor ?? Image));
        return new FakeGitHub().Release(Tag, false,
            (ImageName, Image),
            ("SHA256SUMS.txt", Encoding.ASCII.GetBytes($"{hash}  {ImageName}\n")));
    }

    [Fact]
    public async Task ANewerRelease_IsOfferedToAnOlderPod_AndNotToOneAlreadyOnIt()
    {
        var rig = await StartAsync(Published(), Pod("0.6.0"), Pod("0.7.0", serial: "POD-2"));

        Assert.Equal(UpdateCheckState.Ready, rig.Catalog.CheckState);
        Assert.Equal(Tag, rig.Catalog.OfferFor(rig.State.FindPod("POD-1")!)?.Tag);
        Assert.Null(rig.Catalog.OfferFor(rig.State.FindPod("POD-2")!));
    }

    [Fact]
    public async Task ABoardInCreatePod_IsOfferedNothing_WhileAnotherPodStillIs_AndItsOfferReturnsWhenTheDialogCloses()
    {
        var rig = await StartAsync(Published(), Pod("0.6.0", PodStatus.InLoader), Pod("0.6.0", serial: "POD-2"));
        Assert.Equal(2, rig.Notifications.Active.Count); // both are behind 0.7.0

        rig.Creating.Set(["POD-1"]);

        var left = Assert.Single(rig.Notifications.Active);
        Assert.Equal("firmware/POD-2", left.ConditionKey);

        rig.Creating.Clear();

        Assert.Equal(2, rig.Notifications.Active.Count);
    }

    [Fact]
    public async Task APodInItsLoader_CanBeReinstalled_ButIsNotNotified_WhenItReportedTheLatest()
    {
        var rig = await StartAsync(Published(), Pod("0.7.0", PodStatus.InLoader));
        var pod = rig.State.FindPod("POD-1")!;

        Assert.Equal(Tag, rig.Catalog.RecoveryFor(pod)?.Tag);
        Assert.Null(rig.Catalog.OfferFor(pod));
        Assert.Empty(rig.Notifications.Active);
    }

    [Fact]
    public async Task APodInItsLoader_IsStillNotified_WhenItReportedAnOlderVersion()
    {
        var rig = await StartAsync(Published(), Pod("0.6.0", PodStatus.InLoader));

        Assert.Equal("firmware/POD-1", Assert.Single(rig.Notifications.Active).ConditionKey);
    }

    [Fact]
    public async Task ARefusedList_IsAFailedCheck_AndOffersNothing()
    {
        var rig = await StartAsync(Refused(Published()), Pod("0.6.0"));

        Assert.Equal(UpdateCheckState.Failed, rig.Catalog.CheckState);
        Assert.Null(rig.Catalog.OfferFor(rig.State.FindPod("POD-1")!));
        Assert.Empty(rig.Notifications.Active);
    }

    [Fact]
    public async Task Update_StagesTheVerifiedImage_AsksServiceToInstallIt_ThenDeletesIt()
    {
        var folder = Path.Combine(_dataDirectory, "firmware");
        string[] stagedWhenAsked = [];
        byte[]? contentWhenAsked = null;
        var rig = await StartAsync(Published(), Pod("0.6.0"));
        rig.Service.On("update-firmware", line =>
        {
            // What Service would read while answering.
            stagedWhenAsked = Directory.GetFiles(folder);
            contentWhenAsked = File.ReadAllBytes(stagedWhenAsked.Single());
            return new FirmwareUpdateInfo("POD-1", FirmwareUpdatePhase.EnteringLoader, "0.7.0", null, null);
        });

        await rig.Coordinator.UpdateAsync("POD-1");

        var staged = Assert.Single(stagedWhenAsked);
        Assert.Equal(".uf2", Path.GetExtension(staged));
        Assert.True(Guid.TryParseExact(Path.GetFileNameWithoutExtension(staged), "N", out _));
        Assert.Equal(Image, contentWhenAsked);
        Assert.Contains(rig.Service.Received, line =>
            line.StartsWith("update-firmware", StringComparison.Ordinal)
            && line.Contains("--serial POD-1") && line.Contains("--version 0.7.0") && line.Contains(Path.GetFileName(staged)));
        Assert.Empty(Directory.GetFiles(folder));
        Assert.Null(rig.Coordinator.JobFor("POD-1"));
        Assert.Equal(FirmwareUpdatePhase.EnteringLoader, rig.State.FindFirmwareUpdate("POD-1")?.Phase);
    }

    [Fact]
    public async Task Setup_StagesTheVerifiedImage_AsksServiceToCreateThePod_ThenDeletesIt()
    {
        var folder = Path.Combine(_dataDirectory, "firmware");
        string[] stagedWhenAsked = [];
        var rig = await StartAsync(Published());
        rig.Service.On("setup-pod", line =>
        {
            stagedWhenAsked = Directory.GetFiles(folder);
            return new FirmwareUpdateInfo("BOARD-1", FirmwareUpdatePhase.Erasing, "0.7.0", 0, null);
        });

        await rig.Coordinator.SetupAsync("BOARD-1", Assert.Single(rig.Catalog.Creatable(PodRelease.DevChannel)));

        var staged = Assert.Single(stagedWhenAsked);
        Assert.Contains(rig.Service.Received, line =>
            line.StartsWith("setup-pod", StringComparison.Ordinal)
            && line.Contains("--serial BOARD-1") && line.Contains("--version 0.7.0") && line.Contains(Path.GetFileName(staged)));
        Assert.DoesNotContain(rig.Service.Received, line => line.StartsWith("update-firmware", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(folder));
        Assert.Equal(FirmwareUpdatePhase.Erasing, rig.State.FindFirmwareUpdate("BOARD-1")?.Phase);
    }

    [Fact]
    public async Task ASetupWhoseImageDoesNotMatchItsChecksum_NeverReachesService()
    {
        var rig = await StartAsync(Published(sumsFor: Encoding.ASCII.GetBytes("something else")));

        await rig.Coordinator.SetupAsync("BOARD-1", Assert.Single(rig.Catalog.Creatable(PodRelease.DevChannel)));

        Assert.Equal("Firmware_ErrorChecksum", rig.Coordinator.JobFor("BOARD-1")?.ErrorKey);
        Assert.DoesNotContain(rig.Service.Received, line => line.StartsWith("setup-pod", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheFirstConnection_SweepsLeftoversFromAnEarlierRun()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dataDirectory, "firmware")).FullName;
        File.WriteAllText(Path.Combine(folder, "0123.part"), "interrupted");
        File.WriteAllText(Path.Combine(folder, "Auris.Pod-0.6.0-dev-beta.1.uf2"), "kept by an older Nexus");

        await StartAsync(Published(), Pod("0.6.0"));

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (Directory.GetFiles(folder).Length > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.Empty(Directory.GetFiles(folder));
    }

    [Fact]
    public async Task AnImageThatDoesNotMatchItsChecksum_IsNeverHandedToService()
    {
        var rig = await StartAsync(Published(sumsFor: Encoding.ASCII.GetBytes("something else")), Pod("0.6.0"));

        await rig.Coordinator.UpdateAsync("POD-1");

        var job = rig.Coordinator.JobFor("POD-1");
        Assert.Equal(FirmwareJobStage.Failed, job?.Stage);
        Assert.Equal("Firmware_ErrorChecksum", job?.ErrorKey);
        Assert.DoesNotContain(rig.Service.Received, line => line.StartsWith("update-firmware", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(Path.Combine(_dataDirectory, "firmware")));
    }

    [Fact]
    public async Task ServicesProgress_IsPushedIntoTheMirror()
    {
        var rig = await StartAsync(Published(), Pod("0.6.0"));
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.State.Changed += () =>
        {
            if (rig.State.FindFirmwareUpdate("POD-1")?.Percent == 42)
            {
                arrived.TrySetResult();
            }
        };

        await rig.Service.PublishAsync(PipeEventNames.FirmwareUpdateChanged, new FirmwareUpdateInfo("POD-1", FirmwareUpdatePhase.Writing, "0.7.0", 42, null));
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AReconnect_RestoresTheProgressOfAnUpdateStillRunning()
    {
        var rig = await StartAsync(Published(), Pod("0.6.0", PodStatus.Updating));
        Assert.Null(rig.State.FindFirmwareUpdate("POD-1")); // this Service lists none yet: the old-Service fallback
        rig.Service.On("list-firmware-updates", new[] { new FirmwareUpdateInfo("POD-1", FirmwareUpdatePhase.Writing, "0.7.0", 42, null) });

        rig.State.Apply(await rig.Client.HydrateAsync());

        var update = rig.State.FindFirmwareUpdate("POD-1");
        Assert.Equal(FirmwareUpdatePhase.Writing, update?.Phase);
        Assert.Equal(42, update?.Percent);
    }

    [Fact]
    public async Task APodMidUpdate_StaysOnTheDashboard()
    {
        var rig = await StartAsync(Published(), Pod("0.6.0", PodStatus.Updating) with { Connected = false });

        Assert.Single(rig.State.LivePods);
    }

    [Fact]
    public async Task TheNotification_IsAConditionWithUpdate_ThatResolvesOnceThePodRunsIt()
    {
        var rig = await StartAsync(Published(), Pod("0.6.0"));

        var active = Assert.Single(rig.Notifications.Active);
        Assert.Equal("Notify_FirmwareAvailable", active.Title.Key);
        Assert.Equal(["0.7.0", "Desk Pod"], active.Title.Args);
        Assert.Equal("Notify_UpdateFirmware", active.Action?.Label.Key);

        var resolved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Notifications.Changed += () =>
        {
            if (!rig.Notifications.HasActive)
            {
                resolved.TrySetResult();
            }
        };
        await rig.Service.PublishAsync(PipeEventNames.PodChanged, Pod("0.7.0"));
        await resolved.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("Notify_FirmwareInstalled", Assert.Single(rig.Notifications.History).ResolvedTitle?.Key);
    }

    /// <summary>The notification carries the update as a live operation: progress while it runs, Update again when it stops.</summary>
    [Fact]
    public async Task TheNotification_FollowsTheUpdate_ThroughItsOperation()
    {
        var rig = await StartAsync(Published(), Pod("0.6.0"));
        var operation = Assert.Single(rig.Notifications.Active).Operation;
        Assert.NotNull(operation);
        Assert.Null(operation.Current);

        async Task PublishAndWait(FirmwareUpdateInfo update, Func<OperationProgress?, bool> reached)
        {
            var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Handler()
            {
                if (reached(operation.Current))
                {
                    seen.TrySetResult();
                }
            }

            operation.Changed += Handler;
            try
            {
                await rig.Service.PublishAsync(PipeEventNames.FirmwareUpdateChanged, update);
                await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                operation.Changed -= Handler;
            }
        }

        await PublishAndWait(new FirmwareUpdateInfo("POD-1", FirmwareUpdatePhase.Writing, "0.7.0", 42, null), p => p?.Percent == 42);
        Assert.Equal(new NotificationText("Firmware_PhaseWriting", "0.7.0"), operation.Current!.Label);
        Assert.Same(operation, Assert.Single(rig.Notifications.Active).Operation); // the same channel, not a re-raised copy

        await PublishAndWait(new FirmwareUpdateInfo("POD-1", FirmwareUpdatePhase.Failed, "0.7.0", null, "boom"), p => p is null);
        Assert.Equal("Notify_UpdateFirmware", Assert.Single(rig.Notifications.Active).Action?.Label.Key);
    }

    [Fact]
    public async Task AForgottenPod_WithdrawsItsNotification_RatherThanResolvingIt()
    {
        var rig = await StartAsync(Published(), Pod("0.6.0"));
        Assert.Single(rig.Notifications.Active);

        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Notifications.Changed += () =>
        {
            if (!rig.Notifications.HasActive)
            {
                gone.TrySetResult();
            }
        };
        await rig.Service.PublishAsync(PipeEventNames.PodRemoved, new RemovedInfo("POD-1"));
        await gone.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(rig.Notifications.History);
    }

    /// <summary>docs/root/05-interoperability.md §5.7: one tag carries both builds, and each Pod is offered the image of the build it runs.</summary>
    private static FakeGitHub Refused(FakeGitHub github)
    {
        github.Refusal = System.Net.HttpStatusCode.Forbidden;
        return github;
    }

    private static FakeGitHub PublishedBothBuilds()
    {
        var normal = "Auris.Pod-0.7.0-beta.1.uf2";
        var dev = "Auris.Pod-0.7.0-dev-beta.1.uf2";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Image));
        return new FakeGitHub().Release("pod-v0.7.0-beta.1", false,
            (normal, Image),
            (dev, Image),
            ("SHA256SUMS.txt", Encoding.ASCII.GetBytes($"{hash}  {normal}\n{hash}  {dev}\n")));
    }

    [Fact]
    public async Task AReleasePod_IsOfferedTheNormalBuild_WhicheverNexus()
    {
        var rig = await StartAsync(PublishedBothBuilds(), Pod("0.6.0") with { BuildType = PodBuildType.Release });
        var pod = rig.State.FindPod("POD-1")!;

        Assert.Equal("Auris.Pod-0.7.0-beta.1.uf2", rig.Catalog.OfferFor(pod)?.Image.Name);
        Assert.False(rig.Catalog.LeavesDevBuild(pod));
    }

    [Fact]
    public async Task APodThatReportsNoBuild_IsTreatedAsRelease()
    {
        var rig = await StartAsync(PublishedBothBuilds(), Pod("0.6.0") with { BuildType = null });
        var pod = rig.State.FindPod("POD-1")!;

        Assert.Equal("Auris.Pod-0.7.0-beta.1.uf2", rig.Catalog.OfferFor(pod)?.Image.Name);
        Assert.False(rig.Catalog.LeavesDevBuild(pod));
    }

    /// <summary>A Dev-Release Nexus keeps a Dev-Release Pod on its build; a normal one offers the normal build and says the Pod leaves its own.</summary>
    [Fact]
    public async Task ADevReleasePod_KeepsItsBuild_OnlyWhereTheNexusHasThatBuild()
    {
        var rig = await StartAsync(PublishedBothBuilds(), Pod("0.6.0") with { BuildType = PodBuildType.DevRelease });
        var pod = rig.State.FindPod("POD-1")!;

        Assert.Equal(PodRelease.DevChannel ? "Auris.Pod-0.7.0-dev-beta.1.uf2" : "Auris.Pod-0.7.0-beta.1.uf2", rig.Catalog.OfferFor(pod)?.Image.Name);
        Assert.Equal(!PodRelease.DevChannel, rig.Catalog.LeavesDevBuild(pod));
    }

    /// <summary>Create Pod lists either build in a Dev-Release Nexus, the normal one only elsewhere.</summary>
    [Fact]
    public async Task CreatePod_ListsTheDevBuild_OnlyInADevReleaseNexus()
    {
        var rig = await StartAsync(PublishedBothBuilds());

        Assert.Equal("Auris.Pod-0.7.0-beta.1.uf2", Assert.Single(rig.Catalog.Creatable(devChannel: false)).Image.Name);
        Assert.Equal(
            PodRelease.DevChannel ? "Auris.Pod-0.7.0-dev-beta.1.uf2" : "Auris.Pod-0.7.0-beta.1.uf2",
            Assert.Single(rig.Catalog.Creatable(devChannel: true)).Image.Name);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var disposable in _disposablesSync)
        {
            disposable.Dispose();
        }

        foreach (var disposable in _disposables)
        {
            await disposable.DisposeAsync();
        }

        if (Directory.Exists(_dataDirectory))
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }
}
