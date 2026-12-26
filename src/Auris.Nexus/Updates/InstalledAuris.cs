using Microsoft.Win32;

namespace Auris.Nexus.Updates;

/// <summary>
/// The Auris installation this Nexus belongs to, as Auris Setup recorded it in its Apps &amp; Features entry
/// (docs/setup/11-implementation.md §11): where it is, and which installer made it — the variant an update downloads again,
/// so a light installation stays light and a full one full. Null for a Nexus that is not that installation's — a Debug
/// build, an unzipped copy — which has nothing an installer could update.
/// </summary>
public sealed record InstalledAuris(string Location, string Variant)
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6BC613DE-019E-49FC-90D0-C7D5985211C3}_is1";

    /// <summary>The copy of the installer Setup keeps for Modify, which also runs packages-only updates.</summary>
    public string CachedInstaller => Path.Combine(Location, "Setup", "Auris-Setup.exe");

    /// <summary>
    /// Packages are updated by the cached installer, which an installation made before 0.7.0 does not have: until its
    /// first app update, it is offered no package updates.
    /// </summary>
    public bool CanUpdatePackages => File.Exists(CachedInstaller);

    public static InstalledAuris? Find() => Find(AppContext.BaseDirectory);

    public static InstalledAuris? Find(string nexusDirectory)
    {
        try
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hive.OpenSubKey(UninstallKey);
            if (key?.GetValue("InstallLocation") is not string location || location.Length == 0)
            {
                return null;
            }

            var nexus = Path.TrimEndingDirectorySeparator(Path.Combine(location, "Nexus"));
            if (!Path.TrimEndingDirectorySeparator(nexusDirectory).Equals(nexus, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            // Recorded since 0.7.0; an installation made before then was made by whichever installer, and the full one
            // is the one that needs no download.
            var variant = key.GetValue("AurisInstallerVariant") as string == AppRelease.LightVariant
                ? AppRelease.LightVariant
                : AppRelease.FullVariant;
            return new InstalledAuris(Path.TrimEndingDirectorySeparator(location), variant);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
