# Auris Nexus — Component CLAUDE.md

> Status: **frozen pre-implementation brainstorm**. Nothing described here is built yet — Nexus does not exist as
> code. A clean session picking this up should treat §2–§12 as the specification to implement against and §13 as
> the list of things it will still need to resolve, verify, or flag further along the way. This document must not
> contradict the root [`CLAUDE.md`](../../CLAUDE.md); it cites that document's sections rather than restating them,
> per its own §8 convention, and does the same for `src/Auris.Service/CLAUDE.md` wherever a contract is already
> decided there. Design/visual reference: the mockup canvas linked in §12.

## 1. Purpose and Scope

Auris Nexus is the configuration/monitoring GUI for the Auris ecosystem (root §3). It owns exactly one thing: a
Blazor Hybrid desktop UI that is a pure client of Auris Service's single named pipe (root §4.3, §5.1–§5.2). It has
**no logic of its own** beyond presentation and client-side orchestration of existing pipe commands — it never
touches Core Audio, USB, or `state.json` directly, not even for read-only queries (root §4.2, §5.1). This document
owns Nexus's own internal architecture: its app lifecycle, its communication layer, its screens, its visual
language, and its local (never pipe-routed) settings. It does not restate anything already decided in the root
document or in `src/Auris.Service/CLAUDE.md`.

## 2. Stack

- **.NET 10**, UI via **Photino.Blazor** (Blazor Hybrid inside a Photino native window) — chosen over a plain
  HTML/CSS/JS frontend specifically so Nexus can bind directly to `Auris.Contracts` DTOs as C# objects (no
  JSON↔JS-interop translation layer per pipe event) and reuse the Razor component model already familiar from the
  user's Blazor Server work. Superseded the earlier "Photino.NET + plain HTML/JS" note that was in this folder's
  old `README.md` before this document existed.
- References `Auris.Contracts` directly for every DTO/envelope exchanged on the pipe (§4) — no independent
  re-implementation of any shape Service already defines.
- No design system/component library attached; the visual language (§8) is hand-rolled, structured the way §8.1
  describes.

## 3. Application Lifecycle

### 3.1 Launch Model — Launch-on-Demand, Never Tray-Resident

Nexus opens when the user opens it and closes when the user closes it. It is **deliberately not** a persistent
tray-resident background app (unlike, e.g., Logitech G HUB) — the explicit project constraint is that **Auris
Service must be able to manage Pods completely independently of any GUI running**, keeping the always-on part of
the system minimal (root §2's Service-is-the-brain framing, §4.2). A consequence: Nexus is blind to state changes
that happen while it isn't open (a mute toggled on the Pod's own touchscreen, a card unplugged) — that's accepted,
since the Pod's own display is the real-time source of truth and Nexus is a periodic check-in/configuration tool,
not a live remote.

### 3.2 Single-Instance Enforcement

A named `Mutex` acquired at process start, **session-scoped, not `Global\`** — this restricts a second launch to
being redirected to the first *within the same interactive login session*, but deliberately does not block a
different logged-in user (Fast User Switching, a separate RDP session) from running their own independent Nexus
instance, consistent with Service's own pipe ACL being scoped to the active console session
(`src/Auris.Service/CLAUDE.md` §10.1) rather than to the machine as a whole. If the mutex is already held, the new
process does not open a window at all: it signals the existing instance (a small dedicated mechanism — a named
event or a second tiny pipe, distinct from Service's own — is enough, exact choice unimplemented, §13) to restore
and foreground itself, then exits immediately.

### 3.3 Startup Sequence

A separate, smaller Photino.Blazor window (its own page, not the main shell) drives startup before the main window
ever opens:

1. Single-instance guard (§3.2) — first, before anything else touches the service or the pipe.
2. Query `AurisService`'s state via `System.ServiceProcess.ServiceController`. If not `Running`, call `Start()`
   (works unelevated — §3.4) and `WaitForStatus(Running, timeout)`. A timeout or a thrown exception here (rights
   not actually granted, e.g. an install that predates Setup granting them) surfaces an explicit "couldn't start
   Auris Service" error state — never hangs indefinitely.
3. Connect to the pipe (`Auris.Contracts.Pipe.PipeProtocol.DefaultPipeName`, currently `"Auris.Service"`), send
   `mode --output json` (`src/Auris.Service/CLAUDE.md` §5), then issue `status`. If the returned
   `ServiceStatusInfo.Phase` is `Initializing` (Service is still in its own bootstrap pass,
   `src/Auris.Service/CLAUDE.md` §7), retry with backoff up to a bounded budget — this is the one place Nexus is
   allowed a retry loop, mirroring the same one-time-bootstrap carve-out Service itself gets from root §5.5, not a
   sustained polling loop.
4. Once `Ready`, hydrate `list-pods` / `list-audio`, open the main window already populated, and close the splash
   window.

### 3.4 Service Start Authorization (depends on Auris Setup)

Nexus runs unelevated end-to-end (§7). Starting a stopped Windows Service normally needs `SERVICE_START`
permission, which a standard user does not have by default. **Decided**: `AurisService` is Automatic-start, so
step 2 above is a recovery path, not the normal flow — and **Auris Setup**, at install time, grants the
interactive user/group `SERVICE_START`/`SERVICE_STOP` rights on the service's own SCM security descriptor, so
`ServiceController.Start()` works from Nexus without elevation. This is a real dependency on a component whose own
doc does not exist yet (`src/Auris.Setup/CLAUDE.md`, root §3/§9) — recorded here as an assumption Nexus's startup
sequence requires, and it belongs in Setup's own doc once written (root §8's citation convention).

### 3.5 Window Chrome

Frameless/chromeless Photino window (native OS chrome hidden), replaced by a custom titlebar: a drag region plus
circular icon-only minimize/maximize/close controls (§8, §12 mockup). DevTools and browser-style navigation
shortcuts (F12, Ctrl+R, Ctrl+Shift+I, mouse back/forward) stay fully available in Debug builds and are compiled out
in Release — a standard `#if DEBUG`/Release conditional is sufficient here (unlike Service's dedicated
`AURIS_DEBUG_BRIDGE` symbol, `src/Auris.Service/CLAUDE.md` §9, there is no "ordinary debugging without this"
distinction to preserve — devtools access and Debug-vs-Release already coincide exactly).

## 4. Communication Layer

`NexusClient` — a single internal service (DI-injected into Blazor components, not a separate tool/process) that
owns the pipe connection for Nexus's entire lifetime once past startup (§3.3):

- Wraps a `NamedPipeClientStream` to `PipeProtocol.DefaultPipeName`, always in JSON mode (`mode --output json`
  sent once at connect), using `PipeProtocol.JsonOptions` (kebab-case enum serialization already configured
  there) for every read/write.
- Every outbound call is a `PipeRequest(Id, Command)` — `Command` is still the same verb-first text grammar
  (`"list-pods"`, `"pair --serial ABC123 --endpoint XYZ"`) even inside the JSON envelope; the envelope wraps the
  command string, it does not structure it into separate verb/argument fields. A small command-string
  builder/escaper (quoting a `--name` value containing spaces, etc.) does not exist yet — needed, §13.
- Matches `PipeResponse` replies to their request by `Id`; separately raises a typed C# event per unsolicited
  `PipeEvent`, keyed by `PipeEventNames` (`ServiceStatusChanged`, `ServiceStopping`, `PodChanged`, `PodRemoved`,
  `AudioChanged`, `AudioRemoved`, `SettingChanged`). Components subscribe to these rather than re-querying —
  Nexus's own in-memory state mirror is refreshed only by push, per root §4.1/§4.2.
- `PipeResponse.Data` is loosely typed (`object?`) on the wire — which concrete shape it deserializes to
  (`PodInfo`, `AudioInfo`, `PairStateInfo`, `SettingInfo`, `ServiceStatusInfo`, `RemovedInfo`, or a list of one of
  these) depends on which command produced it. `NexusClient`'s per-command methods (`ListPodsAsync()` →
  `IReadOnlyList<PodInfo>`, etc.) are responsible for that deserialization; there is no generic dispatch for it
  today — implementation work, not a design question, §13.
- Command catalog and event names to build against are exactly `src/Auris.Service/CLAUDE.md` §15.4 as of this
  writing (`help`, `status`, `mode`, `exit`, `list-pods`, `list-audio`, `pair`, `unpair`, `pair-status`,
  `set-name`, `forget`, `set-volume`, `set-mute`, `get-setting`/`set-setting`/`reset-setting`, `force-resync`
  [privileged]). If a screen in §5 needs a command that does not exist yet, that gap is left as an explicit
  `// TODO(service):` note rather than worked around client-side — a separate session extends Service/Contracts.

## 5. Navigation and Screens

Top-level nav: **Dashboard**, **Pods**, **Settings** — icon-only rail, collapsed at rest, expanding to show labels
on hover (§8.5, §12).

### 5.1 Dashboard

Landing screen. Shows only Pods with a *live* PodLink — every `PodStatus` except `Disconnected`
(`src/Auris.Service/CLAUDE.md` §6.2; `Removed` never appears anywhere, by definition). One card per Pod: name,
compact icon-only status indicator (§8.5) with the full status word as a tooltip, and a read-only device-preview
container (§8.6) mirroring current volume/mute from `PodInfo.Volume`/`PodInfo.Muted` or `PairStateInfo` — no
controls, quick mute/volume stays the Pod's/OS's job (root §2).

### 5.2 Pods

The full registry, including persisted-but-absent (`Disconnected`) Pods — this is where a Pod you'll never plug in
again gets forgotten (§5.3). Opening a Pod navigates to its detail page.

### 5.3 Pod Detail

Single page per Pod, tabs: **General** (rename via `set-name`), **Pairing** (§6), **Firmware** (stub, §11).
**Forget** (`forget --serial S`) lives here behind a confirmation dialog — it deletes all saved info and the Pod
disappears from every list the moment it's also not connected (`src/Auris.Service/CLAUDE.md` §6.1's persistence
trigger rule already gives this for free, no client-side special-casing needed).

### 5.4 Settings

A generic renderer only — no per-setting logic anywhere in the UI layer. One `SettingsCategorySection` +
`SettingRow` component pair driven purely by `SettingInfo.Type`/constraint (choice→dropdown, ranged number→slider,
string→text field), grouped by `SettingCategory` in declaration order (root §5.2), fed by `get-setting` (Service's
live catalog, `Owner: Service`) merged with Nexus's own local settings (§10, `Owner: Nexus`). Content/behavior for
individual settings beyond this scaffold is explicitly deferred — "we'll fill those in as it becomes common sense"
was the actual instruction, not a gap to fill speculatively now.

## 6. Pairing UX

The card picker on a Pod's **Pairing** tab (§5.3) lists **every** known audio entity from `list-audio` — present
(`Idle`/`Active`) and persisted-but-absent (`Disconnected`) alike (`AudioStatus`,
`src/Auris.Service/CLAUDE.md` §6.3) — no setup wizard, no precondition. Pairing to a currently-disconnected card is
architecturally fine as-is: the association just gets written to `state.json` and the pair sits `Suspended`
(`src/Auris.Service/CLAUDE.md` §6.6) until the card reappears.

An already-claimed card is **never disabled** — it's flagged "in use" (and by whom), and selecting it shows an
inline warning that doing so will unpair it from its current Pod first. `AudioInfo.PairedSerials` already reports
ownership directly (no need to cross-reference `list-pods`' `PairedAudioId` the way an earlier draft of this
conversation assumed). Since Service's `pair` command only documents replacing *this* Pod's own previous
association, not clearing the *target endpoint's* existing one (`src/Auris.Service/CLAUDE.md` §15.4), Nexus
orchestrates the steal itself: `unpair --serial <currentOwnerSerial>` then `pair --serial <thisSerial> --endpoint
<cardId>`. Not atomic — a narrow race with another client is possible between the two calls — accepted for a local
single-desktop tool, and the final broadcast (`pod-changed`/`audio-changed`) is authoritative regardless, so
Nexus's UI can't end up silently wrong, only briefly stale.

Deliberately left open, not decided: whether pairing can also be initiated from a (not yet designed) audio-card
detail page. The one thing settled now, to keep that door open cheaply, is that the actual pairing call belongs
behind one shared client method rather than inlined into the Pod-detail component.

## 7. Elevation-Aware UI

Nexus checks its **own** process token once at startup
(`new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)`) and stores it as
app-wide state; any UI element gated to a privileged command is hidden entirely when the flag is false, not merely
disabled (per the explicit instruction: "those impossible actions should not even appear in the UI"). **This is a
presentation-layer convenience only, never a security boundary** — the real authorization check is Service's own
per-invocation pipe impersonation (`src/Auris.Service/CLAUDE.md` §10.2), which runs regardless of what Nexus
chooses to show. Today, no privileged command (`force-resync`) is exposed in the UI at all — it stays a
pipe/PowerShell-only "break glass" tool; this section's mechanism exists so that if a privileged command is later
judged worth surfacing, showing it is a matter of wrapping it in the existing elevation flag, not building new
plumbing.

## 8. Theming and Visual Language

### 8.1 Token Architecture

One global stylesheet owns semantic **color tokens only** (CSS custom properties); every other component's CSS is
structural/layout only and references tokens via `var(--token)`, never a raw hex value. This split is deliberately
demonstrated, not just described, in the mockup canvas (§12) — its `<helmet><style>` blocks show the exact
intended shape: a token block scoped to a themed root element, plus structural classes (`.card`, `.pill`, etc.)
that only ever consume `var(--…)`.

### 8.2 Light / Dark / Match-OS

Three modes, "Match OS" is the default: reads `prefers-color-scheme` at startup and stays subscribed to its change
event (event-driven, not polled, per root §4.1) unless the user has set an explicit override, which is stored in
Nexus's own local settings (§10). Applied via a `data-theme` attribute on the app's root element, selecting between
two token blocks (§8.3).

### 8.3 Palette

Neutral grayscale base (near-black in dark, near-white in light); saturated color reserved for semantic status plus
one restrained interactive accent — never used interchangeably. Exact values carried over from the mockup (§12), to
save re-deriving them:

| Token | Light | Dark |
|---|---|---|
| `--bg` | `#f5f5f6` | `#0e0e10` |
| `--surface` | `#ffffff` | `#1a1a1d` |
| `--surface-2` | `#eeeeef` | `#212124` |
| `--border` | `#e2e2e4` | `#2b2b2f` |
| `--text` | `#19191b` | `#f2f2f3` |
| `--text-muted` | `#68686d` | `#9d9da3` |
| `--text-faint` | `#9a9a9f` | `#6c6c72` |

Theme-invariant semantic/accent tokens: `--success` `#2fb872` (+ `--success-bg` at 14% alpha), `--warning`
`#e2992f` (+15%), `--danger` `#e5555c` (+14%), `--accent` `#5b7cfa` (+13%). Radii: `--radius-card` `18px`,
`--radius-pill` `999px`, `--radius-control` `10px`.

### 8.4 Typography

`"Segoe UI Variable Display", "Segoe UI", system-ui, -apple-system, sans-serif` — the actual native Windows 11
system font, chosen so the app feels native on its own platform and to avoid the generic "Inter/Roboto everywhere"
look of most AI-assisted mockups.

### 8.5 Component Language

Rounded/pill-first, "similar-material": status badges, buttons, the nav's active-item highlight, and the custom
titlebar's own minimize/maximize/close controls are all pill or circle shaped. **Icon-only where space is
limited** (Dashboard cards, the titlebar) with the full word as a native `title` tooltip; full worded badges/pills
are reserved for pages with room, e.g. the Pod detail header (§5.3) — never the other way around. The nav rail
itself is the same pattern at a structural level: icon-only at rest, labels revealed only on hover (§3's nav
description, §12).

### 8.6 Device-Preview Container

Every Pod card (Dashboard, §5.1) contains a fixed round bezel/screen element, proportioned like the Pod's actual
1.43" AMOLED — today it renders a simple fallback (an icon, a value, and for the connected case a conic-gradient
ring standing in for the Pod's own on-device arc control). This is intentionally a real, stable container/component
boundary now specifically so that a future "real synced render of what's actually on the Pod's screen"
(G HUB-style literal device preview) is a component swap inside that boundary later, not a layout change. Disabled/
degraded states (audio unavailable, orphaned, incompatible) get a dimmed variant of the same frame rather than the
card losing its shape.

### 8.7 Motion

**Animation is a first-class requirement across the UI, not a one-off on the nav rail** — explicitly stated, not
optional polish. The one concrete reference point built so far (nav-rail hover-expand, §12): rail width transitions
over `.26s cubic-bezier(.4,0,.2,1)`, and each label's opacity transitions over `.14s ease` with an `.18s`
`transition-delay` so the label only starts fading in once the rail has mostly finished widening — growth first,
then reveal, never a snap. A proper systematized motion-token set (a duration/easing scale analogous to §8.3's
color tokens) does not exist yet — open, §13. Not blocking a functional first build, but expected before the UI is
considered done anywhere beyond the nav rail.

### 8.8 Iconography

Undecided, deliberately deferred — not needed for a functional prototype. The mockups used ad hoc hand-drawn inline
SVGs per instance; a real build wants one consistent icon source. Fluent System Icons would fit the
Segoe-UI/Windows-native direction (§8.4) if a decision is wanted later, but nothing is committed.

## 9. Localization

`Microsoft.Extensions.Localization` + `.resx` resource files. Every UI string is a **stable key**, never the
English string itself used as the key — so reworking the English copy later can never silently break a lookup.
Translations are **hand-authored per language only** — no automatic/machine-translation step anywhere in this
pipeline, by explicit instruction; a `.resx` file is just static key→string pairs someone (the user, or a human
translator) wrote. This also gives the stated future goal — downloadable single-language packs — for free: each
language is already its own satellite resource assembly by construction, so "download and install a language pack
later" needs no bespoke package format, just a distribution mechanism for satellite assemblies (undesigned, not
needed for a first build).

## 10. Local Settings and Logs

Nexus's own settings (distinct from Service's `settings.json`, never routed through the pipe — root §5.2, §4.2)
live at **`%LocalAppData%\Auris\Nexus\settings.json`** — Local, not Roaming: this app's state (window geometry,
theme override, which physical Pods are around) is tied to this specific machine and its USB ports, not something
that should follow a roaming profile to a different PC where none of that context applies. Mirrors, in spirit,
Service's own choice of a local-machine-scoped `%ProgramData%` root rather than a per-user roaming one.

**Shape**: reuses the same `SettingInfo`/`SettingCategory`/`SettingOwner` shape Service exposes over the pipe
(`Auris.Contracts.Pipe`, root §5.2), tagged `Owner: Nexus`, specifically so the Settings page's generic renderer
(§5.4) treats both sources identically with zero special-casing. If this shape (designed around Service's
pipe-routed, elevation-checked settings) turns out not to fit a purely local, non-elevated, non-pipe setting
cleanly, the fix happens in both projects and in `Auris.Contracts` together — not a Nexus-only workaround. Not yet
found inapplicable; carried forward as a watch item, §13.

**Content**: no fixed list — grows as a genuine UX need is identified ("every time something can be a setting for
the UX, we'll add it"). Baseline candidates already implied by decisions elsewhere in this document: theme override
(§8.2, only meaningful when not "Match OS"), language (§9), window position/size. Explicitly **not** a "launch
minimized" setting — rejected outright, since Nexus has no tray/background presence to minimize into (§3.1); it
wouldn't make sense in this app's model.

**Nexus's own diagnostic log file** (as opposed to Service's, which Nexus already reads directly per
`src/Auris.Service/CLAUDE.md` §10.5/§11) was never actually discussed beyond the settings file's location — open,
§13.

## 11. Firmware Update (Parked)

Lives on the Pod detail page (§5.3, **Firmware** tab) as a placeholder only — "coming soon," no backing
implementation — until the flow itself is designed in a dedicated future session, after Auris Pod firmware exists
(matching the root document's Service → Pod → Nexus build order, root §3). Two structural constraints are already
settled, not speculative:

- **Must be Nexus → Service → Pod, never Nexus → Pod directly** — this isn't a new decision, it falls straight out
  of root §5.1: Nexus never touches hardware/USB directly, full stop, and that includes firmware flashing.
- **Nexus passes Service a file path, not a streamed blob over the pipe** — implies a dedicated shared staging
  folder under `%ProgramData%\Auris` with the **inverse** ACL of `logs\` (`src/Auris.Service/CLAUDE.md` §10.5):
  write open to interactive users (so Nexus, unprivileged, can place a file there), read restricted to the service
  account (so Service, which actually flashes, can read it back). A small, self-contained addition to Service's
  `%ProgramData%\Auris` layout when the time comes, not a redesign.

Everything else — the Pod's "unusable while flashing" state, exact command syntax, whether the RP2350's own boot
button makes remote flashing even feasible, and Nexus's own idea of downloading available firmware from a repo into
that staging folder — is genuinely undesigned. Full brainstorm notes: `docs/clipboard/nexus-firmware-update.md`.

## 12. Design Reference

Mockup canvas (rough-fidelity by design — intentionally not polished further, per explicit instruction):
**https://claude.ai/artifact/JkKSH95MRgwULPzH718oAd**

Four artboards: **Dashboard** and **Pod detail / Pairing tab**, each in a light and dark variant (theme switched via
a `theme` prop in the artboard's own Tweaks panel — same file, not duplicated logic). Demonstrates: the frameless
custom titlebar, the hover-expanding icon-only nav rail (§8.5; its CSS transition exists in the mockup file but is
not guaranteed to render correctly in every preview context — treat §8.7's written values as authoritative over
what you see, if they ever disagree), the Dashboard's icon-first status badges and device-preview containers
(§8.5–§8.6), and the Pairing tab's "in use, not disabled" card picker with the inline steal-warning (§6). **Not**
covered by any mockup yet: the Pods list page, the Settings page, the Pod detail page's General/Firmware tabs, and
the startup/splash window (§3.3) — no visual reference exists for any of these, §13.

## 13. Open Items

Carried forward for a clean implementation session to resolve, verify, or explicitly re-defer — none of these
block starting the build, per instruction, except where a section above says otherwise:

- Icon library/source (§8.8) — deferred, gimmick-tier, not blocking.
- Motion/easing token system beyond the one nav-rail reference (§8.7) — deferred, not blocking a functional build.
- Nexus's own diagnostic log file location/format — never discussed beyond the settings file's own location (§10).
- Firmware update flow in full (§11) → `docs/clipboard/nexus-firmware-update.md`.
- Whether pairing can also start from a future audio-card detail page (§6) — door deliberately left open, no page
  designed.
- Auris Setup granting `SERVICE_START`/`SERVICE_STOP` rights to the interactive user/group (§3.4) — a real
  dependency on a component whose own doc (`src/Auris.Setup/CLAUDE.md`) does not exist yet.
- `NexusClient`'s command-string builder/escaper and its per-command `PipeResponse.Data` deserialization (§4) —
  implementation gaps against what `Auris.Contracts`/Service already provide, not design questions.
- The single-instance "bring existing window to front" signaling mechanism (§3.2) — not chosen yet, several
  standard options exist.
- Whether `SettingInfo`'s shape needs adjustment once real Nexus-local settings are built against it (§10) — not
  yet found inapplicable, just flagged as a possibility from the original brainstorm.
- Window chrome details Photino itself governs — exact titlebar hit-testing/drag-region setup, multi-monitor and
  DPI-scaling behavior (§3.5) — not discussed at all; likely straightforward, unverified.
- No visual reference yet for: Pods list page, Settings page, Pod detail's General/Firmware tabs, startup/splash
  window (§12).
