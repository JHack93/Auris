// Core 1: the render/interaction core (docs/pod/03-multicore.md §3.2). Today it runs the debug screen, beats
// for the shared watchdog, and replays host injections as real brackets; the touch + LVGL UI it is
// being kept clear for is not written yet. The self-driving interaction simulator that occupied it
// through the bring-up and duplex campaigns was removed once that campaign closed — see the top of
// core1_main.c for what was kept, what went, and the one hard-won property the UI must reproduce.
#pragma once

// Entry point for multicore_launch_core1 — never returns.
void core1_main_entry(void);
