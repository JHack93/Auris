# Auris.WindowSpike — throwaway

Spike for the Nexus refinement backlog's E1 (backlog since deleted; last version: `git show ff0bdc1:docs/clipboard/nexus-refinement-backlog.md`) (real multi-window Blazor for the trace terminal) and C5 (splash strategies), plus whether WebView2's own settings are reachable (C2–C4). **Not part of the solution, never shipped.**

**Decision taken 2026-09-24**: Nexus moved from Photino.Blazor to WPF (`src/Auris.Nexus/CLAUDE.md` §2). The results are in `docs/clipboard/nexus-window-spike-results.md`. Nothing here is needed any more, and the project can be deleted whenever convenient.

- `Shared/` — Razor class library: a process-wide `SharedTicker` and the `Panel` component every window shows. If two windows show the same live counter, they share state.
- `PhotinoHost/` — the old host. `--probe` prints the reachable API surface; no switch runs the multi-window test; `--splash` runs the splash strategies.
- `WpfHost/` — WPF + Microsoft BlazorWebView, the host Nexus now uses.

Versions are pinned here, not in `Directory.Packages.props`, so the spike adds nothing to the product's package set.
