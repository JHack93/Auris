# 3. Release Layout

One GitHub release per version, tag `vX.Y.Z-beta.N`, flagged **pre-release**, on `JHack93/Auris`. Assets:

| Asset | Content |
|---|---|
| `Auris.Service-<ver>[-dev].zip` | Standalone Auris Service (framework-dependent publish output, not installed) |
| `Auris.Nexus-<ver>[-dev].zip` | Standalone Auris Nexus (same) |
| `Auris-Setup-<ver>[-dev].exe` | **Full installer** — both zips' content embedded, plus the .NET and WebView2 installers ([§6](06-prerequisites.md)); works offline |
| `Auris-Setup-Light-<ver>[-dev].exe` | **Light installer** — same install logic, downloads the two zips from *this same release* ([§7](07-light-installer.md)) |
| `SHA256SUMS.txt` | SHA-256 of every other asset |

The `[-dev]` files (the Dev-Release, [§2](02-versioning.md)) are in releases from 0.9.0-beta.1 to 1.0.0-beta.1 only; later releases carry the unmarked ones.

Language packs are **not** among these assets: they live in the rolling `packages` release, versioned apart from the app ([§10.1](10.1-language-packs.md)). Pod firmware has its own releases ([pod §7.1](../pod/07-toolchain-build.md)).

The light installer has the expected SHA-256 of both zips **compiled into it** at release-build time and refuses a download that does not match. One release per version (rather than separate app and setup releases) is what makes the light installer's target unambiguous: same tag, known file names.
