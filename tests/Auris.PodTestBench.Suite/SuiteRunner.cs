using System.Text.Json.Nodes;
using Auris.PodTestBench.Service;
using Auris.PodTestBench.Tracing;

namespace Auris.PodTestBench.Suite;

/// <summary>A run of several scenarios: each one's report, and the counts.</summary>
public sealed record SuiteReport(IReadOnlyList<ScenarioReport> Scenarios)
{
    public bool Ok => Scenarios.All(s => s.Status != ScenarioReport.Failed);

    public JsonObject ToJson() => new()
    {
        ["ok"] = Ok,
        ["passed"] = Scenarios.Count(s => s.Status == ScenarioReport.Passed),
        ["failed"] = Scenarios.Count(s => s.Status == ScenarioReport.Failed),
        ["skipped"] = Scenarios.Count(s => s.Status == ScenarioReport.Skipped),
        ["scenarios"] = new JsonArray(Scenarios.Select(s => (JsonNode?)s.ToJson()).ToArray()),
    };
}

/// <summary>
/// Runs scenarios one after another on an attached bench. Each starts from the same baseline — every helper policy off,
/// no shaping, the Control IN pipe read, the invariant checker on and cleared — and the front end's own settings are put
/// back when the run ends. A scenario passes when every step held and the checker found nothing.
/// </summary>
public sealed class SuiteRunner(PodBench bench, ServiceHelper service, SuiteEnvironment environment)
{
    public async Task<SuiteReport> RunAsync(IEnumerable<Scenario> scenarios, CancellationToken cancellationToken = default)
    {
        var policies = service.Policies;
        var checks = bench.ChecksEnabled;
        var reports = new List<ScenarioReport>();
        try
        {
            foreach (var scenario in scenarios)
            {
                cancellationToken.ThrowIfCancellationRequested();
                reports.Add(await RunOneAsync(scenario));
            }
        }
        finally
        {
            service.Policies = policies;
            bench.EnableChecks(checks);
        }

        return new SuiteReport(reports);
    }

    private async Task<ScenarioReport> RunOneAsync(Scenario scenario)
    {
        bench.Trace.Write(TraceLayer.Bench, "scenario", $"{scenario.Name}: {scenario.Purpose}");
        var context = new ScenarioContext(bench, service, environment);
        var start = bench.Trace.NowMs;
        var from = bench.Cursor;

        string status;
        string? error = null;
        if (scenario.Target == ScenarioTarget.RealPod && !context.IsRealPod)
        {
            status = ScenarioReport.Skipped;
            error = $"needs a real Pod; the bench is on {bench.Transport?.Kind ?? "no transport"}";
        }
        else
        {
            try
            {
                Baseline();
                await scenario.Body(context);
                status = ScenarioReport.Passed;
            }
            catch (ScenarioSkippedException ex)
            {
                status = ScenarioReport.Skipped;
                error = ex.Message;
            }
            catch (Exception ex) when (ex is BenchException or IOException)
            {
                status = ScenarioReport.Failed;
                error = ex.Message;
            }
        }

        var violations = bench.ChecksEnabled ? bench.Checker.Violations.ToArray() : [];
        if (status == ScenarioReport.Passed && violations.Length > 0)
        {
            status = ScenarioReport.Failed;
            error = $"{violations.Length} invariant violation(s), the first: {violations[0].Rule}: {violations[0].Text}";
        }

        bench.Trace.Write(TraceLayer.Bench, "scenario", $"{scenario.Name}: {status}{(error is null ? "" : $" ({error})")}");
        return new ScenarioReport(scenario.Name, status, error, bench.Trace.NowMs - start, from, bench.Cursor, context.Steps, violations);
    }

    private void Baseline()
    {
        service.DisableAll();
        if (bench.Shaper.Clear() is { } held)
        {
            bench.Trace.Write(TraceLayer.Frame, "dropped", $"{held.Name}: was held when the suite cleared the shaping");
        }

        if (bench.Transport is { } transport && !bench.ReadingPipes().Contains(transport.ControlIn))
        {
            bench.StartReading(transport.ControlIn);
        }

        bench.EnableChecks(true);
        bench.Checker.Reset();
    }
}
