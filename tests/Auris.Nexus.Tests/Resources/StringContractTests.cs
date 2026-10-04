using Auris.Nexus.Resources;
using Auris.Nexus.Tests.Infrastructure;

namespace Auris.Nexus.Tests.Resources;

/// <summary>
/// docs/nexus/09-localization.md §9: <see cref="StringContract.Current"/> is what decides which language packs this build accepts, so a key that
/// disappears without a bump would let an old pack in whose texts no longer fit. <c>Resources/StringContracts/N.txt</c>
/// is the key set of contract N; the neutral resx must match the current one exactly.
/// </summary>
public class StringContractTests
{
    [Fact]
    public void TheNeutralKeys_AreTheCurrentContractsKeys()
    {
        var file = Path.Combine(NexusSource.Root, "Resources", "StringContracts", $"{StringContract.Current}.txt");
        Assert.True(File.Exists(file), $"No key list for string contract {StringContract.Current}: create {NexusSource.Relative(file)}.");

        var contract = File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal);
        var neutral = UiTextTests.ResxKeys();

        var removed = contract.Except(neutral).ToList();
        Assert.True(removed.Count == 0,
            $"Keys removed or renamed: {string.Join(", ", removed)}. Packs written for contract {StringContract.Current} " +
            $"would no longer fit: bump StringContract.Current and create its key list.");

        var added = neutral.Except(contract).ToList();
        Assert.True(added.Count == 0,
            $"Keys added: {string.Join(", ", added)}. An addition keeps the contract: append them to {NexusSource.Relative(file)}.");
    }
}
