// Core 1: stands in for touch + LVGL (both deferred — see the session that scoped this build).
// Periodically fabricates the same semantic events real touch would produce (Pod CLAUDE.md
// §5.2/§5.3: ChangeStart -> delta(s) -> ChangeEnd) and pushes them onto the Core1->Core0 intent
// ring, so the full protocol path is exercised without any widget code existing yet.
#pragma once

// Entry point for multicore_launch_core1 — never returns.
void interaction_sim_core1_entry(void);
