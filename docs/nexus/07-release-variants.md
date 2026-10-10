# 7. Release Variants and the Developer Surface

Elevation is not a gate anywhere in Auris ([root §4.3](../../CLAUDE.md), [service §18](../service/18-release-variants.md)): **an elevated Nexus unlocks nothing**. A command or setting not meant for a normal user simply is not declared in a normal build. (This replaced an earlier "elevation-aware UI" design on 2026-09-21/22.)

## 7.1 The Build Split

**Nexus mirrors Service's build mechanism exactly** ([service §18.3](../service/18-release-variants.md)):

- **Three configurations**: `Debug`, `Dev-Release`, `Release`, declared the same way (`Directory.Build.props`'s `Configurations`, `Auris.slnx`'s `BuildType`; `Dev-Release` must set `Optimize`/`DebugType`/`DebugSymbols` explicitly, since the SDK does not recognise the name as a release build).
- **One compile symbol, `AURIS_DEV_TOOLS`**, in `Debug` and `Dev-Release`, absent from `Release` — the same name Service uses. Nexus has no `AURIS_DEBUG_BRIDGE` equivalent (nothing in Nexus stands in for a Pod).
- **Dev-only pages/components/tabs are compiled out** with `#if AURIS_DEV_TOOLS` around their route/registration; a Dev-only component's `.razor.cs` is wrapped too and its `.razor.css` is dropped from Release by the csproj. Absent, not runtime-hidden.
- A Dev-Release Nexus pointed at a normal Service gets `unknown-command` for its Dev-only commands — ordinary behaviour: the Debug tab and the trace terminal report the failure and carry on (no proactive `describe-environment` mismatch detection, decided 2026-09-30).

## 7.2 What Dev-Release Nexus Exposes

- **The Debug tab on Pod Detail**: injection (`inject-volume`/`inject-mute`, driving a Pod as though the user touched it — shown only for a Pod that reports a developer build; for any other the card says the feature needs developer firmware (the Pod's firmware drops injection), [root §5.7](../root/05-interoperability.md); passed end to end 2026-10-10 on an installed 0.10.0-beta.1 Dev-Release with a Pod on a local developer build: the Pod, the Windows endpoint and Service's state all followed, ending at 37% unmuted), `force-resync`, `drop-pod` (behind a confirmation), and this Pod's tunable overrides (`get/set/reset-pod-tunable`, [service §19](../service/19-per-pod-overrides.md)) — reported against the Pod's own defaults, never correlated or validated against Service's settings (Service does none of that correlation; Nexus must not invent it).
- **The Developer Tools settings category** (`SettingCategory.Developer`, last in declaration order). It holds both owners' developer settings that have no user topic; a developer setting that belongs to a user topic stays there with the DEV chip (the log file size under Logging, [§10](10-settings-logs.md)). **Sub-grouped by `SettingScope`** ([root §5.2](../root/05-interoperability.md)): one sub-heading per non-empty scope in declaration order, unscoped last. Nexus's own: `Nexus` for `nexus.dev.trace-history` and `nexus.dev.service-start-timeout-ms` (SCM discovery — Service never sees it); `NexusService` for the connection timings (`Settings/DevConnectionSettings.cs`, wholly inside `#if AURIS_DEV_TOOLS`): connect/command timeouts, reconnect delay, cap, attempt count and backoff factor, the initializing retry delay and budget, the stop waits. Service's assignments: [service §3.8.1](../service/03-macro-architecture.md). The same category hosts `save-now` and `reload-state` (global, so Settings rather than Pod Detail) and the trace terminal's **Open**.
- **The trace stream terminal** (§7.3).
- **Install from file…** on the Firmware tab ([§11](11-updates.md)).

## 7.3 The Trace Stream Terminal

Service's AurisPair trace stream ([service §20](../service/20-trace-stream.md)) exists for this terminal; Service hands the rendering (summary above its frames, indented, coloured) to Nexus.

**One terminal, one movable state.** Docked (bottom or right, inside the main window) or undocked (its own OS window, `Hosting/TraceWindow.cs`), switched by one three-way selector — bottom / right / own window, current one lit — present in the docked header and in the floating window. Settings' Developer Tools has exactly one entry point, **Open**, bringing it up docked. Same subscription and in-flight data across a move, no re-subscribe flicker.

- **Docked, not modal**: the rest of Nexus stays interactive. Events keep arriving regardless of the focused page, since the subscription lives on the connection ([§4](04-communication.md)), not on a page.
- Bottom and right are genuinely two layouts over one data source (full-width header with inline serial/timestamp columns vs. a narrow panel with a stacked header and compact one-Pod lines) — see the mockup ([§12](12-design-reference.md)).
- **The undocked window** is owned by the main window — stays above it, minimises and closes with it, no taskbar button; its title line is its drag region. Alt+F4 on it closes the terminal and stops its subscription. `ThemeService` serves every open page at once and drops a page that does not answer within 2 s (a closed window's runtime neither threw nor returned, stalling every repaint after it).
- **Where it was left is remembered** (`ui-state.json`, [§10](10-settings-logs.md); `Hosting/TraceWindowHost.cs`): the last docked position, the size at each docked position, and the undocked window's bounds, saved as they change. **Whether it was open is not remembered** — opening and undocking are always the user's actions. The docked panel resizes from its handle (drag; double-click resets).
- **A remembered place on a display that is gone is not used** (both windows, `Hosting/Displays.cs`): a saved position counts only if the window's top strip lands on a connected monitor — not merely inside the bounding box of all monitors, which on unequal monitors includes gaps no display shows. Otherwise the main window opens centred on the primary monitor at default size, and the undocked terminal on the main window's monitor at its bottom-right corner, inside the work area; each is shrunk to fit a smaller monitor. Verified on a three-monitor desktop.

What Service's design fixes, which the terminal must honour in any dock state:

- **Subscription, not a query**: `trace (--serial S | --all) [--level off|semantic|frames]` → `trace-frame`/`trace-summary`/`trace-dropped` until the subscription changes or the connection drops. `semantic` (default) shows one line per gesture once it ends; `frames` shows every wire frame live plus the same summary on top.
- **Grouping key is `(serial, bracket)`**, not arrival order. `bracket` is stamped on a frame when a gesture opens, before its summary exists: open a provisional group on first sighting, indent later frames of the same key under it, fill the header when the summary arrives. An event with **no** `bracket` key (absent, never null) is atomic and renders flat. `--all` interleaves Pods, hence serial in the key.
- **A summary's `terminated` reason is styled visibly**: a real `ChangeEnd`, Service's sliding-timeout expiry, or `discarded` (residue swallowed on re-pair, a suspended pair, an endpoint fault) — `discarded` is exactly what this tool exists to show. Atomic occurrences do not render as "completed · 1 ticks"; a mute tap does not read "100% → 100%".
- **`trace-dropped` is shown**, paired with a summary's `frame-count` ("12 of 15 shown"), never absorbed.
- **Two terminals may watch the same Pod at different levels** (Service filters per session) — never assume an exclusive subscription.

## 7.4 Open: Dev-Release Nexus Behaviour of Its Own

Whether a Dev-Release Nexus is only a UI for Service's Dev surface or carries developer-only behaviour of its own is open on both sides ([service §18.1](../service/18-release-variants.md)). The instances so far (connection knobs, the trace terminal's own state) point one way: such behaviour is configuration and presentation, never a second copy of something Service owns.
