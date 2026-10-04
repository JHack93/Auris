using System.Text.Json;
using System.Text.Json.Serialization;
using Auris.Nexus.Resources;

namespace Auris.Nexus.Updates;

/// <summary>One entry of the <c>packages</c> release's index (tools/release/publish-packages.ps1).</summary>
public sealed record PackageEntry(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("contract")] int Contract,
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("asset")] string Asset,
    [property: JsonPropertyName("sha256")] string Sha256);

/// <summary>A newer version of a package that is installed.</summary>
public sealed record PackageUpdate(PackageEntry Package, int InstalledVersion);

/// <summary>
/// <c>packages.json</c>, the index of the rolling <c>packages</c> release (docs/setup/10.1-language-packs.md §10.1):
/// <c>{ format: 1, packages: [ { type, id, name, contract, version, asset, sha256 } ] }</c>.
/// </summary>
public sealed record PackageIndex(IReadOnlyList<PackageEntry> Packages)
{
    public const string ReleaseTag = "packages";
    public const string AssetName = "packages.json";

    /// <summary>Throws <see cref="JsonException"/> for a document that is not format 1.</summary>
    public static PackageIndex Parse(string json)
    {
        var document = JsonSerializer.Deserialize<Document>(json) ?? throw new JsonException("Empty packages index.");
        if (document.Format != 1)
        {
            throw new JsonException($"Unknown packages index format {document.Format}.");
        }

        return new PackageIndex(document.Packages ?? []);
    }

    /// <summary>
    /// For every installed language pack, the newest one in the index written for <paramref name="contract"/> when it
    /// is newer than what is installed. Only installed languages: adding one is not an update. English is always
    /// installed — it is built in — so with no English pack on disk it counts as version 0, and the first published
    /// English pack is offered too. Other package types are ignored until this build knows them.
    /// </summary>
    public IReadOnlyList<PackageUpdate> UpdatesFor(IEnumerable<LanguagePack> installed, int contract) =>
        WithEnglish(installed, contract)
            .Select(pack => (
                pack,
                newest: Packages
                    .Where(p => p.Type == LanguagePack.TypeId && p.Contract == contract
                        && p.Id.Equals(pack.Culture.Name, StringComparison.OrdinalIgnoreCase))
                    .MaxBy(p => p.Version)))
            .Where(x => x.newest is not null && x.newest.Version > x.pack.Version)
            .Select(x => new PackageUpdate(x.newest!, x.pack.Version))
            .ToList();

    private static IEnumerable<LanguagePack> WithEnglish(IEnumerable<LanguagePack> installed, int contract)
    {
        var packs = installed.ToList();
        if (!packs.Any(p => p.Culture.Name.Equals("en", StringComparison.OrdinalIgnoreCase)))
        {
            packs.Add(new LanguagePack(System.Globalization.CultureInfo.GetCultureInfo("en"), "English", contract, 0, ""));
        }

        return packs;
    }

    private sealed record Document(
        [property: JsonPropertyName("format")] int Format,
        [property: JsonPropertyName("packages")] List<PackageEntry>? Packages);
}
