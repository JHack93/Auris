# Nexus window spike — results (2026-09-24)

Spike: `tools/debug/Auris.WindowSpike/` (throwaway). Answers backlog E1 (multi-window), C5 (splash), and whether WebView2's
own settings are reachable (C2–C4). Every result below was observed, not assumed; how is noted per row.

## Photino (current host)

| Question | Result | Evidence |
|---|---|---|
| Second Blazor window, same process | **Works.** A second `PhotinoBlazorApp` built and `Run()` beside the first: `Run()` returns at once for the second window (only the first runs the message loop). | log |
| Shared live state, no duplication | **Yes** — the same `SharedTicker` instance registered in both containers; every tick rendered in both windows. Only the window + its renderer are created again. | log: paired RenderBatch per tick |
| Undock/re-dock ×5, main closes first | **Stable.** 5 open/close cycles, A kept rendering after each; closing A with B open ended the process cleanly (B with it). | `--stress` log |
| Caveat | Undocumented behaviour: Photino.Blazor exposes one `MainWindow`, and nothing promises a second instance keeps working in later versions. | — |
| WebView2 settings from .NET | **Not reachable.** No managed `CoreWebView2` anywhere in Photino.NET/Photino.Blazor; native exports only dev tools, context menu, zoom level, transparency. **No** switch for browser accelerator keys, zoom gestures or the status bar. | `--probe` |
| `Transparent` getter | **Crashes** the native DLL (access violation) on Windows. | `--splash-switch` |
| Splash 1: transparent → opaque at runtime | **Impossible**: Photino throws "Transparent can only be set on Windows before the native window is instantiated". | exception |
| Transparent window at all | **Works** — the page paints a rounded card, the rest is see-through; stays so when grown to main size (a main window drawing its own rounded background is possible, but loses the system shadow/border). | screenshots |
| Splash 3: `DWMWA_WINDOW_CORNER_PREFERENCE = ROUND` | **Works** on a chromeless non-resizable window (`S_OK`): real Windows 11 corners and border vs square without. | screenshot |

## WPF + Microsoft BlazorWebView (candidate)

| Question | Result | Evidence |
|---|---|---|
| Second Blazor window | **Works, officially supported** — every window's `BlazorWebView` uses the one app service provider. | log |
| Shared live state | **Yes** — one `SharedTicker` in one container; both windows showed the same value live; closing B left A running. | screenshot + log |
| WebView2 settings | **All reachable** via `BlazorWebViewInitialized` → `CoreWebView2.Settings`: dev tools, context menu, accelerator keys, zoom control, status bar — set and read back `False`. F12 sent to the window opened **no** DevTools. | log + F12 check |
| Frameless chrome | `WindowChrome` (no caption, standard styles kept): Windows 11 rounded corners and shadow, **no see-through strip** seen in a zoomed capture of the top edge. **User to confirm by eye.** Native resize/snap expected (standard styles) — not yet exercised by hand. | screenshot |
| Splash 2: separate transparent window | **Works cleanly** — `AllowsTransparency` window + transparent WebView2 background: only the rounded card is painted. Possible because .NET 10's BlazorWebView renders through `WebView2CompositionControl` (no child HWND). | screenshot |
| Splash 1: runtime switch | Switching WebView2's background to opaque at runtime **works** (ends as a normal rounded window); the *starting* state on a non-layered window shows white corners behind the card — strategy 2 is the clean one. | screenshots |
| Requirement found | BlazorWebView .NET 10 needs the Windows SDK projection: TFM `net10.0-windows10.0.19041.0` (a plain `net10.0-windows` crashes at first render with a missing `Microsoft.Windows.SDK.NET`). | exception |

## Undocking design (decided with the user)

The undocked terminal is a **second window inside the Nexus process** — a remote screen for Nexus. Nexus keeps the trace
subscription and the whole history; the window is only a view over the same service instances (no second connection,
no copied logic). Re-docking closes the window; the history never left Nexus. Fallback if in-process ever proves
unstable: the same view as a slave process of Nexus (`Auris.Nexus.exe --trace-viewer`) fed over a private channel.

## Not settled by the spike

- Photino's see-through strip was not re-captured (the resizable test window did not appear in the capture); it is
  already known from the real Nexus window.
- Resize/snap/maximise of the WPF chrome by hand; mixed-DPI drag.
- Porting cost is an estimate, not measured: Razor pages move unchanged; `Program.cs`, `NexusWindow`, the titlebar
  drag bridge and `nexus.js`'s window calls are host-specific and would be rewritten.
