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

// Closes the panel and any page at once, with no slide, and commits what was changed in it as a
// close does. For a Bulk transfer, which holds the settings off while it runs (ui/main_screen.c). A
// no-op when the panel is already closed.
void settings_panel_dismiss(void);

#ifdef POD_DEV_TOOLS
// Driven by the render benchmark (ui/render_bench.h), whose scripted finger uses the panel through
// the same touch path a real one does; these only put it in a known place and say where things are.
// Nothing here commits settings or emits anything, and the panel commits nothing while a run lasts.

// Every page closed and the panel hidden, at once: where each scenario starts and ends.
void settings_panel_bench_reset(void);

// Whether the panel and every page are closed — a scenario ends here when its script worked.
bool settings_panel_bench_closed(void);

// What a script can tap or drag. Panel buttons only while the panel shows them, hub buttons while
// the hub is the open page, language entries and sliders while their page is open.
typedef enum
{
    SETTINGS_BENCH_DISPLAY = 0,
    SETTINGS_BENCH_ROTATE,
    SETTINGS_BENCH_LANGUAGE,
    SETTINGS_BENCH_INFO,
    SETTINGS_BENCH_DEV,
    SETTINGS_BENCH_HUB_LINK,
    SETTINGS_BENCH_HUB_INPUT,
    SETTINGS_BENCH_HUB_DRAW,
    SETTINGS_BENCH_HUB_SYSTEM,
    SETTINGS_BENCH_HUB_RECORD,
    SETTINGS_BENCH_HUB_FREEZE,
    SETTINGS_BENCH_LANGUAGE_CURRENT,
    SETTINGS_BENCH_LANGUAGE_OTHER,
    SETTINGS_BENCH_SLIDER_BRIGHTNESS,
    SETTINGS_BENCH_SLIDER_DIM,
    SETTINGS_BENCH_SLIDER_TIMEOUT,
} settings_bench_target_t;

// Where `target` is on screen; for a slider, the point `pct` (0..100) along its track. False when it
// is not on screen now.
bool settings_panel_bench_point(settings_bench_target_t target, uint8_t pct, lv_point_t *out);

// The open page's vertical scroll, if it scrolls: how far it has moved, and how far it can.
bool settings_panel_bench_page_scroll(lv_coord_t *offset, lv_coord_t *max);

// The summary, opened over the main screen once a run ends. Its pages are a carousel; leaving it is
// its Close button, which returns to the Dev Tools hub over the open panel.
void settings_panel_bench_show_results(void);
#endif
