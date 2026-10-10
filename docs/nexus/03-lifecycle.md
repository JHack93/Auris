# 3. Application Lifecycle

## 3.1 Launch Model — Launch-on-Demand, Never Tray-Resident

Nexus opens when the user opens it and closes when the user closes it. It is **deliberately not** a tray-resident background app: **Auris Service must manage Pods completely independently of any GUI**, keeping the always-on part minimal ([root §4.2](../../CLAUDE.md)). Consequence, accepted: Nexus is blind to changes while closed — the Pod's own display is the real-time view; Nexus is a check-in/configuration tool, not a live remote. Hence no "launch minimized" setting either.

## 3.2 Single-Instance Enforcement

A named `Mutex`, **session-scoped (`Local\`), not `Global\`**: a second launch in the same login session is redirected to the first, but another logged-in user (Fast User Switching, RDP) runs their own Nexus — consistent with Service's pipe ACL being scoped to the console session ([service §10.1](../service/10-security.md)). A second process signals the first through a named auto-reset `EventWaitHandle` (also `Local\`) to restore and foreground itself, then exits without opening a window (`Startup/SingleInstanceGuard.cs`). Nothing to do with Service's pipe.

## 3.3 Startup Sequence

A separate transparent splash window (`Hosting/SplashWindow.cs`, `Pages/Splash.razor`; only its rounded card is painted) drives startup; `Hosting/NexusShell.cs` opens the main window once startup succeeds and closes the splash behind it.

1. Single-instance guard (§3.2) — before anything touches the service or the pipe.
2. Query `AurisService` via `ServiceController`. If not `Running`, `Start()` (works unelevated, §3.4) and `WaitForStatus(Running, timeout)`. A timeout or exception surfaces an explicit "couldn't start Auris Service" state — never an indefinite hang. Runs off the UI thread.
3. Connect to the pipe (`PipeProtocol.DefaultPipeName`, `"Auris.Service"`), send `mode --output json` ([service §5](../service/05-command-surface.md)), then `status`. If `ServiceStatusInfo.Phase` is `Initializing` (Service still in its bootstrap pass, [service §7](../service/07-startup.md)), retry with backoff up to a bounded budget — the one place Nexus may retry, mirroring Service's own one-time-bootstrap carve-out ([root §5.5](../root/05-interoperability.md)).
4. Once `Ready`, hydrate `list-pods` / `list-audio`, **then `pair-status --serial S` for every paired Pod** — `pair-changed` only reports the *next* change, so without this the device preview ([§8.6](08-theming.md)) renders blank. Also reads `health` (best effort) and Service's settings catalog. Open the main window already populated.

## 3.4 Service Start Authorization

Nexus runs unelevated end to end — unrelated to the release-variant story ([§7](07-release-variants.md)). `AurisService` is Automatic-start, so step 2 is a recovery path; Auris Setup grants interactive users `SERVICE_START`/`SERVICE_STOP` on the service's SCM descriptor ([setup §5](../setup/05-install-steps.md) step 5), so `ServiceController.Start()` works without elevation. Verified 2026-09-30 on an installed 0.3.0-beta.1: Nexus restarted a stopped service at once.

## 3.5 Window Chrome

The native caption is replaced by a custom titlebar (`Components/TitleBar.razor`): a drag region plus circular icon-only minimize/maximize/close controls (`Hosting/MainWindow.cs`, `Hosting/NexusWindow.cs`).

- **The window keeps its standard styles** under a `WindowChrome` with no caption, so Windows 11 draws the rounded corners, border and shadow, resizes from every edge, snaps, and maximises into the work area. The drag region starts Windows' own move loop as a native caption press does (`WM_NCLBUTTONDOWN`/`HTCAPTION`: Snap, and a maximised window restoring under the pointer as it is dragged — WPF's `DragMove` does nothing unless the window is normal) — only while the left button is still down, since Blazor delivers the press a moment late — and a double-click maximises/restores. Both hang off `mousedown`'s click count (1 drags, 2 toggles), not `pointerdown` (its `detail` is always 0) or `dblclick`: WebView2 delivers a double-click's second press twice, so the count reaches 2 only when the first press's move loop reset it, and on a maximised window, where `DragMove` does nothing, `dblclick` never fired (fixed 2026-10-10, found with a recorder over CDP and a real mouse; synthetic CDP clicks do not show it). A maximised custom-chrome window overhangs the work area by its whole frame (8px a side at 100%), so while maximised the web view gets a margin of exactly that overhang — main and undocked trace window alike (`WindowFrame.Apply`), measured from the window against its monitor's work area (`Displays.MaximisedOverhang`) on every size change; a snapped window is in its normal state, needs none and gets none (checked at halves, thirds and quarters) — `StateChanged` comes before the new size. Not `Window.Padding`, which the default window template ignores, and not `WindowResizeBorderThickness`, which leaves the padded border out: until 2026-10-10 a maximised window lost 8px on every side, the titlebar sitting high and the nav rail tight to the left (checked over CDP: page size equals the work area).
- **Window sizes follow the UI size** ([§8.10](08-theming.md)): every size the host sets in code is at the default UI size and multiplied by its factor (`NexusWindow.Scaled`). The main window's default (1180×760) and minimum (900×600), and the undocked trace window's, scale; a minimum follows a live change (`NexusWindow.KeepMinimum`), growing a smaller window, and never exceeds the work area. A saved size counts as usable down to the Small minimum, so one left at Small reopens and grows at Large. The splash (440×300) cannot be resized, so it takes the size it opens with. Verified 2026-10-08: Large first start 1416×912, splash 528×360, an 820×545 window grown to 1080×720 at start and live.
- **The frame is Windows' own, with the theme's edge colour** (`Hosting/WindowFrame.cs`, shared by the main and the undocked trace window). The glass frame must stay non-zero: at `GlassFrameThickness = 0` Windows drops its frame and only clips the corners, stair-stepped and borderless. The 1px border takes `--window-edge` (darker than `--border` in light so a window reads against a light desktop) and repaints on a live theme change.
- **Browser behaviour is a build decision, set on WebView2 itself** (`Hosting/NexusWebView.cs`). A normal release turns off developer tools, the context menu, browser accelerator keys (F5/Ctrl+R, Ctrl+F, Ctrl+P, Alt+←/→), zoom (Ctrl+wheel, Ctrl+±/0, pinch), swipe navigation, the link status bar and the mouse back/forward buttons (a document-start script — they are not accelerator keys). A build with the developer surface (`AURIS_DEV_TOOLS`: Debug and Dev-Release) keeps all of them. Editing shortcuts in fields work everywhere. Verified 2026-09-24 by scripted keypresses in Release and Dev-Release.
- `--devtools-port N` (developer builds) goes through `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`; it is how Nexus UI work is inspected over CDP.

## 3.6 Debug Builds Beside an Installed Release

A Debug build takes its own name for every resource an installed Nexus also uses, so it can run while a release is installed (`Hosting/BuildIdentity.cs`):

- **Pipe**: `PipeProtocol.DevelopmentPipeName` (`Auris.Service.Dev`), where a `dotnet run` Service listens ([service §7](../service/07-startup.md) step 0). `--pipe <name>` overrides it in any build.
- **Single-instance handles**: `Local\Auris.Nexus.Debug.SingleInstance` / `…Debug.Activate`.
- **Local folder** ([§10](10-settings-logs.md)): `%LocalAppData%\Auris\Nexus.Debug`.
- **Service check** (§3.3 step 2): skipped by default — a `dotnet run` Service is not registered with the SCM. `--no-service-check` remains for other builds.

The split is on `DEBUG`, not `AURIS_DEV_TOOLS`: a Dev-Release is an installed product and keeps the shipped names. What no name separates is the physical Pod — WinUSB grants one handle, so a Development Service shows a Pod the installed Service holds as *in use by another program* on the Pods page's refused-devices strip; stop the installed Service to debug against real hardware, then rescan. `BuildIdentityTests` checks each configuration's side.
