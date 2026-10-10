# 7. Light Installer: Downloading From a Possibly-Private Repo

Assets are fetched through the GitHub REST API (`/repos/JHack93/Auris/releases/tags/<tag>`, then each asset with `Accept: application/octet-stream`), because plain browser download URLs do not work for a private repo. Credentials are tried in order, stopping at the first that works:

1. **Anonymous** — works once the repo is public; then no prompt ever appears.
2. **The `gh` CLI's existing login** (`gh auth token`), if `gh` is installed and logged in.
3. **Browser login via GitHub device flow** against a dedicated **GitHub App** (not an OAuth App, which would need the `repo` scope, i.e. read/write on every private repo). The App has *Contents: Read-only* and is installed only on `JHack93/Auris`; the installer shows a code, opens `github.com/login/device`, and receives a token scoped to that alone (8-hour expiry). The App's **Client ID** `Iv23liL7t34JiPPi6y2G` is compiled in (`build-release.ps1`'s default for `-GitHubClientId`) — public by design; device flow uses no client secret.
4. **Paste a token** — fallback behind a "use a token instead" link: a fine-grained PAT with *Contents: Read-only* on `JHack93/Auris`.

Any token is held in memory only, sent only to `api.github.com`, never persisted or logged. Asset downloads follow GitHub's redirect to a pre-signed storage URL **without** the token (`github-download.ps1`); the token reaches that script through an environment variable of the child process, never its command line. Auris Nexus's Pod firmware download uses the same scheme ([nexus §11](../nexus/11-updates.md)).

**In `/QUICK`** ([§11](11-implementation.md)), every page is skipped except this one, which still appears when neither anonymous access nor `gh` works: a quick light update on a private repository asks for a sign-in rather than failing. The page itself is not yet seen live — `gh` has always given access — though a quick light update without it passed on a published release (2026-10-10, [nexus §13](../nexus/13-open-items.md)).

The device flow's wait is a bounded poll (GitHub's interval, until the code expires) — the protocol itself, since GitHub has no push for "the user approved", and it runs inside the installer, not in an Auris component.

**Testing gotcha**: `gh auth logout` can report "not logged in" while `gh auth token` still returns a token from leftover Credential Manager entries (`gh:github.com:<user>`, `gh:github.com:`), which the installer then (correctly) uses. Delete them with `cmdkey /delete` to make the access page appear.

Verified on published releases (2026-09-22 → 09-30): anonymous 404 on the private repo, `gh` token, browser device flow and pasted fine-grained token each lead to a clean download (hashes matched), install and provisioning.
