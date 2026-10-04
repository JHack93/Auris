namespace Auris.Nexus.Resources;

/// <summary>
/// The marker type <c>IStringLocalizer&lt;UiText&gt;</c> resolves against, naming
/// <c>Resources/UiText.resx</c>, the built-in English (docs/nexus/09-localization.md §9; other languages are <see cref="LanguagePack"/>s). It has no members
/// and never will: the lookup is by stable key at the call site, deliberately not through generated properties,
/// because a generated property per string would make adding a key a code change in two places instead of one.
/// </summary>
/// <remarks>
/// It lives beside the .resx, in the namespace the .resx is embedded under, and localization is registered with no
/// <c>ResourcesPath</c>: the resource name the localizer looks up is then simply this type's full name,
/// <c>Auris.Nexus.Resources.UiText</c>. It used to sit in <c>Auris.Nexus.Localization</c> with
/// <c>ResourcesPath = "Resources"</c>, which makes the localizer look for
/// <c>Auris.Nexus.Resources.Localization.UiText</c> — a resource that does not exist — and every string on screen
/// silently rendered as its own key.
/// </remarks>
public sealed class UiText;
