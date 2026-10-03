#include "ui/updating_screen.h"

#include "lvgl.h"

#include "display/co5300.h"
#include "ui/auris_icons.h"
#include "ui/i18n.h"
#include "ui/lv_port.h"
#include "ui/palette.h"
#include "ui/status_layout.h"

void updating_screen_show(void)
{
    lv_obj_t *screen = lv_obj_create(lv_layer_sys());
    lv_obj_set_size(screen, CO5300_WIDTH, CO5300_HEIGHT);
    lv_obj_center(screen);
    lv_obj_set_style_bg_color(screen, AURIS_COLOR_BACKGROUND, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(screen, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_set_style_border_width(screen, 0, LV_PART_MAIN);
    lv_obj_set_style_radius(screen, 0, LV_PART_MAIN);
    // No theme padding, for the same reason as the main screen's status container: the label is
    // placed from the top edge, which LVGL measures from inside the padding.
    lv_obj_set_style_pad_all(screen, 0, LV_PART_MAIN);
    lv_obj_clear_flag(screen, LV_OBJ_FLAG_SCROLLABLE);
    // Clickable so it swallows every press: nothing underneath may react while the Pod leaves.
    lv_obj_add_flag(screen, LV_OBJ_FLAG_CLICKABLE);

    // The same places as the main screen's fault views (ui/status_layout.h), so the screen reads as
    // one of them.
    lv_obj_t *icon = lv_label_create(screen);
    lv_obj_set_style_text_font(icon, &auris_icons_128, LV_PART_MAIN);
    lv_obj_set_style_text_color(icon, AURIS_STATUS_NEUTRAL, LV_PART_MAIN);
    lv_label_set_text(icon, AURIS_ICON_UPDATING);
    lv_obj_align(icon, LV_ALIGN_CENTER, 0, AURIS_STATUS_ICON_Y);

    lv_obj_t *text = lv_label_create(screen);
    lv_obj_set_style_text_font(text, &auris_text_24, LV_PART_MAIN);
    lv_obj_set_style_text_color(text, AURIS_STATUS_NEUTRAL, LV_PART_MAIN);
    lv_obj_set_style_text_align(text, LV_TEXT_ALIGN_CENTER, LV_PART_MAIN);
    lv_label_set_text(text, tr(STR_UPDATING));
    lv_obj_align(text, LV_ALIGN_TOP_MID, 0, CO5300_HEIGHT / 2 + AURIS_STATUS_TEXT_TOP);

    // A dimmed Pod would show the warning at its idle level; any activity lifts it to the user's
    // own brightness setting.
    lv_disp_trig_activity(NULL);
    lv_port_render_now();
}
