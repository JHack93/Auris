# 11. Updates

Pod firmware, the Auris PC software and its packages — all found by one read of the repository's releases. How Service delivers firmware to a Pod is [root §5.7](../root/05-interoperability.md) and [service §23](../service/23-pod-firmware-update.md); this chapter is Nexus's part.

## Pod firmware

Two structural constraints:
- **Always Nexus → Service → Pod**, never Nexus → Pod ([root §5.1](../root/05-interoperability.md)): Nexus never touches USB.
- **Nexus passes Service a file path, not a blob over the pipe.** The staging folder (Nexus writes, Service reads) is `%ProgramData%\Auris\firmware\` for an installed Service, provisioned by Auris Setup with the inverse ACL of `logs\` ([service §10.5](../service/10-security.md)); for a development Service, its own data directory's `firmware\` (`%LOCALAPPDATA%\Auris\dev\firmware`), following the connection target ([§3.6](03-lifecycle.md)).

The flow (decided and built 2026-10-03, shipped in 0.6.0-beta.1):

- **Checking**: at start and whenever a Pod connects while Nexus is open (on the `pod-changed` push, not a timer), following the update interval and cache (§11.1).
- **Which firmware**: the latest Pod release (`pod-v…` tags) of `JHack93/Auris`, offered when its x.y.z is newer than the Pod's `FirmwareVersion` (beta numbers are invisible to the Pod). **Channel matches the Nexus build**: a Dev-Release Nexus offers `pod-v<ver>-dev-beta.<N>`, a normal one `pod-v<ver>-beta.<N>`; pre-releases count. No protocol-version matching — PC and Pod releases are not coupled; compatibility comes from keeping both current. Downgrades are never offered ([root §9](../root/09-open-items.md)).
- **GitHub access**, session only, as the light installer does ([setup §7](../setup/07-light-installer.md)): anonymous, then `gh auth token`; if both fail the automatic check stays quiet and the Firmware tab offers **Sign in to GitHub** — device flow against the same GitHub App (client ID `Iv23liL7t34JiPPi6y2G`), pasted token as fallback. Token in memory only. API `api.github.com/repos/JHack93/Auris/releases`; assets with `Accept: application/octet-stream`, the redirect followed to the pre-signed URL **without** the token. The device flow's wait polls GitHub — a narrow exception to [root §4.1](../../CLAUDE.md), bounded by the code's expiry and running only while the user signs in.
- **Downloading**: assets `Auris.Pod-<ver>-….uf2` plus `SHA256SUMS.txt`; the image goes to the staging folder and is checked against the hash before `update-firmware`. Service checks the image again ([service §23.5](../service/23-pod-firmware-update.md)).
- **Where it is offered**: the Pod's **Firmware** tab (installed version, available version with a changelog link, **Update**, live progress, the result with **Retry**), and a notification **condition** ([§5.9](05-screens.md)) "Firmware X is available for <Pod>" with Update, resolving once the Pod runs it. No Dashboard badge.
- **The manual step**: when Service cannot put the Pod into the loader itself (firmware up to 0.5.0, a Pod that does not answer, a known Pod not connected), it pushes `waiting-for-loader`, and Nexus shows a dialog with the instructions and **Cancel** (`cancel-firmware-update`): press BOOT + RESET (or hold BOOT while replugging). Service continues by itself when that Pod's loader appears ([service §23.4](../service/23-pod-firmware-update.md)). The text says the Pod may keep its normal screen (BOOT + RESET) or go black (replug), and that a drive may flash up in Explorer for a second or two — Service removes it — and can be ignored.
- **During the update** the Pod is unusable for ~10–15 s and shown as *updating*. The three statuses `waiting-for-loader`, `updating`, `in-loader` get their own pills and words (`StatusPresentation`, `PodStatus_*`); the Dashboard's live-Pod filter keeps an `updating` Pod.
- **Dev-Release only: Install from file…** — a local `.uf2`, for testing a build before publishing. Its version is read from the image: `FirmwareImage`/`PicobinImage`/`PodFlashLayout` live in `Auris.Contracts/Firmware/`, so Nexus names to `update-firmware --version` exactly what Service then checks — one parser, no naming convention for local builds.

Pipe surface ([service §15.4](../service/15-implementation.md), [§23.8](../service/23-pod-firmware-update.md)): `update-firmware --serial --path --version` answers at once (an error when the staged file is refused); `cancel-firmware-update` only while waiting for the user; `firmware-update-changed` pushes the phase (`waiting-for-loader`, `entering-loader`, `writing`, `verifying`, `restarting`, then `done`/`failed`/`cancelled`), the percent while writing and verifying, and the failure reason. `NexusClient` has `UpdateFirmwareAsync`, `CancelFirmwareUpdateAsync` and a `FirmwareUpdateChanged` event.

## 11.1 Finding updates

`Updates/UpdateChecker.cs` reads the release list once for everything: the newest Auris release whose installer exists for this installation's variant (`AppRelease`), the `packages` release's `packages.json` (`PackageIndex`), and the newest Pod release (`FirmwareCatalog` is a view over it). Created at app start (`Program.cs`), not with the main window, so it checks even when Service is unreachable — an update may be what fixes that.

- **When GitHub is asked** — never on a timer: at startup once settings are loaded and when a Pod connects, each only if `nexus.update-check`'s interval has passed since the last *successful* check ("every start": not yet this run; "never": no automatic check); when the network comes back after a failed check (`NetworkChange.NetworkAvailabilityChanged`); and on Check now or a sign-in, regardless of interval.
- **The cache** (`update-cache.json`, only the releases updates are read from) may say "nothing new" by itself. When it says "something new", that is confirmed online before it is offered, so an offer is never older than the run. Offline, the cached offer stands and the download then says it cannot reach GitHub. A screen may *show* the last known firmware before any check; only an offer needs confirming.
- **What is offered**: an app release newer by SemVer precedence (`SemanticVersion`, the same rules as the installer's `CompareSemVer`), only for an installed Nexus (`InstalledAuris`, from Setup's uninstall entry, which also records the variant — full or light — so an update keeps it); a newer pack of an *installed* language for the current string contract, only when the installation has the cached installer that applies packages (0.7.0 on). A Dev-Release Nexus takes the `-dev` installers.
- **Quiet failure**: 30 s timeout; failures are logged and shown as state, never thrown. Conditional (ETag) requests were left out: at most daily checks stay far below GitHub's anonymous limit.

## 11.2 Installing them

Nexus never installs anything itself (`Updates/UpdateInstaller.cs`): it downloads what Auris Setup needs, checks it, and starts Setup, which asks for elevation (one UAC prompt) and does the rest.

- **The PC software**: the installer of the installation's variant from the new release, checked against `SHA256SUMS.txt`. The prompt (`Components/UpdatePrompt.razor`, hosted by the titlebar) offers **Update** — Setup `/QUICK`: same folder and choices, data kept, only a progress window — and **Customize** — Setup's wizard. Setup closes Nexus, upgrades, restarts Service and starts Nexus again ([setup §11](../setup/11-implementation.md)). A declined UAC prompt keeps the download for the next try. With `nexus.update-download` on "right away", the installer downloads as soon as the update is found.
- **Packages**: `packages.json` and the newer packs, each checked against the index's SHA-256, then the installation's cached Setup run with `/PACKAGES=<folder>` ([setup §10.1](../setup/10.1-language-packs.md)), which checks everything again. Setup's exit code says nothing for this mode, so the packs on disk decide; Nexus then restarts, since it reads packs at startup.
- **Where it is offered**: a notification condition each (`Updates/UpdateNotifier.cs`) — "Auris X is available" (Update opens the prompt), "Language updates available: …" (Update runs it) — and the Info page ([§5.8](05-screens.md)). When both are available only the app is offered (its installer brings the newest packs). Offers are withdrawn, not resolved: a successful update restarts Nexus.

## 11.3 Temporary files

Unique names, deleted by whoever created them as soon as they are no longer needed, and a sweep for what a crash left:

- **Firmware staging**: `firmware\{guid}.part` while downloading, `{guid}.uf2` once verified; deleted once `update-firmware` answers (Service has read the image into memory by then) or on any failure. The first connection of each run sweeps the folder, and staging waits for that sweep. Auris Setup clears the folder on install and uninstall, for every user.
- **Update downloads**: `updates\{guid}\` in Nexus's local folder; deleted on failure, and everything under `updates\` is cleared at the next start — the installer that ran from there cannot delete itself.
