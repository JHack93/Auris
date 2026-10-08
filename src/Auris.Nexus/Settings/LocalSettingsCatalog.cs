using Auris.Contracts.Pipe;

namespace Auris.Nexus.Settings;

/// <summary>
/// Nexus's own settings, declared in the very shape Service uses for its own over the pipe (docs/root/05-interoperability.md §5.2) —
/// <see cref="SettingInfo"/>, tagged <see cref="SettingOwner.Nexus"/> — so the Settings screen's generic renderer
/// (docs/nexus/05-screens.md §5.4) merges both sources with no special-casing at all. These never travel the pipe: they are this app's own
/// preferences, not real-world state Service owns (root CLAUDE.md §4.2).
///
/// The list is deliberately short. docs/nexus/10-settings-logs.md §10: "no fixed list — grows as a genuine UX need is identified". What is here is
/// only what decisions elsewhere in that document already imply.
/// </summary>
public static class LocalSettingsCatalog
{
    public const string ThemeKey = "nexus.theme";
    public const string UiSizeKey = "nexus.ui-size";
    public const string LanguageKey = "nexus.language";
    public const string UpdateCheckKey = "nexus.update-check";
    public const string UpdateDownloadKey = "nexus.update-download";

    /// <summary>How large the whole UI is drawn (Theming/UiScale.cs, docs/nexus/08-theming.md §8.10).</summary>
    public static class UiSize
    {
        public const string Small = "small";
        public const string Medium = "medium";
        public const string Large = "large";
    }

    /// <summary>How often, at most, Nexus asks GitHub for new releases on its own (Updates/UpdateChecker.cs).</summary>
    public static class UpdateCheck
    {
        public const string EveryStartup = "startup";
        public const string Daily = "daily";
        public const string Weekly = "weekly";
        public const string Monthly = "monthly";
        public const string Never = "never";
    }

    /// <summary>Whether an update found is downloaded right away or only when the user asks for it.</summary>
    public static class UpdateDownload
    {
        public const string OnDemand = "on-demand";
        public const string Automatic = "automatic";
    }

    // Where the windows were left is not here: it is remembered state, not a preference, and lives in ui-state.json
    // (State/UiStateStore.cs). Everything in this catalog is something the Settings page shows.

    public static readonly string LogVerbosityKey = MirroredSettings.ServiceToLocal[LoggingSettings.VerbosityKey];
    public static readonly string LogRetentionDaysKey = MirroredSettings.ServiceToLocal[LoggingSettings.RetentionDaysKey];
    public static readonly string LogMaxFileSizeKey = MirroredSettings.ServiceToLocal[LoggingSettings.MaxFileSizeKey];

    /// <summary>Where Nexus's own user-facing settings — theme and language — sit (docs/root/05-interoperability.md §5.2).</summary>
    private const SettingCategory NexusCategory = SettingCategory.General;

    /// <summary>
    /// Everything a user is ever shown, plus — in a Dev-Release build only — the connection knobs of
    /// <see cref="DevConnectionSettings"/>. A companion app is expected to keep its own connection up without being
    /// calibrated for it, so those knobs are not merely hidden from a normal build: they are not in it (docs/nexus/07-release-variants.md §7.1).
    /// </summary>
    public static IReadOnlyList<SettingInfo> Defaults { get; } =
    [
#if AURIS_DEV_TOOLS
        .. DevConnectionSettings.Defaults,
#endif
        new SettingInfo(
            ThemeKey,
            Value: "match-os",
            Default: "match-os",
            Description: "Light, dark, or follow the Windows setting.",
            Category: NexusCategory,
            Owner: SettingOwner.Nexus,
            Type: "choice",
            AllowedValues: ["match-os", "light", "dark"],
            Min: null,
            Max: null,
            RequiresRestart: false),

        new SettingInfo(
            UiSizeKey,
            Value: UiSize.Medium,
            Default: UiSize.Medium,
            Description: "How large Auris Nexus is drawn.",
            Category: NexusCategory,
            Owner: SettingOwner.Nexus,
            Type: "choice",
            AllowedValues: [UiSize.Small, UiSize.Medium, UiSize.Large],
            Min: null,
            Max: null,
            // Applied live to every page and to the main window's minimum size; the splash takes it at the next start.
            RequiresRestart: false),

        new SettingInfo(
            LanguageKey,
            Value: UiLanguage.MatchWindows,
            Default: UiLanguage.MatchWindows,
            Description: "The language Auris Nexus is shown in.",
            Category: NexusCategory,
            Owner: SettingOwner.Nexus,
            Type: "select",
            // "System", then every language actually installed (docs/nexus/09-localization.md §9) — each named in itself by
            // SettingOptionLabels, so a language pack added later appears here on its own.
            AllowedValues: [UiLanguage.MatchWindows, .. UiLanguage.InstalledHere().Select(c => c.Name)],
            Min: null,
            Max: null,
            // Applied live (UiLanguageService, docs/nexus/09-localization.md §9).
            RequiresRestart: false),

        new SettingInfo(
            UpdateCheckKey,
            Value: UpdateCheck.Daily,
            Default: UpdateCheck.Daily,
            Description: "How often Auris Nexus looks for updates when it starts.",
            Category: NexusCategory,
            Owner: SettingOwner.Nexus,
            Type: "choice",
            AllowedValues: [UpdateCheck.EveryStartup, UpdateCheck.Daily, UpdateCheck.Weekly, UpdateCheck.Monthly, UpdateCheck.Never],
            Min: null,
            Max: null,
            RequiresRestart: false),

        new SettingInfo(
            UpdateDownloadKey,
            Value: UpdateDownload.OnDemand,
            Default: UpdateDownload.OnDemand,
            Description: "Download updates only when you install them, or as soon as they are found.",
            Category: NexusCategory,
            Owner: SettingOwner.Nexus,
            Type: "choice",
            AllowedValues: [UpdateDownload.OnDemand, UpdateDownload.Automatic],
            Min: null,
            Max: null,
            RequiresRestart: false),

        // Nexus's own copies of the mirrored logging settings (MirroredSettings). Shown only as the Service row they
        // mirror — SettingsView falls back to these when Service's catalog is out of reach — and applied to Nexus's
        // own log by NexusLogging. Declared from the shared definitions, never retyped.
        new SettingInfo(
            LogVerbosityKey,
            Value: LoggingSettings.Format(LoggingSettings.DefaultVerbosity),
            Default: LoggingSettings.Format(LoggingSettings.DefaultVerbosity),
            Description: LoggingSettings.VerbosityDescription,
            Category: SettingCategory.Logging,
            Owner: SettingOwner.Nexus,
            Type: "choice",
            AllowedValues: LoggingSettings.VerbosityNames,
            Min: null,
            Max: null,
            RequiresRestart: false),

        new SettingInfo(
            LogRetentionDaysKey,
            Value: LoggingSettings.DefaultRetentionDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Default: LoggingSettings.DefaultRetentionDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Description: LoggingSettings.RetentionDaysDescription,
            Category: SettingCategory.Logging,
            Owner: SettingOwner.Nexus,
            Type: "number",
            AllowedValues: null,
            Min: LoggingSettings.MinRetentionDays,
            Max: LoggingSettings.MaxRetentionDays,
            RequiresRestart: false),

        new SettingInfo(
            LogMaxFileSizeKey,
            Value: LoggingSettings.DefaultMaxFileSizeMb.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Default: LoggingSettings.DefaultMaxFileSizeMb.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Description: LoggingSettings.MaxFileSizeDescription,
            Category: SettingCategory.Logging,
            Owner: SettingOwner.Nexus,
            Type: "number",
            AllowedValues: null,
            Min: LoggingSettings.MinMaxFileSizeMb,
            Max: LoggingSettings.MaxMaxFileSizeMb,
            RequiresRestart: false,
            IsDeveloperTool: true),
    ];
}

/// <summary>docs/nexus/08-theming.md §8.2's three theme modes; "Match OS" is the default and tracks <c>prefers-color-scheme</c> by event.</summary>
public enum NexusTheme
{
    MatchOs,
    Light,
    Dark,
}
