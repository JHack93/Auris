namespace Auris.Nexus.Localization;

/// <summary>
/// The marker type <c>IStringLocalizer&lt;UiText&gt;</c> resolves against, naming
/// <c>Resources/UiText.resx</c> and its per-language satellites (src/Auris.Nexus/CLAUDE.md §9). It has no members
/// and never will: the lookup is by stable key at the call site, deliberately not through generated properties,
/// because a generated property per string would make adding a key a code change in two places instead of one.
/// </summary>
public sealed class UiText;
