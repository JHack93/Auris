# Auris Nexus

Companion app — configuration/monitoring GUI for the Auris ecosystem (root `CLAUDE.md` §3).

Full architecture, screens, visual language, and open items: **[`CLAUDE.md`](CLAUDE.md)** — this file is
intentionally just a pointer, not a second source of truth.

## Status

**Back end and front end both built. Blocked on rendering by the host, not by this code** — see
[Known blocker](#known-blocker-photinoblazor--webview2-153) below, which is where the next session starts.

Every screen in `CLAUDE.md` §5 exists, the visual language of §8 is implemented against the mockup canvas (§12),
and all three build configurations compile with zero warnings. What has *not* happened is seeing it run: the
Photino window opens and stays blank, for a reason that reproduces in a fifteen-line stock Photino.Blazor sample.

What exists:

| Area | Type | Doc |
|---|---|---|
| Pipe client: typed commands, typed events, reconnect + rehydrate | `Client/NexusClient.cs` | §4 |
| Dev-Release surface: injection, pod tunables, trace subscription | `Client/NexusClient.cs` (`#if AURIS_DEV_TOOLS`) | §7.2, §7.3 |
| Command-string builder/escaper matching Service's tokenizer | `Client/CommandLine.cs` | §4 |
| In-memory mirror, push-updated only | `State/NexusState.cs` | §4.1, §4.2 |
| Startup sequence (settings → service → connect → hydrate) | `Startup/StartupSequence.cs` | §3.3 |
| Session-scoped single-instance guard + activation signal | `Startup/SingleInstanceGuard.cs` | §3.2 |
| Local settings in Service's own `SettingInfo` shape, merged view | `Settings/` | §5.4, §10 |
| Release variants (`AURIS_DEV_TOOLS`, absent not refused) | `Directory.Build.targets`, `Auris.Nexus.csproj` | §7.1 |
| Colour tokens, and structural CSS that only ever consumes them | `wwwroot/css/tokens.css`, `wwwroot/css/app.css` | §8.1, §8.3 |
| Frameless titlebar, hover-expanding nav rail, app shell | `Components/` | §3.5, §8.5 |
| Splash, Dashboard, Pods, Pod detail (+tabs), Sound Cards, Sound Card detail, Settings | `Pages/` | §5 |
| One pairing implementation, called from both directions | `Pairing/PairingCoordinator.cs` | §6 |
| Generic settings renderer, driven only by `SettingInfo` | `Components/Settings/` | §5.4 |
| Trace terminal: bracket grouping, three dock states | `Dev/`, `Trace/` | §7.3 |
| Keyed UI strings, English fallback, satellite-per-language | `Resources/UiText.resx` | §9 |

## Known blocker: Photino.Blazor × WebView2 153

The window opens, the WebView2 child processes start, and nothing is ever painted. Diagnosed 2026-09-22:

- **Photino.Blazor serves the Blazor app by intercepting `http://localhost/`** — `PhotinoWebViewManager` declares
  `BlazorAppScheme = "http"` and `AppBaseUri = "http://localhost/"`, and registers a custom scheme handler for the
  standard `http` scheme.
- **The installed WebView2 runtime (153.0.4234.48) no longer routes that through the handler**, so the navigation
  goes to the network, finds nothing, and renders an empty page.
- **It is not this code.** A stock fifteen-line Photino.Blazor app with one `<h1>` renders identically blank, while
  a plain `Photino.NET` window with `LoadRawString` renders perfectly. The break is between Photino.Blazor and the
  runtime, and the raw Photino layer underneath is healthy.
- **It cannot be worked around from here.** Both fields are `static readonly`, so .NET refuses to patch the scheme
  by reflection (`FieldAccessException: Cannot set initonly static field`), and 4.0.13 is the newest release.

Routes worth trying next, roughly in order of cost: pin an older WebView2 Evergreen runtime on a test machine to
confirm the boundary; check whether Photino upstream has an unreleased fix or an issue already open; or, if the
answer is "Photino.Blazor cannot serve over `http` any more", host the app's static files on a real loopback
listener and point the window at it — which stays inside `CLAUDE.md` §2's reason for choosing Blazor Hybrid (C#
DTO binding, no JS interop layer) and changes only how bytes reach the WebView.

Everything else — pipe, state, startup, all three build configurations — is verified working; see below.

## Running the back end without a UI

```
dotnet run --project src/Auris.Nexus -- --headless
```

Runs the real startup sequence against a real Auris Service, prints the hydrated state, then streams pushed events
until Ctrl+C. Pair it with `tools/debug/Auris.VirtualPod` to exercise Pod-driven changes with no hardware attached.

Two switches exist for a Service started from `dotnet run` rather than installed:

- `--pipe <name>` — a Development-environment Service listens on `Auris.Service.Dev`, not `Auris.Service`.
- `--no-service-check` — such a Service is live but unknown to the Service Control Manager, so the startup
  sequence's "is `AurisService` running?" step has nothing to query. Never use it for a real launch: there, a
  missing service is exactly the failure that step exists to report.

This harness has already earned its place. Two defects survived a green unit-test suite and were found the first
time the back end met a real Service: reconnection gave up on the first attempt (a connect timeout looks like a
cancellation), and events arriving mid-hydration were overwritten by the snapshot they raced. Both now have
regression tests that fail against the old code.

It earned it a third time on 2026-09-22: with the window blank and unable to report anything, `--headless` against
a simulated-Pod Service is what confirmed the back end still connects, hydrates three Pods and three endpoints, and
streams events — isolating the blocker to the rendering host alone.

## Running the app with simulated hardware

No Pod and no installed Service required. Start a Development-environment Service with simulated Pods:

```
$env:DOTNET_ENVIRONMENT="Development"; $env:Auris__Simulation__Enabled="true"; $env:Auris__Simulation__Pods__0__Serial="AUR-9F21C4"; dotnet run --project src/Auris.Service -c Dev-Release
```

then point Nexus at it:

```
dotnet run --project src/Auris.Nexus -c Dev-Release -- --pipe Auris.Service.Dev
```

`appsettings.Development.json` already defines three simulated audio endpoints; the Pods come from the environment
overrides above so the checked-in file stays empty.
