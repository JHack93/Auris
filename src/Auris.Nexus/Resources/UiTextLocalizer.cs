using System.Collections;
using System.Globalization;
using System.Resources;
using Auris.Nexus.Settings;
using Microsoft.Extensions.Localization;

namespace Auris.Nexus.Resources;

/// <summary>
/// The localizer every component is given (§9). The framework's one reads <see cref="CultureInfo.CurrentUICulture"/>,
/// which cannot be changed for the whole UI once it is running; this one reads the language from
/// <see cref="UiLanguageService"/>, which is what lets the language switch without a restart. Lookup and fallback are
/// the ResourceManager's own: a missing translation falls back to English, a missing key reports ResourceNotFound.
/// Arguments are formatted with the current culture — numbers and dates keep following Windows.
/// </summary>
public sealed class UiTextLocalizer(UiLanguageService language) : IStringLocalizer<UiText>
{
    private static readonly string BaseName = typeof(UiText).FullName!;
    private static readonly ResourceManager Resources = new(BaseName, typeof(UiText).Assembly);

    public LocalizedString this[string name] =>
        Resources.GetString(name, language.Current) is { } value
            ? new LocalizedString(name, value, resourceNotFound: false, BaseName)
            : new LocalizedString(name, name, resourceNotFound: true, BaseName);

    public LocalizedString this[string name, params object[] arguments]
    {
        get
        {
            var format = this[name];
            return format.ResourceNotFound
                ? format
                : new LocalizedString(name, string.Format(CultureInfo.CurrentCulture, format.Value, arguments), false, BaseName);
        }
    }

    public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures)
    {
        var set = Resources.GetResourceSet(language.Current, createIfNotExists: true, tryParents: includeParentCultures);
        if (set is null)
        {
            yield break;
        }

        foreach (DictionaryEntry entry in set)
        {
            if (entry is { Key: string key, Value: string value })
            {
                yield return new LocalizedString(key, value, resourceNotFound: false, BaseName);
            }
        }
    }
}
