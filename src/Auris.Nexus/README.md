# Auris Nexus

Companion app: the configuration and monitoring GUI for the Auris ecosystem ([root §3](../../CLAUDE.md)).

Full architecture, screens, visual language and open items: the chapters in [`docs/nexus/`](../../docs/nexus/), indexed by **[`CLAUDE.md`](CLAUDE.md)**. This file is intentionally a short orientation, not a second source of truth.

## Status

Implemented and running against a live Auris Service. It is a Blazor Hybrid app hosted by **WPF** (Microsoft's `BlazorWebView` inside WPF windows), which replaced Photino.Blazor on 2026-09-24 ([nexus §2](../../docs/nexus/02-stack.md)). It targets `net10.0-windows10.0.19041.0`, so it needs Windows 10 2004 or later and the .NET Windows Desktop Runtime, which Auris Setup installs.

Every screen in [nexus §5](../../docs/nexus/05-screens.md) exists: Dashboard, Pods, Pod detail (General/Pairing/Firmware, plus Debug in developer builds), Sound Cards, Sound Card detail (General/Pairing), Settings and Info, plus notifications. The startup splash is a window of its own. In developer builds the trace terminal can be docked at the bottom or right of the main window, or undocked into a real window of its own, with its layout remembered. Both themes, the UI size setting, language packs, mirrored logging settings, restart-required settings handling, Pod firmware, app and package updates, Auris Pod Creator and a Serilog file log are in. All three build configurations compile with zero warnings.

What exists, at a glance:

| Area | Where | Chapter |
|---|---|---|
| Pipe client: typed commands and events, reconnect + rehydrate | `Client/` | [§4](../../docs/nexus/04-communication.md) |
| Dev-Release surface: injection, Pod tunables, trace subscription | `Client/NexusClient.cs` (`#if AURIS_DEV_TOOLS`) | [§7.2](../../docs/nexus/07-release-variants.md), [§7.3](../../docs/nexus/07-release-variants.md) |
| In-memory state mirror, updated only by pushed events | `State/` | [§4](../../docs/nexus/04-communication.md) |
| Startup sequence and single-instance guard | `Startup/` | [§3.2](../../docs/nexus/03-lifecycle.md), [§3.3](../../docs/nexus/03-lifecycle.md) |
| Local settings and remembered window state | `Settings/`, `State/UiStateStore.cs` | [§10](../../docs/nexus/10-settings-logs.md) |
| WPF hosting: main window, splash, frame, WebView2 policy, trace window | `Hosting/` | [§3.5](../../docs/nexus/03-lifecycle.md), [§7.3](../../docs/nexus/07-release-variants.md) |
| Pages and components (three files each, no inline styles) | `Pages/`, `Components/` | [§5](../../docs/nexus/05-screens.md), [§8.10](../../docs/nexus/08-theming.md) |
| Pairing, one implementation called from both directions | `Pairing/` | [§6](../../docs/nexus/06-pairing-ux.md) |
| Trace terminal | `Dev/`, `Trace/` | [§7.3](../../docs/nexus/07-release-variants.md) |
| Pod firmware, app and package updates, Auris Pod Creator | `Firmware/`, `Updates/` | [§11](../../docs/nexus/11-updates.md) |
| Theme tokens and shared CSS, theme and UI size | `wwwroot/css/tokens.css`, `app.css`, `Theming/` | [§8](../../docs/nexus/08-theming.md) |
| Keyed UI strings, English fallback, data language packs | `Resources/`, `Packages/Languages/` | [§9](../../docs/nexus/09-localization.md) |

## Release variants

Same three configurations as Service: `Debug`, `Dev-Release` and `Release`. `AURIS_DEV_TOOLS` is defined in the first two. A developer-only page, tab or setting is compiled out of `Release`, not hidden at runtime. Browser behaviour in the WebView (DevTools, F5, zoom, context menu) is also a build decision: on only in developer builds.

## Language packs

English is built in. Every other language is a data pack in `Packages/Languages/<culture>/` (`pack.json` + `strings.json`) that versions on its own. Auris Setup installs the chosen ones, and `tools/release/publish-packages.ps1` publishes them. See [nexus §9](../../docs/nexus/09-localization.md).

## Running the app with simulated hardware

No Pod and no installed Service are needed. Start a Development-environment Service with simulated Pods:

```
$env:DOTNET_ENVIRONMENT="Development"; $env:Auris__Simulation__Enabled="true"; $env:Auris__Simulation__Pods__0__Serial="AUR-9F21C4"; dotnet run --project src/Auris.Service -c Dev-Release
```

Then run Nexus:

```
dotnet run --project src/Auris.Nexus
```

A **Debug** build of Nexus connects to the development pipe `Auris.Service.Dev` and skips the service check by default. It also uses its own single-instance handles and local folder, so it runs beside an installed Nexus and Service ([nexus §3.6](../../docs/nexus/03-lifecycle.md)). Other builds need to be pointed at a development Service:

```
dotnet run --project src/Auris.Nexus -c Dev-Release -- --pipe Auris.Service.Dev --no-service-check
```

- `--pipe <name>`: a Development-environment Service listens on `Auris.Service.Dev`, not `Auris.Service`.
- `--no-service-check`: such a Service is live but unknown to the Service Control Manager, so the startup sequence's "is `AurisService` running?" step has nothing to query. Never use it for a real launch: there, a missing service is exactly what that step exists to report.

`appsettings.Development.json` (in Service) defines three simulated audio endpoints; the Pods come from the environment overrides above so the checked-in file stays empty. Add `$env:Auris__Simulation__Pods__1__ProtocolVersion="999"` (with a second serial) for an incompatible Pod.

The simulated Pods only answer the handshake, so real change brackets need a Pod that sends them: a Virtual Pod over the debug bridge (`tools/debug/Auris.VirtualPod`, `Debug` Service build only), which runs the Pod firmware's own logic and is driven by touch commands ([service §9.3](../../docs/service/09-debug-bridge.md)).

## Running the back end without a UI

```
dotnet run --project src/Auris.Nexus -- --headless
```

This runs the real startup sequence against a real Auris Service, prints the hydrated state, then streams pushed events until Ctrl+C. It is useful to tell a back-end problem from a UI one, and it takes the same `--pipe` and `--no-service-check` switches.

## Inspecting the running UI

A developer build (`Debug` or `Dev-Release`) accepts `--devtools-port <n>`, which exposes the WebView over the Chrome DevTools Protocol (`http://127.0.0.1:<n>/json`) for DOM, console and screenshots from outside the app. F12 opens the ordinary DevTools in the same builds and does nothing in a normal `Release` ([nexus §3.5](../../docs/nexus/03-lifecycle.md)).

## If the window is ever blank

The window once opened and never painted, because `Main` was `async` and silently lost `[STAThread]`; WebView2 needs an STA UI thread and reports no error otherwise. **Never make `Main` async in this project.** The check is that an `msedgewebview2.exe` exists whose parent process is `Auris.Nexus.exe`. If none does, WebView2 never started, and the thread's apartment state is the first suspect. Full record: [nexus §2](../../docs/nexus/02-stack.md).
