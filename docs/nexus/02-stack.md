# 2. Stack

- **.NET 10, Blazor Hybrid hosted by WPF** — Microsoft's `BlazorWebView` (`Microsoft.AspNetCore.Components.WebView.Wpf`) inside WPF windows. Blazor Hybrid rather than plain HTML/JS so Nexus binds directly to `Auris.Contracts` DTOs as C# objects (no JSON↔JS translation per pipe event) and reuses the Razor component model.
- **Target `net10.0-windows10.0.19041.0`** — required: in .NET 10 the WPF BlazorWebView renders through `WebView2CompositionControl`, which needs the Windows SDK projection (a plain `net10.0-windows` build crashes at first render with a missing `Microsoft.Windows.SDK.NET`). It is also what makes window-level transparency work with WebView2 (no child HWND). Costs: Windows 10 2004 minimum, the **Windows Desktop Runtime** ([setup §6](../setup/06-prerequisites.md)), publish ~30 MB (was ~6 MB).
- **`Main` is synchronous — never make it `async`.** For an async `Main` the compiler emits its own entry point without `[STAThread]`, the process runs MTA, and WebView2 silently never creates its environment: a blank window, no error anywhere (2026-09-22; first misdiagnosed as a Photino/WebView2 version bug). The tell: no `msedgewebview2.exe` has `Auris.Nexus.exe` as parent. The headless path blocks once on its async body — [root §10.1](../../CLAUDE.md)'s one sanctioned shape.
- References `Auris.Contracts` directly for every DTO/envelope on the pipe ([§4](04-communication.md)) — no re-implementation of a shape Service defines.
- **`Microsoft.AspNetCore.Components.WebView` is referenced directly**, beside the WPF package that already brings it: `WebView.Wpf` (up to 10.0.130, the newest on 2026-12-26) asks for 10.0.0, whose chain ends in a vulnerable `Microsoft.Extensions.Validation` ([GHSA-rqwp-67g9-2w53](https://github.com/advisories/GHSA-rqwp-67g9-2w53)); the direct reference lifts the whole Blazor stack to a serviced version. Move it up with ASP.NET Core servicing; drop it once the WPF package asks for a fixed version itself.
- No component library; the visual language ([§8](08-theming.md)) is hand-rolled.

## Why WPF and not Photino (host changed 2026-09-24)

Photino.Blazor exposes only what works on Windows, macOS and Linux alike; Auris is Windows-only, so that reason never applied while its ceiling kept being hit. A spike (`tools/debug/Auris.WindowSpike/`, deleted 2026-10-08; last version in commit `4383396`) compared both, every result observed:

| Question | Photino.Blazor | WPF + BlazorWebView |
|---|---|---|
| Second Blazor window, shared live state | Works, but undocumented (one `MainWindow`; a second instance working is luck) | Officially supported: every window's `BlazorWebView` uses the one service provider |
| WebView2 settings (dev tools, accelerator keys, zoom, status bar, context menu) | **Not reachable** — no managed `CoreWebView2`; its devtools switch did not even take effect | All reachable via `BlazorWebViewInitialized` → `CoreWebView2.Settings` |
| Transparency | Fixed at window creation; the `Transparent` getter crashes the native DLL | `AllowsTransparency` window + transparent WebView2 background works cleanly |
| Frameless chrome | Hand-built drag bridge, no native snap | `WindowChrome` keeps Windows 11 corners, shadow, resize and snap ([§3.5](03-lifecycle.md)) |

Fallback kept in mind for the undocked trace terminal, never needed: the same view as a slave process (`Auris.Nexus.exe --trace-viewer`) over a private channel.
