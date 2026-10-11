// Core 1: the render/interaction core (docs/pod/03-multicore.md §3.2). It runs LVGL, touch, the main
// screen and the settings panel, beats for the shared watchdog, and replays host injections as real
// brackets.
#pragma once

// Entry point for multicore_launch_core1 — never returns.
void core1_main_entry(void);
