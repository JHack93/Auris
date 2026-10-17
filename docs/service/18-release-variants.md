# 18. Release Variants, and Where Dangerous Commands Live

Decided and built 2026-09-21. The cross-cutting half is [root §4.3/§5.2](../../CLAUDE.md); per-Pod overrides grew into [§19](19-per-pod-overrides.md); Nexus mirrors the mechanism ([nexus §7](../nexus/07-release-variants.md)).

## 18.1 The Decision

**Elevation is not the boundary for dangerous commands — a build is.** Each PC-side component (Auris Service, Auris Nexus) has a normal release and a **Dev-Release**, the latter installed by a **Dev Installer** (a variant of Auris Setup: the same script fed the `Dev-Release` build, `-dev` in its file names, [setup §2](../setup/02-versioning.md)). Injection (`SetVolume`/`SetMute`, [§16.1](16-pod-protocol.md)) and every other dangerous or developer-only command or setting exist **only in the Dev-Release**; the normal release does not carry them at all. Releases from 0.9.0-beta.1 to 1.0.0-beta.1 published both; later releases publish the normal one only, and a Dev-Release is built from source (user, 2026-10-17). They share one installation per PC ([setup §2](../setup/02-versioning.md)).

Why: code not in the binary cannot be reached by any caller, elevated or not — the same reasoning as `AURIS_DEBUG_BRIDGE` ([§9](09-debug-bridge.md)). And it is the honest boundary: the risk in "set volume as the user" or a calibration edit is a developer breaking their own tuning, not a non-admin escalating; an admin check never measured that. The user went further than narrowing elevation: elevation should mean "affects critical areas of the OS", Auris Service affects none, so elevation was removed entirely ([§10.2](10-security.md)).

Not touched: the pipe's DACL and active-console-session check ([§10.1](10-security.md)) — "may this process talk to Auris at all" is a genuine security question.

## 18.2 Calibrations: Fine-Tuned Defaults Everywhere, Editable Only in Dev

**Service and Pod both ship fine-tuned default magic values** — calibrations, timings, thresholds — and run on them. That is the complete configuration, not a fallback: a normal installation never needs one edited and offers no way to. The Dev-Release exposes them for tuning in two scopes: **Service's own values** (`change-timeout-ms` and the other Developer settings, [§3.8.1](03-macro-architecture.md)) and **each individual Pod's values** (per Pod, [§19](19-per-pod-overrides.md)).

**An override is the exception, not the configuration** (user, 2026-09-21). The Pod's timing values are its own defaults, compiled into the firmware, and a Pod **normally runs on them with nothing sent**. Service holds an optional **per-Pod override**, persisted on the PC keyed by serial. Overrides live on the PC, never on the Pod, so a Pod moved to another machine carries none of the previous one's tuning; the Pod persists only Pod-owned settings (brightness, theme, orientation — `pod_settings.h`). **Delivery (user, 2026-10-12):** a Dev-Release Service sends every Pod its set at each connection — empty when nothing is saved, which means "all defaults" — so the Pod's echo tells a developer what it actually runs on; a normal release sends nothing, ever ([§19.2](19-per-pod-overrides.md), [root §5.3.1](../root/05-interoperability.md)). (This replaced "transmitted only when one was saved", which held while there was no channel to answer on.)

**Service never correlates its own values with a Pod's** (user, 2026-09-21) — the point of the feature. An override is an **arbitrary value the developer chooses**, sent regardless of what Service runs. Service does not derive a Pod figure from `change-timeout-ms`, check one against the other, refuse an "inconsistent" override, or push because its own setting moved. **Finding a working combination is manual calibration and the developer's job.** The physics ([§16.6](16-pod-protocol.md): the Pod's resync wait should sit above `change-timeout-ms`) is a guideline for whoever tunes, recorded in prose — e.g. the comment on the firmware default in `src/Auris.Pod/src/tunables.c` — never an invariant code computes or enforces.

## 18.3 The Build Mechanism

Three configurations, declared in `Directory.Build.props` (`Configurations`) and `Auris.slnx` (`BuildType`), gates in `Directory.Build.targets` (overridable with `-p:AurisDebugBridge=…` / `-p:AurisDevTools=…`):

| Configuration | What it is | `AURIS_DEBUG_BRIDGE` | `AURIS_DEV_TOOLS` |
|---|---|---|---|
| `Debug` | Bring-up. Everything. | yes | yes |
| `Dev-Release` | A release build carrying the developer surface | no | yes |
| `Release` | What a normal user installs | no | no |

- **Two symbols, neither derived from the other nor from `!= Release`.** The debug bridge is bring-up instrumentation standing in for hardware; the dev surface is what a developer uses against a *real* Pod. `Debug` gets both only by being the superset. **The bridge belongs to `Debug` alone** (user, 2026-09-21): a Dev-Release talks to hardware, which is what the bridge exists to do without.
- **`Dev-Release` sets `Optimize`/`DebugType`/`DebugSymbols` explicitly**: the SDK treats only the literal name `Release` as a release build, so without them it would be an unoptimised build wearing a release name. The two release variants differ in included code and nothing else.
- **A command declares itself Dev-only by not being declared.** The catalog in `CommandRouter`'s constructor is the single source for routing, validation and `help` ([§5](05-command-surface.md)), so `#if AURIS_DEV_TOOLS` around an entry removes the command, its help and its option schema together — no runtime flag to leak what a build cannot do. Same for a setting definition ([§3.8.1](03-macro-architecture.md)): absent from the catalog, not marked in it. Inside hot paths (trace emit sites) the gate is `[Conditional("AURIS_DEV_TOOLS")]` instead ([§20.5](20-trace-stream.md)).
- **No `Privileged` flag, no `SettingInfo.RequiresElevation`** — removed from the wire rather than kept as a permanently-`false` field a future reader would have to research.
- **Per-Pod overrides live in `state.json`** ([§19](19-per-pod-overrides.md)); Service's own dev-editable values are ordinary runtime settings with dev-only definitions.

A Dev-Release Nexus carries developer behaviour of its own only for its own configuration and presentation; everything touching real-world state is a Service Dev command ([nexus §7.4](../nexus/07-release-variants.md)).
