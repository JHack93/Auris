#include "ui/smoke_screen.h"

#include "lvgl.h"

#include "display/co5300.h"
#include "ui/auris_icons.h"

// Provisional colours. The real palette is two sets of semantic tokens (docs/pod/04-display-rendering.md §4.5) — AURIS_COLOR_* for
// the themed operational screen, AURIS_STATUS_* for the fixed fault colours — and neither exists
// yet. Literals here rather than inventing half of that scheme in a file due to be deleted.
#define SMOKE_ACCENT lv_color_hex(0xB03030) // desaturated red, the user's chosen accent
#define SMOKE_ON_SURFACE lv_color_hex(0xC8C8C8)
#define SMOKE_OK lv_color_hex(0x30B050)

// The arc's outer edge, inset far enough that anti-aliased pixels never land on the panel's own
// rim. docs/pod/04-display-rendering.md §4.5's chord-width warning is about text placed off-centre; an arc is the one shape that
// suits a round panel by construction, so it only needs the inset.
#define ARC_DIAMETER 440

void smoke_screen_show(void)
{
    lv_obj_t *screen = lv_scr_act();

    // True black, which on AMOLED is the sub-pixels switched off — so the ~21.5% of the bounding
    // square that falls outside the physical circle costs essentially no power (docs/pod/04-display-rendering.md §4.5).
    lv_obj_set_style_bg_color(screen, lv_color_black(), LV_PART_MAIN);
    lv_obj_set_style_bg_opa(screen, LV_OPA_COVER, LV_PART_MAIN);

    lv_obj_t *arc = lv_arc_create(screen);
    lv_obj_set_size(arc, ARC_DIAMETER, ARC_DIAMETER);
    lv_obj_center(arc);
    lv_arc_set_rotation(arc, 135);
    lv_arc_set_bg_angles(arc, 0, 270);
    lv_arc_set_value(arc, 60);
    lv_obj_set_style_arc_color(arc, SMOKE_ACCENT, LV_PART_INDICATOR);
    lv_obj_set_style_arc_color(arc, lv_color_hex(0x202020), LV_PART_MAIN);
    lv_obj_remove_style(arc, NULL, LV_PART_KNOB);
    lv_obj_clear_flag(arc, LV_OBJ_FLAG_CLICKABLE);

    // The 128 px glyph, drawn as label text so its colour comes from a style property rather than
    // from the asset — the property that decided icon fonts over images in the first place (docs/pod/04-display-rendering.md §4.6).
    lv_obj_t *icon = lv_label_create(screen);
    lv_label_set_text(icon, AURIS_ICON_MIC);
    lv_obj_set_style_text_font(icon, &auris_icons_128, LV_PART_MAIN);
    lv_obj_set_style_text_color(icon, SMOKE_ON_SURFACE, LV_PART_MAIN);
    lv_obj_center(icon);

    // Monospace, because the dev-tools panel this is a rehearsal for is columns of counters.
    lv_obj_t *caption = lv_label_create(screen);
    lv_label_set_text(caption, "LVGL 8.4.0");
    lv_obj_set_style_text_font(caption, &lv_font_unscii_16, LV_PART_MAIN);
    lv_obj_set_style_text_color(caption, SMOKE_OK, LV_PART_MAIN);
    lv_obj_align(caption, LV_ALIGN_CENTER, 0, CO5300_HEIGHT / 4);
}
