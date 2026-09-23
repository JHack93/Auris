# Auris Nexus

Companion app — configuration/monitoring GUI for the Auris ecosystem (root `CLAUDE.md` §3).

Full architecture, screens, visual language, and open items: **[`CLAUDE.md`](CLAUDE.md)** — this file is
intentionally just a pointer, not a second source of truth.

## Status

**Back end and front end both built, running, and through a first full UI debug pass** against a live Development
Service (`CLAUDE.md` §13 lists what it found and what it could not reach). See
[Resolved: the blank window](#resolved-the-blank-window) for what kept it from painting at first.

Every screen in `CLAUDE.md` §5 exists, the visual language of §8 is implemented against the mockup canvas (§12),
and all three build configurations compile with zero warnings.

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

## Resolved: the blank window

For its first sessions the window opened and never painted. That was first blamed on Photino.Blazor × WebView2 153
(the `http://localhost/` scheme interception), and that diagnosis was wrong. The real cause was in `Program.cs`:
`Main` was `async Task<int>`, and for an async Main the compiler generates the real entry point without carrying
`[STAThread]` over. The UI thread was therefore MTA, WebView2 never created its environment, and nothing reported
an error. `Main` is now synchronous. Photino.Blazor 4.0.13 on WebView2 153 works as shipped.

If the window ever goes blank again, first check that an `msedgewebview2.exe` exists whose **parent process is
`Auris.Nexus.exe`**. If none does, WebView2 never started, and the thread's apartment state is the first suspect.
(Other apps, such as Windows' `SearchHost.exe`, run their own WebView2 processes, which is what misled the first
diagnosis.) Full record: `CLAUDE.md` §13.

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

A **Debug** build needs neither: it connects to `Auris.Service.Dev` and skips the service check by default, and uses
its own single-instance handles and local folder, so it runs beside an installed Nexus and Service
(`CLAUDE.md` §3.6). The switches remain for pointing a Dev-Release build at a development Service.

This harness has already earned its place. Two defects survived a green unit-test suite and were found the first
time the back end met a real Service: reconnection gave up on the first attempt (a connect timeout looks like a
cancellation), and events arriving mid-hydration were overwritten by the snapshot they raced. Both now have
regression tests that fail against the old code.

It earned it a third time on 2026-09-22: with the window blank and unable to report anything, `--headless` against
a simulated-Pod Service is what confirmed the back end still connects, hydrates three Pods and three endpoints, and
streams events — isolating the blocker to the windowed path alone.

## Running the app with simulated hardware

No Pod and no installed Service required. Start a Development-environment Service with simulated Pods:

```
$env:DOTNET_ENVIRONMENT="Development"; $env:Auris__Simulation__Enabled="true"; $env:Auris__Simulation__Pods__0__Serial="AUR-9F21C4"; dotnet run --project src/Auris.Service -c Dev-Release
```

then point Nexus at it:

```
dotnet run --project src/Auris.Nexus -c Dev-Release -- --pipe Auris.Service.Dev --no-service-check
```

`--no-service-check` is required here for the same reason as headless: a `dotnet run` Service is unknown to the
Service Control Manager, and without the switch the splash stops at "Couldn't start Auris Service".

`appsettings.Development.json` already defines three simulated audio endpoints; the Pods come from the environment
overrides above so the checked-in file stays empty. Add
`$env:Auris__Simulation__Pods__1__ProtocolVersion="999"` (with a second serial) for an incompatible Pod.

Real change brackets need a Pod that sends them. The simulated Pods only answer the handshake; a Virtual Pod over
the debug bridge (`tools/debug/Auris.VirtualPod`, `Debug` Service build only) sends whatever is typed.

### Inspecting the running UI

A `Debug` build accepts `--devtools-port <n>`, which exposes the WebView over the Chrome DevTools Protocol
(`http://127.0.0.1:<n>/json`): DOM, console and full-resolution screenshots of the running app, from outside it. The
switch sets the WebView2 environment variable for extra browser arguments (it did not work under the previous host,
Photino, which passed its own). Developer builds only (Debug, Dev-Release); F12 inside the window opens the ordinary
DevTools in the same builds, and does nothing in a normal Release (`CLAUDE.md` §3.5).
