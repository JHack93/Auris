using System.Diagnostics.CodeAnalysis;
using System.IO.Pipes;
using System.Text.Json;
using Auris.Contracts.Pipe;
using Auris.Service.Commands;
using Auris.Service.Hosting;
using Auris.Service.Orchestration;
using Auris.Service.Persistence;
using Auris.Service.Pipe;
using Auris.Service.Settings;
using Auris.Service.Simulation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Auris.Service.Tests.Infrastructure;

/// <summary>
/// Runs the real Auris Service composition (same <see cref="ServiceCollectionExtensions.AddAurisService"/> graph as
/// production) in-process with simulated backends, an isolated data directory and a unique pipe name.
/// </summary>
public sealed class AurisTestHost : IAsyncDisposable
{
    private readonly IHost _host;
    private bool _stopped;

    private AurisTestHost(IHost host, string dataDirectory, string pipeName)
    {
        _host = host;
        DataDirectory = dataDirectory;
        PipeName = pipeName;
        Events = new EventRecorder();
        host.Services.GetRequiredService<UiPipeRegistry>().Register(Events);
    }

    public string DataDirectory { get; }

    public string PipeName { get; }

    public EventRecorder Events { get; }

    public IServiceProvider Services => _host.Services;

    public SimulatedPodDiscovery Pods => Services.GetRequiredService<SimulatedPodDiscovery>();

    public SimulatedAudioSystem Audio => Services.GetRequiredService<SimulatedAudioSystem>();

    public Task Ready => Services.GetRequiredService<BootstrapCoordinator>().Ready.WaitAsync(TimeSpan.FromSeconds(10));

    public static async Task<AurisTestHost> StartAsync(
        Action<AurisTestHost>? arrange = null,
        string? dataDirectory = null,
        TimeProvider? timeProvider = null,
        IPersistenceManager? persistence = null,
        bool waitUntilReady = true,
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? services = null,
        ServiceSettings? seedSettings = null)
    {
        dataDirectory ??= Path.Combine(Path.GetTempPath(), "auris-tests", Guid.NewGuid().ToString("N"));
        var pipeName = $"Auris.Test.{Guid.NewGuid():N}";

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = "Test" });
        var configuration = new Dictionary<string, string?>
        {
            ["Auris:DataDirectory"] = dataDirectory,
            ["Auris:Pipe:Name"] = pipeName,
            ["Auris:Simulation:Enabled"] = "true",
            // Never open a physical Pod plugged into the machine running the tests; USB tests opt back in with fakes.
            ["Auris:Pod:UsbEnabled"] = "false",
            // Likewise never touch the machine's real audio endpoints; Core Audio tests opt back in with a fake native seam.
            ["Auris:Audio:CoreAudioEnabled"] = "false",
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            configuration[key] = value;
        }

        builder.Configuration.AddInMemoryCollection(configuration);

        // change-timeout-ms is now a runtime setting (docs/service/03-macro-architecture.md §3.8.1), not deployment configuration — seed settings.json
        // directly so SettingsManager picks up a short, deterministic timeout on its own startup load. `seedSettings`
        // lets a test write the whole file instead, which is also how Auris Setup will bake an install-time choice
        // (docs/service/10-security.md §10.2) — the only way to reach a setting whose definition this build does not carry.
        var paths = new AurisPaths(dataDirectory);
        Directory.CreateDirectory(paths.Root);
        var seed = seedSettings ?? new ServiceSettings { ChangeTimeoutMs = 1000 };
        await File.WriteAllTextAsync(paths.SettingsFile, JsonSerializer.Serialize(seed, PipeProtocol.JsonOptions));

        // Registered before AddAurisService, which only TryAdds these.
        services?.Invoke(builder.Services);
        builder.Services.TryAddSingleton<IPipeClientAuthorizer, AllowAllAuthorizer>();
        if (timeProvider is not null)
        {
            builder.Services.AddSingleton(timeProvider);
        }

        if (persistence is not null)
        {
            builder.Services.AddSingleton(persistence);
        }

        builder.Services.AddAurisService(builder.Configuration);

        var testHost = new AurisTestHost(builder.Build(), dataDirectory, pipeName);
        arrange?.Invoke(testHost); // devices present before start are found by bootstrap enumeration
        await testHost._host.StartAsync();
        if (waitUntilReady)
        {
            await testHost.Ready;
        }

        return testHost;
    }

    public Task<CommandResult> RunAsync(string commandLine) => RunAsync(commandLine, new TestCaller());

    /// <summary>
    /// Runs a command as a specific session. `trace` (docs/service/20-trace-stream.md §20.4) subscribes whichever session sends it, so a test that wants
    /// trace events delivered to a recorder sends the command as that recorder: <c>RunAsync(line, recorder.AsCaller())</c>.
    /// </summary>
    public Task<CommandResult> RunAsync(string commandLine, ICommandCaller caller)
    {
        if (!CommandParser.TryParse(commandLine, out var command, out var error))
        {
            throw new ArgumentException(error, nameof(commandLine));
        }

        return Services.GetRequiredService<ICommandDispatcher>()
            .DispatchAsync(command, caller, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(5));
    }

    public Task<CommandResult> RunOkAsync(string commandLine) => RunOkAsync(commandLine, new TestCaller());

    public async Task<CommandResult> RunOkAsync(string commandLine, ICommandCaller caller)
    {
        var result = await RunAsync(commandLine, caller);
        Assert.True(result.IsOk, $"'{commandLine}' failed: {result.Status} {result.Message}");
        return result;
    }

    /// <summary>A second in-process JSON client, for tests about what one session receives that another does not.</summary>
    public EventRecorder AddClient()
    {
        var recorder = new EventRecorder();
        Services.GetRequiredService<UiPipeRegistry>().Register(recorder);
        return recorder;
    }

    public async Task<PodInfo> GetPodAsync(string serial)
    {
        var result = await RunOkAsync("list-pods");
        return Assert.Single((PodInfo[])result.Data!, p => p.Serial == serial);
    }

    public async Task<NamedPipeClientStream> ConnectAsync()
    {
        var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(5000);
        return client;
    }

    public async Task StopAsync()
    {
        if (!_stopped)
        {
            _stopped = true;
            await _host.StopAsync(TimeSpan.FromSeconds(15));
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _host.Dispose();
    }

    private sealed class AllowAllAuthorizer : IPipeClientAuthorizer
    {
        public bool IsAllowed(NamedPipeServerStream pipe, [NotNullWhen(false)] out ConnectionRejectedInfo? rejection)
        {
            rejection = null;
            return true;
        }
    }
}

public sealed class TestCaller(Guid? id = null) : ICommandCaller
{
    public string Description => "test";

    /// <summary>Stable per instance, so a test driving `trace` (docs/service/20-trace-stream.md §20.4) subscribes one identifiable "session".</summary>
    public Guid Id { get; } = id ?? Guid.NewGuid();
}
