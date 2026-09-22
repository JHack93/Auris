using Auris.Nexus.Client;
using Auris.Nexus.Settings;
using Auris.Nexus.Startup;
using Auris.Nexus.State;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Hosting;

/// <summary>
/// Nexus's back end as one registration: everything a Razor component injects, and everything the headless harness
/// drives, come from here — there is no second composition root for the UI.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddNexusBackend(this IServiceCollection services, NexusClientOptions? options = null)
    {
        services.AddSingleton(options ?? new NexusClientOptions());
        services.AddSingleton<NexusClient>();
        services.AddSingleton<NexusState>();
        services.AddSingleton<ServiceStarter>();
        services.AddSingleton<StartupSequence>();
        services.AddSingleton<SettingsView>();
        services.AddSingleton(provider => new LocalSettingsStore(
            LocalSettingsStore.DefaultFilePath,
            provider.GetRequiredService<ILogger<LocalSettingsStore>>()));

        return services;
    }
}
