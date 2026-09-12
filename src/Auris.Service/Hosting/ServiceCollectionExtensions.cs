using Auris.Service.Audio;
using Auris.Service.Commands;
using Auris.Service.Discovery;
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

namespace Auris.Service.Hosting;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Composition root for everything except the process-level concerns (Windows Service lifetime, Serilog),
    /// so tests build the exact same graph. The hardware backends are the only thing chosen here — once (§9).
    /// </summary>
    public static IServiceCollection AddAurisService(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AurisOptions>().Bind(configuration.GetSection(AurisOptions.SectionName));
        services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(15));

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<AurisPaths>();
        services.TryAddSingleton<IPersistenceManager, JsonFilePersistenceManager>();
        services.TryAddSingleton<IPipeClientAuthorizer, ActiveConsoleSessionAuthorizer>();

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
        services.AddSingleton<AssociationArbiter>();
        services.AddSingleton<EventPublisher>();
        services.AddSingleton<CommandRouter>();

        // Pipe transport.
        services.AddSingleton<UiPipeRegistry>();
        services.AddSingleton<IEventBroadcaster>(sp => sp.GetRequiredService<UiPipeRegistry>());
        services.AddSingleton<PipeServerFactory>();

        AddBackends(services, configuration);

        // Hosted services: start in this order, stop in reverse (§7, §8).
        // Settings first (logging level), Pipe Listener before Orchestrator so it outlives the final broadcast.
        services.AddSingleton<SettingsManager>();
        services.AddSingleton<ISettingsManager>(sp => sp.GetRequiredService<SettingsManager>());
        services.AddHostedService(sp => sp.GetRequiredService<SettingsManager>());
        services.AddHostedService<PipeListener>();
        services.AddHostedService<PodWatcher>();
        services.AddHostedService<AudioWatcher>();
        services.AddSingleton<Orchestrator>();
        services.AddHostedService(sp => sp.GetRequiredService<Orchestrator>());

        return services;
    }

    private static void AddBackends(IServiceCollection services, IConfiguration configuration)
    {
        var simulation = configuration.GetSection($"{AurisOptions.SectionName}:Simulation").Get<AurisOptions.SimulationOptions>();
        if (simulation?.Enabled == true)
        {
            services.AddSingleton<SimulatedPodDiscovery>();
            services.AddSingleton<IPodDiscoverySource>(sp => sp.GetRequiredService<SimulatedPodDiscovery>());
            services.AddSingleton<SimulatedAudioSystem>();
            services.AddSingleton<IAudioDiscoverySource>(sp => sp.GetRequiredService<SimulatedAudioSystem>());
            services.AddSingleton<IAudioEndpointProvider>(sp => sp.GetRequiredService<SimulatedAudioSystem>());
            return;
        }

        services.AddSingleton<IPodDiscoverySource, UsbPodDiscovery>();
        services.AddSingleton<CoreAudioBackend>();
        services.AddSingleton<IAudioDiscoverySource>(sp => sp.GetRequiredService<CoreAudioBackend>());
        services.AddSingleton<IAudioEndpointProvider>(sp => sp.GetRequiredService<CoreAudioBackend>());

        // Future, per §9/§10.3: under #if AURIS_DEBUG_BRIDGE also register DebugPipePodDiscovery here.
    }
}
