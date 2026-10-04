using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Resources;
using Auris.Nexus.Settings;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;

namespace Auris.Nexus.Resources;

/// <summary>
/// The localizer every component is given (docs/nexus/09-localization.md §9). The framework's one reads <see cref="CultureInfo.CurrentUICulture"/>,
/// which cannot be changed for the whole UI once it is running; this one reads the language from
/// <see cref="UiLanguageService"/>, which is what lets the language switch without a restart.
///
/// English is the neutral <c>UiText.resx</c>, built in. Every other language is a <see cref="LanguagePack"/> on disk,
/// read once when first shown. A key the pack lacks — or a whole pack that cannot be read — falls back to English; a
/// key English lacks reports ResourceNotFound. Arguments are formatted with the current culture — numbers and dates
/// keep following Windows.
/// </summary>
public sealed class UiTextLocalizer : IStringLocalizer<UiText>
{
    private static readonly string BaseName = typeof(UiText).FullName!;
    private static readonly ResourceManager Neutral = new(BaseName, typeof(UiText).Assembly);

    private readonly UiLanguageService _language;
    private readonly ILogger<UiTextLocalizer> _logger;
    private readonly Dictionary<string, LanguagePack> _packs;
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> _strings = new(StringComparer.OrdinalIgnoreCase);

    public UiTextLocalizer(UiLanguageService language, ILogger<UiTextLocalizer> logger)
        : this(language, logger, LanguagePack.DirectoryHere)
    {
    }

    internal UiTextLocalizer(UiLanguageService language, ILogger<UiTextLocalizer> logger, string languagesDirectory)
    {
        _language = language;
        _logger = logger;
        var (usable, rejected) = LanguagePack.Scan(languagesDirectory);
        _packs = usable.ToDictionary(p => p.Culture.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var problem in rejected)
        {
            _logger.LogWarning("Language pack ignored: {Problem}", problem);
        }
    }

    public LocalizedString this[string name] =>
        (Translated(name) ?? Neutral.GetString(name, UiLanguage.Fallback)) is { } value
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
        // English is the language itself, not a parent, when no pack is showing.
        var strings = CurrentStrings();
        var withEnglish = includeParentCultures || !_packs.ContainsKey(_language.Current.Name);
        var set = Neutral.GetResourceSet(UiLanguage.Fallback, createIfNotExists: true, tryParents: true);
        if (set is null)
        {
            yield break;
        }

        foreach (DictionaryEntry entry in set)
        {
            if (entry is { Key: string key, Value: string value })
            {
                if (strings.TryGetValue(key, out var translated))
                {
                    yield return new LocalizedString(key, translated, resourceNotFound: false, BaseName);
                }
                else if (withEnglish)
                {
                    yield return new LocalizedString(key, value, resourceNotFound: false, BaseName);
                }
            }
        }
    }

    private string? Translated(string name) => CurrentStrings().TryGetValue(name, out var value) ? value : null;

    private IReadOnlyDictionary<string, string> CurrentStrings()
    {
        var culture = _language.Current;
        return _packs.TryGetValue(culture.Name, out var pack)
            ? _strings.GetOrAdd(culture.Name, _ => Load(pack))
            : Empty;
    }

    private IReadOnlyDictionary<string, string> Load(LanguagePack pack)
    {
        if (pack.ReadStrings(out var problem) is { } strings)
        {
            return strings;
        }

        _logger.LogWarning("Language pack {Language} v{Version} has unreadable strings, showing English: {Problem}",
            pack.Culture.Name, pack.Version, problem);
        return Empty;
    }

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();
}
