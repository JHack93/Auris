# 9. Code Signing

**Unsigned up to and including 1.0.0**, the first final release (user, 2026-12-05: final releases go out before SignPath is in place, and are not re-released signed): expect SmartScreen "unknown publisher" warnings. Self-signing was rejected: it removes the warning only on machines that trust the certificate, and trusting it turns the private key into a liability on those machines. Signatures are per file, per release, so earlier releases stay as they are.

**Signing comes from SignPath Foundation** (free for open-source projects), from the first public release. Their terms (read 2026-10-17, page marked draft): an OSI licence with no commercial dual licensing; binaries built automatically from the project's own source, so only CI builds are signed ([§8.1](08-release-pipeline.md)); MFA on both the SignPath and the GitHub account; a manual approval of every signing request by a named approver; product name and version enforced in the signed files' metadata; and a "Code signing policy" on the project page with their attribution line, the team roles and a privacy statement. The README carries that policy: the owner holds every role, and the only network use is Auris Nexus and Auris Setup contacting GitHub for updates.

## 9.1 What is signed, and where

- **After Build**: Auris's own `.exe` and `.dll` (Service, Nexus, Contracts), before Package zips and embeds them. Third-party files are left as they ship.
- **During Package**: each installer **and its uninstaller**. Inno Setup signs `unins000.exe` only while compiling (`SignedUninstaller=yes` with a `SignTool=` command), so the signing call has to happen inside `ISCC`. Prototyped 2026-10-17 with a stand-in signer (a self-signed certificate and a 5 s wait for the API round trip): ISCC called it synchronously, first for the uninstaller template, then for `Setup.exe`, and the installed `unins000.exe` carried the signature. The SignPath call therefore runs as the `SignTool=` command, submitting and waiting for each file; ISCC has no timeout of its own. The fallback, if that cannot work, is an unsigned uninstaller.
- **Not signed**: the Pod firmware `.uf2` (no Authenticode format exists for it) and the language-pack zips (data, checked against `packages.json` hashes, [§10.1](10.1-language-packs.md)).

The SignPath organization ID and project slug go in the workflow; only the API token is a secret. `build-release.ps1 -Sign` is reserved for this and refuses to run until it is wired.
