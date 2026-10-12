using Auris.Contracts.Pipe;
using Auris.Contracts.Protocol;
using Auris.Service.Pods;
using Auris.Service.Settings;
using Auris.Service.Simulation;
using Auris.Service.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Auris.Service.Tests.Flows;

/// <summary>
/// docs/service/18-release-variants.md §18 (release variants) and docs/service/19-per-pod-overrides.md §19 (per-Pod tunables). The whole point of the design is
/// that availability is a property of the build, so this file asserts the opposite thing in each half: what the dev
/// surface does when it is compiled in, and that a normal release cannot so much as name it.
/// </summary>
public class DevSurfaceTests
{
    private static readonly string[] DevVerbs =
        ["force-resync", "inject-volume", "inject-mute", "get-pod-tunable", "set-pod-tunable", "reset-pod-tunable"];

    /// <summary>
    /// docs/service/10-security.md §10.2 — the half of the install-time bake that must hold in *every* build: the value is read live by the
    /// authorizer whether or not this build declares a setting for it. Only the ability to change it over the pipe
    /// is dev-only, which the two build-specific tests below cover from their own side.
    /// </summary>
    [Fact]
    public async Task BakedSecuritySetting_IsHonoured_EvenWhereNoDefinitionExposesIt()
    {
        await using var host = await AurisTestHost.StartAsync(
            seedSettings: new ServiceSettings { ChangeTimeoutMs = 1000, RequireActiveConsoleSession = false });

        Assert.False(host.Services.GetRequiredService<ISettingsManager>().Current.RequireActiveConsoleSession);
    }

#if AURIS_DEV_TOOLS

    [Fact]
    public async Task DevCommands_AreDeclared_AndNeedNoElevation()
    {
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"));

        var catalog = (IReadOnlyList<CommandInfo>)(await host.RunOkAsync("help")).Data!;

        foreach (var verb in DevVerbs)
        {
            Assert.Single(catalog, c => c.Verb == verb);
        }

        // There is no caller the router could refuse: force-resync — the one command that used to demand an elevated
        // session — now fails only for the reason the Pod's own state gives it, never for who asked (docs/service/18-release-variants.md §18.1).
        Assert.Equal(CommandStatus.Conflict, (await host.RunAsync("force-resync --serial POD-1")).Status);
    }

    [Fact]
    public async Task InjectVolume_ReachesThePodAsSetVolume_NotAsState()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1", buildType: PodBuildType.DevRelease);
            h.Audio.AddEndpoint("mic", "Mic", volume: 0.5f);
        });
        await host.RunOkAsync("pair --serial POD-1 --endpoint mic");

        await host.RunOkAsync("inject-volume --serial POD-1 --level 75");

        // docs/service/16-pod-protocol.md §16.1: the Pod is told to act as the user, so the frame is a SetVolume — never a narrower StateSync.
        Assert.Equal(VolumeScale.ToWire(0.75f), (await pod.NextAsync<SetVolume>()).Volume);

        await host.RunOkAsync("inject-mute --serial POD-1 --state on");
        Assert.Equal(1, (await pod.NextAsync<SetMute>()).Muted);
    }

    [Fact]
    public async Task Injection_DoesNotRequireAPairing_ButDoesRequireALiveSession()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h => pod = h.Pods.PlugIn("POD-1", buildType: PodBuildType.DevRelease));
        Assert.Equal(StateSyncFlags.None, (await pod.NextStateSyncAsync()).Flags); // orphaned, and that is fine

        await host.RunOkAsync("inject-volume --serial POD-1 --level 10");
        Assert.Equal(VolumeScale.ToWire(0.10f), (await pod.NextAsync<SetVolume>()).Volume);

        // Saved from its handshake (docs/service/06-entity-lifecycle.md §6.1), the unplugged Pod is offline rather than gone: no live session to inject into.
        host.Pods.Unplug("POD-1");
        await host.Events.WaitForPodStatusAsync("POD-1", PodStatus.Disconnected);

        Assert.NotEqual(CommandStatus.Ok, (await host.RunAsync("inject-volume --serial POD-1 --level 10")).Status);
    }

    /// <summary>
    /// docs/root/05-interoperability.md §5.7: injection is a developer tool on the Pod too, so a Pod whose Handshake says Release — or says
    /// nothing, as every Pod before protocol v4 — is refused it rather than sent a frame it drops.
    /// </summary>
    [Fact]
    public async Task Injection_IsRefused_ForAReleasePod()
    {
        SimulatedPodDevice pod = null!;
        await using var host = await AurisTestHost.StartAsync(h => pod = h.Pods.PlugIn("POD-1"));
        await pod.NextStateSyncAsync();

        var result = await host.RunAsync("inject-volume --serial POD-1 --level 10");

        Assert.Equal(CommandStatus.Conflict, result.Status);
        Assert.Contains("Release", result.Message);
        Assert.DoesNotContain(ControlMessageId.SetVolume, pod.ReceivedIds);
        Assert.Equal(CommandStatus.Conflict, (await host.RunAsync("inject-mute --serial POD-1 --state on")).Status);
    }

    [Fact]
    public async Task PodTunables_DefaultToTheFirmwaresOwn_AndReportNoSavedValue()
    {
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"));

        var all = (IReadOnlyList<PodTunableInfo>)(await host.RunOkAsync("get-pod-tunable --serial POD-1")).Data!;

        // The whole contract catalog (docs/root/05-interoperability.md §5.4), with its defaults and ranges.
        Assert.Equal(TunableCatalog.All.Count, all.Count);
        foreach (var tunable in all)
        {
            Assert.Null(tunable.Value); // docs/service/18-release-variants.md §18.2: nothing saved is the normal state, not a missing configuration
            Assert.Null(tunable.Adopted); // the simulated Pod has no Data channel, so no echo
            Assert.False(tunable.Delivered);
        }

        var resync = Assert.Single(all, t => t.Key == "resync-timeout-ms");
        Assert.Equal(("2000", 200d, 10000d, "link"), (resync.PodDefault, resync.Min, resync.Max, resync.Group));
        var arc = Assert.Single(all, t => t.Key == "arc-gap-tolerance-deg");
        Assert.Equal(("12", 0d, 44d, "input"), (arc.PodDefault, arc.Min, arc.Max, arc.Group));
    }

    [Fact]
    public async Task PodTunable_IsSavedPerPod_AndSurvivesRestart()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "auris-tests", Guid.NewGuid().ToString("N"));
        SimulatedPodDevice pod = null!;
        var host = await AurisTestHost.StartAsync(h =>
        {
            pod = h.Pods.PlugIn("POD-1");
            h.Pods.PlugIn("POD-2");
        }, dataDirectory);

        var saved = await host.RunOkAsync("set-pod-tunable --serial POD-1 --key resync-timeout-ms --value 3500");
        Assert.Equal("3500", ((PodTunableInfo)saved.Data!).Value);
        // The simulated Pod has no Data channel: nothing can carry the set, and the reply says when it would go.
        Assert.Contains("next connects", saved.Message);
        Assert.DoesNotContain(ControlMessageId.SetVolume, pod.ReceivedIds);

        var other = (IReadOnlyList<PodTunableInfo>)(await host.RunOkAsync("get-pod-tunable --serial POD-2")).Data!;
        Assert.All(other, t => Assert.Null(t.Value)); // per Pod, never one set shared by all of them

        await host.StopAsync();
        await host.DisposeAsync();

        await using var restarted = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"), dataDirectory);
        var reloaded = (PodTunableInfo)(await restarted.RunOkAsync("get-pod-tunable --serial POD-1 --key resync-timeout-ms")).Data!;
        Assert.Equal("3500", reloaded.Value);
    }

    [Fact]
    public async Task PodTunable_RejectsAValueTheFirmwareWouldHaveToClamp()
    {
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"));

        Assert.Equal(CommandStatus.InvalidArguments,
            (await host.RunAsync("set-pod-tunable --serial POD-1 --key resync-timeout-ms --value 10")).Status);
        Assert.Equal(CommandStatus.InvalidArguments,
            (await host.RunAsync("set-pod-tunable --serial POD-1 --key resync-timeout-ms --value 60000")).Status);
        Assert.Equal(CommandStatus.InvalidArguments,
            (await host.RunAsync("set-pod-tunable --serial POD-1 --key nonsense --value 1000")).Status);
    }

    [Fact]
    public async Task ResetPodTunable_ClearsOneOrAll_AndForgetTakesTheRestWithIt()
    {
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"));

        await host.RunOkAsync("set-pod-tunable --serial POD-1 --key resync-timeout-ms --value 3500");
        await host.RunOkAsync("set-pod-tunable --serial POD-1 --key resync-grace-ms --value 600");

        var cleared = (PodTunableInfo)(await host.RunOkAsync("reset-pod-tunable --serial POD-1 --key resync-grace-ms")).Data!;
        Assert.Null(cleared.Value);
        Assert.Equal("3500", ((PodTunableInfo)(await host.RunOkAsync("get-pod-tunable --serial POD-1 --key resync-timeout-ms")).Data!).Value);

        var all = (IReadOnlyList<PodTunableInfo>)(await host.RunOkAsync("reset-pod-tunable --serial POD-1")).Data!;
        Assert.All(all, t => Assert.Null(t.Value));

        // docs/service/06-entity-lifecycle.md §6.1, docs/service/19-per-pod-overrides.md §19: an override is a saved attribute, so forget drops it like any other.
        await host.RunOkAsync("set-pod-tunable --serial POD-1 --key resync-timeout-ms --value 3500");
        await host.RunOkAsync("forget --serial POD-1");
        Assert.All(
            (IReadOnlyList<PodTunableInfo>)(await host.RunOkAsync("get-pod-tunable --serial POD-1")).Data!,
            t => Assert.Null(t.Value));
    }

#else

    [Fact]
    public async Task NormalRelease_CannotEvenNameTheDevSurface()
    {
        await using var host = await AurisTestHost.StartAsync(h => h.Pods.PlugIn("POD-1"));

        var catalog = (IReadOnlyList<CommandInfo>)(await host.RunOkAsync("help")).Data!;

        foreach (var verb in DevVerbs)
        {
            Assert.DoesNotContain(catalog, c => c.Verb == verb);
            Assert.Equal(CommandStatus.UnknownCommand, (await host.RunAsync($"{verb} --serial POD-1")).Status);
        }

        // docs/service/10-security.md §10.2: the security control is baked, so the pipe offers no way to weaken it — not refused, absent.
        Assert.Equal(CommandStatus.NotFound,
            (await host.RunAsync("set-setting --key require-active-console-session --value false")).Status);
    }

#endif
}
