using Auris.Contracts.Firmware;
using Auris.Contracts.Pipe;
using Auris.Service.Firmware;
using Auris.Service.Orchestration;
using Auris.Service.Tests.Firmware;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Auris.Service.Tests.Flows;

/// <summary>
/// docs/root/05-interoperability.md §5.8 and docs/service/06-entity-lifecycle.md §6.1 — a Pod is saved from its first handshake, Forget
/// takes it out of the file at once, and a saved Pod's loader shows the Pod in its loader only while its flash holds an Auris image.
/// </summary>
public class PodIdentityFlowTests
{
    private const string Pod = "POD-1";

    private static string NewDataDirectory() => Path.Combine(Path.GetTempPath(), "auris-tests", Guid.NewGuid().ToString("N"));

    private static void Arrive(AurisTestHost host, FakeLoaders loaders, string serial)
    {
        loaders.Add(serial);
        host.Services.GetRequiredService<IOrchestratorInbox>().Post(new LoaderArrived(serial, FakeLoaders.PathOf(serial), Composite: false));
    }

    [Fact]
    public async Task APodNobodyConfigured_IsSavedAtItsHandshake_AndSurvivesUnplugAndRestart()
    {
        var dataDirectory = NewDataDirectory();
        await using (var first = await AurisTestHost.StartAsync(h => h.Pods.PlugIn(Pod), dataDirectory))
        {
            await first.Events.WaitForPodStatusAsync(Pod, PodStatus.Orphaned);

            first.Pods.Unplug(Pod);
            await first.Events.WaitForPodStatusAsync(Pod, PodStatus.Disconnected);
        }

        await using var second = await AurisTestHost.StartAsync(dataDirectory: dataDirectory);
        Assert.Equal(PodStatus.Disconnected, (await second.GetPodAsync(Pod)).Status);
    }

    [Fact]
    public async Task ForgettingAConnectedPod_DropsItFromTheFileAtOnce_AndFromTheListWhenItLeaves()
    {
        var dataDirectory = NewDataDirectory();
        await using (var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn(Pod), dataDirectory))
        {
            await host.Events.WaitForPodStatusAsync(Pod, PodStatus.Orphaned);
            await host.RunOkAsync($"forget --serial {Pod}");

            Assert.DoesNotContain(Pod, await File.ReadAllTextAsync(Path.Combine(dataDirectory, "state.json")));
            Assert.Equal(PodStatus.Orphaned, (await host.GetPodAsync(Pod)).Status); // still connected, still listed

            host.Pods.Unplug(Pod);
            await host.Events.WaitForAsync(PipeEventNames.PodRemoved, d => d.GetProperty("id").GetString() == Pod);
        }

        // Nothing waited for shutdown: a fresh start knows nothing of it.
        await using var after = await AurisTestHost.StartAsync(dataDirectory: dataDirectory);
        Assert.Empty((PodInfo[])(await after.RunOkAsync("list-pods")).Data!);
    }

    [Fact]
    public async Task APodForgottenWhileConnected_IsSavedAgain_WhenStillConnectedAtTheNextStart()
    {
        var dataDirectory = NewDataDirectory();
        await using (var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn(Pod), dataDirectory))
        {
            await host.Events.WaitForPodStatusAsync(Pod, PodStatus.Orphaned);
            await host.RunOkAsync($"forget --serial {Pod}");
        }

        await using var next = await AurisTestHost.StartAsync(h => h.Pods.PlugIn(Pod), dataDirectory);
        await next.Events.WaitForPodStatusAsync(Pod, PodStatus.Orphaned);
        next.Pods.Unplug(Pod);
        await next.Events.WaitForPodStatusAsync(Pod, PodStatus.Disconnected);
    }

    [Fact]
    public async Task ASavedPodsLoader_WithAnAurisImage_ShowsThePodInItsLoader()
    {
        var loaders = new FakeLoaders();
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn(Pod), services: s => s.AddSingleton<ILoaderOpener>(loaders));
        await host.Events.WaitForPodStatusAsync(Pod, PodStatus.Orphaned);
        host.Pods.Unplug(Pod);
        await host.Events.WaitForPodStatusAsync(Pod, PodStatus.Disconnected);

        loaders.Add(Pod);
        loaders.Flash(Pod).Place(PodFlashLayout.SlotAOffset, TestImages.Image("0.9.0"));
        Arrive(host, loaders, Pod);

        await host.Events.WaitForPodStatusAsync(Pod, PodStatus.InLoader);
    }

    [Fact]
    public async Task ASavedPodsLoader_WithAnErasedFlash_LeavesThePodDisconnected_AndIsAPlainBoardInPodSetup()
    {
        var loaders = new FakeLoaders();
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn(Pod), services: s => s.AddSingleton<ILoaderOpener>(loaders));
        var owner = host.AddClient();
        await host.Events.WaitForPodStatusAsync(Pod, PodStatus.Orphaned);
        host.Pods.Unplug(Pod);
        await host.Events.WaitForPodStatusAsync(Pod, PodStatus.Disconnected);
        await host.RunOkAsync("start-pod-detection", owner.AsCaller());

        Arrive(host, loaders, Pod);

        // The candidate is listed once the board was read, so by then the Pod's status was decided too.
        var info = await owner.WaitForDataAsync(PipeEventNames.PodDetectionChanged, d => d.GetProperty("candidates").GetArrayLength() == 1);
        Assert.False(info.GetProperty("candidates")[0].GetProperty("isAurisPod").GetBoolean());
        Assert.Equal(PodStatus.Disconnected, (await host.GetPodAsync(Pod)).Status);
        Assert.Single(loaders.Flash(Pod).Reads, r => r.Address == PodFlashLayout.XipBase + PodFlashLayout.SlotAOffset); // read once for both
    }

    [Fact]
    public async Task AnUnknownBoardsLoader_IsNeverRead_OutsideDetection()
    {
        var loaders = new FakeLoaders();
        await using var host = await AurisTestHost.StartAsync(services: s => s.AddSingleton<ILoaderOpener>(loaders));

        Arrive(host, loaders, "1122334455667788");
        await host.RunOkAsync("list-pods"); // the arrival has been handled

        Assert.Empty(loaders.Flash("1122334455667788").Reads);
        Assert.Empty((PodInfo[])(await host.RunOkAsync("list-pods")).Data!);
    }
}
