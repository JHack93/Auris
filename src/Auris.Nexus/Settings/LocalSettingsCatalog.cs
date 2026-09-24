using Auris.Contracts.Pipe;

namespace Auris.Nexus.Settings;

/// <summary>
/// Nexus's own settings, declared in the very shape Service uses for its own over the pipe (root CLAUDE.md §5.2) —
/// <see cref="SettingInfo"/>, tagged <see cref="SettingOwner.Nexus"/> — so the Settings screen's generic renderer
/// (§5.4) merges both sources with no special-casing at all. These never travel the pipe: they are this app's own
/// preferences, not real-world state Service owns (root §4.2).
///
/// The list is deliberately short. §10: "no fixed list — grows as a genuine UX need is identified". What is here is
/// only what decisions elsewhere in that document already imply.
/// </summary>
public static class LocalSettingsCatalog
{
    public const string ThemeKey = "nexus.theme";
    public const string LanguageKey = "nexus.language";
    public const string WindowBoundsKey = "nexus.window-bounds";
    public const string TraceDockKey = "nexus.trace-dock";
    public const string TraceBottomSizeKey = "nexus.trace-bottom-size";
    public const string TraceRightSizeKey = "nexus.trace-right-size";
    public const string TraceWindowBoundsKey = "nexus.trace-window-bounds";

    /// <summary>
    /// Keys the store persists but the Settings screen must never offer. Window bounds and the trace terminal's layout
    /// are remembered state, not preferences: typing "x,y,width,height" into a text field is not something a user
    /// should be asked to do, and a half-typed value there moved the window. They stay in the catalog because the
    /// store drops unknown keys.
    /// </summary>
    public static bool IsHiddenFromSettingsPage(string key) =>
        key is WindowBoundsKey or TraceDockKey or TraceBottomSizeKey or TraceRightSizeKey or TraceWindowBoundsKey;

    public static readonly string LogVerbosityKey = MirroredSettings.ServiceToLocal[LoggingSettings.VerbosityKey];
    public static readonly string LogRetentionDaysKey = MirroredSettings.ServiceToLocal[LoggingSettings.RetentionDaysKey];
    public static readonly string LogMaxFileSizeKey = MirroredSettings.ServiceToLocal[LoggingSettings.MaxFileSizeKey];

    /// <summary>
    /// Where the user-facing local settings sit for now. <see cref="SettingCategory"/> has no "Appearance"-like
    /// value, and adding one belongs in Auris.Contracts with Service in the room (root §5.2) — until then these use
    /// the nearest existing category rather than inventing a heading the merge could not reconcile.
    /// <see cref="SettingCategory.Developer"/> is not it: that one is for settings a user never sees.
    /// </summary>
    private const SettingCategory NexusCategory = SettingCategory.Logging;

    /// <summary>
    /// Everything a user is ever shown, plus — in a Dev-Release build only — the connection knobs of
    /// <see cref="DevConnectionSettings"/>. A companion app is expected to keep its own connection up without being
    /// calibrated for it, so those knobs are not merely hidden from a normal build: they are not in it (§7.1).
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
            LanguageKey,
            Value: "auto",
            Default: "auto",
            Description: "UI language, or 'auto' to follow Windows.",
            Category: NexusCategory,
            Owner: SettingOwner.Nexus,
            Type: "text",
            AllowedValues: null,
            Min: null,
            Max: null,
            // The one local setting where §10's open "is RequiresRestart even meaningful locally?" question has a
            // clear answer: a satellite-assembly language switch is not applied live (§9).
            RequiresRestart: true),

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

#if AURIS_DEV_TOOLS
        // §7.3: where the trace terminal was left — docked position, its size at each docked position (CSS pixels),
        // and the undocked window's bounds — so docking and undocking bring it back as it was. Developer builds only,
        // like the terminal.
        Remembered(TraceDockKey, "bottom", "Last docked position of the trace terminal."),
        Remembered(TraceBottomSizeKey, string.Empty, "Height of the trace terminal docked at the bottom."),
        Remembered(TraceRightSizeKey, string.Empty, "Width of the trace terminal docked on the right."),
        Remembered(TraceWindowBoundsKey, string.Empty, "Last undocked trace window position and size, as x,y,width,height."),
#endif

        new SettingInfo(
            WindowBoundsKey,
            Value: string.Empty,
            Default: string.Empty,
            Description: "Last window position and size, as x,y,width,height.",
            Category: NexusCategory,
            Owner: SettingOwner.Nexus,
            Type: "text",
            AllowedValues: null,
            Min: null,
            Max: null,
            RequiresRestart: false),
    ];

    private static SettingInfo Remembered(string key, string defaultValue, string description) => new(
        key,
        Value: defaultValue,
        Default: defaultValue,
        Description: description,
        Category: NexusCategory,
        Owner: SettingOwner.Nexus,
        Type: "text",
        AllowedValues: null,
        Min: null,
        Max: null,
        RequiresRestart: false);
}

/// <summary>§8.2's three theme modes; "Match OS" is the default and tracks <c>prefers-color-scheme</c> by event.</summary>
public enum NexusTheme
{
    MatchOs,
    Light,
    Dark,
}
