using System.Globalization;

namespace Auris.Nexus.Settings;

/// <summary>
/// The UI language this run is showing (docs/nexus/09-localization.md §9), applied live: it follows
/// <see cref="LocalSettingsCatalog.LanguageKey"/> the moment the setting is saved.
///
/// The language is held here rather than in <see cref="CultureInfo.CurrentUICulture"/>, which .NET keeps per async
/// flow: set from a change handler, it would revert as soon as that handler returned. The UI's localizer asks this
/// service instead (<c>Resources/UiTextLocalizer.cs</c>), and each window's <c>LanguageScope</c> redraws on
/// <see cref="Changed"/>.
/// </summary>
public sealed class UiLanguageService : IDisposable
{
    private readonly LocalSettingsStore _settings;

    public UiLanguageService(LocalSettingsStore settings)
    {
        _settings = settings;
        _settings.SettingChanged += OnSettingChanged;
    }

    /// <summary>Raised after <see cref="Current"/> changes, from whichever thread saved the setting.</summary>
    public event Action? Changed;

    /// <summary>Starts as the language Program.cs resolved before the first window (<see cref="UiLanguage.ApplyAtStartup"/>).</summary>
    public CultureInfo Current { get; private set; } = CultureInfo.CurrentUICulture;

    private void OnSettingChanged(Contracts.Pipe.SettingInfo setting)
    {
        if (setting.Key != LocalSettingsCatalog.LanguageKey)
        {
            return;
        }

        var culture = UiLanguage.Resolve(setting.Value, UiLanguage.InstalledHere(), UiLanguage.Windows);
        if (culture.Equals(Current))
        {
            return;
        }

        Current = culture;

        // Threads started from now on — none of them draw UI, but anything that formats a message for the user there
        // should not speak the old language.
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Changed?.Invoke();
    }

    public void Dispose() => _settings.SettingChanged -= OnSettingChanged;
}
