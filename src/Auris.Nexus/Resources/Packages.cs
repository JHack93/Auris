namespace Auris.Nexus.Resources;

/// <summary>
/// Optional content that versions apart from Nexus (src/Auris.Nexus/CLAUDE.md §9): one folder per package type under
/// <c>Packages\</c> next to the executable — <c>Packages\Languages\</c> today (<see cref="LanguagePack"/>). Auris Setup
/// installs them from the <c>packages</c> release (src/Auris.Setup/CLAUDE.md §10.1); each type has its own loader and
/// its own compatibility contract.
/// </summary>
public static class Packages
{
    public const string FolderName = "Packages";
}
