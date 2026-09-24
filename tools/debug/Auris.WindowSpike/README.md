# Auris.WindowSpike — throwaway

Spike for `docs/clipboard/nexus-refinement-backlog.md` E1 (real multi-window Blazor for the trace terminal) and C5
(splash strategies), plus whether WebView2's own settings are reachable (C2–C4). **Not part of the solution, never
shipped.** Delete once the decision is taken and written up.

- `Shared/` — Razor class library: a process-wide `SharedTicker` and the `Panel` component every window shows. If two
  windows show the same live counter, they share state.
- `PhotinoHost/` — the current host. `--probe` prints the reachable API surface; no switch runs the multi-window test;
  `--splash` runs the splash strategies.
- `WpfHost/` — WPF + Microsoft BlazorWebView, the candidate replacement host.

Versions are pinned here, not in `Directory.Packages.props`, so the spike adds nothing to the product's package set.
