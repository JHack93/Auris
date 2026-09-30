# Auris Nexus — refinement backlog (review of 2026-09-23)

Everything found and agreed in the first hands-on review of Nexus (Dev-Release + Debug build against a live
Service and the real Pod). Each item carries **what is wrong**, **what was decided**, and **where** — so it can be
fixed one at a time without re-discussing it. Nothing here is implemented yet. Strike items as they land; delete
the file when it is empty.

**Where we are (2026-09-24, end of session):** worked in list order. Done: all of A (A1–A3), all of B, C2–C5, E1,
G1, H1, H2, C6/D1, D2, D3, D4, D5 (Italian draft `UiText.it.resx` committed; reviewed and accepted by the user 2026-09-30), D6, D7, E2, E3, E4, E5, E6, F1. C1 confirmed by the user. **Left (both closed since):** G2 (done 2026-09-29), the app logo
(done 2026-09-29, J5). Small loose ends found in D5 — all closed by 2026-09-29: `Settings_NormalBuildNote` no longer names the removed categories, the unused `Settings_ThemeMatchOs/Light/Dark` keys are gone (contract 2), and setting descriptions are localized. Verification harness used this session, worth reusing: a Debug build with
`--devtools-port 9333` driven over CDP, a before/after screenshot diff of every route in both themes, and a Virtual
Pod (`tools/debug/Auris.VirtualPod`) for real Pod gestures — the simulated Pods never answer with frames.
Refined 2026-09-24: the DevTools port works again (it had silently stopped after the move to WPF); drive input with
CDP `Input.dispatchMouseEvent`/`dispatchKeyEvent` (real clicks, wheel, keys — not synthetic DOM events); run a Virtual
Pod with redirected stdin and write `Handshake 1 0.1.0` to it, so no human is needed. **No screen captures**: a
PowerShell script compiling Win32 inline to copy the screen was blocked by the user's antivirus.

**2026-09-29:** done J1, J2, J7, J11, J12, G2 and the D5 loose ends, then J5 (app logo and icon). The string contract ended the day at 3, and the Italian pack for it (`it`, contract 3, version 1) was published to the `languages` release the same evening.

**2026-09-30:** J13 done; nothing open. Also built the same day from the user's live review, not backlog items:
the unlinked icon for an unpaired Pod outside the Dashboard, the shared detail header with scrolling tabs, and sticky
page headers (`src/Auris.Nexus/CLAUDE.md` §5.3, §8.6, §8.8, §8.9). The Italian text was reviewed by the user and accepted as is (a later correction ships as pack version 2).

**Added 2026-09-28:** §J, a second review after the Pod settings panel went on hardware — J1–J7, none started.

Items marked **[test first]** are to be settled by a throwaway spike under `tools/debug/` before touching Nexus.
Items marked **[ecosystem]** change something shared (`Auris.Contracts`, root `CLAUDE.md`, or Service).

---

## A. Foundations — do these first, everything else is built on them

### ~~A1. Repository coding rules~~ — done 2026-09-23: root `CLAUDE.md` §10, `src/Auris.Nexus/CLAUDE.md` §8.1 (corrected) and §8.10
- **Wrong:** the user's general coding rules live in their claude.ai profile, which Claude Code never loads. Nexus
  was built without them (see A2).
- **Decided:** copy only the rules that apply to this repository — nothing about the user's job, company stack
  (SqlUtils/Dapper/SQL Server/Docker/Siemens Edge/company git) or personal response style.
  - Root `CLAUDE.md`, **new section appended as §10 "Coding conventions"** (append, never renumber — root §8):
    code and comments in English; Microsoft/.NET conventions, match existing conventions; nullable respected, no
    `!` without a commented reason; async all the way (no `.Result`/`.Wait()`/`.GetAwaiter().GetResult()`);
    KISS/YAGNI/DRY, fix root causes, flag any new library/pattern first; high abstraction on PC side, maximum
    optimization for firmware (Auris Pod); git rules (never commit/push unasked, Conventional Commits,
    personal-project branching: main + feature branches, direct commits allowed); plan before non-trivial work;
    always state how the work was verified.
  - `src/Auris.Nexus/CLAUDE.md` §8 (rewritten): the Blazor rules — see A2.

### ~~A2. Restructure Nexus to the Blazor rules~~ — done 2026-09-24, pixel-identical: every route in both themes plus the docked trace panel (32 screenshots) diffed before/after with zero differing pixels. **Changed from the plan below by the user:** shared building blocks did **not** become components — general styles stay in `app.css` (so one edit restyles the app), a `.razor.css` holds only what is component-specific (`src/Auris.Nexus/CLAUDE.md` §8.1). Two inline styles remain by name (runtime values: the docked trace size, the preview arc's `--level`). A Release window was built and tested but not screenshotted (no DevTools port in Release)
- **Wrong (measured):** 26 components — 0 `.razor.cs`, 0 `.razor.css`, 22 with an `@code` block, 76 inline
  `style=`, ~280 `px` values vs 3 `rem`, 62 icon sizes in px in markup, 0 `ErrorBoundary`.
- **Decided:**
  - Every component is three files: `.razor` (markup + simple bindings), `.razor.cs` (partial class, all logic),
    `.razor.css` (scoped styles). No inline `style=`, no `<style>` blocks.
  - **`rem` for every size** (font, spacing, radius, control heights, widths, icon sizes — icons follow text
    size). `px` only for hairlines: borders, dividers, focus rings, the scrollbar thumb's inset border.
  - Global stylesheet holds semantic variables only (colors, plus new spacing / radius / font-size tokens);
    components consume `var(--…)`. Shared building blocks (buttons, cards, pills, rows) become their own
    components with their own scoped CSS. This supersedes §8.1's "one global structural stylesheet" — rewrite it.
  - `ErrorBoundary` around independently-failable regions: each page, the trace panel, the Debug tab.
  - Tests that fail on a stray `px` (outside the hairline exceptions) and on inline `style=` in `.razor` files.
  - Order: convert 1:1 first (no visual change), **then** scale — see A3.

### ~~A3. Scale the UI up slightly~~ — done 2026-09-24: root **19px** (`--root-size: 118.75%` in `tokens.css`), picked by the user live on their screens from 17.12px / 18px / 19px — past the +15% first guessed. Checked at 19px: every route scanned for overflowing content (none beyond the collapsed nav rail's hidden labels, by design). The docked trace panel's dragged size is now kept in real pixels, so it is unaffected by the root size
- **Wrong:** UI looks too empty at normal scale; nothing scales because of px (A2).
- **Decided:** after A2, one root font-size drives everything. Try roughly +7% to +15% with the user on real
  screens; chosen value goes into `tokens.css`. Not WebView2 zoom.

---

## B. Bugs

### ~~B1. F5 reload kills the renderer — window freezes~~ — fixed 2026-09-24 by the WPF host: the JS drag bridge is gone, `ThemeService` attaches once per JS runtime; verified — Dev-Release recovers from F5 (page re-rendered). ErrorBoundary still comes with A2.
- **Wrong:** `WindowDragBridge` is a singleton that creates its `DotNetObjectReference` once
  (`Hosting/WindowDragBridge.cs:17`). A reload creates a new JSRuntime; `MainLayout.OnAfterRenderAsync`
  (`MainLayout.razor:84`) re-registers the old reference → "DotNetObjectReference`1 is already being tracked by a
  different instance of JSRuntime" → unhandled → renderer dead. Page stays painted; navigation, close, minimise
  and drag all stop (they all go through .NET). Reproduced by pressing F5.
- **Decided:** recreate the reference per JSRuntime (dispose the old one); renderer failures must show a visible
  error/reload UI (Blazor error UI / ErrorBoundary, A2) instead of a dead-looking window. Release also blocks F5
  (C3) — safety net only, not the fix.

### ~~B2. Muted capture card shows a muted *speaker*~~ — done 2026-09-24: `microphone-muted` beside the renamed `speaker-muted`, chosen by flow in `DevicePreview`; verified on screen with a muted microphone card (Dashboard and Pod detail header) and an output card (unmuted speaker). The muted-speaker glyph itself is unchanged, only renamed; not seen muted live, since the simulated speakers do not mute
- **Wrong:** `DevicePreview.razor:26` swaps any muted state to the single `"muted"` icon, which is a speaker
  (`Icon.razor:48`). No muted-microphone glyph exists.
- **Decided:** two muted icons (microphone-with-slash, speaker-with-x), chosen by `Flow` like the unmuted one.
  Covers Dashboard and Pod detail header (same component).

### ~~B3. Endless "Ignoring the previous pairing's last few inputs…" banner~~ — done 2026-09-24: gone from a normal release; a static `--dev` note "Stale-input guard armed" in Debug/Dev-Release, beside (no longer instead of) a suspended-pair warning. Verified end to end with a Virtual Pod: first pairing → not armed; re-pair → armed, note shown; one Pod gesture (ChangeStart / VolumeChanged / ChangeEnd) → cleared, note gone. (Injection from the Debug tab does **not** clear it against a *simulated* Pod, which never answers with frames.) Found and fixed alongside: the Pairing tab's hidden radio inputs were positioned against the document, so clicking a row scrolled the whole window, titlebar included (`.row` now `position: relative`)
- **Wrong:** `PodDetailPage.razor:71` shows `SwallowingStaleInput` as a spinner. By Service design
  (`src/Auris.Service/CLAUDE.md` §3.15, `AurisPair.cs:316`) the flag clears only on the Pod's next bracket
  boundary — if the Pod was idle during the re-pair, never until the next touch. It is "armed", not "in progress".
- **Decided:** removed from the normal release entirely. In Dev-Release/Debug it stays in the same place, styled as
  **dev info** (amber `--dev` styling like the DEV badge), no spinner, no ellipsis, a static fact ("Stale-input
  guard armed"). Compiled under `AURIS_DEV_TOOLS`. No Service change. Rewrite the §6 paragraph that suggested a
  "reassigning…" state, recording why it was rejected.

### ~~B4. Trace terminal resize handle does nothing~~ — done 2026-09-24 with the trace layout persistence (below, D1): pointer drag in `nexus.js`, final size to .NET on release, per-position size, double-click resets, wider hit area; min 120/260 px, max 75% of the page area. Verified by scripted drag in a Debug build
- **Wrong:** `.dock-handle` (`TraceTerminalPanel.razor:33/37`, `app.css:1021`) is decoration only; no drag code.
- **Decided:** JS-side pointer drag (like the titlebar), report final size to .NET on release; min and max per dock
  position, each position remembers its own size; double-click resets to default; hit area larger than the 6px
  visual. Size persisted silently (D1).

### ~~B5. Scrollbars show arrow buttons~~ — done 2026-09-24: the standard `scrollbar-width`/`scrollbar-color` rule removed; verified in a Debug window over CDP with an overflowing box — no arrows, transparent track, rounded thumb; re-adding the rule live brings the arrows back
- **Wrong:** `app.css:49` sets standard `scrollbar-width`/`scrollbar-color` on `*`; current Chromium then ignores
  all `::-webkit-scrollbar*` rules (`app.css:50–60`), so the arrow-hiding never applies.
- **Decided:** remove line 49 so the webkit rules apply (no arrows, transparent track, rounded token-colored
  thumb). Verify on screen in the real window.

### ~~B6. Nav rail buttons are 48×40 rounded rectangles~~ — done 2026-09-24: 2.5rem circle collapsed, 10.25rem pill expanded, `--radius-pill` throughout so only the width animates (rail's duration/easing). Measured over CDP at the 19px root: 47.5×47.5 collapsed, 194.8 wide expanded, icon at the same x collapsed, mid-animation and expanded, labels still at 0 opacity mid-animation
- **Wrong:** rail 64px − 2×8px padding stretches items to 48px wide × 40px tall, fixed 12px radius
  (`app.css:170–224`).
- **Decided:** collapsed = 40×40 circle (radius half the size, rail padding 12px); expanded = full inner width,
  `--radius-pill`. Width and radius animate with the rail (same duration/easing). Icon stays exactly in place;
  label fades in with the existing delay.

### ~~B7. Pod name help text is false~~ — done 2026-09-24 (`UiText.resx`, only English exists yet)
- **Wrong:** `PodDetail_NameHelp` says the name is shown on the Pod's screen; the Pod shows the paired card's name.
- **Decided:** "Shown in Nexus to tell your Pods apart. Leave blank to clear it." No mention of the sound card
  (see copy rule, G1). `CardDetail_NameHelp` is correct, unchanged.

### ~~B8. "Keep log files for (days)" help text counts files~~ — done 2026-09-23 with the Nexus log file: the setting really meant a file count; it now means days (`retainedFileTimeLimit`), in both components. Found alongside it and fixed: reaching `log-max-file-size-mb` **stopped** Service's log until midnight (no `rollOnFileSizeLimit`).
- **Wrong:** label says days, Service description says "How many rolled-over log files to keep"
  (`SettingsManager.cs:129`).
- **Decided:** check what `log-retention-days` actually does in Service and fix whichever side is wrong.

---

## C. Window, chrome and WebView behaviour

### ~~C1. Transparent strip at the top of the window~~ — gone with the WPF host, confirmed by the user by eye 2026-09-24 on the PC where it was first seen. The stale Photino build launched by mistake the same day still showed it, which confirms the cause was the Photino window
- **Wrong:** a thin band at the top shows the desktop through it. Not in the app's CSS; most likely Windows 11
  drawing the resize frame's top edge on Photino's chromeless window (`Program.cs:95`).
- **Decided:** stop DWM drawing it while keeping resize/maximise/snap. Confirm cause first. Related to C5/E1
  (a WPF host would change how this is solved).

### ~~C2. Dev tools / context menu gate is broken in every build~~ — done 2026-09-24 (`Hosting/NexusWebView.cs`, gate `AURIS_DEV_TOOLS`); verified by scripted F12
- **Wrong:** Release and Dev-Release call `SetDevToolsEnabled(false).SetContextMenuEnabled(false)`
  (`Program.cs:121`), yet F12 opened dev tools in the installed Dev-Release — the Photino call does not take
  effect. The gate also uses `#if DEBUG`, so even if it worked Dev-Release would lose dev tools.
- **Decided:** gate on `AURIS_DEV_TOOLS`, not `DEBUG`. Debug + Dev-Release keep everything; Release disables it.
  Don't trust Photino's switches — verify, and if needed set WebView2's settings directly (may mean reaching past
  Photino to `CoreWebView2Settings`).

### ~~C3. Release must disable browser behaviour~~ — done 2026-09-24 on WebView2 settings + a document-start script for mouse back/forward; verified F12/F5/Ctrl+P in Release vs Dev-Release. Not scripted: Ctrl+F, zoom, Alt+←, mouse buttons — covered by the same settings, worth a manual pass
- **Decided:** in **Release only**: F12 / Ctrl+Shift+I, right-click menu, F5 / Ctrl+R, Ctrl+F, Ctrl+P, zoom
  (Ctrl+wheel, Ctrl+±, Ctrl+0), back/forward (Alt+←/→, mouse side buttons, Backspace outside inputs), and the link
  status bar (C4). Must keep working: copy/cut/paste/select-all/undo in fields, Tab, Enter, Esc. Mechanism:
  WebView2 `AreBrowserAcceleratorKeysEnabled`, `IsZoomControlEnabled`, `IsStatusBarEnabled`,
  `AreDevToolsEnabled`, `AreDefaultContextMenusEnabled`; JS key filter only as a fallback. **Verify by pressing
  every key in a real Release window** (the first UI debug pass never saw a Release window). Fix §3.5, which
  claims these were already compiled out.

### ~~C4. Link hover status bar ("localhost/cards")~~ — done 2026-09-24 (`IsStatusBarEnabled = false` in Release)
- **Decided:** hidden in Release, kept in Debug/Dev-Release. Preferred: WebView2 `IsStatusBarEnabled = false`.
  Fallback if unreachable: replace `<a href>` navigation with button + `NavigateTo`.

### ~~C5. Splash screen has square corners~~ — done 2026-09-24: strategy 2, a separate transparent splash window (`Hosting/SplashWindow.cs`); see `nexus-window-spike-results.md`
- **Wrong:** the splash state is `SetResizable(false)` → no frame → Windows 11 doesn't round it. (Splash and main
  are the same window, §3.3.)
- **Decided — [test first], pick the best of three:**
  1. same window, transparent at splash size, switched to opaque when it grows (WebView2 background + window
     style changed at runtime; check the main window gets rounding/border/shadow/snap back, no flicker);
  2. a separate transparent splash window (needs multi-window, E1) — page draws rounded corners, or just a logo;
  3. fallback: `DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND` on the HWND.

### ~~C6. Window and terminal state persist silently~~ — done with D1
- **Decided:** see D1.

---

## D. State and settings

### ~~D1. Silent UI-state persistence (not settings)~~ — done 2026-09-24: `ui-state.json` (`State/UiStateStore.cs`), hidden keys gone from `settings.json`; main window saved on move/resize end, maximise/restore and close, reopens maximised if it was. **Changed by the user:** whether the terminal was open is *not* saved — opening and undocking stay manual, and bring it back docked where/as big as it was, or undocked where it was. Old values not migrated (each window opens at its default once). Verified live: every field written on the triggering action, restored after restart, both off-screen fallbacks. Found alongside: closing with nothing new to save threw (`Close()` re-entered from `Closing`) — fixed
- **Decided:** new file `%LocalAppData%\Auris\Nexus\ui-state.json` (write-then-replace, like the settings file),
  never shown on the Settings page. Holds: main window position/size/maximised (+ restore bounds); terminal dock
  position, per-position size, open/closed (ignored in Release). Off-screen saved position → centre on primary
  monitor; too big → shrink to fit; unreadable file → defaults silently. Saved on close **and** at the end of each
  move/resize. Move window bounds out of `LocalSettingsCatalog`. Closes §13's dock-persistence item.

### ~~D2. Settings categories: add "General" — [ecosystem]~~ — done 2026-09-24: first in `SettingCategory`; theme and language moved there; heading string added; root §5.2 and Nexus §13 updated. Wire unaffected (enum names, not numbers)
- **Wrong:** theme and language are filed under Logging (no fitting `SettingCategory`).
- **Decided:** add `SettingCategory.General`, first in declaration order. Update root `CLAUDE.md` §5.2 and
  `LocalSettingsCatalog`. Closes the §13 "no Appearance category" item.

### ~~D3. Protocol/architectural values are dev tools — [ecosystem]~~ — done 2026-09-24:
- **Categories:** `change-timeout-ms` and `require-active-console-session` now `Developer`; `Protocol`/`Security` removed.
- **Former constants:** the surveyed values the user chose are now developer settings (`docs/clipboard/hardcoded-values-survey.md`).
- **Restart-required settings:**
  - never apply half-way (startup snapshot, `SettingInfo.RunningValue`);
  - saving one prompts to restart only what is needed;
  - Later leaves a banner.
- **Docs:** root §5.2, Service §3.8.1, Nexus §7.2/§10.
- **Changed from the decision:** the pipe line limit is Service-only, because Nexus enforces none.
- **Not verified:** the SCM restart path of an installed build.
- **Rule (user, 2026-09-23):** every magic value affecting protocol or architectural behaviour is a Dev-Release
  tunable — never a user setting, and ideally not an unreachable constant.
- **Decided now:** `change-timeout-ms` and `require-active-console-session` (already `#if AURIS_DEV_TOOLS` in
  `SettingsManager.cs:153–180` — architecture correct) move from `Protocol`/`Security` to `Developer`. Remove
  `Protocol` and `Security` from `SettingCategory`. Drop the "Developer is Nexus-only" rule from Nexus §7.2 and
  root §5.2; update Service §3.8.1.
- **Deferred until this item is picked up:** a read-only **survey of hardcoded values** across Service, Nexus and
  Pod — location, what it controls, protocol/architectural vs implementation detail, proposed exposure, and
  cross-side constraints (values Pod and Service must agree on). Pod calibrations are listed and classified but
  **deferred until the Bulk data channel works** (root §5.3). Output is a table the user decides line by line.

### ~~D4. Developer Tools sub-grouping by scope — [ecosystem]~~ — done 2026-09-24: `SettingScope` in `Auris.Contracts`, root §5.2, `src/Auris.Service/CLAUDE.md` §3.8.1, `src/Auris.Nexus/CLAUDE.md` §7.2. Scoped by the component that uses a value (`rejected-devices-capacity` → Service, `service-start-timeout-ms` → Nexus).
- **Decided:** new `SettingScope` field in `Auris.Contracts`, used **only inside Developer Tools** for now. Values
  / subheadings: `Nexus`, `Service`, `Pod` (empty until Bulk), `Pod ↔ Service` (e.g. echo suppression),
  `Nexus ↔ Service` (e.g. active-console-session). Separate from `SettingOwner` (who persists it). Update root
  §5.2.

### ~~D5. Language selector~~ — done 2026-09-24 (`src/Auris.Nexus/CLAUDE.md` §9); `UiText.it.resx` awaits the user's review. Found on the way: the setting was never applied at all before this. Language packs as optional Setup downloads recorded in `src/Auris.Setup/CLAUDE.md` §10
- **Wrong:** free text box expecting `auto` or a culture code.
- **Decided:** dropdown — "Match Windows" first, then every language actually installed, each in its own name
  ("English", "Italiano"). List discovered from the satellite resource assemblies present (future language packs
  appear by themselves, §9). Unsupported Windows language → English. ~~"Takes effect after a restart" stays.~~ Changed 2026-09-24 by the user:
  the language applies live, no restart (§9).
- **Italian:** Claude drafts `UiText.it.resx` for **every** key; the user reviews and corrects it before commit
  (their review is what makes it hand-authored per §9).

### ~~D6. Number inputs~~ — done 2026-09-24: spinners hidden (`.field-num`), width from the range as `num-4`…`num-8` (`Components/NumberField.cs`, monospace `ch`), wheel and ↑/↓ inert (`nexus.js`); validation stays where values are saved (local store, Service)
- **Decided:** hide native spinners globally; widen fields to fit their max value (e.g. 30000); disable
  mouse-wheel value changes; typing only, still validated against min/max.

### ~~D7. Settings page width~~ — done 2026-09-24: `--content-max-settings` 42.5rem → 57.5rem, still its own token
- **Decided:** keep `--content-max-settings` as its own variable, set to the same value as `--content-max`
  (Dashboard). Detail pages (`--content-max-narrow`) unchanged.

---

## E. Features / screens

### ~~E1. Multi-window: real terminal undocking~~ — done 2026-09-24: a second window inside the Nexus process over the same services (`Hosting/TraceWindow.cs`, `TraceWindowHost.cs`); verified in a Debug build against a simulated Service — undock, live events in the window, theme change reaching both windows, Dock keeps the history, Alt+F4, closing main with it open. Found and fixed alongside: every Nexus exit crashed disposing the container synchronously (`NexusClient` is async-disposable only). Window position/size not remembered yet — D1
- **Wrong:** "undocked" terminal floats inside the main window, clipped by it (Photino.Blazor hosts one Blazor
  window, §13). Not what undocking means.
- **Decided:** find a way to get more Blazor windows, **or remove undocking**. Spike order:
  1. a second Photino.Blazor app instance in the same process, handed the same `NexusClient`/trace-buffer
     instances (one pipe, one subscription, shared data);
  2. WPF host with Microsoft's BlazorWebView (official multi-window with shared DI; would also help C1, C2, C5 and
     the mixed-DPI drag item).
  If neither is acceptable: remove the floating state and Dock/Undock controls, keep bottom/right docking, rewrite
  §7.3. The spike also covers C5's splash strategies.

### ~~E2. Dashboard cards are clickable~~ — done 2026-09-24: stretched link (`.card.clickable`, `.card-link`, `.above-card-link` in `app.css`), no JS; the status pill is lifted above the link too, so its tooltip still shows (clicking the pill itself does not navigate). §5.1 rewritten
- **Decided:** whole card → Pod detail **General** tab; hover/press affordance; keyboard (focus + Enter). "Pair a
  card" stays a separate target → **Pairing** tab; the two never trigger each other (no nested links).
  "Read-only" in §5.1 means *no volume/mute control from Nexus* (injection is Dev-only in the Debug tab), not
  "not interactive" — rewrite §5.1 in those terms.

### ~~E3. Pairing lists: link on every row~~ — done 2026-09-24 (on the current single-page Sound Card Detail; E4 moves its list into a Pairing tab). Verified over CDP with real clicks: an arrow on every row but "No card"/"Unpair", each to the right page, no radio change; a click on the row itself still selects
- **Pod → Pairing tab:** every card row gets the arrow link to its Sound Card Detail (not just the paired one,
  `PairingTab.razor:75`); not on "No card". The arrow only navigates, never selects. An unsaved selection is simply
  lost when navigating away — accepted.
- **Card → Pairing tab (E4):** every Pod row gets the same arrow to its Pod detail.

### ~~E4. Sound Card Detail becomes tabbed like Pod Detail~~ — done 2026-09-24 (`Pages/CardTabs/`); §5.6 rewritten, §12 notes the mockup is stale. Verified over CDP against two Virtual Pods: tabs and order, an incompatible Pod hidden, a disconnected one kept, the current Pod still listed after reconnecting as incompatible, an unknown tab → General. Wording changed by the user on the way: the pairing button is "Apply"/"Applica" (was "Save pairing"), and Italian "Associazione" is "Accoppiamento" (the noun only so far)
- **Decided:** header unchanged; tabs **General** and **Pairing** only (no Firmware, no Debug).
  - General: "Paired with <Pod>" box at the top (kept as its own box, with View Pod), then Name, then Identity.
  - Pairing: the "Pair with a Pod" list, arrow on every row, paired one marked, Cancel/Save.
  - Routes `/cards/{id}` (General) and `/cards/{id}/pairing`.
  - The list shows **only usable Pods** — incompatible Pods are hidden, not disabled. Disconnected Pods stay
    (pairing while absent is valid). Exception: a Pod currently paired to this card that became incompatible still
    shows as the current pairing.
  - Rewrite §5.6. Mockup (§12) becomes stale for this page — note it, don't redraw unless asked.

### ~~E5. Pod General tab gets the paired-card box~~ — done 2026-09-24. The card page's box got the same plain status line, and its unpaired state a button to its Pairing tab (its help said "pick a Pod below", untrue since E4). Verified over CDP with a Virtual Pod, unpaired and paired, both pages
- **Decided:** "Paired with <card>" box at the top of Pod → General (card flow icon, status line, **View card**
  button); unpaired → "Not paired" with a button to the Pairing tab. Remove the "Paired card" row from Identity.
  Order: paired box, Name, Identity, Forget. Status line on both boxes is plain status only ("Connected" /
  "Disconnected") — drop "driving this card live".

### ~~E6. Icons: Fluent UI System Icons, swappable~~ — done 2026-09-24 (`Components/Icons/`, §8.8). Verified: all three builds, 0 warnings, tests pass (the coverage test checked to fail on a removed glyph); every route in both themes over CDP with two Virtual Pods (one left handshaking), no empty or unsized icon. Found on the way: the Dashboard cards' status badges sit on a fractional position, so disc and icon snapped apart by almost a pixel — the badge is now its own layer (`will-change: transform`), measured back to centre
- **Decided:** adopt Fluent UI System Icons (MIT), SVG paths embedded in code — no package at runtime, no CDN,
  works offline; keep the licence notice in the repo. Structure for swapping:
  - a fixed Nexus-owned list of role names (`Microphone`, `MicrophoneMuted`, `Speaker`, `SpeakerMuted`, `Settings`,
    `ArrowRight`, …);
  - one file per icon set (`FluentIconSet.cs`) supplying every name, declaring its own fill/stroke style and grid;
  - the active set chosen at one place in `Program.cs`; `Icon.razor` renders whatever the set returns, colour via
    `currentColor`;
  - a test that every set covers every name.
  Show current vs replacement icons to the user before swapping. Rewrite §8.8 as a decision.
- **Chosen with the user (2026-09-24),** after a comparison of every use (not per glyph — several glyphs carried
  more than one meaning):
  - **App logo:** unchanged here; it needs a dedicated session. It stops doubling as "a Pod" (Sound Cards chip,
    card "Paired with" box), which take the Pod icon instead.
  - **Pod, custom** (Fluent has nothing fitting a round device), 1.5 line on the 24 grid:
    single = ring `r8.75` at 12,12 + volume arc `r5` open at the bottom (`M8.46 15.54A5 5 0 1 1 15.54 15.54`), no foot;
    two Pods = detailed Pod top-left (ring `r7.31` at 9.31,9.31, arc `M6.21 12.41A4.39 4.39 0 1 1 12.41 12.41`) and a
    second one only as an outline, bottom-right at 45°, 88% the size (`r6.47` at 15.53,15.53), cut back by a
    `r8.56` mask around the front one. Two Pods = nav rail and empty states; single = one Pod anywhere.
  - **Handshaking:** our own spinning ring (a faint full ring + a quarter arc, CSS rotation), not the clock.
  - **Links** (View card / View Pod / Go to pairing / row arrows): `chevron_circle_right`.
  - **Chevrons:** keep all four directions in the set, `chevron-down` included, even unused.
  - **Trace dock:** one three-way selector — `panel_bottom` / `panel_right` / `window_new` — replacing the two-way
    picker plus the separate Undock/Dock button.
  - **Everything else** as in the first comparison: `grid`, `device_eq`, `settings`, `mic`/`mic_off`,
    `speaker_2`/`speaker_mute`, `checkmark`, `subtract`, `warning`, `add`, `plug_disconnected`, `arrow_clockwise`,
    `search`, `delete`, `dismiss`, `window_console`, `developer_board`, titlebar
    `subtract`/`square`/`square_multiple`. Meanings split into glyphs of their own: errors `error_circle`, not-found
    `question_circle`, reconnecting `arrow_sync`, reset-to-default `arrow_reset`, developer note `code`.
  - **Names are meanings, not shapes:** every use gets a role name of its own even where two roles share a glyph
    today, so one can change later without touching its callers.

---

## F. Theme

### ~~F1. Neutral palette, both themes~~ — done 2026-09-24, previewed to and approved by the user first: pure greys (R=G=B) in both theme blocks, the semantic set `--primary` `#3d6fb6` / `--secondary` / `--info` / success / warning / danger (+ `--dev`), `--accent` gone; active nav, tab and icon-link neutral; volume arc primary; handshaking and trace live markers info. `PaletteTests` fails on a tinted grey (checked against the old values). Verified by a computed-colour scan of every main page in both themes: only greys and semantic colours (one stray fixed — the Dashboard card link's default link blue). §8.3 rewritten
- **Wrong:** every grey in `tokens.css` has a blue bias (dark `#0e0e10`, `#1a1a1d`, `#2b2b2f`, text `#9d9da3`,
  `#6c6c72`; light likewise), and `--accent` blue is used broadly (active nav, volume ring, badges), so the whole UI
  reads blue.
- **Decided:** custom palette on Darkly-like principles (not a copy): **pure neutral greys (R=G=B)** for every
  background, surface, border and text token, in **both** light and dark. Saturated colour only for small semantic
  details: primary, secondary, success, warning, danger, info — plus the separate `--dev` marker. Same semantic
  colours in both themes. Update §8.3's table.

---

## G. Copy rules

### ~~G1. UI text describes only what the user is looking at~~ — rule written 2026-09-23: `src/Auris.Nexus/CLAUDE.md` §9
- No architecture or internals in user-facing text (which component shows what, Service safeguards, pairing
  mechanics). Diagnostics go to dev-build UI with dev styling, or nowhere. The texts that break it are fixed by
  their own items (B3, B7, E5).

### ~~G2. Terse controls pass~~ — done 2026-09-29 (string contract 2)
- **Done:** rescan and the View Pod / View card links are icon-only (`.btn.icon-only`, a circle); the other controls
  got the shortest verb; `Error_TryAgain` merged into `Common_Retry`, `Pairing_ViewCard` into `PodDetail_ViewCard`;
  the Dev drop/resync buttons got their own `*Action` keys. Italian now says accoppia/accoppiato throughout.
- **Rule** (written 2026-09-24, `src/Auris.Nexus/CLAUDE.md` §9): controls get the shortest verb, or an icon alone with
  the word as tooltip. The pairing button is already "Apply"/"Applica".
- **Deferred:** a pass over every other control ("Associa una scheda", "Vedi Pod", "Ripeti ricerca", …), proposing a
  word or icon for each as a list for the user to choose from. Also open: whether the Italian verb forms follow
  "Accoppiamento" (accoppia/disaccoppia) — only the noun changed so far.

---

## H. Debug side-by-side with an installed release

### ~~H1. Separate names for Debug builds~~ — done 2026-09-23 (`src/Auris.Nexus/CLAUDE.md` §3.6). Service already had its development identity (`appsettings.Development.json`: pipe `Auris.Service.Dev`, data `%LOCALAPPDATA%\Auris\dev`); it was reused rather than a new `Auris.Service.Debug` name invented — the pipe name is now `PipeProtocol.DevelopmentPipeName`, pinned by a test, and only Nexus needed changing.
- **Wrong:** Debug and installed releases share every name, so they collide: pipe `Auris.Service`
  (`PipeProtocol.cs:12`), Nexus mutex/activation `Local\Auris.Nexus.*` (`SingleInstanceGuard.cs:13/20`), Nexus
  local folder, Service data folder, and Nexus's SCM check against the installed `AurisService`.
- **Decided:** Debug configuration derives its own names automatically: pipe `Auris.Service.Debug` (defined once
  in `Auris.Contracts`), `…Debug` mutex/event, `Nexus.Debug` local folder, separate Service data folder by default,
  and a Debug Nexus skips the SCM check. Dev-Release and Release keep today's names (their coexistence stays root
  §9's open item).

### ~~H2. Busy-Pod detection~~ — done 2026-09-23 as `RejectionCategory.InUse` in `list-rejected` (not the Pod's `StatusDetail`: an unopenable device's serial is never read, so there is no Pod to attach it to). `src/Auris.Service/CLAUDE.md` §15.4. **Verified live 2026-09-23** with the physical Pod: installed Service holding it, a Development Service refused it as `in-use` with the Debug hint, the installed Service undisturbed.
- **Follow-ups found during that check:**
  - *Rescan after the holder lets go did not pick the Pod up.* After the Development Service (which held the Pod) was killed, `re-enumerate --pods` on the installed Service returned OK twice but found neither the Pod nor a refusal, while PnP reported the device present and OK; only a physical replug made it appear. The installed service is a build **older** than this change, and the holder was killed rather than closed cleanly — so this may be old-build behaviour or a handle-release timing issue, not proven either way. Reproduce with a current build before designing anything; it matters because "then re-enumerate" is exactly what the in-use hint tells the developer to do.
  - ~~*Event Log source is shared.*~~ **Done 2026-09-29**: only a real Windows service writes to the Event Log, so a console-run Service skips it (`src/Auris.Service/CLAUDE.md` §11). A Development Service writes to the Windows Event Log under the installed service's source name `AurisService`, so its entries are indistinguishable from the installed one's in Event Viewer. Give it its own source name (or none) — one line, belongs with H1.
- **Limit:** WinUSB is exclusive — a Debug Service cannot open a Pod the installed Service holds. The user stops the
  installed Service when testing with the physical Pod.
- **Decided:** Service recognises the "device in use" open failure distinctly from real failures and reports it —
  in the log and in the Pod's `StatusDetail` (so Nexus shows the Pod with a reason). Debug wording names the likely
  cause ("probably the installed Auris Service — stop it to debug with the physical Pod"); other builds neutral.
  No automatic retry; `re-enumerate` or replug picks it up. Check Service's current open-failure path first.

---

## J. Second review (2026-09-28)

Found by the user after the Pod settings panel was tried on hardware. Recorded only — nothing decided beyond what is
written, nothing implemented.

### ~~J1. Unnamed Pod shows its serial number~~ — done 2026-09-29: `Display.PodName` falls back to "Auris Pod" (the Pod's own default); no name-as-key found in Service or Nexus; the serial stays in the Pod page's Identity section
- **Wrong:** a newly discovered Pod with no name is shown in Nexus by its USB serial.
- **Decided:** show the product name "AurisPod" as the default instead.
- **Check first:** that two or more Pods sharing a name collides with nothing — the name must never be an identifier or
  lookup key (dictionaries, `state.json`, pipe commands, Nexus routes), and nothing may assume names are unique
  (validation, duplicate warnings). The serial stays the identity.
- **Open:** whether the serial still shows somewhere (tooltip, Identity section) so two unnamed Pods can be told apart.

### ~~J2. Flow labels: "Input" / "Output"~~ — done 2026-09-29
- **Wrong:** capture vs render cards are labelled "Microphone" / "Output" (IT "Microfono" / "Uscita") — one specific,
  one general.
- **Decided:** generalise both: "Input" / "Output", IT "Ingresso" / "Uscita". Every place the label appears
  (filters, chips, headers, detail pages), both `UiText.resx` and `UiText.it.resx`. Icons unchanged — text only.

### ~~J3. Pod disconnected from the dev tools is not found again by "search again"~~ — done 2026-09-29: not intended — USB discovery kept the dropped path attached to its closed transport, so re-enumerate skipped it. Discovery now forgets a path when its transport is disposed (`UsbPodDiscovery.ReleasingTransport`); a drop still never reconnects by itself (user: that is the point), Rescan brings it back. Nexus texts say so; regression test `DroppedPod_IsOpenedAgainByReEnumerate_AsAFreshSession`; confirmed by the user on a real Pod with a Debug build, 2026-09-29
- **Wrong:** after disconnecting a Pod from the dev tools, the "search again" button does not bring it back; only a
  physical replug does.
- **To do:** establish whether that is intended — what the dev-tools disconnect does in Service (close the handle, or
  also mark the serial ignored/rejected) and whether `re-enumerate` deliberately skips it. Intended → give the user a
  clear way back and make the wording say what happens. Not intended → a `re-enumerate` bug for a device still
  present. Likely the same root as H2's first follow-up (rescan after the holder lets go found nothing until a replug).

### ~~J4. Trace dock selector: make the selected option evident~~ — done 2026-09-29: the dock icons are `.seg-btn.seg-icon` circles in the same `.seg` as the level picker; the old active style was `--surface-2` on a `--surface-2` track, i.e. invisible
- **Wrong:** in the three-icon dock selector (`panel_bottom` / `panel_right` / `window_new`) the selected option is
  hard to tell apart.
- **Decided:** as the trace-type selector (Off / Semantic / Frame) does it — a darker background behind the selected
  item and a more evident icon colour. Behind an icon-only item that background is a **circle**, not a pill: icon-only
  elements share their X and Y size (same rule as the collapsed nav rail, B6). Share the selector styling between the
  two rather than keeping two looks.

### ~~J5. App icon for the taskbar and the .exe~~ — done 2026-09-29 (`bcbd9a9`): `assets/brand/auris-logo.svg` is the only source, `tools/icon-gen/gen_app_icon.py` renders the multi-size `auris.ico` used by `Auris.Nexus.exe` and Auris Setup; `AppLogo` replaces the placeholder glyph in the titlebar, splash and Info page
- **Wrong:** Nexus has no icon of its own on the taskbar/window or on its executable.
- **Decided:** needs the app logo first (its own design session). Then a multi-size `.ico` (16–256), set as
  `ApplicationIcon` in the project and as the WPF windows' `Icon`; Auris Setup's shortcuts inherit it from the .exe.

### ~~J6. Info nav item~~ — done 2026-09-29: `src/Auris.Nexus/CLAUDE.md` §5.8; changelogs for the PC software and the firmware, used as release notes. Refined the same day after a first look: one Version + Build pair when Nexus and Service match, one `version · build` row each otherwise; the changelog link opens `CHANGELOG.md#v<version>` (anchors required by the release script); licence notices are one pill-to-card surface each
- **Decided:** a new "Info" nav item, pinned to the **very bottom** of the nav rail (same circle/pill rules as the
  other items), opening an About page with the app's general information, as many apps do.
- **Open:** exact content — likely Nexus version, Service version when connected, build variant, copyright/licence and
  third-party notices (Fluent icons, E6), repository link; maybe connected Pods' firmware. Keep to the copy rule (§9).

### ~~J7. "Match Windows" → "System"~~ — done 2026-09-29
- **Wrong:** the theme option "Match Windows" / "Come Windows" is too long.
- **Decided:** "System" / "Sistema". Same pattern in the **language dropdown**'s follow-Windows option. Note the
  `Settings_ThemeMatchOs` key is already unused (header); the live ones are `SettingOption_*`.

### ~~J8. Icon-only circle button: glyph off-centre~~ — done 2026-09-29: geometry was exact but the button was 37.625px, so its far edges fell between pixels; a whole 2rem (38px) and its own layer, but a circled glyph inside a ring still read off-centre at any half-pixel, one way or the other — the icon-only View buttons now use the bare chevron (`IconName.OpenDetail`), so the button's ring is the only circle
- **Wrong:** in the new `.btn.icon-only` circle (View Pod / View card, `IconName.Link` at 16px), the arrow glyph does
  not sit visually centred in the circle.
- **To do:** check whether the cause is the glyph's own box (Fluent path offset or viewBox padding), the button's
  line-height/`gap`, or the 1px border, and centre it; then check the Rescan circle the same way. Not changed yet.

### ~~J9. Radio button dot off-centre~~ — done 2026-09-29: dot painted in the ring's box as a radial gradient, ring on its own layer; checked by eye only (no box to measure)
- **Wrong:** the selected radio button's inner dot does not sit centred in its ring (seen on the pairing lists).
- **To do:** likely the same kind of cause as J8 (sub-pixel sizes from rem, border counted in the box); fix both
  together and check at the scales in use. Not changed yet.

### ~~J10. Pill content sits below the mid line~~ — done 2026-09-29: `--lift` per control (.04em pills/buttons, .08em chips/segments/link chips), children moved back down; every control within 0.1px over CDP, heights unchanged
- **Wrong:** in every pill (status pills, chips such as "Accoppiato altrove · <card>"), the text and icons sit
  slightly below the vertical centre.
- **To do:** one shared fix, not per pill — likely the font's ascent/descent metrics under `line-height`, or
  asymmetric padding. Review with J8/J9 as one vertical-alignment pass. Not changed yet.

### ~~J11. "Paired elsewhere" pill: name only~~ — done 2026-09-29
- **Wrong:** the pill on a pairing-list row whose card or Pod is already paired to something else reads
  "Paired elsewhere · <name>" (`CardDetail_PairedElsewhere` and its Pod-side counterpart, if any) — too long.
- **Decided:** the pill shows only the other Pod's or card's name; its warning colour alone says it is paired to
  something other than this device. Keep the full sentence as the tooltip/aria-label so it stays accessible.
  Changes a key's meaning → string contract bump (fold into the same bump if done before publishing contract 2).
  Not changed yet.

### ~~J12. Pairing-list pills and row subtitles~~ — done 2026-09-29 (contract 2). Card pill now derived from presence + pairing (Connected / Paired / Disconnected), Idle/Active never shown; Orphaned → Not paired, Handshaking → Connecting; subtitles are the flow only, none on Pod rows; renamed cards already persist (Service §6.1)
Seen on Sound Card Detail → Pairing (Italian UI); the same review applies to Pod → Pairing.
- **Wrong — mixed meanings:** the currently paired row's pill says "Questo Pod" (`CardDetail_ThisPod`) — a
  "this is the selected one" marker, and wrongly worded on a card page (the row already names the Pod) — while every
  other row's pill shows that device's **status** (Inattiva, Orfano, …).
- **Decided:** the pill on a row **always** shows the status of the device in that row, including the paired row.
  Which row is the current pairing is already said by the selected radio and the row highlight. ("This Sound Card"
  was considered and rejected: wrong idea, and too long anyway.)
- **Wrong — jargon:** "Orfano" (`PodStatus_Orphaned`) is technical slang.
  **Decided:** a user-friendly word, e.g. "Not paired" / "Disaccoppiato" — final wording in the overhaul below.
- **Wrong — long subtitles:** the text after the status/flow in the row subtitle is too long, e.g.
  "Connesso · attualmente accoppiata a questo Pod", "Ingresso · attualmente accoppiata a questo Pod"
  (`Pairing_CurrentlyPaired`), "attualmente non collegata" (`Pairing_NotPluggedIn`), and others.
- **To do — overhaul pass:** list every status word and pairing-list subtitle fragment (Pod statuses, card
  statuses, pairing hints, both languages) and propose shorter, non-technical wording for the user to choose, like
  G2. Fold in J11 (name-only "paired elsewhere" pill). Also found: `Pairing_StealWarning` / `CardDetail_StealWarning`
  still say "dissociata/dissociato" — missed by G2's accoppia rename; fix to "disaccoppiata/disaccoppiato" here.
  Key meanings change → same string contract bump as G2 if done before contract 2 is published. Not changed yet.

### ~~J13. Dashboard Pod card: the circular widget does not navigate~~ — done 2026-09-30: the positioned `.device-screen` sat above `.card-link` and took the click; it now lets clicks through (`pointer-events: none` inside a clickable card), and an unpaired Pod's preview is wrapped in a mouse-only pairing link lifted above the card. Verified with real CDP clicks against Virtual Pods: unpaired → `/pods/<serial>/pairing`, paired → `/pods/<serial>`. Follow-up by the user the same day: "+" means "pair" only where it is that shortcut, so `DevicePreview` shows it only with `PairShortcut` (the Dashboard); elsewhere an unpaired Pod shows `IconName.Unpaired` (Fluent's link-off, whose slash matches the set's other "off" glyphs).
- **Wrong:** on the Dashboard, clicking the circular widget in a Pod card plays the card's press animation but
  navigates nowhere, unlike the rest of the card.
- **Decided:** the widget behaves like the card around it — it opens that Pod's page. The one exception is an
  unpaired Pod, whose widget shows the "+" symbol: there it opens the pairing page, like the button below it.

---

## I. Parked for later (recorded so they are not lost)

- **Pod screen naming** — show the Pod's own name on its main screen and the card's alias in the Pod's future
  settings panel. Needs Pod + Service + Nexus; for now only Nexus's text is corrected (B7).
- ~~**Nexus log file**~~ — done 2026-09-23 (`src/Auris.Nexus/CLAUDE.md` §10). Logging settings are now **mirrored**
  between Service and Nexus (one row in the UI, one value per component, Service authoritative — root §5.2); users see
  log detail and retention, file size and Event Log detail are developer settings shown under Logging with the DEV
  chip. Service's logs also no longer stop at the size limit, and crashes/Serilog failures are recorded in both.
- **Rule for D3/D4 (user, 2026-09-23):** developer settings may live in **any** category, and a Developer category
  also exists for developer-specific ones — the two coexist. A developer setting that belongs to a user topic stays in
  that topic's category, flagged `IsDeveloperTool` and shown with the DEV chip (log file size under Logging); one with
  no user topic goes to Developer (the pipe connection timings). D3 applies this per setting rather than moving every
  developer value to Developer wholesale; D4's scope sub-headings apply inside the Developer category.
