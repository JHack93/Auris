// The settings panel: a disc that slides down over the main screen, following the finger, and its
// pages (docs/pod/04-display-rendering.md §4.11).
//
// It is pulled open from the main screen — the main screen owns the press and hands its downward
// drag here through the pull_* calls — and from then on it owns every touch until it has slid away
// again. Settings changed inside it apply immediately and reach flash once, when it closes
// (pod_settings.h's commit policy).
//
// Core 1 only.
#pragma once

#include <stdbool.h>

#include "lvgl.h"

// Creates the panel on LVGL's top layer, hidden. After main_screen_show().
void settings_panel_init(void);

// A downward drag on the main screen, as the total distance from where its press began. The first
// call's value is where the panel starts from, so it appears under the finger rather than jumping
// by the tap-versus-drag threshold. `press_t` is when the finger went down (lv_port_input_time() at
// the press), so a flick that is over within a frame or two still has a speed.
void settings_panel_pull_begin(lv_coord_t dy, uint32_t press_t);
void settings_panel_pull_move(lv_coord_t dy);
void settings_panel_pull_end(void);

// What the panel's bottom shows: the endpoint's name while everything works (`icon` NULL), and
// otherwise the small icon of whatever is wrong, in its status colour. Cheap to call repeatedly;
// it only redraws on a change.
void settings_panel_set_status(const char *icon, lv_color_t color, const char *alias);

#ifdef POD_DEV_TOOLS
// Driven by the render benchmark (ui/render_bench.h), which moves the panel and a page itself
// instead of through a finger. None of these commits settings or emits anything.
void settings_panel_bench_panel_at(lv_coord_t pos); // vertical offset, 0 fully open
void settings_panel_bench_panel_hide(void);
void settings_panel_bench_page_open(void);
void settings_panel_bench_page_at(lv_coord_t x); // horizontal offset, 0 fully shown
void settings_panel_bench_page_close(void);

// The summary page, opened over the main screen once a run ends. A side swipe closes it.
void settings_panel_bench_show_results(void);
#endif
