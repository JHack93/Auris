# 5. Navigation and Screens

Top-level nav: **Dashboard**, **Pods**, **Sound Cards**, **Settings**, with **Info** pinned apart at the bottom — an icon-only rail, collapsed at rest, labels on hover ([§8.5](08-theming.md)). Sound Cards is its own top-level screen because audio endpoints are a distinct entity with their own lifecycle (`AudioStatus`, [service §6.3](../service/06-entity-lifecycle.md)) and management needs (rename, forget, initiate pairing). (§5.7 was never assigned.)

**Diagnostics commands are situational, not mandatory controls** (user, 2026-09-22): `health`/`describe-environment`/`re-enumerate`/`list-rejected` are tools a screen reaches for when its own state looks wrong. As applied: `re-enumerate` is a rescan control on Pods and Sound Cards and the one action on an empty Dashboard; `list-rejected` is a strip on Pods shown only when Service actually refused something; `health` feeds notifications ([§5.9](#59-notifications)); `describe-environment` feeds Info.

## 5.1 Dashboard

Landing screen. Shows only Pods with a *live* PodLink — every `PodStatus` except `Disconnected` ([service §6.2](../service/06-entity-lifecycle.md)); a Pod that is `updating` stays. One card per Pod: name, compact icon-only status indicator ([§8.5](08-theming.md)), and a read-only device preview ([§8.6](08-theming.md)) mirroring volume/mute — **sourced from `PairStateInfo` only** (`pair-status`/`pair-changed`), never `PodInfo`, which has no volume/mute. No volume/mute controls — quick mute/volume stays the Pod's/OS's job ([root §2](../../CLAUDE.md)).

Read-only means no volume/mute control, not "not interactive": the whole card is a real link to the Pod's General tab (focus + Enter works) with a hover/press affordance. "Pair a card" is a separate target to the Pairing tab, drawn above the link rather than nested in it, as is the status pill (whose tooltip must stay reachable). What the preview shows decides where a click on it leads (mouse-only): an unpaired Pod's "+" to Pairing, beside the keyboard-reachable button; a firmware update (update mode, updating, waiting for its loader), paired or not, to the Firmware tab; anything else to the card's own target, the General tab. Not offered on an incompatible Pod. The status tooltip is `PodInfo.StatusDetail` when present ([service §21](../service/21-pipe-surface-audit.md) — the reason behind `warning`/`incompatible`/`handshaking`), else the status word.

## 5.2 Pods

The full registry, including persisted-but-absent (`Disconnected`) Pods — where a Pod you will never plug in again gets forgotten (§5.3). Opening a Pod navigates to its detail page. Hosts the `re-enumerate` rescan control, the **Create Pod** button opening Auris Pod Creator ([§11](11-updates.md)) and the `list-rejected` refused-devices strip (devices that *aren't* showing up as Pods are this page's subject). The strip is read when the page opens and then replaced by each `rejected-changed` push ([service §21](../service/21-pipe-surface-audit.md)). Checked live on 2026-10-12 (installed 0.11.0-beta.1): a real Pod held by the Pod test bench while Service started showed as *in use*; once freed, a rescan attached it — and the strip kept it listed, since it was read only on opening, which is what the push fixes. The fix passed live the same day (Debug Nexus and a `dotnet run` Service, the installed Service holding the Pod): the strip showed it *in use*, and once the installed Service stopped and a rescan was sent over the raw pipe, it emptied with nothing done in Nexus. Service does not retry a refused device on its own (no polling), so the rescan control is the way back. Built without a mockup; the running screen is the reference ([§12](12-design-reference.md)).

## 5.3 Pod Detail

**Header (shared with Sound Card Detail, §5.6)**: title and status, sub-line, any note about the Pod (fault reason, suspended pair, the dev stale-input note), then the tabs form one column left of the device preview, with one divider under both. The column is at least the preview's height (`--device-frame-size`), so title and tabs sit at the same heights on both detail pages and a note never pushes the tabs down. The device preview is the Dashboard's component, worded rather than icon-only here ([§8.5](08-theming.md)).

**Build tag** (`Components/BuildTag.razor`, decided 2026-10-10): every firmware version on this page — the header's sub-line, General's Identity row, the Firmware tab's Installed and Available — carries a "Developer" chip when that version is the developer build, and nothing for the standard one (an unknown build counts as standard). Each tag describes the version beside it, so on a normal Nexus a developer Pod shows the tag on Installed and not on Available: the switch to standard firmware is visible in the rows. A build name, so the same word in every language.

**Tab strip** (`Components/TabStrip`, both detail pages): tabs that do not fit scroll sideways, with chevrons that carry their own edge fade and show only on a side with more to scroll to (`nexus.js` `aurisTabs`, kept current by scroll events and resize observation), scroll snapping that leaves a whole tab beside a chevron, and drag-to-scroll. The browser's `::scroll-button` was tried and dropped: in this WebView it stayed drawn with nothing to scroll, which DevTools' state reading did not reveal — only a screenshot did.

Tabs:
- **General**: a "Paired with <card>" box first (the card's flow icon, Connected/Disconnected, **View card**; unpaired: "Not paired" with a button to Pairing), then rename (`set-name`), identity, and **Forget** (`forget --serial S`) behind a confirmation — the Pod disappears from every list once it is also not connected, which Service's persistence trigger rule gives for free ([service §6.1](../service/06-entity-lifecycle.md)). A connected Pod stays listed, reset, until it is unplugged; still connected at the next Service start, it is saved again.
- **Pairing** ([§6](06-pairing-ux.md)). Every card row (not "No card") carries a small arrow to that card's Sound Card Detail — the reciprocal of its **View Pod**. The arrow only navigates and never selects; an unsaved selection is simply left behind (accepted).
- **Firmware** ([§11](11-updates.md)).
- **Debug** — **Dev-Release only**, absent (not hidden) from a normal build ([§7.2](07-release-variants.md)).

**Reconnect** sits beside the status pill: an icon-only button (`IconName.ReconnectPod`, word as tooltip) running `reconnect-pod` ([service §15.4](../service/15-implementation.md)), for the one case Service cannot see — the Pod shows "No service" while this page says connected. A last resort: the Pod normally asks for the same restart itself ([service §16.5](../service/16-pod-protocol.md)). Present whenever the Pod has a link (`PodInfo.Connected`), disabled while handshaking or a request is in flight, no confirmation. Square at the pill's height (the two share a grid cell height in `PodDetailPage.razor.css`, since a flex item's `aspect-ratio` does not widen it from a stretched height). Glyph: Fluent sync arrows at `icon-md` (even, like the pill's height, so it centres; [§8.10](08-theming.md)) turned 45°, chosen by the user by eye. Neutral, not accent: a recovery action should not outshout the status beside it.

## 5.4 Settings

A generic renderer only — no per-setting logic in the UI layer. `SettingsCategorySection` + `SettingRow` driven by `SettingInfo.Type`/constraint (choice→dropdown, ranged number→slider, string→text field, `select`→dropdown however few options), grouped by `SettingCategory` in declaration order ([root §5.2](../root/05-interoperability.md)), fed by `get-setting` (`Owner: Service`) merged with Nexus's local settings ([§10](10-settings-logs.md), `Owner: Nexus`). A normal release therefore shows General (Nexus's theme, language, update settings) and Logging; the Developer category exists only in developer builds ([§7.2](07-release-variants.md)). Individual setting content is added as genuine needs appear, not speculatively.

## 5.5 Sound Cards

The full audio-endpoint registry from `list-audio` — present and persisted-but-absent ([service §6.3](../service/06-entity-lifecycle.md)). One row per endpoint: name, flow (Input/Output) as icon and as the only subtitle, the status pill ([§9](09-localization.md) "Status words"), and when paired a link chip naming the owning Pod. Opening a row goes to Sound Card Detail. Rescan as on Pods.

## 5.6 Sound Card Detail

Routes `/cards/{id}` (General) and `/cards/{id}/pairing` (`Pages/CardTabs/`), same header as Pod Detail, no Firmware or Debug tab.

- **General**: the "Paired with <Pod>" box with **View Pod** (or "Not paired"), the rename field (`set-name --endpoint`), and the read-only identity snapshot (flow, Windows name halves, hardware instance ID, form factor — [service §17.1](../service/17-audio-endpoint-identity.md)).
- **Pairing**: the "Pair with a Pod" picker — the mirror of the Pod's card picker with roles reversed ([§6](06-pairing-ux.md)), an arrow to every Pod, calling the same shared pairing method. Only Pods that can drive a card are offered: an incompatible Pod is **hidden, not disabled**; a disconnected one stays (pairing while absent is valid); the card's current Pod is listed even if it has since become incompatible, with the reason as subtitle.

Round trip: Pod → Pairing tab → arrow → this page → View Pod → back.

## 5.8 Info

`Pages/InfoPage.razor`, `/info` — what an open-source desktop app is expected to have (Auris goes open source at v1.0.0). Every fact it states comes from `Hosting/ProductInfo.cs`, so the page and Copy info cannot disagree.

- **Versions**: when Nexus's and Service's version and build variant match (Service's from `describe-environment`), one Version row and one Build row; otherwise one row each, `version · build`, "Not connected" for Service. The protocol version follows while connected. **Copy info** puts those, the Windows and .NET versions and the UI language on the clipboard, in English, for a bug report; **Open logs** opens Nexus's log folder.
- **Updates** ([§11.2](11-updates.md)): one status line (checking, couldn't check, sign in, update available, or "Up to date · checked <time>"), **Check now** as an icon, and when available the new Auris version (with changelog link) or language updates, each with **Update**. A GitHub sign-in card appears when needed.
- **Links**, opened in the default browser (an ordinary external anchor): `CHANGELOG.md` at this version's section via the `#v<version>` anchor the release script requires ([setup §8](../setup/08-release-pipeline.md)) — an unreleased version has none, so the file opens at `[Unreleased]`; the Pod firmware changelog; the source; Issues. They work only for someone with access while the repo is private.
- **Third-party components**: what the PC software ships and under which licence, each text embedded from `Resources/Notices/` (`Resources/ThirdPartyNotices.cs`). Build- and test-only packages are not listed; **a package that ships gets a row when it is added**.
- **Legal**: "© 2026 Giuseppe Gasparro and contributors", then "Licensed under GPL-3.0-or-later" from `ProductInfo.License` ([root §6](../root/06-repository-structure.md) says why).

## 5.9 Notifications

For what affects the whole app rather than one page (`State/NotificationCenter.cs`).

- **Two kinds.** An **event** happened and is done. A **condition** is true until Service reports otherwise: it stays in the panel's Active list after its toast is dismissed, keeps its action, and **resolves by itself** into history ("Resolved at hh:mm", worded as good news) with a short toast. Producers re-assert what they see on every change; the store de-duplicates by key, so that raises no second toast.
- **Operations.** A notification about a process (an update, later anything long-running) carries that process as an `INotificationOperation` (`State/NotificationOperation.cs`), a live channel, never a copy: whoever draws the notification reads its progress and redraws on its `Changed`, so the process reports as often as it likes without the notification being raised again. While it runs, its progress (`Components/OperationProgressBar.razor`, the same drawing as the screen the process belongs to) takes the action's place; when it stops, the action is back. A new kind of notification plugs in its own operation without touching the store or the components.
- **Toasts**: bottom-right, stacked upward, newest at the bottom, at most three. An event's and a resolution's toast hide after 6 s (paused on hover); an active condition's stays until dismissed. None while the panel is open.
- **The bell**, in the titlebar before the dev badge: an unread count, and the filled bell while any condition is active, so a dismissed toast never hides a live problem. Bell and an active condition's border take the tone, not a fixed red: error red, warning amber, info blue; the bell shows the most severe active tone. The unread badge stays red.
- **The panel** overlays from the right — above the nav rail and a docked trace terminal, below a dialog. Active on top, "Earlier" below; Clear empties history only. Closes on the bell, Esc, or any click outside; its backdrop starts below the titlebar so the window can still be dragged. Opening it marks everything read and puts the toasts away.
- **Session only**, in memory, history capped at 100; on the next launch every active condition is rebuilt from Service. Text is stored as resource keys and arguments, so a live language change re-renders it.
- **Hosted by `TitleBar`**, which every main-window page draws (the detail pages use their own shell, which the main layout would have missed). The undocked trace window has no bell.

Producers today (each further one is its own agreed addition):
- **Discovery health** (`State/SourceHealthNotifier.cs`): one condition per Service discovery source not `running` ([service §21](../service/21-pipe-surface-audit.md)) — "Pods / Sound cards can't be discovered right now", source name and error as detail, **Restart discovery** running `re-enumerate` for that kind. Read from `health` in every hydration, kept current by `source-health-changed`. Verified 2026-10-01 by squatting a Development Service's debug-bridge pipe from PowerShell, then releasing it.
- **Firmware available** for a Pod, and **app / language updates** ([§11](11-updates.md)).
