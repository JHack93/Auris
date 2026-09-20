// LVGL's binding to this board: display driver, draw buffers, tick source.
//
// Every lv_* call that is about the DISPLAY rather than about a widget lives in lv_port.c and
// nowhere else. That is deliberate: CLAUDE.md §4.4 picks v8 for v1 while acknowledging v8 is
// end-of-life upstream, so a v9 port is deferred cost rather than avoided cost. Keeping the
// driver-facing surface in one file means that port touches this file and the widgets, never
// display/co5300.* or display/qspi_pio.* beneath it.
//
// Core 1 only. LVGL is not thread-safe and every lv_* call must happen on the core that owns it
// (§3.2) — including the ones in here.
#pragma once

// Brings the panel up and registers it with LVGL. `beat` is pulsed through the ~440 ms of panel
// reset and sleep-out, for §3.4's reason: the shared watchdog cannot tell a core asleep in a long
// routine from a wedged one. May be NULL.
//
// Reads the persisted brightness (pod_settings.h), which is why pod_settings_init() must have run
// first — that header already states brightness has to be known before the display comes up.
void lv_port_init(void (*beat)(void));

// One LVGL service pass. Rasterizes and flushes only if something was invalidated (§4.2), so a
// steady screen costs a walk of an empty list. Returns once the panel bus is idle again.
void lv_port_tick(void);
