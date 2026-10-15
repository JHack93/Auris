// The developer tools' pages (dev builds only, docs/pod/04-display-rendering.md §4.9): what the Dev
// Tools hub opens — Link, Input, Draw, System, and the render benchmark's pages — and the recording
// controls the hub carries for all of them.
//
// The hub itself, and the navigation between it and these pages, are the settings panel's
// (ui/settings_panel.c): each page here is built into the panel's open page and lives exactly as long
// as it does.
//
// Core 1 only.
#pragma once

#include <stdbool.h>
#include <stdint.h>

typedef enum
{
    DEV_PAGE_LINK = 0,
    DEV_PAGE_INPUT,
    DEV_PAGE_DRAW,
    DEV_PAGE_SYSTEM,
    DEV_PAGE_GESTURES, // GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8)
} dev_page_t;

// Builds `page` into the open page, with its own refresh timer.
void dev_tools_build(dev_page_t page);

// A tap on something on a page built above, with the user data the tapped object carries.
void dev_tools_tap(uintptr_t data);

// The hub's controls. Recording is Core 0's and the Pod's, not a page's: it carries on, or stays
// stopped, whichever page is open. Freeze holds what every page shows at one moment, recording
// carrying on underneath; Live lets the pages follow it again. Reset zeroes every figure every page
// shows, which a frozen page shows once it is live again.
bool dev_tools_recording(void);
void dev_tools_toggle_recording(void);
bool dev_tools_frozen(void);
void dev_tools_toggle_freeze(void);
void dev_tools_reset(void);

// The render benchmark's pages (ui/render_bench.h): the one that starts a run, and its summary, a
// carousel whose end pages hold its Close button. A tap on that button carries
// DEV_TOOLS_BENCH_CLOSE as its user data; the panel, which owns the page, acts on it.
#define DEV_TOOLS_BENCH_CLOSE 1u

void dev_tools_build_bench_confirm(void);
void dev_tools_build_bench_result(void);
