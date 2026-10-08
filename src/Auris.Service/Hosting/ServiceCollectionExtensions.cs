using Auris.Service.Audio;
using Auris.Service.Commands;
using Auris.Service.Diagnostics;
using Auris.Service.Discovery;
using Auris.Service.Discovery.CoreAudio;
#if AURIS_DEBUG_BRIDGE
using Auris.Service.Discovery.DebugBridge;
#endif
using Auris.Service.Discovery.Usb;
using Auris.Service.Firmware;
using Auris.Service.Orchestration;
using Auris.Service.Persistence;
using Auris.Service.Pipe;
using Auris.Service.Pods;
using Auris.Service.Settings;
using Auris.Service.Simulation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Auris.Service.Hosting;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Composition root for everything except the process-level concerns (Windows Service lifetime, Serilog),
    /// so tests build the exact same graph. The hardware backends are the only thing chosen here — once (docs/service/09-debug-bridge.md §9).
    /// </summary>
    public static IServiceCollection AddAurisService(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AurisOptions>().Bind(configuration.GetSection(AurisOptions.SectionName));
        services.AddOptions<HostOptions>()
            .Configure<IOptions<AurisOptions>>((host, auris) => host.ShutdownTimeout = auris.Value.ShutdownTimeout);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<AurisPaths>();
        services.TryAddSingleton<ServiceDiagnostics>();
        services.TryAddSingleton<TraceSubscriptions>();
        services.TryAddSingleton<IPersistenceManager, JsonFilePersistenceManager>();
        services.TryAddSingleton<IPipeClientAuthorizer, ActiveConsoleSessionAuthorizer>();

        // No-op by default (dev console, tests); Program.cs replaces this with a real SCM-backed one (docs/service/08-shutdown.md §8) only
        // when actually running as a Windows Service — a process-level concern, so it stays out of this root.
        services.TryAddSingleton<IShutdownCheckpoint, NullShutdownCheckpoint>();

        // Mailbox + bootstrap rendezvous (no dependencies: breaks the Orchestrator <-> PodLink cycle).
        services.AddSingleton<OrchestratorMailbox>();
        services.AddSingleton<IOrchestratorInbox>(sp => sp.GetRequiredService<OrchestratorMailbox>());
        services.AddSingleton<ICommandDispatcher>(sp => sp.GetRequiredService<OrchestratorMailbox>());
        services.AddSingleton<BootstrapCoordinator>();

        // Orchestrator sub-modules (orchestrator-thread only).
        services.AddSingleton<PodLinkFactory>();
        services.AddSingleton<AurisPairFactory>();
        services.AddSingleton<DeviceRegistry>();
        services.AddSingleton<PairingManager>();
        services.AddSingleton<FirmwareUpdateManager>();
        services.AddSingleton<LoaderInspector>();
        services.AddSingleton<PodSetupManager>();
        services.AddSingleton<AssociationArbiter>();
        services.AddSingleton<EventPublisher>();
        services.AddSingleton<CommandRouter>();

        // Pipe transport.
        services.AddSingleton<UiPipeRegistry>();
        services.AddSingleton<IEventBroadcaster>(sp => sp.GetRequiredService<UiPipeRegistry>());
        services.AddSingleton<ITraceBroadcaster>(sp => sp.GetRequiredService<UiPipeRegistry>());
        services.AddSingleton<PipeServerFactory>();

        AddBackends(services, configuration);

        // Hosted services: start in this order, stop in reverse (docs/service/07-startup.md §7, docs/service/08-shutdown.md §8).
        // Settings first (logging level), Pipe Listener before Orchestrator so it outlives the final broadcast.
        services.AddSingleton<SettingsManager>();
        services.AddSingleton<ISettingsManager>(sp => sp.GetRequiredService<SettingsManager>());
        services.AddHostedService(sp => sp.GetRequiredService<SettingsManager>());
        services.AddHostedService<PipeListener>();

        // Singleton + hosted-service facade: `re-enumerate` (docs/service/21-pipe-surface-audit.md §21) drives the same watcher instance the host started,
        // so a source it restarts is the one actually feeding the Orchestrator.
        services.AddSingleton<PodWatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<PodWatcher>());
        services.AddSingleton<AudioWatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<AudioWatcher>());
        services.AddSingleton<Orchestrator>();
        services.AddHostedService(sp => sp.GetRequiredService<Orchestrator>());

        return services;
    }

    private static void AddBackends(IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(AurisOptions.SectionName).Get<AurisOptions>() ?? new AurisOptions();

        // Pod discovery sources: every registered source feeds the same Pod Watcher (docs/service/09-debug-bridge.md §9).
        // The version check only satisfies the platform analyzer (CM_Register_Notification is Windows 8+): .NET 10 needs Windows 10.
        if (options.Pod.UsbEnabled && OperatingSystem.IsWindowsVersionAtLeast(10))
        {
            // TryAdd: the native seams can be replaced (tests) without touching the discovery logic itself.
            services.TryAddSingleton<IUsbDeviceInterfaceMonitor, CmDeviceInterfaceMonitor>();
            services.TryAddSingleton<IUsbPodDeviceOpener, WinUsbPodDeviceOpener>();
            services.AddSingleton<IPodDiscoverySource, UsbPodDiscovery>();

            // docs/service/23-pod-firmware-update.md §23.2: the boot ROM's loader, for firmware updates. A watcher of its own, beside the Pods' (docs/service/03-macro-architecture.md §3.2).
            services.TryAddSingleton<ILoaderOpener, PicobootLoaderOpener>();
            services.AddHostedService<LoaderWatcher>();
        }

        services.TryAddSingleton<ILoaderOpener, UnavailableLoaderOpener>();

#if AURIS_DEBUG_BRIDGE
        if (options.DebugBridge.Enabled)
        {
            services.AddSingleton<DebugPipePodDiscovery>();
            services.AddSingleton<IPodDiscoverySource>(sp => sp.GetRequiredService<DebugPipePodDiscovery>());
        }
#endif

        // Audio backends: every registered source feeds the same Audio Watcher; opens are routed to whichever knows the endpoint.
        services.AddSingleton<CompositeAudioEndpointProvider>();
        if (options.Audio.CoreAudioEnabled && OperatingSystem.IsWindowsVersionAtLeast(10))
        {
            // TryAdd: the native seam can be replaced (tests) without touching the backend logic itself.
            services.TryAddSingleton<ICoreAudioSystem, WindowsCoreAudioSystem>();
            services.AddSingleton<CoreAudioBackend>();
            services.AddSingleton<IAudioDiscoverySource>(sp => sp.GetRequiredService<CoreAudioBackend>());
            services.AddSingleton<IAudioEndpointProvider>(sp => sp.GetRequiredService<CoreAudioBackend>());
        }

        if (options.Simulation.Enabled)
        {
            services.AddSingleton<SimulatedPodDiscovery>();
            services.AddSingleton<IPodDiscoverySource>(sp => sp.GetRequiredService<SimulatedPodDiscovery>());
            services.AddSingleton<SimulatedAudioSystem>();
            services.AddSingleton<IAudioDiscoverySource>(sp => sp.GetRequiredService<SimulatedAudioSystem>());
            services.AddSingleton<IAudioEndpointProvider>(sp => sp.GetRequiredService<SimulatedAudioSystem>());
        }
    }
}
