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

    /// <summary>
    /// Keys the store persists but the Settings screen must never offer. Window bounds are remembered state, not a
    /// preference: typing "x,y,width,height" into a text field is not something a user should be asked to do, and
    /// a half-typed value there moved the window. They stay in the catalog because the store drops unknown keys.
    /// </summary>
    public static bool IsHiddenFromSettingsPage(string key) => key == WindowBoundsKey;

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
}

/// <summary>§8.2's three theme modes; "Match OS" is the default and tracks <c>prefers-color-scheme</c> by event.</summary>
public enum NexusTheme
{
    MatchOs,
    Light,
    Dark,
}
