using Auris.PodTestBench.Service;
using Auris.PodTestBench.Suite;
using Xunit.Abstractions;

namespace Auris.PodTestBench.Tests;

/// <summary>
/// Every suite scenario that needs no real Pod, against a fresh in-process Virtual Pod with its probe and a simulated
/// finger — so the suite runs in the normal test run, and a firmware change Virtual Pod mirrors is caught there.
/// </summary>
public sealed class SuiteTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly VirtualPodRig _rig = new();

    public static TheoryData<string> Scenarios() =>
        new(PodScenarios.All.Where(s => s.Target == ScenarioTarget.Any).Select(s => s.Name));

    public Task InitializeAsync() => _rig.InitializeAsync();

    public Task DisposeAsync() => _rig.DisposeAsync();

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Scenario_Passes_OnAVirtualPod(string name)
    {
        using var service = new ServiceHelper(_rig.Bench);
        var runner = new SuiteRunner(_rig.Bench, service, new SuiteEnvironment(Probe: _rig, Hand: _rig));

        var report = await runner.RunAsync(PodScenarios.Select([name]));

        var scenario = Assert.Single(report.Scenarios);
        output.WriteLine(scenario.ToJson().ToJsonString());
        Assert.True(scenario.Status == ScenarioReport.Passed, $"{name} {scenario.Status}: {scenario.Error}");
        Assert.DoesNotContain(scenario.Steps, s => s.Outcome == "skipped");
    }

    [Fact]
    public async Task RealPodScenarios_AreSkipped_OnAVirtualPod()
    {
        using var service = new ServiceHelper(_rig.Bench);
        var report = await new SuiteRunner(_rig.Bench, service, new SuiteEnvironment()).RunAsync(PodScenarios.Select(["loader-entry", "trial-boot-fallback"]));

        Assert.All(report.Scenarios, s => Assert.Equal(ScenarioReport.Skipped, s.Status));
        Assert.True(report.Ok);
    }

    [Fact]
    public async Task ARun_PutsThePoliciesBack()
    {
        using var service = new ServiceHelper(_rig.Bench);
        service.EnableAll();
        var before = service.Policies;

        await new SuiteRunner(_rig.Bench, service, new SuiteEnvironment(Probe: _rig, Hand: _rig)).RunAsync(PodScenarios.Select(["handshake-rejected"]));

        Assert.Equal(before, service.Policies);
    }
}
