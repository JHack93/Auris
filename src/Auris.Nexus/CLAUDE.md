# Auris Nexus — Component CLAUDE.md

> Status: **implemented, running, and through a first full UI debug pass** (2026-09-22). Every section of this
> document from §3 to §11 describes code that exists under `src/Auris.Nexus/` — all four screens of §5 with their
> detail pages and tabs, §6's pairing from both directions, §7's release-variant split including the Debug tab and
> the trace terminal, §8's token architecture and visual language, §9's keyed strings, and §11's placeholder. All
> three build configurations compile with zero warnings; 60 tests pass (55 in Release, where the dev-only ones are
> not compiled).
>
> **Refinement pass, 2026-09-24:** hosted by WPF instead of Photino (§2), the undocked trace terminal is a real
> window with its layout remembered (§7.3), and every component follows §8.10's rules at a 19px root — worked through
> item by item from the refinement backlog, fully built by 2026-09-30 and then deleted (its last version:
> `git show ff0bdc1:docs/clipboard/nexus-refinement-backlog.md`).
>
> **The window paints, and every screen has now been driven against a live Service** — a Development-environment
> Auris Service with three simulated Pods (one on an incompatible protocol), the real Core Audio endpoints of the
> development machine, and a Virtual Pod over the debug bridge for real change brackets. Until then the window
> stayed blank; that was first misdiagnosed as Photino.Blazor × WebView2 153, and was really an `async Task<int>
> Main` silently losing `[STAThread]` (§13 keeps the corrected record). What the pass found and fixed is §13's
> "First UI debug pass" entry; what it could not reach is listed there too.
>
> §13 remains the list of things still to resolve, verify or flag. This document must not
> contradict the root [`CLAUDE.md`](../../CLAUDE.md); it cites that document's sections rather than restating them,
> per its own §8 convention, and does the same for `src/Auris.Service/CLAUDE.md` wherever a contract is already
> decided there. Design/visual reference: the mockup canvas linked in §12.
>
> **Reconciled against Service's status as of 2026-09-22** (§4, §5.1–§5.3, §6, §7, §10, §13 touched). The most
> consequential change: Service dropped elevation as a security boundary entirely on 2026-09-21 in favor of
> **release variants** (`src/Auris.Service/CLAUDE.md` §18, root §4.3) — this document's old §7 was written against
> the elevation model and has been rewritten around the variant model instead. Everything else touched is either a
> pipe-surface addition (new commands/events/fields, §4) or a UI opportunity a new Service capability opens up
> (§5, §6) — none of it changes this document's screens/nav/visual language decisions themselves.
>
> **Design pass, 2026-09-22 (same day, later session): the mockup canvas (§12) now covers nearly every screen.**
> Two new screens were added and designed, not just mocked up from existing decisions: **Sound Cards** and
> **Sound Card Detail** (§5.5, §5.6) — a dedicated place to manage audio endpoints, with pairing now possible from
> either side (§6) via a bidirectional shortcut between a Pod's Pairing tab and its card's detail page. The nav
> rail grew from 3 items to 4 as a direct consequence (§5). Separately, the trace stream terminal (§7.3) went from
> a parked, undesigned surface to a fully worked interaction model — one dockable panel (bottom or right), not
> three separate entry points — with its own mockups. Aesthetic detail (exact colors, spacing, icon choices) is
> deliberately not repeated here; the mockup canvas is the source of truth for that, per instruction.

## 1. Purpose and Scope

Auris Nexus is the configuration/monitoring GUI for the Auris ecosystem (root §3). It owns exactly one thing: a
Blazor Hybrid desktop UI that is a pure client of Auris Service's single named pipe (root §4.3, §5.1–§5.2). It has
**no logic of its own** beyond presentation and client-side orchestration of existing pipe commands — it never
touches Core Audio, USB, or `state.json` directly, not even for read-only queries (root §4.2, §5.1). This document
owns Nexus's own internal architecture: its app lifecycle, its communication layer, its screens, its visual
language, and its local (never pipe-routed) settings. It does not restate anything already decided in the root
document or in `src/Auris.Service/CLAUDE.md`.

## 2. Stack

- **.NET 10**, UI via **Blazor Hybrid hosted by WPF** — Microsoft's `BlazorWebView` (`Microsoft.AspNetCore.
  Components.WebView.Wpf`) inside WPF windows. Blazor Hybrid rather than a plain HTML/CSS/JS frontend so Nexus
  binds directly to `Auris.Contracts` DTOs as C# objects (no JSON↔JS-interop translation layer per pipe event) and
  reuses the Razor component model already familiar from the user's Blazor Server work.
- **Host changed 2026-09-24, from Photino.Blazor to WPF**, after a spike (`docs/clipboard/nexus-window-spike-results.md`).
  Photino exposes only what works on Windows, macOS and Linux alike, and Auris is Windows-only, so its reason to
  exist here never applied while its ceiling kept being hit: no managed access to WebView2's settings (its
  "devtools off" switch did not take effect, and browser shortcuts, zoom and the status bar could not be switched
  off at all), transparency fixed at window creation, and one Blazor window per app with a second one working only
  by undocumented luck. WPF gives all of that officially: several windows over **one** service provider, every
  WebView2 setting, and native window chrome.
- **Target `net10.0-windows10.0.19041.0`** — required, not incidental: in .NET 10 the WPF BlazorWebView renders
  through `WebView2CompositionControl`, which needs the Windows SDK projection (a plain `net10.0-windows` build
  crashes at first render). It is also what makes window-level transparency work with WebView2 (no child HWND).
  Costs: Windows 10 2004 is the minimum, the app needs the **Windows Desktop Runtime** (Auris Setup installs it,
  `src/Auris.Setup/CLAUDE.md` §6), and the publish grew from ~6 MB to ~30 MB, nearly all of it the SDK projection.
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
process does not open a window at all: it signals the existing instance to restore and foreground itself, then
exits immediately. **Implemented** as a named auto-reset `EventWaitHandle`, also `Local\`-scoped, which the owning
instance waits on — the smallest mechanism that does the job, and distinct from Service's own pipe, which has
nothing to do with this (`Startup/SingleInstanceGuard.cs`).

### 3.3 Startup Sequence

A separate, smaller window drives startup before the main window ever opens — **a window of its own since the move
to WPF** (`Hosting/SplashWindow.cs`, rooted at `Pages/Splash.razor`), transparent at the window level with a
transparent WebView2 background so its rounded card is the only thing painted; `Hosting/NexusShell.cs` opens the
main window once startup succeeds and closes the splash behind it. (Under Photino it was one window playing both
parts, growing from splash size into the main window.)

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
4. Once `Ready`, hydrate `list-pods` / `list-audio`, **then `pair-status --serial S` for every Pod that came back
   paired** (§4) — `pair-changed` (§4) only reports the *next* change, so without this pull the volume/mute
   mini-UI (§8.6) would render blank until something happens to change. Open the main window already populated,
   and close the splash window.

### 3.4 Service Start Authorization (depends on Auris Setup)

Nexus runs unelevated end-to-end — an OS-level fact about starting a Windows Service, unrelated to (and unaffected
by) §7's release-variant story, which is about which *commands* exist in a build, not about the caller's own
integrity level. Starting a stopped Windows Service normally needs `SERVICE_START`
permission, which a standard user does not have by default. **Decided**: `AurisService` is Automatic-start, so
step 2 above is a recovery path, not the normal flow — and **Auris Setup**, at install time, grants the
interactive user/group `SERVICE_START`/`SERVICE_STOP` rights on the service's own SCM security descriptor, so
`ServiceController.Start()` works from Nexus without elevation. Setup does this as of 2026-09-22
(`src/Auris.Setup/CLAUDE.md` §5 step 5); the grant is confirmed on the descriptor, and **Nexus using it is verified
(2026-09-30)**: on the user's installed 0.3.0-beta.1, with the service stopped, opening Nexus started it again at once.

### 3.5 Window Chrome

The native caption is hidden and replaced by a custom titlebar (`Components/TitleBar.razor`): a drag region plus
circular icon-only minimize/maximize/close controls (§8, §12 mockup). **Rewritten 2026-09-24 for the WPF host**
(`Hosting/MainWindow.cs`, `Hosting/NexusWindow.cs`):

- **The window keeps its standard styles** under a `WindowChrome` with no caption, so Windows 11 still draws the
  rounded corners, border and shadow, resizes from every edge, snaps, and maximises into the work area. Every
  control is the window's own native operation. The drag region starts Windows' own move loop (`DragMove`, Snap
  included) — only while the left button is still down, since Blazor delivers the press a moment late — and a
  double-click maximises/restores, as a caption would. A maximised custom-chrome window overhangs the work area by its
  resize border; the content is padded by that amount while maximised. Replaced: the move-by-delta JavaScript bridge
  (`WindowDragBridge`, `aurisWindow` in `nexus.js`) and the hand-sized "maximise to work area" — and with the bridge,
  the renderer crash on F5 (backlog B1).
- **The frame is Windows' own, with the theme's edge colour (2026-09-24)** — `Hosting/WindowFrame.cs`, shared by the
  main and the undocked trace window. The glass frame must stay non-zero: at `GlassFrameThickness = 0` Windows drops
  its frame and only clips the corners, stair-stepped and with no border line (how the first WPF build looked). The
  1px border takes `--window-edge` (`tokens.css`; darker than `--border` in light, so a window reads against a light
  desktop), the same colour as the splash card's page-drawn edge, and repaints on a live theme change.
- **Browser behaviour is a build decision, set on WebView2 itself** (`Hosting/NexusWebView.cs`). A normal release
  turns off developer tools, the context menu, browser accelerator keys (F5/Ctrl+R, Ctrl+F, Ctrl+P, Alt+←/→),
  zoom (Ctrl+wheel, Ctrl+±/0, pinch), swipe navigation, the link status bar, and the mouse's back/forward buttons (a
  document-start script, since they are not accelerator keys). A build with the developer surface (Debug and
  Dev-Release — `AURIS_DEV_TOOLS`, not `DEBUG`) keeps all of them. Editing shortcuts inside fields keep working in
  every build. **This section used to say these were compiled out of Release; that was never true under Photino**,
  whose devtools switch did not take effect and which could not reach the rest at all. Verified 2026-09-24 by
  scripted keypresses: Release — F12 opens nothing, F5 does not reload, Ctrl+P does nothing; Dev-Release — all three
  work, and the page recovers from the reload.
- `--devtools-port N` (developer builds) now goes through `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`, which Photino used
  to override.

### 3.6 Debug Builds Beside an Installed Release

**Added 2026-09-23.** A Debug build of Nexus takes its own name for every resource an installed Nexus also uses, so
it can be run and debugged while a release is installed and running (`Hosting/BuildIdentity.cs`):

- **Pipe**: it connects to `PipeProtocol.DevelopmentPipeName` (`Auris.Service.Dev`) — the pipe a Service started
  with `dotnet run` already listens on (`src/Auris.Service/CLAUDE.md` §7 step 0) — instead of the installed
  Service's `Auris.Service`. `--pipe <name>` still overrides it in any build.
- **Single-instance handles** (§3.2): `Local\Auris.Nexus.Debug.SingleInstance` / `…Debug.Activate`, so a Debug
  launch no longer brings the installed Nexus forward and exits.
- **Local folder** (§10): `%LocalAppData%\Auris\Nexus.Debug`, so a Debug run never rewrites the installed Nexus's
  preferences.
- **Service check** (§3.3 step 2): skipped by default — a `dotnet run` Service is never registered with the SCM, so
  checking the installed one would test the wrong process. `--no-service-check` remains for other builds.

The split is on the build configuration (`DEBUG`), not on `AURIS_DEV_TOOLS`: a Dev-Release is an installed product
like a Release and keeps the shipped names. What no name can separate is the physical Pod — WinUSB grants one
handle, so a Development Service shows a Pod the installed Service holds as *in use by another program* on the
Pods page's refused-devices strip (§5.2, `src/Auris.Service/CLAUDE.md` §15.4); stop the installed Service to debug
against real hardware, then rescan. `BuildIdentityTests` checks each configuration's side of the split.

## 4. Communication Layer

`NexusClient` — a single internal service (DI-injected into Blazor components, not a separate tool/process) that
owns the pipe connection for Nexus's entire lifetime once past startup (§3.3):

- Wraps a `NamedPipeClientStream` to `PipeProtocol.DefaultPipeName`, always in JSON mode (`mode --output json`
  sent once at connect), using `PipeProtocol.JsonOptions` (kebab-case enum serialization already configured
  there) for every read/write.
- Every outbound call is a `PipeRequest(Id, Command)` — `Command` is still the same verb-first text grammar
  (`"list-pods"`, `"pair --serial ABC123 --endpoint XYZ"`) even inside the JSON envelope; the envelope wraps the
  command string, it does not structure it into separate verb/argument fields. A small command-string
  builder/escaper (quoting a `--name` value containing spaces, an empty string, a value that itself starts with
  `--`) is **implemented** in `Client/CommandLine.cs`, written against Service's own tokenizer rather than against
  what looks reasonable.
- Matches `PipeResponse` replies to their request by `Id`; separately raises a typed C# event per unsolicited
  `PipeEvent`, keyed by `PipeEventNames` (`ServiceStatusChanged`, `ServiceStopping`, `PodChanged`, `PodRemoved`,
  `AudioChanged`, `AudioRemoved`, `SettingChanged`). Components subscribe to these rather than re-querying —
  Nexus's own in-memory state mirror is refreshed only by push, per root §4.1/§4.2.
- `PipeResponse.Data` is loosely typed (`object?`) on the wire — which concrete shape it deserializes to
  (`PodInfo`, `AudioInfo`, `PairStateInfo`, `SettingInfo`, `ServiceStatusInfo`, `RemovedInfo`, or a list of one of
  these) depends on which command produced it. `NexusClient`'s per-command methods (`ListPodsAsync()` →
  `IReadOnlyList<PodInfo>`, etc.) are responsible for that deserialization; there is no generic dispatch for it,
  by design. **Implemented**: every typed method names its own payload shape, and `SendAsync(string)` stays as the
  seam for a command that has no typed method yet.
- Command catalog and event names to build against are exactly `src/Auris.Service/CLAUDE.md` §15.4 as of this
  writing. **Normal release** (every install has these): `help`, `status`, `health`, `describe-environment`,
  `mode`, `exit`, `list-pods`, `list-audio`, `pair`, `unpair`, `pair-status`, `set-name`, `forget`, `set-volume`,
  `set-mute`, `get-setting`/`set-setting`/`reset-setting`, `re-enumerate`, `list-rejected`. There is no privileged
  subset any more — elevation as a gate is gone (§7); `force-resync` is an ordinary command that happens to be
  **Dev-Release-only**, not a normal-release command requiring admin. **Dev-Release adds**: `force-resync`,
  `inject-volume`, `inject-mute`, `get-pod-tunable`/`set-pod-tunable`/`reset-pod-tunable`, `drop-pod`, `save-now`,
  `reload-state`, `trace` — see §7 for what a Dev-Release Nexus does with these. Events: `service-status-changed`,
  `service-stopping`, `pod-changed`, `pod-removed`, `audio-changed`, `audio-removed`, `setting-changed`,
  `pair-changed`, `source-health-changed` (followed since 2026-10-01 for §5.9, with `health` read in every
  hydration — best effort, so a Service that cannot answer it still hydrates); Dev-Release adds `trace-frame`, `trace-summary`, `trace-dropped` (§7.3). If a screen in §5 needs
  a command that does not exist yet, that gap is left as an explicit `// TODO(service):` note rather than worked
  around client-side — a separate session extends Service/Contracts.
- **`pair-status` is the pull-side counterpart to `pair-changed`, the same shape as `list-pods`/`list-audio`
  against `pod-changed`/`audio-changed`.** `pair-changed` only reports the *next* change to a pairing's live
  state (volume, mute, `IsChangeInProgress`, …) — it does not hand a newly-subscribed client the current value,
  the same way `pod-changed` doesn't retroactively describe a Pod's state at the moment of connection either.
  **This is Nexus's own hydration responsibility, not a Service gap** — `pair-status --serial S` already exists
  and already returns everything needed (§21's `pod-live`/`audio-present`/`swallowing-stale-input` included);
  Nexus just has to call it, in three places: at startup for every already-paired Pod (§3.3 step 4), right after
  a `pair` command succeeds (so a freshly-paired card isn't blank until its first change), and as part of the
  reconnect rehydration below.
- **Reconnection is not optional and needs designing, not just noting.** `PipeRequest`/`PipeResponse` and every
  event above assume a live connection; Service's own decision *not* to put a sequence number on state events
  (`src/Auris.Service/CLAUDE.md` §14) rests entirely on "a client does one full re-read after every reconnect" —
  that re-read is `NexusClient`'s responsibility and nothing describes it yet. On an unexpected pipe drop (Service
  restarted, crashed, or a `service-stopping` event followed by the connection actually closing),
  `NexusClient` must detect the break, attempt to reconnect (bounded retry/backoff — exact policy open, §13), and
  on success re-run the same `list-pods`/`list-audio`-then-`pair-status` hydration §3.3 step 4 does at startup
  before trusting its in-memory mirror again. Until reconnected, the UI should show a disconnected state rather
  than a silently stale one. **Implemented** in `NexusClient`: a supervisor task watches the live connection, and
  on a drop reconnects (250 ms doubling to a 5 s cap) before re-running hydration and raising `Hydrated` with the
  full re-read — consumers replace their mirror from it rather than merging. Two properties of that loop are worth
  stating because a live Service proved both matter, and neither was obvious from the design:
  - **Reconnection never gives up.** After 12 attempts the state goes `Disconnected` so the UI can say so, but
    attempts continue at the capped delay until Service returns. A companion app whose service comes back a minute
    later must notice by itself; making the user restart Nexus would be a worse answer than a slow retry. (The
    first implementation treated a *connect timeout* — which surfaces as a cancellation, since the timeout is a
    linked `CancelAfter` — as its own shutdown, and abandoned reconnection on the first attempt.)
  - **Events are held while hydrating and replayed after.** A snapshot is several round trips, so an event landing
    mid-hydration describes state newer than part of it; raised immediately, the snapshot then overwrites it and
    that change is lost until something unrelated happens to change again.

  Only the disconnected-state UI is still open, §13; the cadence is a shipped default a user never configures (§7.2).

## 5. Navigation and Screens

Top-level nav: **Dashboard**, **Pods**, **Sound Cards**, **Settings**, and **Info** pinned apart at the very bottom
(§5.8, 2026-09-29) — icon-only rail, collapsed at rest,
expanding to show labels on hover (§8.5, §12). **Grew from 3 to 4 items 2026-09-22**, when Sound Cards (§5.5) was
added as its own top-level screen rather than folded into Pods or a Pod-detail sub-view — audio endpoints are a
distinct entity with their own lifecycle (`AudioStatus`, `src/Auris.Service/CLAUDE.md` §6.3) and their own
management need (rename, forget-by-disconnection, initiate pairing), the same standing Pods already has.

### 5.1 Dashboard

Landing screen. Shows only Pods with a *live* PodLink — every `PodStatus` except `Disconnected`
(`src/Auris.Service/CLAUDE.md` §6.2; `Removed` never appears anywhere, by definition). One card per Pod: name,
compact icon-only status indicator (§8.5), and a read-only device-preview container (§8.6) mirroring current
volume/mute — **corrected 2026-09-22: sourced from `PairStateInfo` only** (via `pair-status`/`pair-changed`, §4),
never `PodInfo`, which carries no volume/mute field at all — no controls, quick mute/volume stays the Pod's/OS's
job (root §2). **Read-only means no volume/mute control, not "not interactive" (2026-09-24, backlog E2):** the whole
card opens that Pod's detail page (General tab) — a real link stretched over the card, so focus + Enter works — with
a hover/press affordance; "Pair a card" is a separate target to the Pairing tab, drawn above the link rather than
nested in it, and so is the status pill, whose tooltip must stay reachable. The device preview lets a click
through to the card's link, so it opens the Pod like the rest of the card; an unpaired Pod's preview shows "+"
and is itself a (mouse-only) link to the Pairing tab, beside the keyboard-reachable button below it (2026-09-30,
backlog J13). The status indicator's tooltip is `PodInfo.StatusDetail` when present
(`src/Auris.Service/CLAUDE.md` §21's addition — the actual reason behind `warning`/`incompatible`/`handshaking`,
prose for a human) falling back to the bare status word for states that explain themselves (`orphaned`, `paired`,
…) and have no detail to show.

**Diagnostics commands are available here, not mandatory as dedicated controls** (decided with the user
2026-09-22, applies equally to §5.2): `health`/`describe-environment`/`re-enumerate`/`list-rejected` (§4) are
tools Nexus reaches for when a screen's own state looks wrong, not a checklist of buttons to place. A concrete,
already-anticipated case: if a Pod or card the user expects isn't showing up, a "having trouble? rescan" prompt
on this screen calling `re-enumerate` is a reasonable use — but whether *this* screen gets that prompt, versus
Pods (§5.2) alone, is a per-situation call for whoever builds the screen, not a rule to enumerate in advance.

### 5.2 Pods

The full registry, including persisted-but-absent (`Disconnected`) Pods — this is where a Pod you'll never plug in
again gets forgotten (§5.3). Opening a Pod navigates to its detail page.

The natural home for `list-rejected` (§4) — USB devices Service saw and refused, for the "I plugged it in and
nothing happened" case — and for a `re-enumerate` rescan action, since both are about devices that *aren't*
showing up as Pods, which is this page's subject. As with §5.1, neither is a mandated dedicated control; this is
where they'd go if/when a screen author decides they're worth surfacing here.

Whether this page's rows reuse the Dashboard's card-and-device-preview treatment (§8.6) or a plainer list/table is
undesigned — no mockup exists for it (§12/§13). Either way, the same live `PairStateInfo` data (§5.1) is equally
available here; only the visual treatment is open, not the data.

### 5.3 Pod Detail

The page header carries the same device-preview container as the Dashboard card (§8.6, same `PairStateInfo`
source, §5.1) — worded rather than icon-only here, per §8.5's "full badges where there's room" rule, but the same
live data and the same component. **Header layout (2026-09-30), shared with Sound Card Detail (§5.6):** title and
status, sub-line, any note about the Pod (fault reason, suspended pair, the dev stale-input note) and then the tabs
form one column left of the preview, with one divider under both; the column is at least the preview's height
(`--device-frame-size`), so the title and the tabs sit at the same heights on both detail pages and a note never
pushes the tabs down. Tabs that do not fit the column scroll sideways (`Components/TabStrip`, shared by both detail
pages): chevrons that carry their own edge fade and show only on a side with more to scroll to (`nexus.js`'s
`aurisTabs`, kept current by the row's scroll events and resize observation), scroll snapping that leaves a whole tab
beside a chevron, and drag-to-scroll. The browser's own `::scroll-button` was tried first and dropped the same day: in
this WebView it stayed drawn with nothing to scroll, which a DevTools reading of its state did not reveal — only a
screenshot did. Tabs: **General** (since 2026-09-24, backlog E5: a "Paired with <card>"
box first — the card's flow icon, a plain Connected/Disconnected line, **View card**; unpaired, "Not paired" with a
button to the Pairing tab — then rename via `set-name`, identity, Forget), **Pairing** (§6), **Firmware** (stub, §11), and
— **Dev-Release only** — **Debug** (§7.2): injection (`inject-volume`/`inject-mute`) and this Pod's tunable
overrides (`get/set/reset-pod-tunable`). The tab itself does not exist in a normal-release Nexus, mirroring how
the commands behind it don't exist in a normal-release Service (§7.1) — not a hidden/disabled tab, an absent one.
**Reconnect (2026-09-30)** sits beside the header's status pill: an icon-only button (`IconName.ReconnectPod`, the word
as tooltip) running `reconnect-pod` (`src/Auris.Service/CLAUDE.md` §14). It is for the one case where the Pod shows "no
service" while this page says connected, which Service cannot see; the pill itself shows the Pod going through
handshaking and back. Present whenever the Pod has a link (`PodInfo.Connected`), disabled while it is handshaking or a
request is in flight, no confirmation. Square at the pill's own height, whatever that comes to: the two share a grid
cell height (`PodDetailPage.razor.css`), since a flex item's `aspect-ratio` does not widen it from a stretched height.
The glyph (Fluent's sync arrows) is size 17, 20.19px at the 19px root — the first size rounding to an even pixel
count, which centres it in the circle — and turned 45° clockwise, both chosen by the user by eye. Neutral like the
other icon buttons (Rescan), not accent: a recovery action should not outshout the status beside it.
**Forget** (`forget --serial S`) lives here behind a confirmation dialog — it deletes all saved info and the Pod
disappears from every list the moment it's also not connected (`src/Auris.Service/CLAUDE.md` §6.1's persistence
trigger rule already gives this for free, no client-side special-casing needed).

Every card row on the Pairing tab (not "No card") carries a small arrow straight to that card's own Sound Card Detail
page (§5.6) — the reciprocal of that page's **View Pod** button, so navigation works in both directions (§6). Every
row since 2026-09-24 (backlog E3), where it used to be only the paired one; the Pod rows of §5.6's picker got the
same arrow to each Pod. The arrow only navigates and never selects (a link inside the row's label follows the link);
a selection not yet saved is simply left behind — accepted.

### 5.4 Settings

A generic renderer only — no per-setting logic anywhere in the UI layer. One `SettingsCategorySection` +
`SettingRow` component pair driven purely by `SettingInfo.Type`/constraint (choice→dropdown, ranged number→slider,
string→text field), grouped by `SettingCategory` in declaration order (root §5.2), fed by `get-setting` (Service's
live catalog, `Owner: Service`) merged with Nexus's own local settings (§10, `Owner: Nexus`). Content/behavior for
individual settings beyond this scaffold is explicitly deferred — "we'll fill those in as it becomes common sense"
was the actual instruction, not a gap to fill speculatively now.

### 5.5 Sound Cards

The full audio-endpoint registry, from `list-audio` — present and persisted-but-absent alike, the same set §6
describes for the Pairing-tab picker (`src/Auris.Service/CLAUDE.md` §6.3). One row per endpoint: name, the flow
(Input/Output) as icon and as the only subtitle, the status pill (§9), and — when paired — a small link chip naming the owning Pod, straight to that Pod's
detail page (§6). Opening a row navigates to Sound Card Detail (§5.6). Same relationship to `re-enumerate --audio`
and diagnostics as Pods (§5.2) — available when useful, not a mandated dedicated control (§5.1).

### 5.6 Sound Card Detail

**Tabbed like Pod Detail since 2026-09-24 (backlog E4)**: the same header, then **General** — the "Paired with
<Pod>" box with **View Pod** (or "Not paired"), the rename field, the identity snapshot, in that order — and
**Pairing**, the picker below with an arrow to every Pod (§5.3). No Firmware or Debug tab. Routes `/cards/{id}`
(General) and `/cards/{id}/pairing` (`Pages/CardTabs/`). The picker offers only Pods that can drive a card: an
incompatible Pod is **hidden, not disabled**; a disconnected one stays (pairing while it is absent is valid, §6); the
exception is the card's current Pod, still listed if it has since become incompatible, with the reason as its
subtitle. The rest of this section describes the page's content as it was before the split, still accurate per tab.

Single page per audio entity: identity (Flow, Windows name halves, hardware instance ID, form factor — the
identity snapshot of `src/Auris.Service/CLAUDE.md` §17.1, read-only), a rename field (`set-name --endpoint`), and
— the reason this page exists rather than just being a drill-down of §5.5 — a **"Pair with a Pod" picker**,
symmetric to the Pairing tab's card picker (§6) but with the roles reversed: rows are Pods, not cards, the
currently-paired one shows selected, an already-paired-elsewhere Pod carries the identical "in use" steal warning,
and the same shared pairing client method (§6) is what a "Save pairing" here calls — no second pairing
implementation. When the card is currently paired, a **View Pod** shortcut goes straight to that Pod's detail
page, completing the round trip: Pod → Pairing tab → this page → View Pod → back.

### 5.8 Info

**Built 2026-09-29 (backlog J6)**, as an open-source desktop app is expected to have one (`Pages/InfoPage.razor`,
`/info`). Auris goes open source at v1.0.0.

- **Versions**: Nexus and Service ship together, so when both version and build variant match (Service's build from
  `describe-environment`) the page shows one Version row and one Build row. Otherwise — they differ, or Service is
  not connected — it shows one row each, `version · build`, with "Not connected" for Service (user, 2026-09-29).
  The protocol version follows while connected. **Copy info** puts those, the Windows and .NET versions and the UI language on the
  clipboard, in English, for a bug report; **Open logs** opens Nexus's log folder (§10).
- **Updates** (2026-10-04, §11.2): one status line (checking, couldn't check, sign in, update available, or "Up to
  date · checked <time>"), **Check now** as an icon, and when there is one the new Auris version (with its changelog)
  or the language updates, each with **Update**. When GitHub needs a sign-in, the same sign-in card as the Firmware tab
  appears below.
- **Links**, opened in the default browser (an ordinary external anchor; BlazorWebView hands it to Windows): `CHANGELOG.md` opened at this version's section, through the explicit
  `#v<version>` anchor the release script requires (`src/Auris.Setup/CLAUDE.md` §8) — an unreleased version has
  none, so the file opens at the top, where `[Unreleased]` is (user, 2026-09-29); the Pod
  firmware's own changelog, which the Firmware tab (§11) links to as well; the source; and Issues. The repository is
  private until then, so the links work only for someone with access.
- **Third-party components**: what the PC software ships and under which licence, each text embedded from
  `Resources/Notices/` and shown on click (`Resources/ThirdPartyNotices.cs`). Build- or test-only packages are not
  listed. A package that ships gets a row when it is added.
- **Legal**: "© 2026 Giuseppe Gasparro and contributors", and the licence of Auris itself — **not chosen yet**, so
  `ProductInfo.License` is null, no row is shown, and the repository has no `LICENSE` file.

Every fact the page states is in `Hosting/ProductInfo.cs`, so the page and Copy info cannot disagree.

### 5.9 Notifications

**Built 2026-10-01**, with the user, for what affects the whole app rather than one page. The first case is a
Service discovery source that is not running (`src/Auris.Service/CLAUDE.md` §21): Pods or sound cards silently
stop appearing on every screen, so the user is told wherever they are.

- **Two kinds.** An **event** happened and is done. A **condition** is true until Service reports otherwise: it
  stays in the panel's Active list after its toast is dismissed, keeps its action, and **resolves by itself** into
  history ("Resolved at hh:mm", worded as the good news), with a short toast saying so. Producers re-assert what they
  see on every change; the store de-duplicates by key, so that costs nothing and raises no second toast
  (`State/NotificationCenter.cs`).
- **Toasts**, bottom-right, stacked upward, the newest at the bottom pushing the others up; at most three. An event's
  and a resolution's toast hide after 6 s, paused while hovered; an active condition's stays until dismissed. None
  show while the panel is open.
- **The bell**, in the titlebar before the dev badge: an unread count, and the filled bell in the danger tone while
  any condition is active, so a dismissed toast never hides a problem that is still there.
- **The panel** overlays the window from the right — pushing nothing, above the nav rail and a docked trace terminal,
  below a dialog. Active on top, history ("Earlier") below, Clear empties history only. It closes on the bell, on Esc,
  and on any click outside it; its backdrop starts below the titlebar, so the titlebar still drags the window while it
  is open (user, 2026-10-01). Opening it marks everything read and puts the toasts away. An undocked trace terminal is
  a window of its own, which the panel cannot cover.
- **Session only**, in memory, history capped at 100: on the next launch every active condition is rebuilt from
  Service. Text is stored as resource keys and arguments, so a live language change re-renders it (§9).
- **Hosted by `TitleBar`**, which every main-window page draws; the detail pages use their own shell (§5.3), so the
  main layout would have missed them. The undocked trace window has no bell.

**Discovery health** (`State/SourceHealthNotifier.cs`): one condition per source not `running` — "Pods / Sound cards
can't be discovered right now", the source name and Service's error as detail, and **Restart discovery**, which runs
`re-enumerate` for that kind only. Read from `health` in every hydration and kept current by `source-health-changed`
(§4). Verified 2026-10-01 against a Development Service whose debug-bridge pipe was squatted from PowerShell: the toast
on the Dashboard, the panel, then the squatter released and Restart discovery pressed — resolved, bell back to normal.
Nothing else produces notifications yet; each further one is its own agreed addition.

## 6. Pairing UX

The card picker on a Pod's **Pairing** tab (§5.3) lists **every** known audio entity from `list-audio` — present and
persisted-but-absent alike (`src/Auris.Service/CLAUDE.md` §6.3) — no setup wizard, no precondition. Pairing to a currently-disconnected card is
architecturally fine as-is: the association just gets written to `state.json` and the pair sits `Suspended`
(`src/Auris.Service/CLAUDE.md` §6.6) until the card reappears.

**Row shape, both pairing lists (2026-09-29, backlog J11/J12).** Which row is the current pairing is said by the
radio and the row highlight only. Every row's pill is that row's own device status (§9); a device paired to
something else instead shows the other device's **name** in a warning pill, the full sentence as its tooltip. The
subtitle is the flow alone on card rows and absent on Pod rows — never a repeat of what the pill says.

An already-claimed card is **never disabled** — it's flagged by its owner's name, and selecting it shows an
inline warning that doing so will unpair it from its current Pod first. `AudioInfo.PairedSerials` already reports
ownership directly (no need to cross-reference `list-pods`' `PairedAudioId` the way an earlier draft of this
conversation assumed). Since Service's `pair` command only documents replacing *this* Pod's own previous
association, not clearing the *target endpoint's* existing one (`src/Auris.Service/CLAUDE.md` §15.4), Nexus
orchestrates the steal itself: `unpair --serial <currentOwnerSerial>` then `pair --serial <thisSerial> --endpoint
<cardId>`. Not atomic — a narrow race with another client is possible between the two calls — accepted for a local
single-desktop tool, and the final broadcast (`pod-changed`/`audio-changed`) is authoritative regardless, so
Nexus's UI can't end up silently wrong, only briefly stale.

**Decided and designed 2026-09-22** (was previously left open): pairing can also be initiated from the audio-card's
own detail page (§5.6) — its "Pair with a Pod" picker is the exact mirror of this tab's card picker, roles
reversed. What was flagged as worth keeping cheap turned out to matter immediately: the actual pairing call
belongs behind one shared client method, called identically from both directions, rather than inlined into either
component — there is exactly one pairing implementation, not two that happen to agree today.

**The steal sequence is no longer just "two calls, briefly stale" — it's a documented wire sequence Nexus can
reflect.** Re-pointing a live Pod (`src/Auris.Service/CLAUDE.md` §3.15) now goes `StateSync{None}` →
`AudioName{new}` → `StateSync{Paired, new values}`, and the pair spends a window **swallowing stale input** from
the old association before the new one is trusted (`PairStateInfo.SwallowingStaleInput`,
`src/Auris.Service/CLAUDE.md` §21). None of this
changes what Nexus must do — the final broadcast is still authoritative regardless.

**Decided 2026-09-24 (backlog B3): that state is not shown to the user as progress.** An earlier note here suggested
a brief "reassigning…" state backed by `SwallowingStaleInput`, and the first build showed it as a spinner. It is not
brief: the flag clears only on the Pod's next bracket boundary, so on a Pod that was idle during the re-pair it stays
set until the next touch — the spinner could run forever over a Pod that was working perfectly. It is also nothing a
user can act on (§9). A normal release therefore shows nothing; a Dev-Release or Debug build shows it, in the same
place on the Pod-detail page, as developer information in the `--dev` styling — "Stale-input guard armed", a static
fact with no spinner and no ellipsis — beside, never instead of, a real warning such as a suspended pair.

## 7. Release Variants and the Developer Surface

**Supersedes this document's earlier "Elevation-Aware UI" section.** That design (Nexus checking its own process
token for Administrator and hiding privileged-command UI accordingly) was written against a Service model that no
longer exists: elevation was removed as a security boundary entirely on 2026-09-21
(`src/Auris.Service/CLAUDE.md` §10.2, §18.1) on the grounds that elevation should gate things that affect
critical areas of the OS, and nothing Auris Service does affects any. **An elevated Nexus process unlocks nothing
on the pipe — there is nothing left to unlock by elevation.** What replaced it, ecosystem-wide (root §4.3), is a
**release-variant** split: a normal release and a **Dev-Release** of each PC-side component, and a command or
setting that shouldn't be in a normal user's hands simply isn't declared in that variant's build at all
(`src/Auris.Service/CLAUDE.md` §18.3's "a command declares itself Dev-only by not being declared"). Nexus needs
the same split, for the same reason, and this section replaces the old runtime-check design with it.

### 7.1 The Build Split

**Decided (2026-09-22): Nexus mirrors Service's build mechanism exactly**, for consistency across the two .NET
components that already share `Auris.Contracts` — there is no reason for the two halves of one release variant to
be defined two different ways. Concretely:

- **Three configurations**: `Debug`, `Dev-Release`, `Release` — same names as Service's (`src/Auris.Service/CLAUDE.md`
  §18.3), declared the same way (`Directory.Build.props`'s `Configurations`, `Auris.slnx`'s `BuildType`, since
  `Dev-Release` isn't a name the SDK recognizes as a release build on its own — `Dev-Release` must explicitly set
  `Optimize`/`DebugType`/`DebugSymbols`, exactly as Service's does).
- **One compile symbol, `AURIS_DEV_TOOLS`, present in `Debug` and `Dev-Release`, absent from `Release`** — the same
  symbol name Service uses, so a contributor working across both projects has one concept to hold, not two. Nexus
  has no equivalent of Service's `AURIS_DEBUG_BRIDGE` (that gate is about an alternate hardware-facing transport,
  `src/Auris.Service/CLAUDE.md` §9 — nothing in Nexus stands in for a Pod).
- **A Dev-only Razor page/component/tab is compiled out with `#if AURIS_DEV_TOOLS`** around its route/registration,
  not runtime-hidden behind a flag — matching Service's "absent, not refused" principle. This is a stronger and
  simpler guarantee than the old admin-token check ever was: the component genuinely is not in a `Release` binary.
- A **Dev-Release Nexus can still, in principle, be pointed at a normal-Release Service** (mismatched installs) —
  its Dev-only commands then come back `unknown-command`, which is expected, ordinary behavior, not a fault to
  special-case. `describe-environment` (§4) lets Nexus tell the two apart if it ever needs to (e.g. to explain a
  Debug tab that renders but whose actions all fail) — whether it's worth doing that proactively is open, §13.

### 7.2 What Dev-Release Nexus Exposes

Everything below exists only when `AURIS_DEV_TOOLS` is defined, mirroring the identical Service-side gate:

- **The Debug tab on Pod Detail** (§5.3): injection (`inject-volume`/`inject-mute`, driving a Pod as though the
  user touched it) and this Pod's tunable overrides (`get/set/reset-pod-tunable`, `src/Auris.Service/CLAUDE.md`
  §19 — a developer's per-Pod calibration values, reported against the Pod's own compiled-in defaults, never
  correlated or validated against Service's own settings; Service deliberately does none of that correlation, so
  Nexus shouldn't invent it either).
- **A Dev-Release variant of the Settings page** (decided and mocked up 2026-09-22, §12) — not a section bolted
  onto the normal page, a genuinely different build of it, with a **Developer Tools** category. **Changed
  2026-09-24 (backlog D3):** that category is no longer Nexus-only. Service's developer settings with no user topic
  (`change-timeout-ms`, `require-active-console-session`) are filed there too, and the `Protocol`/`Security`
  categories they used to have are gone; a developer setting that does belong to a user topic stays there with the
  DEV chip (the log file size under Logging, §10). **Sub-grouped 2026-09-24 (backlog D4)** by `SettingScope`
  (root §5.2): one sub-heading per non-empty scope, in its declaration order, inside the one card; an unscoped setting
  goes last under no heading. Nexus's own: `Nexus` for `nexus.dev.trace-history` and
  `nexus.dev.service-start-timeout-ms` (service discovery through the SCM — Service never sees it), `NexusService`
  for the other connection timings. Service's assignments are `src/Auris.Service/CLAUDE.md` §3.8.1. **Implemented 2026-09-22** as `SettingCategory.Developer` in `Auris.Contracts`
  (root §5.2): declared in the shared enum like every other category, so the two components can never spell it two
  ways, and last in declaration order so it sorts to the bottom. Its first residents are Nexus's own
  connection-timing knobs (`Settings/DevConnectionSettings.cs`) — the reconnect cadence and timeouts of §4, which a
  developer chasing a flaky pipe wants and a user should never be asked to calibrate; the whole file is inside
  `#if AURIS_DEV_TOOLS`, so a normal build has no such setting rather than a hidden one. That category is also
  where `save-now` and `reload-state` live (both global, not Pod-scoped, so Settings is the right home rather than
  Pod Detail) and where the trace terminal is opened from (§7.3). `drop-pod` is Pod-scoped and belongs on the Debug
  tab instead, alongside injection — decided by the same reasoning, not yet drawn in the mockup, §13.
- **The trace stream terminal** — big enough a UI surface to own its own subsection, §7.3.

### 7.3 The Trace Stream Terminal

Service's AurisPair trace stream (`src/Auris.Service/CLAUDE.md` §20) exists specifically **for a dev-tools
terminal in Auris Nexus** — that document says so directly, and hands the rendering problem to this one: *"The
rendering — summary pushed above its frames, indented, coloured — is Nexus's problem."* **Designed and mocked up
2026-09-22** (§12); no longer parked.

**One feature, not three.** An earlier pass toward this (dropped the same day) had a Dock link, an "Open in
window" link, and a separate always-floating Terminal page as three distinct things a user had to choose between.
That's gone. There is exactly one trace terminal, and it has exactly one state that moves: **docked** (attached
inside the main Nexus window) or **undocked** (its own separate OS window) — with a control to switch each way
from wherever it currently is, not a one-way "open elsewhere." Settings' Developer Tools category (§7.2)
therefore has exactly one entry point, **Open**, which brings it up docked.

- **Docked, not modal.** The rest of Nexus — nav rail, whatever page is open — stays fully interactive while the
  panel is docked; it is an attached drawer, not a dialog. It keeps receiving `trace-frame`/`trace-summary` events
  the whole time regardless of which page has focus, since the subscription lives on the pipe connection (§4),
  not on any one page component.
- **Dock position is a user choice, bottom or right**, switchable from a control in the panel's own header in
  either state (docked or undocked — the undocked window shows the same control, so where it'll land is chosen
  before re-docking, not decided for you). The two positions are different enough — a horizontal drawer with a
  full-width header row and inline serial/timestamp columns, versus a narrow vertical panel with a stacked header
  and one-Pod-at-a-time compact log lines — that they're genuinely two layouts sharing one data source, not one
  layout with a CSS flip; see the mockup (§12) rather than re-deriving the exact breakpoints here.
- **Undocking and re-docking are the same control from either side (2026-09-24, backlog E6):** one three-way
  selector — bottom, right, own window — with the current one lit, in the docked panel's header and in the floating
  window's (`Hosting/TraceWindow.cs`, owned by the main window). It replaced a bottom/right picker plus a separate
  Undock/Dock button, which let the picker look chosen while the terminal was in its own window. Same subscription,
  same in-flight data across the move, no re-subscribe-from-scratch flicker.
- **Where the terminal was left is remembered (decided 2026-09-24):** the last docked position, the size at each
  docked position (bottom height and right width, separately) and the undocked window's position and size, saved as
  they change — the undocked window at the end of each move or resize and on close — so opening the terminal brings it
  back docked where it last was at that position's size, and undocking brings the window back where it last was.
  **Whether it was open is not remembered**: opening it, and undocking it, are always the user's actions. Stored in
  `ui-state.json` (§10); the docked panel is resized from its handle (drag; double-click resets). Developer builds only,
  like the terminal. `Hosting/TraceWindowHost.cs`.
- **A remembered place on a display that is gone is not used (decided 2026-09-24, both windows).** A saved position
  counts only if the window's top strip — where it is dragged from — lands on a monitor that is still connected
  (`Hosting/Displays.cs`), not merely inside the box around all monitors, which on unequal monitors includes gaps no
  display shows. Otherwise the **main window** opens centred on the **primary** monitor at its default size, and the
  **undocked terminal** opens on **the monitor the main window is on**, in the main window's bottom-right corner, kept
  inside that monitor's work area; each is shrunk to fit a monitor smaller than it. Verified on a three-monitor desktop
  with both windows saved into the uncovered band above the side monitors, and with the main window on a side monitor.

What Service's design fixes, and what Nexus must therefore honor regardless of dock state:

- **Subscription, not a query**: `trace (--serial S | --all) [--level off|semantic|frames]` — the terminal picks a
  Pod (or `--all`) and a verbosity, then receives `trace-frame`/`trace-summary`/`trace-dropped` events (§4) until
  the subscription changes or the connection drops. There is no poll-and-refresh version of this screen.
  `--level semantic` (the default) shows one line per gesture, retrospectively, only once it ends; `frames` shows
  every wire frame live, plus the same retrospective summary on top of it (Service emits summaries at both
  levels precisely so a raw `frames` trace is still readable without a second terminal open).
- **Grouping key is `(serial, bracket)`, not arrival order.** `bracket` is stamped on a `trace-frame`
  the moment a gesture opens, before any `trace-summary` exists for it — the terminal opens a provisional
  group on first sighting an unfamiliar `bracket`, indents subsequent frames for that same `(serial, bracket)`
  under it, and fills in the group's header once the matching `trace-summary` arrives. An event with **no**
  `bracket` key at all (absent, never an explicit null) is atomic and renders flat, with no header to wait for.
  `--all` means several Pods' brackets interleave, which is why `serial` is part of the key, not just `bracket`.
- **A summary's `terminated` reason matters as much as its values** — a bracket can close via a real `ChangeEnd`,
  via Service's own sliding-timeout expiry (a Pod that stopped talking mid-gesture), or `discarded` (residue
  swallowed on re-pair, §3.15/§6; a suspended pair; an endpoint fault) — the terminal styles these visibly
  differently, since `discarded` in particular is exactly the kind of thing this tool exists to make visible.
- **`trace-dropped` must be shown, not silently absorbed** — it carries a count, and pairs with a summary's
  `frame-count` so the terminal can render "12 of 15 shown" rather than presenting a partial bracket as complete.
- **Two terminals can watch the same Pod at different verbosity simultaneously** without interfering (Service
  filters delivery per-session against production, which is the max any subscriber asked for) — a Nexus instance
  should not assume it owns a Pod's trace subscription exclusively just because it opened one.

### 7.4 Open Question Carried From Service's Own Doc

**Whether a Dev-Release Nexus is only a UI for Service's Dev-Release surface, or carries dangerous/developer-only
behavior of its own** (e.g., a local debug log verbosity beyond what §10 already plans, or Nexus-side test
scaffolding) is explicitly still open on the Service side (`src/Auris.Service/CLAUDE.md` §18.1's open items) and
is equally open here — not decided in either direction. Tracked in §13.

## 8. Theming and Visual Language

### 8.1 Token Architecture

One global stylesheet (`wwwroot/css/tokens.css`) owns the **semantic theme variables** — colors, and the size scale
(spacing, radii, font sizes, content widths), the motion scale (§8.7) — as CSS custom properties named for their
role, never their value. Every stylesheet consumes them via `var(--token)` and never contains a raw color.

**Two layers of structure, decided with the user 2026-09-24** (superseding the 2026-09-23 note that shared building
blocks would become components with their own scoped CSS): **`wwwroot/css/app.css` keeps every general style** — the
shared vocabulary (`.card`, `.pill`, `.row`, `.btn`, `.seg`, …), page structure, and a small set of layout/text
utilities (`.grow`, `.fill`, `.mt-lg`, `.item-title`, …) — because those are what change the whole app's look in one
edit, and splitting them across components would scatter exactly the thing that must stay in one place. A
component's own `.razor.css` holds **only what is specific to that component and cannot be generalised** (a fixed
column width in one row, one badge's padding). When in doubt, it is general.

### 8.2 Light / Dark / Match-OS

Three modes, "Match OS" is the default: reads `prefers-color-scheme` at startup and stays subscribed to its change
event (event-driven, not polled, per root §4.1) unless the user has set an explicit override, which is stored in
Nexus's own local settings (§10). Applied via a `data-theme` attribute on the app's root element, selecting between
two token blocks (§8.3).

### 8.3 Palette

**Rewritten 2026-09-24 (backlog F1), on Darkly-like principles, not a copy.** Every background, surface, border and
text token is a **pure neutral grey (R = G = B)** in both themes — the mockup's values carried a blue bias, and with
the accent used for every "current" state the whole UI read blue. Saturated colour is reserved for a small semantic
set, the same in both themes, and only on small details:

| Token | Light | Dark |
|---|---|---|
| `--bg` | `#f4f4f4` | `#0f0f0f` |
| `--surface` | `#ffffff` | `#1a1a1a` |
| `--surface-2` | `#ebebeb` | `#242424` |
| `--border` | `#e0e0e0` | `#2c2c2c` |
| `--window-edge` | `#bcbcbc` | `#2c2c2c` |
| `--text` | `#1a1a1a` | `#f2f2f2` |
| `--text-muted` | `#666666` | `#9e9e9e` |
| `--text-faint` | `#9a9a9a` | `#6e6e6e` |

Semantic set (each with a `-bg` tint at ~15%): `--primary` `#3d6fb6` — the action and the chosen option (primary
button, toggle, radio, focus ring, a selected row's edge, the volume arc); `--secondary` `#6c6c6c`; `--info` `#3a9bd9`
— something live or under way (handshaking, the trace's live markers); `--success` `#2fb872`; `--warning` `#e2992f`;
`--danger` `#e5555c`; plus the separate `--dev` marker. **Where you are is neutral**: the active nav item, tab and
icon-link are a grey fill in the text colour, not a colour. `--accent` no longer exists. Radii: `--radius-card` for
cards and panels, `--radius-pill` for every control, row, chip and note (rem, `tokens.css`) — since 2026-09-24 there is
no in-between rounded-rectangle radius; the old `--radius-control` is gone. A dropdown's open list is drawn by Nexus
too (`appearance: base-select`, `app.css`), not by Windows.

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

**The rail collapses when the pointer leaves the window from it (2026-09-29).** WebView2 does not reliably report
that leave (across the resize border, on a fast move, or when another window comes over it), so the CSS hover
stayed on. While the rail is expanded, and only then, the page tells the host (`rail-open`/`rail-closed`, `nexus.js`
`aurisPointer`) and `Hosting/PointerAwayWatcher.cs` checks at 20 Hz which window is under the cursor; once it is not
Nexus, the page is marked `pointer-away`, which the rail's hover rules exclude, until the pointer moves over the page
again. The timer is root `CLAUDE.md` §4.1's sanctioned UI-hover exception; a low-level mouse hook was rejected (up
to 1 kHz of callbacks, and a stalled Nexus would stall the pointer system-wide).

### 8.6 Device-Preview Container

Every Pod card (Dashboard, §5.1) contains a fixed round bezel/screen element, proportioned like the Pod's actual
1.43" AMOLED — an icon, a value, and for the connected case a conic-gradient arc-slider standing in for the Pod's
own on-device arc control (shaped like it since 2026-09-24: 270°, open at the bottom, the volume filling it from
bottom-left over the top), with the mute icon at its center, matching the mockup (§12). **Confirmed 2026-09-22:
the values behind it are real and live today, no further Service work needed** — `pair-status`/`pair-changed`
(§4) already carry everything this rendering needs (live volume/mute, `IsChangeInProgress` for a
currently-being-dragged visual state), with real-time coverage for every origin of a change except the live
intermediate ticks of an in-progress Pod-touch gesture, which resolve to the final value once released rather
than streaming (`src/Auris.Service/CLAUDE.md` §3.6's echo suppression — deliberate, not a gap). What remains a
genuine placeholder is only the *rendering technique* itself — this fallback (icon + arc + value) versus a future
"real synced render of what's actually on the Pod's screen" (G HUB-style literal device preview) — which is why
the container is a real, stable component boundary now: swapping the rendering later is a component swap inside
that boundary, not a layout change, and not something that changes once the data source is already real. Disabled/
degraded states (audio unavailable, orphaned, incompatible) get a dimmed variant of the same frame rather than the
card losing its shape. An unpaired Pod's preview shows "+" only where it is a shortcut to pairing (the Dashboard,
`PairShortcut`); elsewhere, the Pod's own page, it states the fact with `IconName.Unpaired` (2026-09-30).

### 8.7 Motion

**Animation is a first-class requirement across the UI, not a one-off on the nav rail** — explicitly stated, not
optional polish. The one concrete reference point built so far (nav-rail hover-expand, §12): rail width transitions
over `.26s cubic-bezier(.4,0,.2,1)`, and each label's opacity transitions over `.14s ease` with an `.18s`
`transition-delay` so the label only starts fading in once the rail has mostly finished widening — growth first,
then reveal, never a snap. A proper systematized motion-token set (a duration/easing scale analogous to §8.3's
color tokens) does not exist yet — open, §13. Not blocking a functional first build, but expected before the UI is
considered done anywhere beyond the nav rail.

### 8.8 Iconography

**Decided and built 2026-09-24 (backlog E6): Fluent UI System Icons, Regular style**, which fit the
Segoe-UI/Windows-native direction (§8.4). The paths are embedded in code (`Components/Icons/FluentIconSet.cs`, MIT
notice in `FLUENT-ICONS-LICENSE.txt` beside it) — no package at runtime, no CDN, works offline.

- **Names are meanings, not shapes.** `IconName` lists what an icon means where it is used (`Pod`, `Offline`,
  `ServiceDisconnected`, `Error`, `NotFound`, `Link`, …). Two names may share a drawing today and each stays its own
  name, so one can be redrawn later without touching a page. A typo is a compile error, not a fallback circle.
- **Swappable.** A set implements `IIconSet` and supplies every name; each glyph declares its own grid (24, or 20 for
  the few Fluent only publishes there), whether it is filled or stroked, and whether it spins. The set in use is
  registered once in `AddNexusUi`; `Components/Icon.razor` draws whatever it returns, always in `currentColor`.
  `IconSetTests` fails when a set misses a name or a glyph paints in a colour of its own.
- **Our own glyphs** where Fluent has nothing fitting, drawn to its 1.5 line: the Pod (round screen with the volume
  arc, open at the bottom), two Pods (for the nav rail and empty states: the detailed one top-left, a smaller outline
  behind it at 45°), and the handshaking spinner (Fluent's spinner is a component, not an icon).
- **The app logo is not an icon (2026-09-29).** It is the Auris logo, designed with the user that day: a coral disc,
  a white 270° arc open at the bottom forming an "A", and a crossbar that fades into an uneven two-peak charcoal
  sound wave and back. It keeps its own colours wherever it sits, so it is `Components/AppLogo.razor`, painted from
  the `--brand-*` tokens (the same in both themes), not a glyph of the icon set. `assets/brand/auris-logo.svg` is its
  only source (root `CLAUDE.md` §6); the component repeats that geometry, and the exe's icon is rendered from the
  file (`ApplicationIcon`, `tools/icon-gen/gen_app_icon.py`). It sits in the titlebar at 1.75rem, in a slot as wide
  as the nav rail so it is centred over the rail's icons (the titlebar grew to 3rem for it; a detail page's Back
  control takes the same slot), on the splash and on the Info page. A variant for the dark theme is not made: the
  coral disc reads on both; one would change colours only, never shape.
- **Links to another page** (Go to pairing, row arrows) use `chevron_circle_right`: a link, not a direction. The
  icon-only View card / View Pod buttons use the bare chevron instead (2026-09-29, §8.10): their own ring is the
  circle. A link that leaves Nexus (§5.8) uses `open`. The trace terminal's position is one three-way selector (bottom / right / own window, §7.3).
- **An unpaired Pod** outside the Dashboard is `Unpaired`, Fluent's `link_off` (2026-09-30): its slash matches the
  set's other "off" glyphs (the muted microphone), where `link_dismiss`'s badge matched none.

### 8.9 Content Width and Scrollbars

Two small platform-consistency decisions, added 2026-09-22 once a real window-resize made their absence visible;
exact values live in the mockup (§12), not repeated here. Every scrollable page's content is **capped at a
max-width and centered**, independent of window width — a wide monitor stretching a card grid or a settings list
edge-to-edge was judged to read worse than generous side margins, and the cap applies uniformly (Dashboard, Pods,
Sound Cards, Settings, every Pod/Sound-Card detail page) rather than case-by-case. Structurally this means the
**scroll container spans the page's full width** and the width-capped content sits nested inside it — the
scrollbar itself must render at the true window edge, not floating next to the constrained content, which is a
layout detail easy to get backwards by capping the scrolling element itself. Separately, scrollbars are
**custom-styled everywhere**: no up/down arrow buttons, a transparent track (so the themed background shows
through), and a thumb colored from the existing `--border`/`--text-faint` tokens (idle/hover) — reusing tokens
rather than inventing scrollbar-specific colors is what makes contrast correct in both themes for free.

**Every page keeps its header in view (2026-09-30).** The title block (a list page's title and sub-line, Info's logo
head, a detail page's whole header including its tabs) is `.page-top`: sticky inside the page's own scroll
container, so only what is below it scrolls and the scrollbar stays at the window edge. Its background reaches
exactly across the scroll container (a size container, `100cqw`), so nothing shows past its sides, and its lower
edge is a fade — solid for its first stretch, starting .5rem below the last line of text on every page — that comes
in over the first 1.25rem of scrolling (a scroll-driven animation, no script) and is absent at rest.

### 8.10 Blazor Component and CSS Rules

Binding rules for every component in this project, on top of root §10. **Added 2026-09-23; the code complies since
2026-09-24** (backlog A2 — a pixel-identical conversion, checked by screenshotting every route in both themes before
and after and diffing them).

- **Centring is measured, not assumed (2026-09-29, backlog J8–J10).** A labelled control lifts its text by `--lift`
  (Segoe UI reads about a pixel low when centred by its box) and moves its element children back down, so icons stay
  centred; an icon-only button is a whole number of rem (2rem) on its own layer (`will-change: transform`), and never
  holds a circled glyph — two concentric rings show any half-pixel, so the button's ring is the only circle; a radio's dot is painted in the ring's own box. A new control that shows text or a glyph in a
  shape uses the same means, and any change to them is re-checked over CDP (`getBoundingClientRect` against the
  font's cap height), not by eye alone.
- **Three files per component**: `.razor` holds markup and simple bindings only; `.razor.cs` is the partial class
  with all logic (handlers, state, lifecycle); `.razor.css`, when there is anything component-specific to say
  (§8.1's split), holds the component's scoped styles. **No `@code` block, no inline `style=` and no `<style>` block
  in a `.razor` file** — with exactly one inline style allowed by name, a value set at runtime that no stylesheet can
  hold: the docked trace panel's dragged size. (The device preview's arc sweep used to be the second; since it became
  an SVG, 2026-09-24, it is a `stroke-dasharray` attribute instead.) A
  Dev-only component's `.razor.cs` is wrapped in `#if AURIS_DEV_TOOLS`, and its `.razor.css` is dropped from a Release
  build by the csproj, like its `.razor`.
- **Small, single-purpose components.** Extract a child component when a section is meaningfully more complex than
  its surroundings, is easy to get subtly wrong, or is a reusable element (buttons, cards, pills, rows, form
  fields, dialogs) — but do not fragment trivial one-off markup.
- **Strongly typed `[Parameter]` properties**; no loose `object`/dictionary parameters.
- **`rem` for every size** — font sizes, spacing, radii, widths, heights, icon sizes (an icon's size follows the
  text beside it) — so the root font size scales the whole UI. **`px` only where scaling makes no sense**: borders,
  divider lines, focus rings and similar hairlines of 1–2px. Converted at the browser's 16px root, so 1rem = 16px
  and the conversion changed nothing on screen. **The root is 19px** (`--root-size: 118.75%` in `tokens.css`, set on
  `html`), chosen with the user on their screens 2026-09-24 — the one value that scales the whole UI. The docked
  trace panel's dragged size is the exception, kept in CSS pixels: it is a size the user set on screen, not a design
  value, so it comes back as left whatever the root is. `Icon`'s `Size` is still
  written as the pixel number every design reference uses, and rendered as rem.
- **Themed values come from `tokens.css` variables** (§8.1). A literal in a component stylesheet is allowed only
  when it is genuinely one-off and not part of the theme; a color literal never is.
- **Icons are inline SVG** through the single `Icon` component (§8.8), colored with `currentColor` — never an icon
  font, never loaded from the network.
- **`ErrorBoundary` around every region that can fail independently** — each routed page, the trace panel, the
  Debug tab — so one exception shows a recoverable error in that region instead of stopping the renderer and
  leaving a window that looks alive but ignores every click (backlog item B1 is exactly that failure). Built as
  `Components/SafeRegion.razor`: the error with a Try again button, recovered on navigation too; it renders no
  element of its own, so wrapping a region changes nothing about its layout. Every page gets one from its layout.
- **DI lifetimes, adapted to a desktop app.** Nexus has one user and one Blazor root, so "scoped per circuit" has
  no separate meaning here: **singleton** is for what is shared for the app's lifetime and owns something real —
  the pipe connection (`NexusClient`), the state mirror, the window — and must be thread-safe where it holds
  mutable state reached from pipe threads; **scoped** is for per-render-tree state that must be recreated with the
  Blazor root (anything tied to a `IJSRuntime` or a `DotNetObjectReference`, which a reload replaces); **transient**
  for cheap stateless helpers. A singleton must never cache a JS-runtime-bound object — that is B1's root cause.
- **Enforced by tests** (`MarkupRulesTests`), the same way `UiTextTests` enforces the keyed-strings rule (§9): an
  inline `style=` or `<style>` block outside the two allowed by name, an `@code` block, a `px` size in any stylesheet
  beyond a ≤2.5px hairline on a border/outline/shadow/size property, and a pixel size in markup each fail the build's
  tests. Each was checked to fail on a planted violation.

## 9. Localization

`Microsoft.Extensions.Localization` + `.resx` resource files. Every UI string is a **stable key**, never the
English string itself used as the key — so reworking the English copy later can never silently break a lookup.
Translations are **hand-authored per language only** — no automatic/machine-translation step anywhere in this
pipeline, by explicit instruction; a `.resx` file is just static key→string pairs someone (the user, or a human
translator) wrote.

**Language packs (built 2026-09-25).** English is the neutral `Resources/UiText.resx`, compiled in, always present
and the fallback. Every other language is a **data pack**, not a satellite assembly, so a translation fix is a new
pack and never a new Nexus build. Language packs are one type of **package** (2026-10-04): a folder
`Packages\Languages\<culture>\` beside the executable (`Resources/Packages.cs`; another type would get its own
`Packages\<Type>\`), with `pack.json` (`type`, optional and then `language`; `language`, `nativeName`, `contract`,
`version`) and `strings.json` (flat key → text). The repo's packs live in `src/Auris.Nexus/Packages/Languages/` and
are copied to the build output, so a Debug run has them; a release ships them separately, in the `packages` release,
and Auris Setup installs the chosen ones (`src/Auris.Setup/CLAUDE.md` §10.1) — Nexus offers newer ones by itself
(§11.2). `Resources/LanguagePack.cs` reads them; `Resources/UiTextLocalizer.cs` looks a key up in the current pack,
then in English. A pack that lacks a key, or cannot be read at all, shows English for it and is logged, never a crash.

**English is a pack too (2026-10-04).** So an English fix can ship without an app release, an `en` pack is shown over
the built-in English, which stays the fallback for a missing pack and for every key a pack lacks; English is still
listed once. The repo holds only `Packages/Languages/en/pack.json` (its version); `tools/release/publish-packages.ps1`
builds its `strings.json` from `UiText.resx` when publishing, so English is written in one place. The folder is not
copied to a Debug build, which shows the same text built in. Setup always installs it (§10.1 of the Setup doc).

**String contract.** `Resources/StringContract.cs` declares one integer, `StringContract.Current`: what the key set
*means*, independent of the app version. A pack is used only when its `contract` matches — by Nexus (a mismatched
pack is left out of the language list and logged) and by Setup when it picks which pack to install. **Bump it** when
a key is renamed or removed, or an existing key's text changes meaning; a pack written for the old meanings would
show wrong text. **Do not bump it** for an added key: an older pack shows English there, and a newer pack's extra key
is unused. `Resources/StringContracts/<N>.txt` is contract N's key list; `StringContractTests` fails when the neutral
resx drifts from the current list — an addition is appended to it, a removal needs a bump and a new list. A changed
meaning cannot be detected, so it is a review rule. tools/release reads the value from that file with a regex; keep
it a plain literal.

**Language choice (built 2026-09-24, backlog D5).** `nexus.language` is a dropdown: "System" (`auto`) first,
then every **installed** language, each named in itself ("English", "Italiano"). Installed means a usable language
pack on disk, as above, plus English (`Settings/UiLanguage.cs`) — so a pack that Auris Setup drops in appears on its
own (`src/Auris.Setup/CLAUDE.md` §10). `auto` follows Windows' display language up its parents (it-IT → it) to the first
installed one; an unsupported Windows language, or a chosen pack since removed, falls back that way and then to
English. Only the UI language changes; number and date formatting keep following Windows. **It applies live
(2026-09-24)**: the value is first resolved on the main thread before any window exists, and a saved change takes
effect at once. It is not kept in `CultureInfo.CurrentUICulture` — .NET holds that per async flow, so set from a
change handler it reverts when the handler returns, which is why D5 first shipped it as restart-required. Instead
`Settings/UiLanguageService.cs` holds the current language, `Resources/UiTextLocalizer.cs` (registered in place of the
framework's localizer) looks every string up in it, and `Components/LanguageScope.razor` wraps each window's root,
keyed on the language, so a change rebuilds the tree and sets the page's `lang`. WebView2's own language (its built-in
menus) is fixed per profile and still follows the startup value.
Language names cannot be resource strings (a pack installed later has none, and "Italiano" is "Italiano" whatever the
UI language), so `Settings/SettingOptionLabels.cs` lets the catalog that declares a setting register labels for its
options; `SettingRow` asks it before it looks for a `SettingOption_*` string and knows nothing about languages. The
setting uses the `select` type — a dropdown however few options there are — so the control does not change shape the
day a pack is added.

**Italian** (`Packages/Languages/it/strings.json`, moved from `UiText.it.resx` 2026-09-25) was drafted by Claude for every key
and is reviewed and corrected by the user, which is what makes it hand-authored in the sense above. The firmware-update
strings of contract 4 (§11, pack version 4) and the update strings (§11.2, pack version 5) were accepted by the user as
drafted (2026-10-03, 2026-10-04); a correction is a new pack version, opened when wanted. `UiTextTests`
fails the build when a repo pack lacks a neutral key, carries one the neutral file does not have, or does not fit the
current contract. Changing a pack's text means bumping its `version` before publishing it (§10 of the Setup doc). **Still English in every language:** setting
*descriptions*, which are `SettingInfo.Description` — Service's travel the pipe, Nexus's are in its catalog. A
`SettingDesc_<key>` resource overrides one when present (built 2026-09-29, §13); only the user settings have one.

**Status words are the user's, not Service's (2026-09-29, backlog J12).** A card's pill is built by
`StatusPresentation.For(AudioInfo)` from presence and pairing — Connected, Paired, Disconnected — and Service's
`AudioStatus` Idle/Active (whether it is driving the card right now) is never shown. A Pod with no card is "Not
paired", never "Orphaned". An unnamed Pod is "Auris Pod" (`Display.DefaultPodName`), the Pod's own default; names
may repeat and are never an identity.

**Controls say as little as they can (user, 2026-09-24), everywhere.** A control's label is the shortest word that
names the action, because the context already says what it acts on: the pairing button is "Apply", not "Save
pairing" — the card you are choosing from says what is being applied. Where an icon can carry the action, prefer the
icon alone over any label, with the word kept as its `title` tooltip and `aria-label` (§8.5's icon-only rule). This
is about controls (buttons, links, tabs, chips); headings and help text still say what they need to.

**What the copy says (added 2026-09-23).** User-facing text describes only what the user is looking at, in the
user's terms. It never explains the architecture — which component shows what, how pairing works underneath, a
Service safeguard that is running — because nothing there is something the user can act on from that screen, and
it makes a simple field read as complicated. A diagnostic state worth seeing belongs in Dev-Release-only UI styled
as developer information (the `--dev` treatment, compiled under `AURIS_DEV_TOOLS`, §7), or nowhere. Two concrete
cases that set the rule: the Pod name's help text must not explain that the Pod's screen shows the sound card's
name, and a stale-input guard with no user-visible duration must not appear as a progress message.

## 10. Local Settings and Logs

Nexus's own settings (distinct from Service's `settings.json`, never routed through the pipe — root §5.2, §4.2)
live at **`%LocalAppData%\Auris\Nexus\settings.json`** — Local, not Roaming: this app's state (window geometry,
theme override, which physical Pods are around) is tied to this specific machine and its USB ports, not something
that should follow a roaming profile to a different PC where none of that context applies. Mirrors, in spirit,
Service's own choice of a local-machine-scoped `%ProgramData%` root rather than a per-user roaming one.

**Implemented** (`Settings/LocalSettingsStore.cs`): the file is a flat key→value map and nothing else — each key's
metadata lives in the catalog in code, so a default that changes in a later build actually takes effect instead of
being frozen into every existing install's file, and a key the build doesn't know is dropped rather than honored.
Writes are write-then-replace. A corrupt or unreadable file is a warning and the defaults, never a failed startup:
these are preferences, not state.

**Shape**: reuses the same `SettingInfo`/`SettingCategory`/`SettingOwner` shape Service exposes over the pipe
(`Auris.Contracts.Pipe`, root §5.2), tagged `Owner: Nexus`, specifically so the Settings page's generic renderer
(§5.4) treats both sources identically with zero special-casing. **Corrected 2026-09-22**: `SettingInfo` no longer
carries a `RequiresElevation` field at all — it was removed outright with the elevation gate it served
(`src/Auris.Service/CLAUDE.md` §18.3), not kept as a vestigial always-`false` field — so there is no
elevation-shaped baggage left in the shape for a local Nexus setting to not-quite-fit. What Nexus's own settings
still need to answer for themselves: whether `RequiresRestart` is meaningful for a purely local, non-pipe setting
(most candidates in this section — theme, language, window geometry — plausibly apply live) and whether
`Category`/`Owner` genuinely round-trip through a local JSON file the same way they round-trip the pipe. Not yet
found inapplicable; carried forward as a watch item, §13.

**A normal-release Settings page will show exactly one Service category.** With `change-timeout-ms` and
`require-active-console-session` now Dev-Release-only settings (`src/Auris.Service/CLAUDE.md` §3.8.1, §18.1), a
normal-release Service's `get-setting` returns only its user-facing `Logging` settings — its Developer-category
settings only exist for a Dev-Release Service talking to a Dev-Release Nexus. The generic
renderer (§5.4) doesn't need to special-case this — an empty category group simply never renders — but it means
"the Settings page" in a normal install is, in practice, Logging settings plus whatever Nexus's own local settings
contribute, and screen mockups/testing should reflect that rather than assuming a fuller multi-category page.

**Content**: no fixed list — grows as a genuine UX need is identified ("every time something can be a setting for
the UX, we'll add it"). Baseline candidates already implied by decisions elsewhere in this document: theme override
(§8.2, only meaningful when not "Match OS") and language (§9). Explicitly **not** a "launch
minimized" setting — rejected outright, since Nexus has no tray/background presence to minimize into (§3.1); it
wouldn't make sense in this app's model.

**Where the windows were left is remembered state, not a setting — built 2026-09-24** (`State/UiStateStore.cs`,
backlog D1). It lives in its own file beside this one, `%LocalAppData%\Auris\Nexus\ui-state.json` (`Nexus.Debug` for a
Debug build), so `settings.json` holds only what the Settings page shows. It holds the main window's normal bounds and
whether it was maximised, and — developer builds only — the trace terminal's layout (§7.3). The main window is saved
at the end of each move or resize (`WM_EXITSIZEMOVE`, `Hosting/MoveResizeWatcher.cs`), on every maximise/restore, and
on close; it reopens where it was, maximised if it was closed maximised, or centred on the primary monitor when that
place is on no connected display (§7.3's rule). Write-then-replace, one writer at a time; an unreadable file means
defaults, silently. The values a pre-D1 build kept in `settings.json` were not migrated — each window opens at its
default once.

**Update settings and files (2026-10-04, §11.1).** Two General settings: `nexus.update-check` (every start, daily —
the default —, weekly, monthly, never) and `nexus.update-download` (when installing — the default —, or right away).
Beside the settings, `update-cache.json` keeps what the last successful check found (`Updates/UpdateCache.cs`), and
`updates\` holds update downloads, each in a folder of its own, cleared at every start (§11.3).

**Nothing of Nexus's survives a clean install or a clean uninstall for that user** (2026-10-04): Auris Setup removes
`%LocalAppData%\Auris\Nexus` — logs included — through a task running as the user at the console, since an elevated
installer cannot see the user's real profile under Windows 11's Administrator Protection (`src/Auris.Setup/CLAUDE.md`
§5). Other users' folders are theirs and stay.

**Nexus's own log file — built 2026-09-23** (`Hosting/NexusLogging.cs`). Serilog behind
`Microsoft.Extensions.Logging`, the same set Service uses, writing `%LocalAppData%\Auris\Nexus\logs\nexus-YYYYMMDD.log`
(`Nexus.Debug\logs` for a Debug build, §3.6); the console sink stays for `--headless`. The pipeline is installed first
thing in `Main`, before any setting is read, so startup is never unrecorded. Blazor reports a component's unhandled
exception through the same logging abstraction, so a renderer failure is on disk even with no dev tools open; unhandled
and unobserved-task exceptions are logged too, and the pipeline is flushed on exit. Nothing silently stops it: the file
rolls at its size limit instead of stopping, retention is by age with Serilog's default 31-file count disabled, and
Serilog's own failures go to `logs\serilog-selflog.txt`. `NexusLoggingTests` covers all three.

**Restart-required settings (built 2026-09-24, backlog D3).** A setting marked "takes effect after a restart" is read once at startup, by Service or by Nexus, and the running component keeps its startup value until it restarts. A saved change is therefore *pending*, never half-applied. `SettingInfo.RunningValue` (root §5.2) reports the value still in use, from Service over the pipe and from `LocalSettingsStore`'s own startup snapshot. The row shows "Restart pending — still using X until then".

- **The prompt.** Saving or resetting such a setting asks at once whether to restart.
- **What restarts** (`Hosting/RestartCoordinator.cs`): only what is needed.
  - A pending Service setting restarts `AurisService` through the SCM (`ServiceStarter.Restart`, using the stop/start rights Setup grants, §3.4). Nexus just reconnects and refetches the catalog.
  - A pending Nexus setting relaunches Nexus with its own arguments plus `--restarted-from <pid>`. The new process waits for the old one to exit before taking the single-instance lock (§3.2).
- **Later** leaves `Components/RestartBanner.razor` up, with its own **Restart now**, until nothing is pending. Service's catalog is now fetched at startup and after every reconnect, so the banner appears without opening Settings and clears once Service is back.
- **Debug builds** run Service under `dotnet run`, which Nexus cannot restart (§3.6). The prompt and banner say to restart it by hand, and offer only the Nexus restart, if one is pending.

Nexus's own developer settings grew to cover the rest of the connection timing and the trace history: the backoff factor, the initializing retry delay and budget, the service-start timeout, the stop waits, and the number of trace lines kept.

Verified live in a Debug build against a dev Service:
- the Service-setting prompt (Later only) and the banner;
- the Nexus relaunch, with a new PID and the pending Nexus row cleared;
- the Service row still pending after the Nexus restart;
- the banner clearing after the Service was restarted by hand.

The SCM path (an installed build) is not yet exercised.

**Its settings are mirrored with Service's** (root §5.2, "Mirrored settings"): `nexus.log-verbosity`,
`nexus.log-retention-days` and `nexus.log-max-file-size-mb` are Nexus's own copies of Service's `log-verbosity`,
`log-retention-days` and `log-max-file-size-mb`, declared from the same `Auris.Contracts` `LoggingSettings`. The
Settings page shows only Service's row and writes both (`SettingsView`); `SettingsMirror` copies Service's value into
the local one after startup, after every reconnect, and on every `setting-changed`, so a value set anywhere converges.
A local copy is shown as a row only while Service's catalog is out of reach. The user sees log detail and retention;
the file size is a developer setting (`SettingInfo.IsDeveloperTool`), shown under the same Logging heading with the DEV
chip, and absent from a normal build's Settings page.

## 11. Updates

Pod firmware (this section's first part), the Auris PC software and its packages (§11.1–§11.3, built 2026-10-04).
All three come from one read of the repository's releases.

Firmware lives on the Pod detail page (§5.3, **Firmware** tab), with a notification (§5.9) offering it wherever the user is.
**Built 2026-10-03** (as built: the end of this section); until then the tab was a "coming soon" placeholder. How
Service delivers firmware to a Pod is root `CLAUDE.md` §5.7 and `src/Auris.Service/CLAUDE.md` §23; this section is
Nexus's part. Two structural constraints:

- **Must be Nexus → Service → Pod, never Nexus → Pod directly** — this isn't a new decision, it falls straight out
  of root §5.1: Nexus never touches hardware/USB directly, full stop, and that includes firmware flashing.
- **Nexus passes Service a file path, not a streamed blob over the pipe** — implies a dedicated shared staging
  folder under `%ProgramData%\Auris` with the **inverse** ACL of `logs\` (`src/Auris.Service/CLAUDE.md` §10.5):
  write open to interactive users (so Nexus, unprivileged, can place a file there), read restricted to the service
  account (so Service, which actually flashes, can read it back). A small, self-contained addition to Service's
  `%ProgramData%\Auris` layout when the time comes, not a redesign.

**The flow Nexus owns (decided 2026-10-03, root `CLAUDE.md` §5.7):**

- **Checking for updates**: when Nexus starts, and whenever a Pod connects while it is open (on the `pod-changed`
  push, not a timer — root §4.1), it looks up the firmware available for each connected Pod and offers an update
  where there is one. Since 2026-10-04 this follows the update check interval and its cache (§11.1).
- **Which firmware**: the latest Pod release (`pod-v…` tags) from the GitHub releases of `JHack93/Auris`, offered when
  it is newer than the Pod's `FirmwareVersion`. No protocol-version matching: PC and Pod releases are not coupled, and
  compatibility comes from keeping both up to date (root §5.7).
- **Downloading**: from GitHub the way Auris Setup's light installer does — browser sign-in or pasted token while the
  repository is private (`src/Auris.Setup/CLAUDE.md`), anonymous once it is public — into the staging folder above, then checking it against the release's published `SHA256SUMS.txt`
  before asking Service to update. Service checks the image again on its own (`src/Auris.Service/CLAUDE.md` §23.5).
- **The manual step**: when Service cannot put a Pod into the loader by itself — legacy firmware up to 0.5.0, a Pod
  that does not answer, or a known Pod that is not connected — it pushes a *waiting for the loader* state, and Nexus
  shows the instructions with a Cancel: press BOOT + RESET on the Pod (or hold BOOT while replugging). Service
  continues by itself when that Pod's loader appears (`src/Auris.Service/CLAUDE.md` §23.4). The text says that the
  Pod may keep showing its normal screen (BOOT + RESET) or go black (replug), and that a drive may appear in Explorer for a
  second or two — Service removes it (`src/Auris.Service/CLAUDE.md` §23.2) — and can be ignored.
- **During the update** the Pod is unusable for ~10–15 s and shown as *updating*, not as disconnected
  (`src/Auris.Service/CLAUDE.md` §23.6); a failure offers a retry.

The pipe side exists since 2026-10-03 (`src/Auris.Service/CLAUDE.md` §15.4, §23.8):
- `update-firmware --serial --path --version` answers at once, with an error when the staged file is refused;
- `cancel-firmware-update`, only while waiting for the user;
- `firmware-update-changed` pushes the phase (`waiting-for-loader`, `entering-loader`, `writing`, `verifying`, `restarting`, then `done`/`failed`/`cancelled`), the percent while writing and verifying, and the reason when it fails;
- the Pod's own status becomes `waiting-for-loader`, `updating` or `in-loader` for the duration.

**Decided with the user 2026-10-03, and built the same day:**
- **GitHub access, like Auris Setup's light installer, session only** (`src/Auris.Setup/CLAUDE.md` §7):
  1. anonymous;
  2. then `gh auth token`;
  3. if both fail, the automatic check stays quiet and the Firmware tab offers **Sign in to GitHub**: the device flow against the same GitHub App, client ID `Iv23liL7t34JiPPi6y2G`, with a pasted token as fallback.

  The token is kept in memory only and is gone when Nexus closes. API calls are `api.github.com/repos/JHack93/Auris/releases`. Assets are fetched with `Accept: application/octet-stream`, and the redirect is followed to the pre-signed URL **without** the token (`src/Auris.Setup/github-download.ps1`). The device flow's wait polls GitHub, because that is the protocol: a narrow exception to root §4.1, bounded by the code's expiry and running only while the user signs in, recorded there.
- **Where an update is offered:**
  - the Pod's Firmware tab: installed version, available version with a changelog link, **Update**, live progress, the result with **Retry**;
  - a notification **condition** (§5.9), "Firmware X is available for <Pod>", with an Update action, resolving by itself once the Pod runs it. No Dashboard badge.
- **Channel matches the Nexus build:** a Dev-Release Nexus offers `pod-v<ver>-dev-beta.<N>` releases, a normal one `pod-v<ver>-beta.<N>`. Pre-releases count, since every release is one today. Offered only when the release's x.y.z is newer than the Pod's `FirmwareVersion` (beta numbers are invisible to the Pod). Assets are `Auris.Pod-<ver>-….uf2` plus `SHA256SUMS.txt`; the hash is checked before `update-firmware`.
- **Dev-Release only:** **Install from file…**, a local `.uf2`, for testing a build before it is published. Its version is read from the image (decided with the user while building): `FirmwareImage`/`PicobinImage`/`PodFlashLayout` moved from Service to `Auris.Contracts/Firmware/`, so Nexus names to `update-firmware --version` exactly what Service then checks, with one parser and no naming convention for local builds.
- **The manual step** is a dialog while `waiting-for-loader`, with the instructions above and Cancel (`cancel-firmware-update`).
- **The three new statuses** get their own pills and words (`StatusPresentation`, `PodStatus_*` strings), never "disconnected". The Dashboard's live-Pod filter must keep a Pod that is `updating`.
- **Staging folder** (Nexus writes, Service reads): `%ProgramData%\Auris\firmware\` for an installed Service, provisioned by Auris Setup (`src/Auris.Service/CLAUDE.md` §10.5). For a development Service, its own data directory's `firmware\` (`%LOCALAPPDATA%\Auris\dev\firmware`), which follows the connection target (§3.6). Cleanup: §11.3.

**Notes for whoever builds it:**
- Removing `Firmware_ComingSoon`/`Firmware_ComingSoonBody` is a string-contract bump to 4 (§9): `Resources/StringContracts/4.txt`, and the Italian pack moved to contract 4 with a version bump. New keys need Italian too, drafted and then reviewed by the user.
- `NexusClient` gains `UpdateFirmwareAsync`, `CancelFirmwareUpdateAsync` and a `FirmwareUpdateChanged` event. The Firmware tab's tab chip `PodDetail_TabSoon` goes.
- UI copy follows §9: minimal, terse controls. Sizes are in rem (§8.10).

### 11.1 Finding updates (built 2026-10-04)

`Updates/UpdateChecker.cs` reads the repository's release list once for everything: the newest Auris release whose
installer exists for this installation's variant (`AppRelease`), the `packages` release's `packages.json`
(`PackageIndex`), and the newest Pod release (`FirmwareCatalog` is a view over it). It is created at app start
(`Program.cs`), not with the main window, so it checks even when Service cannot be reached — an update may be exactly
what fixes that.

- **When GitHub is asked** — never on a timer (root §4.1): at startup once settings are loaded and when a Pod connects,
  each only if `nexus.update-check`'s interval has passed since the last *successful* check ("every start": not yet
  this run; "never": no automatic check at all); when the network comes back after a failed check
  (`NetworkChange.NetworkAvailabilityChanged`); and on Check now or a sign-in, whatever the interval.
- **The cache** (`update-cache.json`, only the releases updates are read from) may say "nothing new" by itself. When
  it says "something new" — a newer app, a newer pack, a Pod behind the latest firmware — that is confirmed online
  before it is offered, so an offer is never older than the run. Offline, the cached offer stands, and the download
  then says it cannot reach GitHub. A screen may *show* the last known firmware before any check has run; only an
  offer needs confirming.
- **What is offered**: an app release newer than the running version by SemVer precedence (`SemanticVersion`, the same
  rules as the installer's `CompareSemVer`), only for an installed Nexus (`InstalledAuris`, read from Setup's
  uninstall entry, which also records the variant — full or light — so an update keeps it); a newer pack of an
  *installed* language for the current string contract, only when the installation has the cached installer that
  applies packages (0.7.0 on). Channel as for firmware: a Dev-Release Nexus takes the `-dev` installers.
- **Quiet failure**: a 30 s timeout; failures are logged and shown as the state, never thrown. Conditional (ETag)
  requests were planned and left out: at most daily checks stay far below GitHub's anonymous limit.

### 11.2 Installing them (built 2026-10-04)

Nexus never installs anything itself (`Updates/UpdateInstaller.cs`): it downloads what Auris Setup needs, checks it,
and starts Setup, which asks Windows for elevation — one UAC prompt — and does the rest.

- **The Auris PC software**: the installer of the installation's variant, from the new release, checked against its
  `SHA256SUMS.txt`. The prompt (`Components/UpdatePrompt.razor`, hosted by the titlebar) offers **Update** — Setup
  `/QUICK`: same folder and choices, data kept, only a progress window — and **Customize** — Setup's own wizard. Setup
  closes Nexus, upgrades, restarts Service and starts Nexus again (`src/Auris.Setup/CLAUDE.md` §11). A declined UAC
  prompt keeps the download for the next try. With `nexus.update-download` on "right away", the installer is
  downloaded as soon as the update is found.
- **Packages**: `packages.json` and the newer packs, each checked against the index's SHA-256, then the installation's
  own copy of Setup run with `/PACKAGES=<folder>` (`src/Auris.Setup/CLAUDE.md` §10.1), which checks everything again.
  Setup's exit code says nothing for this mode, so the packs on disk decide; Nexus then restarts, since it reads packs
  at startup.
- **Where it is offered**: a notification condition each (`Updates/UpdateNotifier.cs`) — "Auris X is available" with
  Update opening the prompt, "Language updates available: …" with Update running it — and the Info page (§5.8). When
  both are available only the app is offered: its installer brings the newest packs too. Offers are withdrawn, not
  resolved: a successful update restarts Nexus.

Not yet exercised live: an update from a published release (needs one newer than the installed version), and the
light variant's path, including a sign-in during `/QUICK` (needs an older published light installer) — §13.

### 11.3 Temporary files (built 2026-10-04)

Unique names, deleted by whoever created them as soon as they are no longer needed, and a sweep for what a crash left:

- **Firmware staging**: `firmware\{guid}.part` while downloading, `{guid}.uf2` once verified; deleted once
  `update-firmware` answers (Service has read the image into memory by then) or on any failure. The first connection
  of each run sweeps the folder, and staging waits for that sweep. Auris Setup clears the folder on install and
  uninstall, for every user (`src/Auris.Setup/CLAUDE.md` §5).
- **Update downloads**: `updates\{guid}\` in Nexus's local folder; deleted on failure, and everything under `updates\`
  is cleared at the next start — the installer that ran from there cannot delete itself.

## 12. Design Reference

Mockup canvas (rough-fidelity by design — intentionally not polished further, per explicit instruction):
**https://claude.ai/artifact/JkKSH95MRgwULPzH718oAd**

30 artboards as of 2026-09-22, every screen/state in a light and dark variant (theme switched via a `theme` prop
in each artboard's own file — same markup, not duplicated logic, per-variant only in which default the prop
starts on). This section indexes what exists by category rather than re-describing each screen's visuals, which
belong to the canvas, not this document:

- **Normal-release screens**: Dashboard, Pods, Sound Cards, Settings, Pod Detail (General/Pairing/Firmware tabs),
  Sound Card Detail, the startup splash window (§3.3).
- **Dev-Release-only screens**: Pod Detail's Debug tab (§7.2), the Settings Dev-Release variant with its
  Developer Tools category (§7.2), and the trace stream terminal in both dock states — bottom-docked, right-docked,
  and undocked/floating (§7.3).
- **Cross-cutting conventions demonstrated in the markup itself, not just described here**: the token
  architecture (§8.1), the frameless titlebar and hover-expanding nav rail (§8.5; its CSS transition is not
  guaranteed to render in every preview context — §8.7's written values are authoritative over what you see if
  they ever disagree), the device-preview container (§8.6), and the width-cap/scrollbar conventions (§8.9).

**Stale since 2026-09-24:** the Sound Card Detail artboard is one page; the app splits it into General and Pairing
tabs (§5.6). Not redrawn.

Known gaps, not visual — a mockup exists but a detail described elsewhere isn't drawn: `drop-pod`'s placement on
the Debug tab (§7.2). The trace terminal's undocked state is drawn floating inside the main window; since
2026-09-24 it is a window of its own (§7.3). Its remembered layout needs no settings control — it is not a setting (§10).

## 13. Open Items

Carried forward for a clean implementation session to resolve, verify, or explicitly re-defer. Items the build of
2026-09-22 settled are struck through and written up where they were settled, rather than deleted, so a later
reader can see what was decided by building rather than by discussing:

- ~~**Refinement backlog from the hands-on review of 2026-09-23**~~ — **all built as of 2026-09-30** (the last, J13,
  that day), and the backlog file deleted the same day; its last version is
  `git show ff0bdc1:docs/clipboard/nexus-refinement-backlog.md`. About forty fixes (theme, window chrome and WebView
  behaviour, the F5 renderer crash, the Blazor coding-rule restructure, Sound Card Detail tabs, icons, settings
  categories and scopes, Debug-vs-installed coexistence, …), each written into this document as it was built.

- ~~**Setting descriptions are not localized**~~ — **built 2026-09-29**: `SettingRow` prefers a `SettingDesc_<key>`
  resource and falls back to the catalog's English text, as labels do (§9). Only the user settings carry one (theme,
  language, log detail, log retention — both owners' keys of a mirrored pair); developer settings stay English, by
  the user's choice.

- ~~**BLOCKING — the app does not paint**~~ — **fixed 2026-09-22; the first diagnosis was wrong.** It was blamed
  on Photino.Blazor's `http://localhost/` interception no longer working under WebView2 153.0.4234.48. The real
  cause was `Program.Main` being `async Task<int>`: for an async Main the compiler emits its own entry point and
  `[STAThread]` is not carried over, so the process ran **MTA**. WebView2 needs an STA UI thread; on MTA its
  environment is never created, and no error is raised anywhere. The tell that was missed: no `msedgewebview2.exe`
  had `Auris.Nexus.exe` as its parent (the WebView2 processes seen running belonged to Windows' `SearchHost.exe`).
  `Main` is now synchronous, with the headless path blocking on its async body. Photino.Blazor 4.0.13 on WebView2
  153 works as shipped. **Never make `Main` async in this project.**
- **First UI debug pass — done 2026-09-22.** Every route, both themes, all three trace-panel dock states, window
  maximise/restore/drag/close, single-instance hand-off, reconnect after a killed Service, and each command a
  screen issues (pair from both sides with a steal, rename, forget, settings change/reset/toggle, save-now,
  reload-state, injection, tunable override) were driven against a live Development Service, inspected over the
  WebView's DevTools protocol (`--devtools-port`, Debug only) and by screenshot. Defects found and fixed, each a
  one-line note so the reasoning survives in the code comments rather than here:
  - Every UI string rendered as its own `.resx` key: the marker type sat in a namespace that, with
    `ResourcesPath = "Resources"`, pointed the localizer at a resource that does not exist. It now lives beside the
    `.resx` (`Resources/UiText.cs`); `UiTextTests` resolves the real localizer and checks every literal key used in
    source against the `.resx` — which immediately found `CardDetail_SubLine` missing.
  - **Screens did not follow pushed state.** `Subscribe` re-rendered with `StateHasChanged` only, while every page
    derives its view in `OnParametersSet`, so a moved card kept its old owner and a freshly paired Pod kept its
    unpaired preview until the user navigated. The base component now re-derives, then renders.
  - The splash never showed a startup failure (no re-render after `RunAsync` returned from `OnAfterRenderAsync`),
    and the synchronous SCM check ran on the UI thread; `--no-service-check` was honoured only headless.
  - Maximise covered the taskbar (a chromeless native maximise fills the monitor); it now sizes to the monitor's
    work area. Closing saved `0,0,0,0` as the window bounds (read after the native window was destroyed).
  - The nav rail pushed the page sideways on every hover; it now overlays from a fixed 64px slot.
  - Trace panel: position buttons in the floating state docked immediately and Dock always went to the bottom
    (§7.3 wants the position chosen, then applied); the close button fell off a right-docked panel; atomic
    occurrences rendered as "completed · 1 ticks · 0 ms"; a mute tap read "100% → 100%".
  - Device preview: "no card" for a paired Pod whose card is present but not yet live, "waiting" for a Pod that is
    itself disconnected, and a microphone icon for output cards.
  - Dashboard offered "Pair a card" on an incompatible Pod, and always said "update firmware" — wrong when the Pod
    is the newer side; the Pod detail page never said *why* a Pod was incompatible (`StatusDetail`).
  - Settings: the Developer Tools heading appeared twice; window bounds were offered as an editable text field;
    labels were humanized keys; a true/false choice was a "True | False" segmented control; Service descriptions
    carried doc references ("(§11)") into user-facing text.
  - Flaky test, real bug: disposing a connection whose pipe had dropped could throw from the final flush, and the
    supervisor and `DisposeAsync` could dispose the same connection twice.
  - **Service-side, found through Nexus:** with simulation beside real Core Audio, a simulated endpoint's open threw
    an uncaught `ArgumentException` inside the Core Audio backend and left its pair suspended for good
    (`src/Auris.Service/CLAUDE.md` §15.5).

  **Not reached by this pass**, and worth doing when the means exist: a Release build's window (screenshot access
  to it was declined, so it was verified structurally — dev types absent from the binary, 36 tests — rather than by
  eye); injection end to end (the simulated Pods do not replay `SetVolume`/`SetMute` the way firmware does — the
  command reaches Service, which logs it); `list-rejected`'s strip (needs a refused USB device); a mixed-DPI
  desktop (§3.5's drag reasoning); and a real Pod, which §22 of Service's doc shows is now within reach.
- ~~Icon library/source (§8.8)~~ — **decided and built 2026-09-24**: Fluent UI System Icons behind a swappable,
  meaning-named icon set (§8.8). The app logo followed on 2026-09-29 (§8.8).
- ~~Motion/easing token system beyond the one nav-rail reference (§8.7)~~ — **done**: `tokens.css` carries a
  duration and easing scale (`--dur-*`, `--ease-*`) alongside the colours, kept to the scale the mockups actually
  imply rather than invented past it, and the nav rail's own values are now named once instead of retyped.
- ~~Nexus's own diagnostic log file location/format~~ — **built 2026-09-23**, §10: a Serilog file log with mirrored
  logging settings.
- ~~Firmware update, Nexus's part (§11)~~ — **built 2026-10-03** and shipped in 0.6.0-beta.1 (§11).
- **Notifications must look like their tone** (user, 2026-10-04, next release): an active condition's toast border and
  the bell's filled state are always the danger red (`NotificationItem`'s `active`, `NotificationBell`), from when
  conditions only ever meant "something is wrong" — so "Language updates available", an info condition with the blue
  info icon inside, reads as an error. Style by tone instead — error red, warning amber, info neutral or blue — and
  give the bell icon the most severe active tone. The unread-count badge can stay as it is: the bell's colour carries
  the meaning, the badge is only its number.
- **App and package updates (§11.1–§11.3), built 2026-10-04 — live checks owed:** an update offered from a published
  release, Update with a real UAC prompt from an unelevated Nexus, and a package update (planned with the 0.7.0-beta.1
  release); the light variant's update path, which needs an older published light installer (the release after).
- Auris Setup granting `SERVICE_START`/`SERVICE_STOP` rights to the interactive user/group (§3.4) — **built
  2026-09-22** and confirmed on the service's descriptor (`src/Auris.Setup/CLAUDE.md` §5 step 5, §11). Exercised
  end to end 2026-09-30 (§3.4): an installed Nexus started the stopped service, unelevated.
- ~~**`SettingCategory` has no "Appearance", and the mockup's Settings page shows one**~~ — **closed 2026-09-24**
  (backlog D2): `SettingCategory.General`, first in declaration order, now holds theme and language (root §5.2). The
  original entry, for the record: (§5.4, §10, root §5.2). Theme
  and language are real, user-facing Nexus settings and no existing category fits them: `LocalSettingsCatalog`
  files them under `Logging`, which reads plainly wrong on screen. Deliberately not fixed unilaterally — the enum
  is shared with Auris Service and its values are enumerated in the root document, so adding a member is an
  ecosystem change with Service in the room, not a Nexus edit. This is the concrete instance of the "does
  `SettingInfo`'s shape need adjustment" item below; the decision is the user's, and it is a one-line change either
  way.
- ~~Whether `SettingInfo`'s shape needs adjustment now that real Nexus-local settings are built against it (§10)~~ —
  **closed 2026-09-30**, answered by building: `RequiresRestart` is meaningful locally (the developer connection settings need one; theme and language apply live), and
  `Category`/`Owner` round-trip fine because the local file stores values only while the metadata lives in the
  catalog in code. The missing category above was the one genuine misfit found, now fixed.
- ~~**Window chrome details Photino itself governs**~~ — **superseded 2026-09-24**: the WPF host (§2, §3.5) drags,
  snaps and maximises natively, so the delta-reporting drag and its mixed-DPI question below are gone. Still to try by
  hand: resize/snap/maximise on the user's desktop, including a mixed-DPI one. The original entry, for the record: was
  "not discussed at all; likely straightforward, unverified"; then partly answered and still unverified. WebView2 ignores `-webkit-app-region`, so the drag region
  is a plain element whose `pointerdown` hands the pointer to `nexus.js`, which reports *deltas* to
  `NexusWindow.MoveBy` — deltas rather than absolute coordinates precisely because the WebView's coordinate space
  is not the desktop's under per-monitor DPI scaling. That reasoning is written down; whether it behaves on a
  mixed-DPI multi-monitor desktop has not been tested yet.
- **Whether a Dev-Release Nexus carries dangerous/developer-only behaviour of its own** (§7.4) — still open in
  general, and now with a second instance beside the connection knobs: the trace terminal's own state (target,
  level, dock position) is Nexus-side and owes nothing to Service's catalog. Both instances point the same way —
  such behaviour is configuration and presentation, never a second copy of something Service owns.
- ~~The disconnected-state UI (§4)~~ — **decided and built** as `Components/ConnectionBanner.razor`: the last known
  state stays on screen and a banner says it is no longer being updated, with two distinguishable sentences for
  "reconnecting" and "the fast burst is over". Deliberately not a modal and not an empty screen — the reconnect
  loop never actually gives up, so implying an end to it would be untrue, and the state already on screen is still
  worth reading.
- ~~`drop-pod`'s exact placement on the Debug tab (§7.2)~~ — **built**, beside injection and force-resync, behind a
  confirmation. Still undrawn in the mockup.
- ~~Exact triggers for surfacing `health`/`describe-environment`/`re-enumerate`/`list-rejected`~~ — **applied** by
  that section's own rule (situational, not a checklist of buttons): `re-enumerate` is a rescan control on Pods and
  Sound Cards and the one action offered on an empty Dashboard; `list-rejected` is a strip on Pods that appears
  only when Service has actually refused something. `health` and `describe-environment` are deliberately *not*
  surfaced anywhere yet — no screen has so far had a state that needed them, and giving them a control would be
  exactly the pre-emptive enumeration that section rejects.
- ~~Whether Nexus should proactively call `describe-environment` to detect a mismatched Dev-Release-Nexus /
  normal-Release-Service pairing (§7.1) and explain the resulting `unknown-command` failures, versus letting them
  surface as ordinary command errors.~~ **Closed 2026-09-30** — built as the latter: the Debug tab and the trace terminal each report the
  failure and carry on, which §7.1 already calls ordinary expected behaviour rather than a fault.
- ~~**Whether the trace terminal's dock position/size (§7.3) persists as a Nexus local setting**~~ — **decided and
  built 2026-09-24**: it does, per docked position, plus the undocked window's bounds (§7.3).
- **§3.3's splash — no longer an approximation (2026-09-24):** a window of its own on the WPF host. **§7.3's
  undocked trace window — built 2026-09-24** as a real second window over the same services
  (`Hosting/TraceWindow.cs`, opened and closed by `Hosting/TraceWindowHost.cs` following `UiState.TraceDock`). It is
  owned by the main window — stays above it, minimises and closes with it, no taskbar button of its own — and its
  panel's title line is its drag region. Alt+F4 on it means the panel's close: the terminal goes and its subscription
  stops. `ThemeService` now serves every open page at once (it held one, so the second window would have taken
  theme changes away from the first) and drops a page that does not answer within 2 s — a closed window's runtime
  neither threw nor returned, which stalled every repaint after it. The original entry follows, for the record.
- ~~**§3.3's separate splash window and §7.3's undocked trace window are both single-window approximations.**~~
  Photino.Blazor 4.0.13 hosts exactly one Blazor window — `PhotinoBlazorApp` exposes one `MainWindow` and one
  WebView manager, with no factory for a second — so the splash is this window at splash size growing into the main
  window (`Hosting/NexusWindow.cs`), and the undocked trace panel floats inside the main window rather than in an
  OS window of its own. Both preserve what the user sees and everything §7.3 requires of the subscription; neither
  is a second window. (The rendering blocker was fixed without changing hosts, so this stays as it is for now.)
