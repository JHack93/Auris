using Auris.Nexus.Client;
using Auris.Nexus.Pairing;
using Auris.Nexus.Settings;
using Auris.Nexus.Startup;
using Auris.Nexus.State;
using Auris.Nexus.Theming;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Hosting;

/// <summary>
/// Nexus's composition, in two halves that are registered separately for one reason: the headless harness
/// (<c>--headless</c>) drives the back end without a window, and must not be made to depend on a JS runtime or a
/// Photino window it does not have. Everything a Razor component injects and everything the harness drives still
/// come from here — there is no second composition root for the UI.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>The pipe client, the state mirror, settings and startup — everything that runs without a window.</summary>
    public static IServiceCollection AddNexusBackend(this IServiceCollection services, NexusClientOptions? options = null)
    {
        services.AddSingleton(options ?? new NexusClientOptions());
        services.AddSingleton<NexusClient>();
        services.AddSingleton<NexusState>();
        services.AddSingleton<NotificationCenter>(_ => new NotificationCenter());
        services.AddSingleton<SourceHealthNotifier>();
        services.AddSingleton<Firmware.GitHubSource>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(_ => Updates.UpdateEnvironment.Current());
        services.AddSingleton(provider => new Updates.UpdateCache(
            Updates.UpdateCache.DefaultFilePath,
            provider.GetRequiredService<ILogger<Updates.UpdateCache>>()));
        services.AddSingleton<Updates.UpdateChecker>();
        services.AddSingleton<Firmware.FirmwareCatalog>();
        services.AddSingleton<Firmware.FirmwareUpdateCoordinator>();
        services.AddSingleton<Firmware.PodCreationBoards>();
        services.AddSingleton<Firmware.FirmwareProgress>();
        services.AddSingleton<Firmware.FirmwareUpdateNotifier>();
        services.AddSingleton<ServiceStarter>();
        services.AddSingleton<StartupSequence>();
        services.AddSingleton<SettingsView>();
        services.AddSingleton<PairingCoordinator>();
        services.AddSingleton<SettingsMirror>();
        services.AddSingleton(provider => new LocalSettingsStore(
            LocalSettingsStore.DefaultFilePath,
            provider.GetRequiredService<ILogger<LocalSettingsStore>>()));
        services.AddSingleton(provider => new UiStateStore(
            UiStateStore.DefaultFilePath,
            provider.GetRequiredService<ILogger<UiStateStore>>()));

#if AURIS_DEV_TOOLS
        // docs/nexus/07-release-variants.md §7.2. The trace subscription lives on the connection, not on a component, which is what lets the docked
        // panel keep receiving while the user is on an unrelated page — so it is a singleton, registered here
        // beside the client it listens to. Absent from a Release build along with everything it serves.
        services.AddSingleton<Trace.TraceController>();
#endif

        return services;
    }

    /// <summary>
    /// The window-bound half: presentation state, theming, and the two objects that reach the OS window. Only the
    /// windowed entry point registers these.
    /// </summary>
    public static IServiceCollection AddNexusUi(this IServiceCollection services)
    {
        // Not the framework's AddLocalization: that localizer reads the ambient UI culture, which cannot follow a live
        // language change (docs/nexus/09-localization.md §9). This one reads UiLanguageService.
        services.AddSingleton<UiLanguageService>();
        services.AddSingleton<Microsoft.Extensions.Localization.IStringLocalizer<Resources.UiText>, Resources.UiTextLocalizer>();
        services.AddSingleton<UiState>();

        // The icon set in use (docs/nexus/08-theming.md §8.8) — the one line to change to swap every icon in the app.
        services.AddSingleton<Components.Icons.IIconSet, Components.Icons.FluentIconSet>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton<NexusWindow>();
        services.AddSingleton<NexusShell>();
        services.AddSingleton<RestartCoordinator>();

        // docs/nexus/11-updates.md §11: installing updates starts Auris Setup and may restart Nexus, so it belongs to the windowed half.
        services.AddSingleton(provider => new Updates.UpdateInstaller(
            provider.GetRequiredService<Updates.UpdateChecker>(),
            provider.GetRequiredService<Firmware.GitHubSource>(),
            provider.GetRequiredService<LocalSettingsStore>(),
            Updates.UpdateInstaller.ShellLaunchAsync,
            () => provider.GetRequiredService<RestartCoordinator>().RelaunchNexus("to load the updated packages"),
            Updates.UpdateInstaller.DefaultUpdatesRoot,
            provider.GetRequiredService<ILogger<Updates.UpdateInstaller>>()));
        services.AddSingleton<Updates.UpdateNotifier>();
#if AURIS_DEV_TOOLS
        services.AddSingleton<TraceWindowHost>();
#endif

        return services;
    }
}
