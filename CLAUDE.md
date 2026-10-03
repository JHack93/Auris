# Auris — Ecosystem CLAUDE.md

> Status: v1 draft. This is the **ecosystem-level** document. Each component owns its own `CLAUDE.md` with implementation-level detail (see §3 and §6 for expected locations — most do not exist yet and will be authored in dedicated per-component sessions). This document defines the architecture, contracts, and conventions that hold the ecosystem together; it deliberately does not restate detail that belongs to a single component. Background on how these decisions were reached is archived in [docs/claude-md-context.md](docs/claude-md-context.md).

## 1. Purpose and Scope of This Document

This file answers two questions: *what is Auris, at a glance*, and *how do its parts talk to each other*. It is the contract that every component-specific `CLAUDE.md` must agree with. When a topic is owned by one component, this document states only the cross-cutting fact or constraint and points to where the detail lives (§8 defines exactly how that pointer is written). If a decision has not been made yet, it is listed as open in §9 rather than guessed at.

## 2. Project Overview

Auris is a software ecosystem built around a custom device — a **Waveshare RP2350 Touch AMOLED 1.43"** — paired with the user's Windows PC. Its purpose is to let the user toggle mute/unmute and adjust volume for any associated audio device directly from the device's display, with particular emphasis on **input devices (microphones)**, which typically lack dedicated hardware media keys (unlike output, often already covered by multimedia keys). Once a card is selected, behavior is identical regardless of device type.

The device must enumerate on Windows as a **USB vendor-class plug-and-play device**, with no manual driver installation.

## 3. Components at a Glance

| Component | Type | Role | Detailed doc |
|---|---|---|---|
| **Auris Pod** | RP2350 firmware (Pico SDK, C/C++, TinyUSB) | On-device quick interface: touch-driven mute toggle and volume slider | `src/Auris.Pod/CLAUDE.md` *(draft — USB transport (§2), the multicore split (§3), storage (§9), the display layer, LVGL, touch and the main screen all decided and hardware-confirmed; the execution budget (§6) remains unmeasured; the settings panel (§4.11–§4.12) is built and tried on hardware, and the dev-tools panel is unbuilt; Debug / Dev-Release / Release builds (§7.2) and a render benchmark with a recorded baseline (§6.6) exist since 2026-09-28; see its own §8 for open product decisions)* |
| **Auris Service** | Windows Service (C#/.NET 10) | Central orchestrator; the only component that owns real state | `src/Auris.Service/CLAUDE.md` *(draft — mid-brainstorm snapshot, see its own §14 for open items)* |
| **Auris Nexus** | Companion app (C#/.NET 10, Blazor Hybrid on WPF) | Configuration/monitoring GUI | `src/Auris.Nexus/CLAUDE.md` *(back end and UI implemented and running; the 2026-09-24 refinement pass is fully built as of 2026-09-30, §13 for what is still open)* |
| **Auris.Contracts** | Shared C# library | Command/DTO and protocol type definitions shared by Service and Nexus | `src/Auris.Contracts/CLAUDE.md` *(not yet written, if warranted)* |
| **Auris Setup** | Installer | Installs Auris Service and Auris Nexus, provisions `%ProgramData%\Auris` and its ACLs, the Service virtual account, and the Event Log source; migrates persisted files on upgrade; bakes the install-time single-user/multi-user choice a normal release cannot change afterwards (`src/Auris.Service/CLAUDE.md` §10.2). Must also produce a **Dev Installer** for the Dev-Release variants of Service and Nexus (§4.3, `src/Auris.Service/CLAUDE.md` §18) | `src/Auris.Setup/CLAUDE.md` *(draft — Inno Setup full + light installer and the `tools/release/` pipeline built; the full installer verified on the user's PC through install, upgrade, repair, change-folder and uninstall, with Auris Service running as `NT SERVICE\AurisService` against a real Pod; the light installer verified on published releases, browser sign-in and pasted token included; migration flow still open, §9)* |

These names — **Auris Pod**, **Auris Service**, **Auris Nexus**, **Auris Setup** — are the official component names and must be used consistently in code, docs, and commits. `Auris.Pod`, `Auris.Service`, `Auris.Nexus`, `Auris.Contracts`, `Auris.Setup` are the corresponding project folder/namespace names under `src/` (§6), following .NET dotted-namespace convention even where the component itself isn't a .NET project (Auris Pod is C/C++ firmware). Auris Setup lives under `src/`, not `tools/`, because it is a shipped deliverable an end user runs — unlike `tools/`, which holds developer-only tooling (§6).

Development order: **Service → Pod → Nexus**, with **Auris Setup** last — Service is the foundation the other two integrate against, and Setup packages the finished set.

## 4. Cross-Cutting Architectural Principles

These constraints apply to every component and are non-negotiable defaults; a component-specific doc may add detail but must not contradict them.

### 4.1 Event-Driven Everywhere — No Polling
No component polls for state, anywhere. Auris Service observes audio state via Core Audio API notifications (`IMMNotificationClient`, interop via CsWin32) and USB I/O via asynchronous/overlapped operations. Auris Nexus receives state changes as pushed events from Service (§5.2), never by re-querying on a timer. The one sanctioned exception is a single, explicit enumeration pass at Service startup to reconcile pre-existing state (§5.5) — a one-time bootstrap read, not recurring polling. A second, narrow exception covers UI hover state only, never device or service state: while Auris Nexus's nav rail is expanded, the host checks at 20 Hz which window is under the cursor, to collapse it when the pointer leaves the window or another window comes over it, which WebView2 does not report (user, 2026-09-29; `src/Auris.Nexus/Hosting/PointerAwayWatcher.cs`). A third covers a GitHub sign-in only: while the user signs in to download Pod firmware, Auris Nexus asks GitHub at the interval it sets whether the code was approved, because the device flow has no push for it, bounded by the code's expiry (2026-10-03; `src/Auris.Nexus/CLAUDE.md` §11).

### 4.2 Single Source of Truth
Auris Service is the only component that mutates or authoritatively reads real-world state (audio device state, Pod connection state, associations). Auris Pod and Auris Nexus are views/controllers over that state — they display it and request changes to it, but never read hardware/OS state directly and never maintain their own copy of truth. See §5.1.

### 4.3 Single Command Surface
Auris Service exposes exactly one command surface: a single named pipe (§5.2) carrying every command. Dangerous and developer-only commands (injection, calibration edits, debug/test operations) are separated **by release variant, not by elevation** — decided and built 2026-09-21, superseding this document's earlier "gated behind elevation" wording: a **Dev-Release** of Service and Nexus, installed by a Dev Installer, carries them, and the normal release does not contain them at all. **Auris Service performs no privilege check on a command at all**: elevation is the right boundary for something that touches critical areas of the OS, and this ecosystem's PC-side components touch none. Detail and mechanism: `src/Auris.Service/CLAUDE.md` §18, §18.3 and §10.2. There is no separate CLI executable or module of any kind — manual/ad hoc use means connecting to that same pipe directly (e.g. a raw PowerShell session using `System.IO.Pipes`) and is not a different mechanism from what Nexus uses, only a different usage pattern of it (one-off connection vs. Nexus's persistent one). Auris Nexus has no logic of its own — it is a client of this exact same surface, not a reimplementation of it.

### 4.4 No Background Database
No resident database engine of any kind (no SQL Server, no SQLite/LiteDB-as-a-service). Persistence is lightweight, file-based (JSON), rooted at `%ProgramData%\Auris` — a Windows Service runs under a service account with no interactive user profile, so `%AppData%` is not usable here.

### 4.5 Multi-Pod as an Architectural Requirement
The system must support N Pods simultaneously (unique USB serial number per Pod, Service maintains a Pod↔audio-device map per pair) even though current real-world usage is a single physical Pod.

### 4.6 Official Naming
Always use **Auris Pod**, **Auris Service**, **Auris Nexus** for the components in prose; use the dotted project names (`Auris.Pod`, etc.) only when referring to the code/folder.

## 5. Interoperability Architecture

This is the core of this document: the contracts between components. Byte-level and implementation detail is intentionally deferred to component-specific docs (pointers given inline); what follows is the shape of each contract and the reasoning constraints it must satisfy.

### 5.1 Component Roles in the Interoperability Model

- **Auris Service** — the brain. Owns all state, all decisions, all mutation of the outside world (audio endpoints, persistence file). Exposes state and actions through the single command surface (§4.3).
- **Auris Pod** — a realtime physical view/controller of one Service-owned state slice (its associated audio device's mute/volume). Shows Service's state, sends the user's touch intent to Service, never assumes its intent has taken effect until Service confirms it (§5.3).
- **Auris Nexus** — a configuration-time view/controller over Service's state and associations. Never touches Core Audio, USB, or the persistence file directly — including for read-only operations (e.g., listing available audio devices to associate with a Pod uses Service's command surface, not a direct `NAudio`/Core Audio call from Nexus).

### 5.2 Nexus ↔ Service Interface

- **Transport**: a single local named pipe — the only entry point into Auris Service, for every kind of client (§4.3). There is no separate CLI executable or process to spawn: manual/scriptable use is a direct connection to this same pipe (e.g. a raw PowerShell session, typing commands via `System.IO.Pipes`), and Nexus is a client of the identical pipe and protocol, just held open persistently instead of reconnecting per command. Both speak the same command surface through the same shared contracts (below). The pipe's name is itself a shared contract (`PipeProtocol` in `Auris.Contracts`): `Auris.Service` for an installed Service, and a separate `Auris.Service.Dev` for a Service under development, which a Debug Nexus connects to by default — so development builds run beside an installed release instead of colliding with it (`src/Auris.Service/CLAUDE.md` §7 step 0, `src/Auris.Nexus/CLAUDE.md` §3.6).
- **Traffic pattern**: bidirectional over one persistent connection — Nexus-initiated request/response for commands, and Service-initiated asynchronous push for state-change notifications (so Nexus's UI reflects a Pod-driven or externally-driven change without polling, per §4.1). The message framing that distinguishes a response from an unsolicited push is owned by `src/Auris.Service/CLAUDE.md` §5 ("Framing").
- **Security**: one pipe, not two. Service runs under a least-privilege virtual service account — never administrator or LocalSystem unless a feature proves it necessary (see `src/Auris.Service/CLAUDE.md` §10.7) — and Nexus as an interactive user — the pipe's ACL allows any interactive user to connect, which remains a genuine security boundary (who may talk to Auris at all) and is unchanged. What is **no longer** an elevation check is which commands that connection may then issue: that is decided by which release variant of Service is installed (§4.3), not by the caller's integrity level. The impersonation the pipe used to perform was removed with the gate it served — see `src/Auris.Service/CLAUDE.md` §10.2 for what went and what stayed.
- **Shared contracts**: `Auris.Contracts` (`src/Auris.Contracts/`) defines every command/DTO exchanged on this pipe. Auris Service references it to expose commands; Auris Nexus references it to consume them. One definition, referenced by both sides — no independent re-implementation to drift out of sync.
- **Settings shape, shared for a reason beyond the pipe itself**: `SettingInfo` (`Auris.Contracts`) is the one self-describing shape for a runtime setting — key, current value, default, description, type and its constraint, requires-restart (there is no requires-elevation: it was removed with the gate, §4.3) — plus two fields that exist specifically so a client's settings UI never hardcodes anything: a `SettingCategory` enum (`General`, `Logging`, `Developer`; declaration order is the canonical display order; `General` added 2026-09-24 for how the app looks and speaks — theme, language; `Protocol` and `Security` removed the same day, their one developer setting each moving to `Developer`, which either component may use for developer settings with no user topic) groups settings for display, and a `SettingOwner` enum (`Service`, `Nexus`) tags which component owns and persists a given one. Every `SettingInfo` Auris Service returns over the pipe is `Owner: Service` — this is **not** Service managing Auris Nexus's own settings, which stay entirely local to Nexus (its own file, under its own interactive-user profile, never touching this pipe, per §4.2's real-world-state-only scope). The point of reusing one shape is narrower: it lets a component with local settings of its own (Auris Nexus) build a single generic settings-form renderer that merges Service's catalog (fetched live over this pipe) with its own local settings into one categorized screen, without needing two parallel data models. Both enums living in `Auris.Contracts` — rather than as a free string each component might spell differently — is what keeps a category like "Logging" mergeable across components instead of silently drifting into two headings for the same topic. Service's own concrete settings catalog is `src/Auris.Service/CLAUDE.md` §3.8.1; Auris Nexus's own local settings storage is `src/Auris.Nexus/CLAUDE.md` §10.
- **Mirrored settings (added 2026-09-23).** Some settings mean the same thing in both components — today the logging ones: how much to log and for how long. A user thinks "log more or less", not "Service's log and Nexus's log", so Auris Nexus shows each such pair as **one** row and writes the value to both: to Service over this pipe (`set-setting`) and to its own local file. The values stay separate underneath — each component applies its own copy to its own log, so Nexus keeps logging correctly while Service is unreachable — and **Service's value is authoritative**: whenever Nexus sees it (after connecting, after each reconnect, on every `setting-changed` push) it brings its copy in line. Keys, ranges, defaults and descriptions are declared once in `Auris.Contracts` (`LoggingSettings`, and the `LogVerbosity` enum moved there from Service). This refines, not reverses, the rule above: Service still never manages Nexus's settings, and Nexus's settings still never travel the pipe — Nexus only offers one control that sets both. Detail: `src/Auris.Nexus/CLAUDE.md` §10.
- **Restart-required settings never apply half-way (added 2026-09-24).** A component reads each `RequiresRestart` setting once at startup and runs on that value until it restarts; a saved change is *pending*. `SettingInfo.RunningValue` carries the value still in use whenever it differs from the saved `Value` (null otherwise), so a pending restart is visible to every client, from either owner, and survives a client being reopened. Auris Nexus prompts to restart on save, restarts only what is needed (Service through the SCM, itself by relaunching), and keeps a banner up while anything is pending. Detail: `src/Auris.Service/CLAUDE.md` §3.8.1, `src/Auris.Nexus/CLAUDE.md` §10.
- **`SettingScope` (added 2026-09-24)** on `SettingInfo` is another display fact: what part of the ecosystem a developer setting tunes — `Nexus`, `Service`, `Pod`, `PodService` (e.g. echo suppression), `NexusService` (e.g. the pipe's sessions) — and the sub-heading it is shown under inside the `Developer` category, in declaration order. It is used only there for now (null elsewhere), and it is deliberately separate from `SettingOwner`: the owner is who persists a value, the scope is what the value is about (Nexus owns its pipe timings, but they tune the Nexus ↔ Service link). A setting is scoped by the component that actually uses it — a value only one side reads is that side's, even when it concerns the other. Assignments: `src/Auris.Service/CLAUDE.md` §3.8.1, `src/Auris.Nexus/CLAUDE.md` §7.2.
- **`IsDeveloperTool` (added 2026-09-23)** on `SettingInfo` is a display fact, not an access control — a developer setting remains absent from a normal release's catalog (§4.3). It exists because a developer setting may sit inside a user category (the log file size beside the log level, under Logging) and a client must style it as developer information there.

### 5.3 Pod ↔ Service Interface

- **Transport**: USB, a **single non-composite vendor-class interface** binding `winusb.sys` via Microsoft OS 2.0 Descriptors (no driver install — §2), presenting as **one device node** in Device Manager. Decided and hardware-confirmed 2026-09-18, superseding an intermediate composite two-interface design. That design existed because a 2026-09-17 bisection concluded Windows only consults the MS OS 2.0 → `USB\MS_COMP_WINUSB` compatible-ID injection for a composite (`bNumInterfaces > 1`) device; **that conclusion was disproven**. The deciding variable is where the MS OS 2.0 feature descriptors sit — directly under the Set Header for a non-composite device, under Function Subset Headers for a composite one — not interface count. Composite is needed neither for the WinUSB binding nor for a second channel. Descriptor-level detail, the full shape-vs-device matrix, and the byte-level traps are owned by `src/Auris.Pod/CLAUDE.md` §2.
- **Two logical channels, each its own endpoint pair on that one interface**, because Pod↔Service traffic has two genuinely different shapes that shouldn't share one framing scheme. (Separate *endpoint pairs*, not separate interfaces: WinUSB exposes every endpoint of an interface as a pipe on a single handle, so the channels stay fully independent while the device stays one node. The earlier design gave each channel its own interface; only that mapping changed, not the reasoning.)
  - **Control channel (Interrupt IN/OUT)** — realtime traffic, fixed-size frames, low latency. Carries: commands Service→Pod (`SetVolume`, `SetMute`, full `StateSync`), events Pod→Service (`VolumeChanged`, `MuteToggled`, both user-touch-originated), and the initial `Handshake` (protocol version and firmware version — §5.6; the serial itself is a USB-descriptor-level fact Service reads at discovery, before the handshake, not a handshake field — see `src/Auris.Service/CLAUDE.md` §16.2). This is the only channel implemented in v1.
  - **Data channel (Bulk IN/OUT)** — enumerated and WinUSB-bound now but **not implemented in v1** (no application logic behind it). Earmarked for future large/occasional transfers (theme/config payloads, already flagged as future work). Firmware updates were earmarked here too until 2026-10-03; they now go through the RP2350 boot ROM's own USB loader instead (§5.7), so this channel carries configuration only. **Calibration settings are confirmed as one of those config payloads** (2026-09-19): they travel as one complete set over this channel rather than as control-channel messages, which removes any size ceiling as the set grows and avoids a later forced migration between channels — see `src/Auris.Pod/CLAUDE.md` §9.2 and `src/Auris.Service/CLAUDE.md` §16.6. The hold-off rule below therefore governs a routine operation, so the pause protocol must carry a dead-host timeout from the start: a host that opens a Data session and dies must not leave a Pod holding normal flow indefinitely. Declaring its endpoints today rather than adding them later is deliberate: adding endpoints to an existing interface is invisible to the host and keeps one device node, whereas adding an interface later would make the device composite and change its hardware-ID footprint on every deployed Pod. When the Data channel is in use, Pod holds off other functionality until it completes, so the two pairs are never active at once.
- **Exact frame layout, full message catalog, and endpoint numbers**: owned jointly by `src/Auris.Pod/CLAUDE.md` and `src/Auris.Service/CLAUDE.md`; the schema described in §5.4 is the actual source of truth for the wire format, not either doc's prose.

### 5.4 Cross-Language Protocol Consistency (Pod ↔ Contracts)

Auris Pod is C/C++; Auris Service and Auris Nexus are C#. The control-channel message shapes (§5.3) must be identical on both sides without being hand-authored twice:

- A single neutral schema (YAML) at `tools/protocol-gen/` is the source of truth for every control-channel message: name, numeric ID, fields, and the overall `protocol_version` (§5.6).
- A lightweight, bespoke code generator (Python — already part of the toolchain, no new dependency) reads that schema and emits both a packed C header for Auris Pod and matching C# types for `Auris.Contracts`. Neither is written by hand.
- The schema fixes explicit struct packing and asserts little-endian on both sides (true for both Cortex-M33 and x64 today) — these are contract properties, not left to compiler defaults.
- Deliberately not using a third-party serialization framework (Protobuf, FlatBuffers, etc.): it would add a runtime dependency on a resource-constrained MCU for no benefit at this message volume.
- The generator is run manually when the schema changes; generated output is committed. CMake (firmware) and MSBuild (.NET) are not coupled at build time.

### 5.5 State Ownership and Bootstrap

Restating and sharpening §4.2 for the startup case: when Auris Service starts, it performs one explicit enumeration pass — USB devices already connected, audio endpoints already present — to reconcile state that predates the service's own process. After that pass, it operates purely on events (§4.1) for the rest of its lifetime. This one-time pass is a bootstrap read, not the polling that is otherwise prohibited everywhere.

### 5.6 Versioning and Compatibility

- The `Handshake` message (§5.3) carries an explicit integer `protocol_version`, defined in the same schema as everything else (§5.4).
- Service performs a compatibility check as one isolated policy step — not scattered logic — whose result feeds into the same Pod-connection-state model Nexus already needs for other cases (saved-but-disconnected, unassociated, etc. — see §2.3 of [docs/claude-md-context.md](docs/claude-md-context.md)), extended with an explicit "incompatible firmware" state.
- Today's policy is intentionally minimal: exact version match required; anything else surfaces as incompatible rather than being negotiated. No multi-version protocol support exists yet.
- This is a deliberate, cheap-now investment: because the version is an explicit field and the compatibility result already has a place to surface in Nexus's state model, a future policy change (e.g., a supported min/max range) or a future update-notification/auto-update flow can be built without changing the wire format or Nexus's state shape. How firmware is delivered, when an update is offered and where the image comes from are decided (§5.7); compatibility is kept by updating Pod and PC software alike, not by version negotiation.

### 5.7 Pod Firmware Update

Decided 2026-10-03 after three feasibility spikes on a real Pod (branch `spike/pod-firmware-update`, commit `c6859d5`, which keeps the test firmware, a C# loader client and the raw run notes). The Pod, Service and Nexus sides are built and hardware-confirmed (2026-10-03, firmware 0.6.0: `src/Auris.Pod/CLAUDE.md` §10.6, `src/Auris.Service/CLAUDE.md` §23.8, `src/Auris.Nexus/CLAUDE.md` §11); Auris Setup provisions the staging folder (2026-10-03, `src/Auris.Service/CLAUDE.md` §10.5). The shape:

- **Transport: the RP2350 boot ROM's own USB loader, not Auris Pod's Bulk channel.** On a command from Service, Auris Pod reboots itself into the loader with its mass-storage drive disabled — no button. Windows binds the loader to WinUSB by itself (no driver install, no drive letter — §2 holds), and the loader reports **the same USB serial** as the Pod, so Service always knows which Pod it is talking to (§4.5). Service then writes the image over the loader's PICOBOOT protocol, verifies it by read-back and reboots the Pod. The loader is in ROM and cannot be overwritten, so a failed or interrupted transfer leaves the Pod in the loader, retryable — never bricked.
- **Safety: two image slots (A/B) inside the existing 4 MB image budget, with try-before-you-buy.** Service writes the slot that is *not* running and reboots into it; the boot ROM gives the new image one try, and Auris Pod keeps it only by confirming itself once it has proven it works. An image that crashes, hangs or never confirms falls back to the previous slot by itself (measured: ~17 s for a hang). This guards the trial; it is not a rollback to the last version. Confirming leaves the other slot's image in place unless the new one is a version downgrade, so nothing relies on that image either way (corrected 2026-10-03, `src/Auris.Pod/CLAUDE.md` §10.5).
- **What does not change**: the settings region and the reserved blob region keep their addresses and stay outside both slots (`src/Auris.Pod/CLAUDE.md` §9.3). Every Pod moves from today's single-image layout to the slots **once**, through the same loader path, as an ordinary update (`src/Auris.Pod/CLAUDE.md` §10.4).
- **Roles stay as §5.1 has them**: Auris Nexus finds and downloads the right firmware, hands Auris Service a file path and shows progress; Auris Service alone checks the file and drives the loader. During an update the Pod is not an Auris device for ~10–15 s, and Service and Nexus show it as *updating*, not as disconnected.
- **The user's flow (decided 2026-10-03)**: Auris Nexus checks for available firmware when it starts and whenever a Pod connects while it is open — event-triggered, not a timer (§4.1) — and offers an update in a few clicks; it downloads the image, verifies its published hash, stages it, and asks Service to update that Pod.
- **Which firmware: the latest Pod release**, from the GitHub releases of `JHack93/Auris`, fetched the way Auris Setup's light installer fetches its own (browser sign-in or pasted token while the repository is private, which it will not stay — `src/Auris.Setup/CLAUDE.md`). PC and Pod releases are **not coupled**, and Nexus does no protocol-version matching: compatibility comes from keeping both up to date — the Pod through this flow, the PC software through an automatic app update planned next (user, 2026-10-03).
- **The Pod shows an *updating* screen before it leaves**: on Service's command it hides everything else, draws a status icon with text, waits until that frame is fully on the panel, acks, and only then reboots into the loader. The panel keeps showing its last frame while the Pod is in the loader, so that frame is what the user sees until the new firmware starts.
- **Best effort for every Pod already in the field.** Service updates Pods with no slots yet (creating the partition table as part of the update) and Pods with no updating screen. The one thing it cannot do by itself is put a Pod into the loader when the Pod's firmware has no command for it (everything up to 0.5.0), or when the Pod does not answer it: then Service asks the user, through Nexus, to press BOOT + RESET, waits for that Pod's loader to appear (by serial, event-driven) and carries on by itself. Such a first update shows no updating screen. A loader whose serial Service does not know as an Auris Pod is never touched — it may be someone's unrelated RP2350 board.
- **Protocol addition (decided 2026-10-03, protocol 3)**: Service→Pod `EnterLoader` and Pod→Service `EnterLoaderAck`, neither with a payload, both pinned like the handshake — a **fixed ID and layout forever, accepted at any `protocol_version`**, because an incompatible Pod is precisely one that needs updating (`src/Auris.Service/CLAUDE.md` §16.1, §23.1). Service learns which slot to write by reading the flash through the loader, so no slot report is needed from the Pod (`src/Auris.Service/CLAUDE.md` §23.3).

Detail: the Pod side is `src/Auris.Pod/CLAUDE.md` §10, the Service side `src/Auris.Service/CLAUDE.md` §23, the Nexus side `src/Auris.Nexus/CLAUDE.md` §11.

## 6. Repository Structure

```
Auris/
├── CLAUDE.md                      (this file)
├── CHANGELOG.md                   (the PC software's user-facing changelog; the firmware's is src/Auris.Pod/CHANGELOG.md)
├── assets/
│   └── brand/                     (the Auris logo: auris-logo.svg is the only source; auris.ico is generated from it by tools/icon-gen/gen_app_icon.py for Auris.Nexus.exe and Auris Setup's installer)
├── docs/
│   └── claude-md-context.md       (background/history — not a substitute for this file)
├── Auris.slnx                     (.NET solution; Directory.Build.props / Directory.Packages.props alongside)
├── src/
│   ├── Auris.Pod/                 (firmware — own CLAUDE.md, draft; USB, multicore, storage, display, touch and the main screen built and hardware-confirmed; includes lib/lvgl, LVGL 8.4.0 vendored)
│   ├── Auris.Service/             (Windows Service — own CLAUDE.md, draft)
│   ├── Auris.Nexus/               (companion app — own CLAUDE.md, draft; every screen built and running against a live Service)
│   ├── Auris.Contracts/           (shared C# command/DTO + generated protocol types)
│   └── Auris.Setup/               (installer — own CLAUDE.md, draft; Inno script + provisioning scripts; installs Service+Nexus, provisions folders/ACL/service account/Event Log source)
├── tests/                         (.NET test projects, one per component, e.g. Auris.Service.Tests)
└── tools/
    ├── debug/                     (isolated debug/test mini-projects)
    ├── icon-gen/                  (manifest + generator for Auris Pod's icon fonts — see src/Auris.Pod/CLAUDE.md §4.6 — and the app icon generator)
    ├── protocol-gen/              (§5.4: schema + code generator for the Pod↔Service protocol)
    └── release/                   (builds and publishes a GitHub release — see src/Auris.Setup/CLAUDE.md §8)
```

Monorepo, single GitHub repository `JHack93/Auris` (private). Reference material for hardware bring-up (Waveshare datasheets, official demo firmware) lives outside the repo at `<reference folder>` — consulted as needed, never committed.

## 7. Development Environment Notes

Cross-cutting constraints that apply regardless of which component is being worked on:

- All software installs go on **`D:\`** (mirrors the standard `Program Files`/`ProgramData`/`Users`/`Windows Kits` layout). `C:\` is reserved for the OS and minimal drivers. `E:\` is the data archive, holding the external reference material above.
- Component-specific toolchain requirements (exact SDK versions, CMake presets, build steps) belong in that component's own `CLAUDE.md`, not here.
- **Never pass a multi-line commit message to `git` inline from PowerShell — always write it to a file and use `git commit -F <file>`.** The obvious form, `git commit -m @'…'@`, does not survive PowerShell's parser here: the here-string is broken apart and each fragment is handed to git as a separate pathspec, so the commit fails with a wall of `error: pathspec '…' did not match any file(s)`. Apostrophes and colons in ordinary prose are enough to trigger it. This has been rediscovered more than once, each time costing a failed commit and the context to diagnose it — go straight to the message file, including for a one-off commit that looks simple enough to inline.
- **Write that message file, and any file a tool will read, as UTF-8 *without* a BOM.** Windows PowerShell 5.1's `Set-Content -Encoding utf8`, `Out-File` and `>` all prepend a byte-order mark; git keeps it as an invisible first character of the commit subject (it then shows up as `﻿feat(...)` and has had to be amended out), and other tools choke on it the same way. Use the Write tool, or `[IO.File]::WriteAllText($path, $text, [Text.UTF8Encoding]::new($false))` from PowerShell. After committing, check `git log -1 --format=%s` starts with the type, not an invisible character.

## 8. Documentation Conventions

To keep this document and the future component-specific ones from re-explaining each other or drifting apart:

- Each component's `CLAUDE.md` lives at its project root (e.g. `src/Auris.Service/CLAUDE.md`).
- Section headings in every `CLAUDE.md` are numbered (`## N` / `### N.M`) and, once published, are stable identifiers — do not renumber a published section without updating everything that cites it.
- A reference to another document always names the file (relative path) and the specific section, e.g. *"See `src/Auris.Service/CLAUDE.md` §10.1 for the pipe's access control."* Never restate the referenced content — a one-clause summary of *why* it's relevant is fine, the detail is not.
- This document states cross-cutting architecture and contracts only; it does not own implementation detail belonging to one component. A component-specific document states its own implementation detail only; for a cross-cutting contract it is bound by, it cites this document's section rather than re-deriving or restating it.
- Sibling component docs may reference each other directly (e.g. Pod's doc citing Service's doc) when a contract is genuinely bilateral (e.g. the USB protocol, §5.3) — there is no requirement to route every cross-component reference through this document.

## 9. Open Items Deferred to Component-Specific Sessions

Listed here so they are not silently forgotten, each with where it will actually be decided. Items since decided are removed from this list and their decision written into the owning component doc, mirroring how each component doc prunes its own list (e.g. `src/Auris.Service/CLAUDE.md` §14) — named-pipe wire framing was decided there (§5, "Framing") and removed from here accordingly.

- Full control-channel message catalog beyond the v1 set in §5.3 (the v1 set itself, with exact field types, is decided — `src/Auris.Service/CLAUDE.md` §16.1) → the `tools/protocol-gen/` schema + `src/Auris.Pod/CLAUDE.md` / `src/Auris.Service/CLAUDE.md`. The generator itself is **built** (this line said otherwise until 2026-09-21) and generates both sides from `schema/control_protocol.yaml`; since 2026-09-30 it also enforces the append-only ID rule against a `retired:` list in the schema — see `src/Auris.Service/CLAUDE.md` §16.1.
- ~~Exact elevation/impersonation mechanism for privileged commands over the pipe~~ — **closed 2026-09-21**: elevation is gone entirely rather than replaced (§4.3), and what took over — three build configurations, two compile gates, a command declaring itself Dev-only by not being declared — is built and written up in `src/Auris.Service/CLAUDE.md` §18.3. The `Privileged` and `RequiresElevation` flags were removed from the pipe contract rather than kept as vestigial fields; Auris Nexus, which does not exist yet, is the only consumer this could have affected.
- Normal/Dev installation coexistence on one machine → `src/Auris.Setup/CLAUDE.md` §10 + `src/Auris.Service/CLAUDE.md` §18.3. Moot during beta, where only the Dev variant is released (`src/Auris.Setup/CLAUDE.md` §2).
- Automatic update of the PC software (Auris Service, Auris Nexus), which §5.7's compatibility relies on → `src/Auris.Setup/CLAUDE.md`, future session.
- Auris Setup's persisted-file migration flow (`src/Auris.Service/CLAUDE.md` §3.7/§15.6 assume an installer performs any future major `state.json` migration; the mechanism is undesigned) → `src/Auris.Setup/CLAUDE.md` §10. Technology, install steps and release layout are decided there (§4–§8).

## 10. Coding Conventions

Rules for all code in this repository, whoever or whatever writes it. A component document may add rules of its own (Auris Nexus's Blazor and CSS rules are `src/Auris.Nexus/CLAUDE.md` §8.10) but must not contradict these. They apply to new code; existing code that predates them is brought in line when it is touched or in a dedicated pass, not reformatted in passing.

### 10.1 Code

- **Code and code comments are always in English**, whatever language the conversation around them is in.
- **Microsoft/.NET conventions** (naming, formatting) are the default reference — also outside .NET (the firmware's C, the Python generators) where no stronger local convention exists. Where a component already has an established convention, match it.
- **Nullable reference types stay on and are respected.** Optionality is modelled explicitly (`Foo?`); a warning is never silenced with `!` unless there is a genuine reason, written in a comment beside it.
- **Async all the way for I/O**: no `.Result`, `.Wait()` or `.GetAwaiter().GetResult()` on a task. Blocking on async code deadlocks UI and pipe threads, and it has already cost this project once (`src/Auris.Nexus/CLAUDE.md` §13, the `async Main` that lost `[STAThread]`). The one sanctioned shape is a synchronous entry point that has to stay synchronous for a documented reason, blocking once on its async body.
- **Abstraction versus optimization depends on the component.** The PC side (Auris Service, Auris Nexus, Auris.Contracts, tools) favours high abstraction and clean, idiomatic code. Auris Pod is a resource-constrained microcontroller: there, performance and footprint come first, and abstraction is earned rather than assumed.

### 10.2 Design

- **Established industry practice by default**; deviate only when a component's purpose gives a clear, stated reason.
- **Clarity over cleverness. KISS, YAGNI, DRY** — no abstraction or configurability that nothing needs yet. (Configurability of protocol and architectural values as Dev-Release tunables is a need, not speculation — §4.3, `src/Auris.Service/CLAUDE.md` §18.)
- **Fix root causes, not symptoms.** A failing build or test is reported with its actual error and fixed at the cause, never suppressed or worked around.
- **No new library, pattern or architectural approach enters an existing component without being flagged first.**

### 10.3 Working Method

- **Plan before non-trivial work.** Anything multi-file, architecturally ambiguous, or changing behaviour in a way not fully specified gets a short plan (what changes, which files, what is risky or uncertain) and waits for a go-ahead. Small, clearly scoped fixes are just done.
- **Stop and ask** when an ambiguity would meaningfully change the implementation; do not interrupt for what the code or context already answers.
- **Always say how the work was verified** — what was built, which tests ran, what was reproduced by hand — never only that it works. Test rigour follows what the code is (protocol and state handling warrant more than a label); when the right level is not obvious, ask.

### 10.4 Git

- **Never commit or push without an explicit instruction** for that change — not when work looks finished, not mid-session. Stage and prepare, then wait for "commit" / "push".
- **Conventional Commits** (`feat:`, `fix:`, `docs:`, `refactor:`, `chore:` …, with a component scope such as `fix(nexus):`): short imperative summary, body when useful. Multi-line messages go through a file and `git commit -F` (§7).
- **A user-visible change carries its changelog entry in the same commit**: under `## [Unreleased]` in `CHANGELOG.md` for Auris Service, Auris Nexus and Auris Setup, or in `src/Auris.Pod/CHANGELOG.md` for the firmware, written for users rather than developers. Docs-, test- and refactor-only commits need none. The release script builds the release notes from these sections, so an entry left for later is an entry missing from a release.
- **Branching**: this is a personal project — `main` plus short feature branches when isolation helps; direct commits to `main` are fine, and pull requests are not required.
