// The settings panel's building blocks, shared with the pages built outside settings_panel.c — the
// developer tools (ui/dev_tools.c). Not an API: the panel owns the page these act on, and only its
// own page builders call them, while that page is being built or is open.
//
// Core 1 only.
#pragma once

#include <stdint.h>

#include "lvgl.h"

// Page content is laid out inside this width. At the vertical extent a page uses (about ±130 px),
// the chord is ~386 px, so 280 leaves a margin either side.
#define SETTINGS_PAGE_W 280

// An object with no style at all, not scrollable.
lv_obj_t *settings_bare_obj(lv_obj_t *parent);

// A centred label in `font` and `color`.
lv_obj_t *settings_text_label(lv_obj_t *parent, const lv_font_t *font, lv_color_t color);

// The open page's disc, which a page builder fills.
lv_obj_t *settings_page_disc(void);

// A flex column centred on the open page, `gap` px between its children. Taps on its children bubble
// to the page, which recognises them by distance and hands them to the page's owner.
lv_obj_t *settings_page_column(lv_coord_t gap);

// Makes the open page scroll `obj` vertically: at offset 0 it sits at `base_y`, and a drag moves it up
// by as much as `max`.
void settings_page_scroll_set(lv_obj_t *obj, lv_coord_t base_y, lv_coord_t max);

// A settings_page_column taller than the screen scrolls; one that fits stays centred.
void settings_page_scroll_if_tall(lv_obj_t *col);
