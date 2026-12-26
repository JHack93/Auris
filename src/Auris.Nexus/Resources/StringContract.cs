namespace Auris.Nexus.Resources;

/// <summary>
/// What the UI's string keys mean (docs/nexus/09-localization.md §9). A language pack declares the contract it was
/// written for, and is loaded only when it matches — by Nexus, and by Auris Setup when it picks which pack to install.
/// </summary>
/// <remarks>
/// Bump it when a key is renamed or removed, or when an existing key's text changes meaning (it labels a different
/// control, says something else): a pack written for the old meanings would show wrong text. Do not bump it for an
/// added key — an older pack leaves it in English, and a newer pack's extra key is simply unused.
/// <c>StringContractTests</c> catches a removed key without a bump; a changed meaning is a review rule.
/// tools/release reads this value from this file, so keep it a plain integer literal.
/// </remarks>
public static class StringContract
{
    public const int Current = 7;
}
