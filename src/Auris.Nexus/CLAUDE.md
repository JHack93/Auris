# Auris Nexus — Index

The configuration/monitoring GUI: a Blazor Hybrid desktop app (WPF host, .NET 10) that is a **pure client of Auris Service's single named pipe**. It has no logic of its own beyond presentation and client-side orchestration of existing pipe commands, and never touches Core Audio, USB or `state.json` — not even to read ([root §4.2/§5.1](../../CLAUDE.md)). This index owns nothing by itself; chapters live in `docs/nexus/`, one per section number (numbers are stable citation IDs; §1 Purpose and Scope is this paragraph).

Bound by the root rules and contracts in [`/CLAUDE.md`](../../CLAUDE.md). Wire contracts it consumes: [service §5](../../docs/service/05-command-surface.md) (framing) and [§15.4](../../docs/service/15-implementation.md) (command catalog).

## Rules that always apply here

- **Never make `Main` async** — the compiler drops `[STAThread]`, WebView2 silently never starts, the window stays blank ([§2](../../docs/nexus/02-stack.md)).
- **Component rules** ([§8.10](../../docs/nexus/08-theming.md), enforced by `MarkupRulesTests`): `.razor` markup only, logic in `.razor.cs`, component-specific styles in `.razor.css`; no `@code`, no inline `style=` and no size of any kind in markup, no `<style>`; **one-decimal `rem` for every size (10px root), `px` only for ≤2.5px hairlines**; font sizes, spacing and icon sizes from their `tokens.css` scales, icons sized by class; colours only from `tokens.css`; icons only through `Icon`; `ErrorBoundary` (`SafeRegion`) around every independently failing region; no singleton caches a JS-runtime-bound object.
- **Every UI string is a resource key**; a new key needs its Italian text too (drafted, then reviewed by the user); renaming/removing a key or changing its meaning bumps the string contract ([§9](../../docs/nexus/09-localization.md)).
- **UI copy describes only the screen at hand** — no architecture, no internals, no doc references; diagnostics only in Dev-Release UI with `--dev` styling. **Controls use the shortest verb, icon-only where possible** with the word as tooltip ([§9](../../docs/nexus/09-localization.md)).
- **No polling.** State comes from pipe pushes; after a reconnect, re-read everything and replace the mirror ([§4](../../docs/nexus/04-communication.md)). The only timers are the sanctioned UI-hover and GitHub device-flow exceptions.
- **Developer-only UI is compiled out** with `#if AURIS_DEV_TOOLS`, never runtime-hidden ([§7.1](../../docs/nexus/07-release-variants.md)).
- **Verify UI changes by looking**: drive a Debug build against a Development Service (simulated/Virtual Pods), inspect over CDP (`--devtools-port`) and by screenshot — not by reading the CSS.
- **A shipped third-party package gets an Info-page licence row when added** ([§5.8](../../docs/nexus/05-screens.md)).

## Chapters

| § | File | Read when | Skip when |
|---|---|---|---|
| 2 | [Stack](../../docs/nexus/02-stack.md) | Target framework, why WPF over Photino, the async-`Main` trap | Screen or styling work |
| 3 | [Lifecycle](../../docs/nexus/03-lifecycle.md) | Startup sequence, single instance, starting the service, window chrome / WebView2 behaviour per build, running Debug beside an installed release | Pipe protocol details |
| 4 | [Communication](../../docs/nexus/04-communication.md) | `NexusClient`, command catalog in use, hydration, reconnection, disconnected banner | Pure UI work |
| 5 | [Screens](../../docs/nexus/05-screens.md) | Any page: Dashboard, Pods, Pod/Sound Card detail and their tabs, Settings renderer, Info, notifications | Theming tokens, pipe internals |
| 6 | [Pairing UX](../../docs/nexus/06-pairing-ux.md) | Pairing pickers, stealing a claimed card, the stale-input guard display | Anything not pairing |
| 7 | [Release variants](../../docs/nexus/07-release-variants.md) | Debug/Dev-Release/Release split, Debug tab, Developer settings, the trace terminal (docking, rendering rules) | Normal-release UI |
| 8 | [Theming](../../docs/nexus/08-theming.md) | CSS, tokens, palette, typography, icons, logo, device preview, motion, layout, **component/CSS rules** | Back-end work |
| 9 | [Localization & copy](../../docs/nexus/09-localization.md) | Strings, language packs, string contract, live language switching, wording rules | Non-text work |
| 10 | [Settings & logs](../../docs/nexus/10-settings-logs.md) | Local settings file, mirrored logging settings, restart-required flow, `ui-state.json`, Nexus's log | Service-owned settings ([service §3.8](../../docs/service/03-macro-architecture.md)) |
| 11 | [Updates](../../docs/nexus/11-updates.md) | Pod firmware download/flow, app and package updates, GitHub access, temp-file cleanup | Anything not update-related |
| 12 | [Design reference](../../docs/nexus/12-design-reference.md) | What the GUI was built from (a mockup canvas outside the repository; the running app is the reference now) | Implementation |
| 13 | [Open items](../../docs/nexus/13-open-items.md) | Starting Nexus work; picking what to verify next | — |

## Related elsewhere

- Settings shape, categories, scopes, mirrored and restart-required settings (shared with Service): [root §5.2](../../docs/root/05-interoperability.md).
- Service-side state model behind every status pill: [service §6](../../docs/service/06-entity-lifecycle.md).
- Firmware update, Service side: [service §23](../../docs/service/23-pod-firmware-update.md); Setup modes Nexus runs: [setup §11](../../docs/setup/11-implementation.md).
