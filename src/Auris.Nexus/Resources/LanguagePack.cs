using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Auris.Nexus.Resources;

/// <summary>
/// An optional UI language (docs/nexus/09-localization.md §9): a package of type <see cref="TypeId"/>, i.e. a folder
/// <c>Packages\Languages\&lt;culture&gt;\</c> next to the executable holding <c>pack.json</c> (what it is) and
/// <c>strings.json</c> (key → text). Plain data, versioned by itself: a translation fix is a new pack, not a new Nexus
/// build.
/// </summary>
public sealed record LanguagePack(CultureInfo Culture, string NativeName, int Contract, int Version, string Directory)
{
    /// <summary>The package type, as the packages index and an optional <c>type</c> in <c>pack.json</c> name it.</summary>
    public const string TypeId = "language";

    public const string ManifestFileName = "pack.json";
    public const string StringsFileName = "strings.json";

    /// <summary>Where language packs sit, relative to the executable (or to Nexus's source folder, for the repo's own).</summary>
    public static string RelativeDirectory { get; } = Path.Combine(Packages.FolderName, "Languages");

    /// <summary>The language packs folder next to this executable.</summary>
    public static string DirectoryHere { get; } = Path.Combine(AppContext.BaseDirectory, RelativeDirectory);

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Every pack under <paramref name="languagesDirectory"/> that this build can show, and every folder that is not
    /// one, with why. A pack is usable only when its manifest reads, names a real culture that is also its folder's
    /// name, and matches <see cref="StringContract.Current"/>.
    /// </summary>
    public static (IReadOnlyList<LanguagePack> Usable, IReadOnlyList<string> Rejected) Scan(string languagesDirectory, int contract = StringContract.Current)
    {
        var usable = new List<LanguagePack>();
        var rejected = new List<string>();
        if (!System.IO.Directory.Exists(languagesDirectory))
        {
            return (usable, rejected);
        }

        foreach (var directory in System.IO.Directory.EnumerateDirectories(languagesDirectory))
        {
            var name = Path.GetFileName(directory);
            var pack = TryRead(directory, out var problem);
            if (pack is null)
            {
                rejected.Add($"{name}: {problem}");
            }
            else if (pack.Contract != contract)
            {
                rejected.Add($"{name}: written for string contract {pack.Contract}, this build is {contract}");
            }
            else
            {
                usable.Add(pack);
            }
        }

        return (usable, rejected);
    }

    /// <summary>The pack's strings, or null when the file is missing or not a flat object of strings.</summary>
    public IReadOnlyDictionary<string, string>? ReadStrings(out string? problem)
    {
        problem = null;
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Directory, StringsFileName)))
                ?? throw new JsonException("empty document");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            problem = ex.Message;
            return null;
        }
    }

    private static LanguagePack? TryRead(string directory, out string? problem)
    {
        problem = null;
        Manifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(directory, ManifestFileName)), Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            problem = $"{ManifestFileName} unreadable ({ex.Message})";
            return null;
        }

        // The folder says what a package is; a manifest may say it too, and must then agree.
        if (manifest?.Type is { } type && !type.Equals(TypeId, StringComparison.OrdinalIgnoreCase))
        {
            problem = $"{ManifestFileName} is a '{type}' package, not a {TypeId} pack";
            return null;
        }

        var folder = Path.GetFileName(directory);
        if (manifest?.Language is not { Length: > 0 } language || !language.Equals(folder, StringComparison.OrdinalIgnoreCase))
        {
            problem = $"{ManifestFileName} names language '{manifest?.Language}', not its folder's '{folder}'";
            return null;
        }

        CultureInfo culture;
        try
        {
            culture = CultureInfo.GetCultureInfo(language, predefinedOnly: true);
        }
        catch (CultureNotFoundException)
        {
            problem = $"'{language}' is not a known language";
            return null;
        }

        if (culture.Equals(CultureInfo.InvariantCulture))
        {
            problem = "no language";
            return null;
        }

        return new LanguagePack(culture, manifest.NativeName ?? culture.NativeName, manifest.Contract, manifest.Version, directory);
    }

    private sealed record Manifest(
        [property: JsonPropertyName("type")] string? Type,
        [property: JsonPropertyName("language")] string? Language,
        [property: JsonPropertyName("nativeName")] string? NativeName,
        [property: JsonPropertyName("contract")] int Contract,
        [property: JsonPropertyName("version")] int Version);
}
