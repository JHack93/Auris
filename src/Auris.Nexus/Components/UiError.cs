namespace Auris.Nexus.Components;

/// <summary>
/// A failure as a page shows it: <paramref name="Text"/> in the user's language, saying what failed; <paramref name="Detail"/>
/// the technical reason (an exception's text, Service's own wording), shown only through <see cref="DevDetail"/>
/// (docs/nexus/09-localization.md §9).
/// </summary>
public sealed record UiError(string Text, string? Detail = null);
