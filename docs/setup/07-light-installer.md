# 7. Light Installer: Downloading From GitHub

The repository is public, so the light installer downloads anonymously and asks for nothing. Each asset comes from its release download URL, `https://github.com/JHack93/Auris/releases/download/<tag>/<asset>`, through Inno Setup's download page (progress, cancel); these URLs do not count against GitHub's REST API rate limit.

- **Service and Nexus zips** (this version's tag): checked against the SHA-256 compiled into the installer. A failed or refused download says so, with the reason, and stays on the Ready page to try again.
- **Language packs** (the `packages` release): `packages.json`, then each chosen zip, checked against the index's SHA-256 ([§10.1](10.1-language-packs.md)). Never fatal. A list that did not arrive is asked for once more after the zips above have downloaded: the Ready page can be retried once GitHub is back, and that must not install without the languages.

Auris Nexus reads the same releases, also anonymously ([nexus §11](../nexus/11-updates.md)).

Sign-in fallbacks (the `gh` CLI's login, a device flow against a GitHub App, a pasted token), from when the repository was private, were removed on 2026-12-26 (user): a public repository needs none.
