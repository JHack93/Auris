// The developer tools' pages (ui/dev_tools.h). Dev builds only: the whole file is.
#include "ui/dev_tools.h"

#include <stddef.h> // offsetof, for the Gestures page's table
#include <string.h>

#include "hardware/clocks.h" // the benchmark summary reports the system clock
#include "pico/time.h"       // elapsed times

#include "auris_protocol.h"
#include "display/co5300.h"
#include "ipc/diag_mailbox.h"
#include "ipc/state_mailbox.h"
#include "pod_state.h" // pod_link_state_t, pod_sync_state_t — the snapshot carries them as plain bytes
#include "pod_version.h"
#include "touch/ft6146.h"
#include "ui/auris_icons.h"
#include "ui/lv_port.h"
#include "ui/main_screen.h" // GESTURE PROBE: gesture_probe_t
#include "ui/palette.h"
#include "ui/render_bench.h"
#include "ui/settings_panel_parts.h"
#include "chip_info.h"
#include "temp_monitor.h"
#include "usb_bus_probe.h"
#include "watchdog.h"

// --- Render benchmark pages -------------------------------------------------------------------
//
// English only and in the monospace font: these are developer tools, and the summary is read off
// the panel into notes, where aligned columns matter more than looks.

void dev_tools_build_bench_confirm(void)
{
    lv_obj_t *col = settings_page_column(16);

    lv_obj_t *t = settings_text_label(col, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(t, "Render benchmark");

    lv_obj_t *c = settings_text_label(col, &auris_text_18, AURIS_COLOR_CAPTION);
    lv_obj_set_width(c, 240);
    lv_label_set_long_mode(c, LV_LABEL_LONG_WRAP);
    lv_label_set_text(c, "Plays scripted scenes from the main screen.\nTouch is ignored until it ends.");

    lv_obj_t *start = settings_bare_obj(col);
    lv_obj_set_size(start, 200, 60);
    lv_obj_set_style_radius(start, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_bg_color(start, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_color(start, AURIS_COLOR_PANEL_BUTTON_PRESSED, LV_STATE_PRESSED);
    lv_obj_set_style_bg_opa(start, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_set_style_border_color(start, AURIS_COLOR_ACCENT, LV_PART_MAIN);
    lv_obj_set_style_border_width(start, 3, LV_PART_MAIN);
    // Bubbling, like a language entry: the tap is recognised in page_event_cb, by distance.
    lv_obj_add_flag(start, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_EVENT_BUBBLE);

    lv_obj_t *label = settings_text_label(start, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(label, "Start");
    lv_obj_center(label);
}

// Microseconds as milliseconds with one decimal, into `out`.
static const char *ms(char *out, size_t size, uint32_t us)
{
    const uint32_t tenths = (us + 50u) / 100u;
    lv_snprintf(out, size, "%lu.%lu", (unsigned long)(tenths / 10u), (unsigned long)(tenths % 10u));
    return out;
}

// The summary: a carousel of pages (settings_page_pager_set), each a column of cards that scrolls by
// a vertical drag when it is taller than the screen (user, 2026-10-11):
//
//   Close · Run · Normal · Normal scenes · Dev · Dev scenes · Close
//
// It opens on Run. A bundle's page is its performance as a whole; its scenes page sets the scenes
// side by side on their main figures. The blank page at either end holds only the Close button:
// leaving is deliberate, never a swipe past the end.
//
// The cards are wider than the Info page's SETTINGS_PAGE_W: at 280 px their captions and values
// stacked on top of each other (user, 2026-10-11). 320 px is the circle's chord 170 px from centre,
// and the column's padding keeps a card's corners inside that while the page is at rest. Nothing clips
// a column but the circle; RESULT_VIEW_H is the band its ends rest in, ±190 px from centre.
#define RESULT_VIEW_H 380
#define RESULT_VIEW_W 320
#define CARD_W RESULT_VIEW_W
#define CARD_PAD 12
#define CARD_INNER_W (CARD_W - 2 * CARD_PAD)

// Frame-time bands, in µs: one frame of the panel's 60 Hz is good, two (30 fps) is acceptable,
// more is visibly slow. Frame times only — the split has no target of its own.
#define FRAME_GOOD_US 16700u
#define FRAME_OK_US 33300u

// Titles and captions are neutral; each value on a card has its own colour, so the eye can follow
// one quantity down the list. Frame times instead take the band colour.
#define BENCH_TITLE_COLOR lv_color_hex(0xFFFFFF)
#define BENCH_SECTION_COLOR lv_color_hex(0x7FA7D9)
#define BENCH_DRAW_COLOR lv_color_hex(0x5A9CF0)
#define BENCH_BUS_COLOR lv_color_hex(0xB080E0)
#define BENCH_ROTATE_COLOR lv_color_hex(0x50D0C0)
#define BENCH_CARD_COLOR lv_color_hex(0x262626)

// Tenths as a signed decimal with one digit, into `out`.
static const char *tenths(char *out, size_t size, int16_t v)
{
    const int32_t a = v < 0 ? -(int32_t)v : v;
    lv_snprintf(out, size, "%s%ld.%ld", v < 0 ? "-" : "", (long)(a / 10), (long)(a % 10));
    return out;
}

static lv_color_t frame_color(uint32_t us)
{
    return us <= FRAME_GOOD_US ? AURIS_STATUS_OK : (us <= FRAME_OK_US ? AURIS_STATUS_WARNING : AURIS_STATUS_ERROR);
}

static lv_obj_t *bench_card(lv_obj_t *parent)
{
    lv_obj_t *card = settings_bare_obj(parent);
    lv_obj_set_size(card, CARD_W, LV_SIZE_CONTENT);
    lv_obj_set_style_radius(card, 18, LV_PART_MAIN);
    lv_obj_set_style_bg_color(card, BENCH_CARD_COLOR, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(card, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_set_style_pad_all(card, CARD_PAD, LV_PART_MAIN);
    lv_obj_set_flex_flow(card, LV_FLEX_FLOW_COLUMN);
    lv_obj_set_style_pad_row(card, 4, LV_PART_MAIN);
    // The drag has to reach page_event_cb whatever it starts on.
    lv_obj_add_flag(card, LV_OBJ_FLAG_EVENT_BUBBLE);
    return card;
}

static lv_obj_t *bench_text(lv_obj_t *parent, const lv_font_t *font, lv_color_t color, const char *text)
{
    lv_obj_t *l = lv_label_create(parent);
    lv_obj_set_style_text_font(l, font, LV_PART_MAIN);
    lv_obj_set_style_text_color(l, color, LV_PART_MAIN);
    lv_label_set_text(l, text);
    lv_obj_clear_flag(l, LV_OBJ_FLAG_CLICKABLE);
    return l;
}

// A row of equal cells, wrapping onto a second line when there are more than `per_row`.
static lv_obj_t *bench_row(lv_obj_t *card)
{
    lv_obj_t *row = settings_bare_obj(card);
    lv_obj_set_size(row, CARD_INNER_W, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(row, LV_FLEX_FLOW_ROW_WRAP);
    lv_obj_set_style_pad_row(row, 6, LV_PART_MAIN);
    lv_obj_add_flag(row, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(row, LV_OBJ_FLAG_CLICKABLE);
    return row;
}

// One value under its own caption: "p95" small and grey above "79.1" large and coloured.
static void bench_cell(lv_obj_t *row, lv_coord_t w, const char *caption, const char *value, lv_color_t color)
{
    lv_obj_t *cell = settings_bare_obj(row);
    lv_obj_set_size(cell, w, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(cell, LV_FLEX_FLOW_COLUMN);
    lv_obj_add_flag(cell, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(cell, LV_OBJ_FLAG_CLICKABLE);
    bench_text(cell, &auris_text_18, AURIS_COLOR_CAPTION, caption);
    bench_text(cell, &auris_text_24, color, value);
}

static void bench_section(lv_obj_t *card, const char *title)
{
    lv_obj_t *l = bench_text(card, &auris_text_18, BENCH_SECTION_COLOR, title);
    lv_obj_set_style_pad_top(l, 6, LV_PART_MAIN);
}

static void bench_run_card(lv_obj_t *list)
{
    lv_obj_t *card = bench_card(list);
    bench_text(card, &auris_text_24, BENCH_TITLE_COLOR, "Render benchmark");

    char version[16];
    char clock[16];
    lv_snprintf(version, sizeof(version), "%u.%u.%u", (unsigned)AURIS_POD_FIRMWARE_MAJOR,
                (unsigned)AURIS_POD_FIRMWARE_MINOR, (unsigned)AURIS_POD_FIRMWARE_PATCH);
    lv_snprintf(clock, sizeof(clock), "%lu MHz", (unsigned long)(clock_get_hz(clk_sys) / 1000000u));

    lv_obj_t *row = bench_row(card);
    bench_cell(row, CARD_INNER_W / 2, "Build", POD_BUILD_TYPE, AURIS_COLOR_ON_SURFACE);
    bench_cell(row, CARD_INNER_W / 2, "Firmware", version, AURIS_COLOR_ON_SURFACE);
    bench_cell(row, CARD_INNER_W / 2, "CPU clock", clock, AURIS_COLOR_ON_SURFACE);
    // Amber when it changed mid-run: that run's numbers mixed two conditions.
    const render_bench_service_t service = render_bench_service();
    bench_cell(row, CARD_INNER_W / 2, "Service",
               service == RENDER_BENCH_SERVICE_YES ? "Connected"
               : service == RENDER_BENCH_SERVICE_NO ? "Not connected"
                                                    : "Changed",
               service == RENDER_BENCH_SERVICE_CHANGED ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE);

    bench_section(card, "Frame time colours");
    bench_text(card, &auris_text_18, AURIS_STATUS_OK, "up to 16.7 ms (60 fps)");
    bench_text(card, &auris_text_18, AURIS_STATUS_WARNING, "up to 33.3 ms (30 fps)");
    bench_text(card, &auris_text_18, AURIS_STATUS_ERROR, "slower than 30 fps");
}

// A share of `total` as a whole percentage, into `out`.
static const char *percent(char *out, size_t size, uint32_t part, uint32_t total)
{
    const uint32_t pct = total == 0u ? 0u : (uint32_t)(((uint64_t)part * 100u + total / 2u) / total);
    lv_snprintf(out, size, "%lu%%", (unsigned long)pct);
    return out;
}

static const char *const s_bundle_names[RENDER_BENCH_BUNDLES] = {"Normal", "Dev"};

// A bundle as a whole: every drawn frame of its scenes together.
static void bench_bundle_card(lv_obj_t *list, render_bench_bundle_id_t id)
{
    const render_bench_bundle_t *b = render_bench_bundle(id);
    lv_obj_t *card = bench_card(list);
    bench_text(card, &auris_text_24, BENCH_TITLE_COLOR, s_bundle_names[id]);

    char text[48];
    const uint32_t drawn_ms = (uint32_t)((b->total_us + 500u) / 1000u);
    lv_snprintf(text, sizeof(text), "%u scenes, %lu frames, %lu.%lu s", (unsigned)b->scenes,
                (unsigned long)b->frames, (unsigned long)(drawn_ms / 1000u), (unsigned long)(drawn_ms % 1000u / 100u));
    bench_text(card, &auris_text_18, AURIS_COLOR_CAPTION, text);
    if (b->completed < b->scenes)
    {
        // A scene whose script stopped short measured less than it should: the run is not comparable.
        lv_snprintf(text, sizeof(text), "%u did not finish", (unsigned)(b->scenes - b->completed));
        bench_text(card, &auris_text_18, AURIS_STATUS_WARNING, text);
    }

    char v[12];
    bench_section(card, "Frame time, ms");
    lv_obj_t *frame = bench_row(card);
    bench_cell(frame, CARD_INNER_W / 2, "Average", ms(v, sizeof(v), b->avg_us), frame_color(b->avg_us));
    bench_cell(frame, CARD_INNER_W / 2, "95th pct", ms(v, sizeof(v), b->p95_us), frame_color(b->p95_us));
    bench_cell(frame, CARD_INNER_W / 2, "99th pct", ms(v, sizeof(v), b->p99_us), frame_color(b->p99_us));
    bench_cell(frame, CARD_INNER_W / 2, "Worst", ms(v, sizeof(v), b->max_us), frame_color(b->max_us));
    bench_cell(frame, CARD_INNER_W / 2, "Best", ms(v, sizeof(v), b->min_us), frame_color(b->min_us));

    bench_section(card, "Frames by rate");
    lv_obj_t *rate = bench_row(card);
    const uint32_t slower = b->frames - b->frames_60fps - b->frames_30fps;
    bench_cell(rate, CARD_INNER_W / 3, "60 fps", percent(v, sizeof(v), b->frames_60fps, b->frames), AURIS_STATUS_OK);
    bench_cell(rate, CARD_INNER_W / 3, "30 fps", percent(v, sizeof(v), b->frames_30fps, b->frames),
               AURIS_STATUS_WARNING);
    bench_cell(rate, CARD_INNER_W / 3, "Slower", percent(v, sizeof(v), slower, b->frames), AURIS_STATUS_ERROR);

    bench_section(card, "Split, ms per frame");
    lv_obj_t *split = bench_row(card);
    bench_cell(split, CARD_INNER_W / 3, "Draw", ms(v, sizeof(v), b->draw_us), BENCH_DRAW_COLOR);
    bench_cell(split, CARD_INNER_W / 3, "Bus", ms(v, sizeof(v), b->bus_us), BENCH_BUS_COLOR);
    bench_cell(split, CARD_INNER_W / 3, "Rotate", ms(v, sizeof(v), b->rotate_us), BENCH_ROTATE_COLOR);

    lv_snprintf(text, sizeof(text), "%luk px per frame", (unsigned long)((b->px + 500u) / 1000u));
    bench_text(card, &auris_text_18, AURIS_COLOR_CAPTION, text);

    // Neutral: the sensor is uncalibrated, so no absolute band is honest. Compare runs instead.
    bench_section(card, "Chip temperature, \xC2\xB0" "C");
    lv_obj_t *temp = bench_row(card);
    bench_cell(temp, CARD_INNER_W / 2, "Average", tenths(v, sizeof(v), b->temp_avg_dc), AURIS_COLOR_ON_SURFACE);
    bench_cell(temp, CARD_INNER_W / 2, "Peak", tenths(v, sizeof(v), b->temp_peak_dc), AURIS_COLOR_ON_SURFACE);
}

// Three values in a row of equal columns, each in its own colour.
static void bench_triple(lv_obj_t *card, const lv_font_t *font, const char *const values[3], const lv_color_t colors[3])
{
    lv_obj_t *row = bench_row(card);
    lv_obj_set_flex_flow(row, LV_FLEX_FLOW_ROW);
    for (uint8_t i = 0; i < 3u; i++)
    {
        lv_obj_t *l = bench_text(row, font, colors[i], values[i]);
        lv_obj_set_width(l, CARD_INNER_W / 3);
    }
}

// A bundle's scenes side by side on their main figures: average, 95th percentile and worst frame.
static void bench_scenes_card(lv_obj_t *list, render_bench_bundle_id_t id)
{
    lv_obj_t *card = bench_card(list);
    char title[24];
    lv_snprintf(title, sizeof(title), "%s scenes", s_bundle_names[id]);
    bench_text(card, &auris_text_24, BENCH_TITLE_COLOR, title);

    static const char *const heads[3] = {"Avg", "95th", "Worst"};
    const lv_color_t head_colors[3] = {AURIS_COLOR_CAPTION, AURIS_COLOR_CAPTION, AURIS_COLOR_CAPTION};
    bench_section(card, "Frame time, ms");
    bench_triple(card, &auris_text_18, heads, head_colors);

    for (uint8_t i = 0; i < render_bench_scene_count(); i++)
    {
        const render_bench_scene_t *r = render_bench_scene(i);
        if (r->bundle != id)
        {
            continue;
        }
        char name[40];
        lv_snprintf(name, sizeof(name), "%s%s", r->name, r->completed ? "" : " (stopped)");
        lv_obj_t *l = bench_text(card, &auris_text_18, r->completed ? AURIS_COLOR_ON_SURFACE : AURIS_STATUS_WARNING, name);
        lv_obj_set_style_pad_top(l, 6, LV_PART_MAIN);

        char avg[12];
        char p95[12];
        char worst[12];
        const char *const values[3] = {ms(avg, sizeof(avg), r->avg_us), ms(p95, sizeof(p95), r->p95_us),
                                       ms(worst, sizeof(worst), r->max_us)};
        const lv_color_t colors[3] = {frame_color(r->avg_us), frame_color(r->p95_us), frame_color(r->max_us)};
        bench_triple(card, &auris_text_24, values, colors);
    }
}

// --- The summary carousel ----------------------------------------------------------------------

typedef enum
{
    BENCH_PAGE_CLOSE_FIRST = 0,
    BENCH_PAGE_RUN,
    BENCH_PAGE_NORMAL,
    BENCH_PAGE_NORMAL_SCENES,
    BENCH_PAGE_DEV,
    BENCH_PAGE_DEV_SCENES,
    BENCH_PAGE_CLOSE_LAST,
    BENCH_PAGES
} bench_page_t;

#define BENCH_DOT_D 8
#define BENCH_DOT_GAP 8
#define BENCH_DOTS_BOTTOM 18 // from the disc's bottom edge, where the chord still holds the row

// Each page's column and its scroll, kept while another page is in view. Valid while the summary
// is open; the page deletes every object with itself.
static struct
{
    lv_obj_t *col[BENCH_PAGES];
    lv_coord_t base_y[BENCH_PAGES];
    lv_coord_t max[BENCH_PAGES];
    lv_coord_t offset[BENCH_PAGES];
    lv_obj_t *dots[BENCH_PAGES];
    uint8_t current;
} s_bench_view;

static lv_obj_t *bench_page_column(lv_obj_t *page)
{
    lv_obj_t *list = settings_bare_obj(page);
    lv_obj_set_size(list, RESULT_VIEW_W, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(list, LV_FLEX_FLOW_COLUMN);
    lv_obj_set_flex_align(list, LV_FLEX_ALIGN_START, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
    lv_obj_set_style_pad_row(list, 12, LV_PART_MAIN);
    // Keeps the first card clear of the window's top edge, where the circle is narrowest, and lets
    // the last one scroll just as far up.
    lv_obj_set_style_pad_ver(list, 40, LV_PART_MAIN);
    lv_obj_add_flag(list, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(list, LV_OBJ_FLAG_CLICKABLE);
    return list;
}

// The blank end pages: the one way out of the summary.
static void bench_close_button(lv_obj_t *page)
{
    lv_obj_t *b = settings_bare_obj(page);
    lv_obj_set_size(b, 104, 104);
    lv_obj_center(b);
    lv_obj_set_style_radius(b, LV_RADIUS_CIRCLE, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_color(b, AURIS_COLOR_PANEL_BUTTON_PRESSED, LV_STATE_PRESSED);
    lv_obj_set_style_bg_opa(b, LV_OPA_COVER, LV_PART_MAIN);
    // Bubbling, like every tappable thing on a page: the tap is recognised in page_event_cb.
    lv_obj_add_flag(b, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_set_user_data(b, (void *)(uintptr_t)DEV_TOOLS_BENCH_CLOSE);

    lv_obj_t *label = settings_text_label(b, &lv_font_unscii_16, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(label, "CLOSE");
    lv_obj_center(label);
}

static void bench_page_changed(uint8_t index)
{
    s_bench_view.offset[s_bench_view.current] = settings_page_scroll_offset();
    s_bench_view.current = index;
    settings_page_scroll_bind(s_bench_view.max[index] > 0 ? s_bench_view.col[index] : NULL,
                              s_bench_view.base_y[index], s_bench_view.max[index], s_bench_view.offset[index]);
    for (uint8_t i = 0; i < BENCH_PAGES; i++)
    {
        lv_obj_set_style_bg_color(s_bench_view.dots[i], i == index ? AURIS_COLOR_ON_SURFACE : AURIS_COLOR_PANEL_BUTTON,
                                  LV_PART_MAIN);
    }
}

void dev_tools_build_bench_result(void)
{
    lv_obj_t *disc = settings_page_disc();
    memset(&s_bench_view, 0, sizeof(s_bench_view));

    // The pages side by side, each the disc's size: the pager moves the strip, and the disc clips it.
    lv_obj_t *strip = settings_bare_obj(disc);
    lv_obj_set_size(strip, (lv_coord_t)(CO5300_WIDTH * BENCH_PAGES), CO5300_HEIGHT);
    lv_obj_set_pos(strip, 0, 0);
    lv_obj_add_flag(strip, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(strip, LV_OBJ_FLAG_CLICKABLE);

    for (uint8_t i = 0; i < BENCH_PAGES; i++)
    {
        lv_obj_t *page = settings_bare_obj(strip);
        lv_obj_set_size(page, CO5300_WIDTH, CO5300_HEIGHT);
        lv_obj_set_pos(page, (lv_coord_t)(i * CO5300_WIDTH), 0);
        lv_obj_add_flag(page, LV_OBJ_FLAG_EVENT_BUBBLE);
        lv_obj_clear_flag(page, LV_OBJ_FLAG_CLICKABLE);

        if (i == BENCH_PAGE_CLOSE_FIRST || i == BENCH_PAGE_CLOSE_LAST)
        {
            bench_close_button(page);
            continue;
        }

        lv_obj_t *list = bench_page_column(page);
        switch ((bench_page_t)i)
        {
        case BENCH_PAGE_RUN:
            bench_run_card(list);
            break;
        case BENCH_PAGE_NORMAL:
            bench_bundle_card(list, RENDER_BENCH_NORMAL);
            break;
        case BENCH_PAGE_NORMAL_SCENES:
            bench_scenes_card(list, RENDER_BENCH_NORMAL);
            break;
        case BENCH_PAGE_DEV:
            bench_bundle_card(list, RENDER_BENCH_DEV);
            break;
        case BENCH_PAGE_DEV_SCENES:
            bench_scenes_card(list, RENDER_BENCH_DEV);
            break;
        default:
            break;
        }

        lv_obj_update_layout(list);
        const lv_coord_t h = lv_obj_get_height(list);
        // Centred, then moved so its top rests where the old window's top was; scrolling brings its
        // bottom up to where the window's bottom was.
        lv_obj_center(list);
        s_bench_view.col[i] = list;
        s_bench_view.base_y[i] = (lv_coord_t)(h / 2 - RESULT_VIEW_H / 2);
        s_bench_view.max[i] = h > RESULT_VIEW_H ? (lv_coord_t)(h - RESULT_VIEW_H) : 0;
        lv_obj_set_y(list, s_bench_view.max[i] > 0 ? s_bench_view.base_y[i] : 0);
    }

    // Which page is in view, on the disc itself so it stays put while the strip moves.
    lv_obj_t *dots = settings_bare_obj(disc);
    lv_obj_set_size(dots, LV_SIZE_CONTENT, BENCH_DOT_D);
    lv_obj_set_flex_flow(dots, LV_FLEX_FLOW_ROW);
    lv_obj_set_style_pad_column(dots, BENCH_DOT_GAP, LV_PART_MAIN);
    lv_obj_align(dots, LV_ALIGN_BOTTOM_MID, 0, -BENCH_DOTS_BOTTOM);
    lv_obj_add_flag(dots, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(dots, LV_OBJ_FLAG_CLICKABLE);
    for (uint8_t i = 0; i < BENCH_PAGES; i++)
    {
        lv_obj_t *d = settings_bare_obj(dots);
        lv_obj_set_size(d, BENCH_DOT_D, BENCH_DOT_D);
        lv_obj_set_style_radius(d, LV_RADIUS_CIRCLE, LV_PART_MAIN);
        lv_obj_set_style_bg_opa(d, LV_OPA_COVER, LV_PART_MAIN);
        lv_obj_add_flag(d, LV_OBJ_FLAG_EVENT_BUBBLE);
        lv_obj_clear_flag(d, LV_OBJ_FLAG_CLICKABLE);
        s_bench_view.dots[i] = d;
    }

    s_bench_view.current = BENCH_PAGE_RUN;
    settings_page_pager_set(strip, BENCH_PAGES, BENCH_PAGE_RUN, bench_page_changed);
}

// --- The dev-tools pages ----------------------------------------------------------------------------
//
// Everything a developer reads off the Pod itself (docs/pod/04-display-rendering.md §4.9), split over
// four pages so each stays small enough to scroll quickly and to fit LVGL's heap:
//
//   Link    which of the "Pod went quiet" states this is, the link, sending, the USB bus;
//   Input   touch, and the frame times with the finger down and up;
//   Draw    the draw profile;
//   System  processor, clocks, memory, chip temperature, the cross-core rings.
//
// Each costs Core 1 nothing while closed: its objects, its refresh timer and every read below exist
// only while the page does. Core 0 keeps recording meanwhile (ipc/diag_mailbox.h), so peaks reached
// in normal use are there when a page opens; the hub's Start/Stop pauses that, for every page.
//
// A page refreshes every DEV_REFRESH_MS, and a label is rewritten only when its text or colour
// changed, so a steady page redraws nothing and a moving one only the values that moved. The chip
// reads are slower and costlier (chip_info_read times two clocks), so they run once a second.
// Values a page does not show have no label (NULL) and are skipped.
//
// One row per value, caption left and value right, at 18 px: two to a row, or a 24 px value, does
// not fit inside the circle. English only, whatever the Pod's language, like the benchmark pages: a
// developer tool, read into notes (user, 2026-10-11). Protocol message names are the catalog's.

#define DEV_REFRESH_MS 250u
#define DEV_CHIP_EVERY 4u // refreshes per chip read: once a second
#define DIAG_CARD_W 280   // the page column's full width (SETTINGS_PAGE_W)
#define DIAG_INNER_W (DIAG_CARD_W - 2 * CARD_PAD)
#define RING_BAR_H 10

// A measured clock further than this from what was configured shows amber: a sign the overclock
// (docs/pod/07-toolchain-build.md §7.2) is not holding.
#define DIAG_CLOCK_TOLERANCE_PCT 1u

enum
{
    DIAG_SYNC = 0,
    DIAG_FLAGS,
    DIAG_VOLUME,
    DIAG_MUTED,
    DIAG_CONFIRMATIONS,
    DIAG_LAST_MESSAGE,
    DIAG_LAST_MESSAGE_AGE,
    DIAG_RECEIVED,
    DIAG_DROPPED_SESSION,
    DIAG_DROPPED_BOOT,
    DIAG_QUEUED,
    DIAG_STALLED,
    DIAG_BRACKET,
    DIAG_RESYNC,
    DIAG_TO_CORE0,
    DIAG_TO_CORE1,
    DIAG_RING_DROPPED,
    DIAG_INTERRUPTS,
    DIAG_READS,
    DIAG_EMPTY_READS,
    DIAG_RECOVERED,
    DIAG_WORST_LATENCY,
    DIAG_FAILED_READS,
    DIAG_READ_AVG,
    DIAG_READ_WORST,
    // Two blocks of FRAME_ROWS, finger down first (refresh_frames).
    DIAG_FRAMES_DOWN,
    DIAG_FRAMES_UP = DIAG_FRAMES_DOWN + 6,
    DIAG_CPU = DIAG_FRAMES_UP + 6,
    DIAG_VOLTAGE,
    DIAG_UPTIME,
    DIAG_RESET,
    DIAG_HANG,
    DIAG_USB,
    DIAG_FLASH,
    DIAG_BUS,
    DIAG_HEAP,
    DIAG_FRAG,
    DIAG_STACK1,
    DIAG_TEMP_NOW,
    DIAG_TEMP_AVG5,
    DIAG_TEMP_PEAK5,
    DIAG_TEMP_BOOT,
    DIAG_USB_MOUNTS,
    DIAG_USB_UNMOUNTS,
    DIAG_USB_SUSPENDS,
    DIAG_USB_RESUMES,
    DIAG_USB_LAST,
    DIAG_USB_SINCE,
    // GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8): the Gestures page.
    DIAG_GESTURE_FIRST,
    DIAG_GESTURE_LAST = DIAG_GESTURE_FIRST + 21, // 22 rows: 8 arc, 8 mute disc, 6 Core 0
    DIAG_COUNT
};

// The open page's labels; NULL for whatever it does not show.
static lv_obj_t *s_diag_value[DIAG_COUNT];
static lv_timer_t *s_dev_timer;
static uint8_t s_diag_ticks;
static dev_page_t s_dev_page;

// Link's headline, and on every page the line under the title saying recording is stopped.
static lv_obj_t *s_dev_state;
static lv_obj_t *s_dev_mode;

// One bar per ring: the fill is live occupancy, the marker the high-water mark.
typedef struct
{
    lv_obj_t *fill;
    lv_obj_t *peak;
    lv_coord_t fill_w;
    lv_coord_t peak_x;
} ring_bar_t;

static ring_bar_t s_ring_bar[2];

// Confirmations are the mirror's confirm_seq, protocol state other code compares, so Reset cannot
// zero them: the page counts from a baseline instead, and moves it past whatever arrived while
// recording was stopped. Static, not per page: they outlive the page, as recording does.
static uint32_t s_confirm_base;
static uint32_t s_confirm_stop_seq;

// When recording stopped: elapsed times are measured to here while it stays stopped, so nothing
// recorded moves on the page.
static uint32_t s_stopped_at_ms;

// Everything the pages show, read from its source. Live, each page re-reads what it shows before
// every refresh; Freeze takes all of it at once and the pages then draw only from here, so every
// page — one opened after the freeze too — shows the same moment. ~1.2 KB, dev builds only.
typedef struct
{
    pod_render_state_event_t state;
    pod_diag_event_t diag;
    usb_bus_probe_t usb;
    ft6146_stats_t touch;
    lv_port_frame_stats_t frames[2];
    lv_port_draw_stats_t draw[2];
    chip_info_t chip;
    lv_mem_monitor_t mem;
    temp_monitor_stats_t temp;
    uint32_t now_ms; // when it was taken: what a frozen elapsed time is measured to
} dev_sample_t;

static dev_sample_t s_sample;
static bool s_frozen;

static void sample_link(void)
{
    pod_state_mailbox_read(&s_sample.state);
    usb_bus_probe_read(&s_sample.usb);
}

static void sample_core0(void)
{
    pod_diag_mailbox_read(&s_sample.diag);
}

static void sample_input(void)
{
    ft6146_get_stats(&s_sample.touch);
    lv_port_frame_stats(s_sample.frames);
}

static void sample_draw(void)
{
    memcpy(s_sample.draw, lv_port_draw_stats(), sizeof(s_sample.draw));
}

// The costly one (chip_info_read times two clocks): once a second while live.
static void sample_chip(void)
{
    chip_info_read(&s_sample.chip);
    lv_mem_monitor(&s_sample.mem);
    temp_monitor_read(&s_sample.temp);
}

// What a recorded value is drawn in: its own colour while recording, caption grey while stopped.
static lv_color_t recorded(lv_color_t color)
{
    return pod_diag_recording() ? color : AURIS_COLOR_CAPTION;
}

// "Now" for an elapsed time on a recorded event.
static uint32_t recorded_now_ms(void)
{
    if (!pod_diag_recording())
    {
        return s_stopped_at_ms;
    }
    return s_frozen ? s_sample.now_ms : to_ms_since_boot(get_absolute_time());
}

// `value` in units of 10^-decimals: fixed(.., 2201, 1) is "220.1".
static const char *fixed(char *out, size_t size, int32_t value, unsigned decimals)
{
    int32_t scale = 1;
    for (unsigned i = 0; i < decimals; i++)
    {
        scale *= 10;
    }
    const int32_t a = value < 0 ? -value : value;
    if (decimals == 0u)
    {
        lv_snprintf(out, size, "%s%ld", value < 0 ? "-" : "", (long)a);
    }
    else
    {
        lv_snprintf(out, size, "%s%ld%s%0*ld", value < 0 ? "-" : "", (long)(a / scale), ".",
                    (int)decimals, (long)(a % scale));
    }
    return out;
}

// Only what changed is touched: setting a label's text invalidates it even when the text is the same,
// and at DEV_REFRESH_MS that would repaint every value on the page four times a second.
static void set_label(lv_obj_t *label, const char *text, lv_color_t color)
{
    if (strcmp(lv_label_get_text(label), text) != 0)
    {
        lv_label_set_text(label, text);
    }
    if (lv_obj_get_style_text_color(label, LV_PART_MAIN).full != color.full)
    {
        lv_obj_set_style_text_color(label, color, LV_PART_MAIN);
    }
}

static void set_value(unsigned which, const char *text, lv_color_t color)
{
    if (s_diag_value[which] != NULL)
    {
        set_label(s_diag_value[which], text, color);
    }
}

// A measured clock in kHz, as MHz with one decimal, amber if it strays from the configured one.
static void set_clock(unsigned which, uint32_t measured_khz, uint32_t expected_hz)
{
    char num[16];
    char text[24];
    lv_snprintf(text, sizeof(text), "%s MHz", fixed(num, sizeof(num), (int32_t)(measured_khz / 100u), 1));
    const uint32_t expected_khz = expected_hz / 1000u;
    const uint32_t diff = measured_khz > expected_khz ? measured_khz - expected_khz : expected_khz - measured_khz;
    const bool off = diff * 100u > expected_khz * DIAG_CLOCK_TOLERANCE_PCT;
    set_value(which, text, off ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE);
}

static void set_mhz(unsigned which, uint32_t hz)
{
    char num[16];
    char text[24];
    lv_snprintf(text, sizeof(text), "%s MHz", fixed(num, sizeof(num), (int32_t)(hz / 100000u), 1));
    set_value(which, text, AURIS_COLOR_ON_SURFACE);
}

// The temperature figures are recorded (temp_monitor.h): grey while stopped.
static void set_celsius(unsigned which, bool valid, int16_t dc)
{
    char num[16];
    char text[24];
    if (!valid)
    {
        set_value(which, "-", recorded(AURIS_COLOR_ON_SURFACE));
        return;
    }
    lv_snprintf(text, sizeof(text), "%s \xC2\xB0" "C", fixed(num, sizeof(num), dc, 1));
    set_value(which, text, recorded(AURIS_COLOR_ON_SURFACE));
}

// hh:mm:ss, with days in front once it passes 24 hours.
static const char *duration(char *out, size_t size, uint32_t s)
{
    const uint32_t days = s / 86400u;
    if (days != 0u)
    {
        lv_snprintf(out, size, "%lu%s %02lu:%02lu:%02lu", (unsigned long)days, "d",
                    (unsigned long)((s / 3600u) % 24u), (unsigned long)((s / 60u) % 60u), (unsigned long)(s % 60u));
    }
    else
    {
        lv_snprintf(out, size, "%02lu:%02lu:%02lu", (unsigned long)(s / 3600u), (unsigned long)((s / 60u) % 60u),
                    (unsigned long)(s % 60u));
    }
    return out;
}

// A recorded count: grey while stopped.
static void set_count(unsigned which, uint32_t n)
{
    char text[12];
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)n);
    set_value(which, text, recorded(AURIS_COLOR_ON_SURFACE));
}

// The last bus event names itself with its counter's caption. Unmount and suspend show amber: they
// are the ones that mean the host is no longer talking to us. All of it is recorded
// (usb_bus_probe.h), so grey while stopped.
static void refresh_usb_bus(void)
{
    char text[32];
    const usb_bus_probe_t p = s_sample.usb;

    set_count(DIAG_USB_MOUNTS, p.mounts);
    set_count(DIAG_USB_UNMOUNTS, p.unmounts);
    set_count(DIAG_USB_SUSPENDS, p.suspends);
    set_count(DIAG_USB_RESUMES, p.resumes);

    static const char *const names[] = {
        [USB_BUS_EVENT_MOUNT] = "Mounted",
        [USB_BUS_EVENT_UNMOUNT] = "Unmounted",
        [USB_BUS_EVENT_SUSPEND] = "Suspended",
        [USB_BUS_EVENT_RESUME] = "Resumed",
    };
    if (p.last == USB_BUS_EVENT_NONE)
    {
        set_value(DIAG_USB_LAST, "-", recorded(AURIS_COLOR_ON_SURFACE));
        set_value(DIAG_USB_SINCE, "-", recorded(AURIS_COLOR_ON_SURFACE));
        return;
    }
    const bool away = p.last == USB_BUS_EVENT_UNMOUNT || p.last == USB_BUS_EVENT_SUSPEND;
    set_value(DIAG_USB_LAST, names[p.last], recorded(away ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE));
    set_value(DIAG_USB_SINCE, duration(text, sizeof(text), (recorded_now_ms() - p.last_ms) / 1000u),
              recorded(AURIS_COLOR_ON_SURFACE));
}

static const char *const s_reset_text[] = {
    [CHIP_RESET_POWER_ON] = "Power-on", [CHIP_RESET_BROWN_OUT] = "Brown-out",
    [CHIP_RESET_WATCHDOG] = "Watchdog", [CHIP_RESET_SOFTWARE] = "Software",
    [CHIP_RESET_PIN] = "Reset pin",           [CHIP_RESET_DEBUG] = "Debugger",
    [CHIP_RESET_GLITCH] = "Glitch",     [CHIP_RESET_OTHER] = "Other",
};

// Indexed by chip_hang_t; the Core 0 entries follow pod_wd_stage_t from USB on (watchdog.h).
static const char *const s_hang_text[] = {
    [CHIP_HANG_NONE] = "-", [CHIP_HANG_CORE1] = "Core 1", [CHIP_HANG_CORE0_IDLE] = "Core 0 idle",
    "Core 0 USB", "Core 0 panel", "Core 0 link", "Core 0 power", "Core 0 settings", "Core 0 temp",
};
_Static_assert(sizeof(s_hang_text) / sizeof(s_hang_text[0]) == CHIP_HANG_CORE0 + POD_WD_STAGE_COUNT - 1,
               "s_hang_text out of step with pod_wd_stage_t");

static void chip_refresh(void)
{
    char num[16];
    char text[32];

    const chip_info_t chip = s_sample.chip;

    set_clock(DIAG_CPU, chip.cpu_khz_measured, chip.cpu_hz_configured);
    if (chip.core_mv != 0u)
    {
        lv_snprintf(text, sizeof(text), "%s V", fixed(num, sizeof(num), chip.core_mv / 10, 2));
        set_value(DIAG_VOLTAGE, text, AURIS_COLOR_ON_SURFACE);
    }
    else
    {
        set_value(DIAG_VOLTAGE, "?", AURIS_STATUS_WARNING);
    }

    set_value(DIAG_UPTIME, duration(text, sizeof(text), (uint32_t)(chip.uptime_us / 1000000u)),
              AURIS_COLOR_ON_SURFACE);

    // A timeout means a core stopped beating (docs/pod/03-multicore.md §3.4), which is the one reason worth flagging.
    set_value(DIAG_RESET, s_reset_text[chip.last_reset],
              chip.last_reset == CHIP_RESET_WATCHDOG ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE);
    set_value(DIAG_HANG, s_hang_text[chip.hang],
              chip.hang != CHIP_HANG_NONE ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE);

    set_clock(DIAG_USB, chip.usb_khz_measured, 48u * 1000u * 1000u);
    set_mhz(DIAG_FLASH, chip.flash_hz);
    set_mhz(DIAG_BUS, chip.display_bus_hz);

    const lv_mem_monitor_t mem = s_sample.mem;
    lv_snprintf(text, sizeof(text), "%u %%", (unsigned)mem.used_pct);
    set_value(DIAG_HEAP, text, AURIS_COLOR_ON_SURFACE);
    lv_snprintf(text, sizeof(text), "%u %%", (unsigned)mem.frag_pct);
    set_value(DIAG_FRAG, text, AURIS_COLOR_ON_SURFACE);

    // Peak against size; amber past three quarters, since running out is a fault (CMakeLists.txt).
    lv_snprintf(text, sizeof(text), "%lu / %lu B", (unsigned long)chip.core1_stack_peak,
                (unsigned long)chip.core1_stack_size);
    set_value(DIAG_STACK1, text,
              chip.core1_stack_peak * 4u > chip.core1_stack_size * 3u ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE);

    const temp_monitor_stats_t t = s_sample.temp;
    set_celsius(DIAG_TEMP_NOW, t.valid, t.now_dc);
    set_celsius(DIAG_TEMP_AVG5, t.valid, t.avg5_dc);
    set_celsius(DIAG_TEMP_PEAK5, t.valid, t.peak5_dc);
    set_celsius(DIAG_TEMP_BOOT, t.valid, t.boot_peak_dc);
}

// The catalog's own names for what Service sends, shortened only where the full name does not fit
// the row (docs/service/16-pod-protocol.md §16.1).
static const char *msg_name(uint8_t id)
{
    switch (id)
    {
    case AURIS_MSG_HANDSHAKE_REQUEST:
        return "HandshakeReq";
    case AURIS_MSG_STATE_SYNC:
        return "StateSync";
    case AURIS_MSG_SET_VOLUME:
        return "SetVolume";
    case AURIS_MSG_SET_MUTE:
        return "SetMute";
    case AURIS_MSG_HANDSHAKE_REJECTED:
        return "HandshakeRej";
    case AURIS_MSG_AUDIO_NAME:
        return "AudioName";
    case AURIS_MSG_SERVICE_STOPPING:
        return "ServiceStopping";
    case AURIS_MSG_POD_NAME:
        return "PodName";
    case AURIS_MSG_ENTER_LOADER:
        return "EnterLoader";
    default:
        return "?";
    }
}

// The headline: which of the states that all look like "the Pod went quiet" from the host this one
// is (docs/pod/04-display-rendering.md §4.9's table). The link state decides first; on a healthy
// link, an unanswered resync outranks the flags, because it is the case that looks healthy from the
// host while every gesture is reverted. "No state yet" is flags_known, NOT flags == 0: told nothing
// and told it is orphaned both carry zero flags (docs/service/06-entity-lifecycle.md §6.5).
static void refresh_status(const pod_render_state_event_t *s)
{
    const char *word;
    lv_color_t color;
    switch ((pod_link_state_t)s->link_state)
    {
    case POD_LINK_WAITING_HANDSHAKE:
        word = "Waiting";
        color = AURIS_STATUS_WARNING;
        break;
    case POD_LINK_REJECTED:
        word = "Rejected";
        color = AURIS_STATUS_ERROR;
        break;
    case POD_LINK_SERVICE_UNAVAILABLE:
        word = "No service";
        color = AURIS_STATUS_ERROR;
        break;
    case POD_LINK_UPDATING:
        word = "Updating";
        color = AURIS_STATUS_NEUTRAL;
        break;
    case POD_LINK_ACTIVE:
    default:
        if ((pod_sync_state_t)s->sync_state == POD_SYNC_UNANSWERED)
        {
            word = "Not responding";
            color = AURIS_STATUS_ERROR;
        }
        else if (!s->flags_known)
        {
            word = "No state yet";
            color = AURIS_STATUS_WARNING;
        }
        else if ((s->flags & AURIS_STATE_SYNC_FLAGS_PAIRED) == 0u)
        {
            word = "Not paired";
            color = AURIS_STATUS_NEUTRAL;
        }
        else if ((s->flags & AURIS_STATE_SYNC_FLAGS_AUDIO_AVAILABLE) == 0u)
        {
            word = "Card unavailable";
            color = AURIS_STATUS_WARNING;
        }
        else
        {
            word = "Active";
            color = AURIS_STATUS_OK;
        }
        break;
    }
    if (s_dev_state != NULL)
    {
        set_label(s_dev_state, word, color);
    }
}

// The mirror Core 1 already keeps (ipc/state_mailbox.h): live even while recording is stopped.
static void refresh_link(const pod_render_state_event_t *s)
{
    char num[16];
    char text[32];

    static const char *const sync_text[] = {
        [POD_SYNC_CONFIRMED] = "Confirmed",
        [POD_SYNC_PENDING] = "Pending",
        [POD_SYNC_UNANSWERED] = "Unanswered",
    };
    const pod_sync_state_t sync = (pod_sync_state_t)s->sync_state;
    set_value(DIAG_SYNC, sync <= POD_SYNC_UNANSWERED ? sync_text[sync] : "?",
              sync == POD_SYNC_CONFIRMED ? AURIS_COLOR_ON_SURFACE
              : sync == POD_SYNC_PENDING ? AURIS_STATUS_WARNING
                                         : AURIS_STATUS_ERROR);

    // P/A/C as digits for every combination rather than named, so "P0 A0" (orphaned) and "P1 A0"
    // (paired, audio endpoint absent) stay visibly different — two separate rows of
    // docs/service/06-entity-lifecycle.md §6.2 and two separate reasons the Pod goes quiet.
    if (!s->flags_known)
    {
        set_value(DIAG_FLAGS, "-", AURIS_STATUS_WARNING);
    }
    else
    {
        lv_snprintf(text, sizeof(text), "P%u A%u C%u", (s->flags & AURIS_STATE_SYNC_FLAGS_PAIRED) ? 1u : 0u,
                    (s->flags & AURIS_STATE_SYNC_FLAGS_AUDIO_AVAILABLE) ? 1u : 0u, s->controllable ? 1u : 0u);
        set_value(DIAG_FLAGS, text, s->controllable ? AURIS_COLOR_ON_SURFACE : AURIS_STATUS_WARNING);
    }

    // The CONFIRMED values, never the provisional ones the arc shows mid-gesture: showing those
    // here would re-merge the two numbers docs/pod/02-usb-transport.md §2.8 keeps apart.
    lv_snprintf(text, sizeof(text), "%s %%", fixed(num, sizeof(num), (int32_t)(s->volume / 10u), 1));
    set_value(DIAG_VOLUME, text, AURIS_COLOR_ON_SURFACE);
    set_value(DIAG_MUTED, (s->muted ? "Yes" : "No"), AURIS_COLOR_ON_SURFACE);

    // Counted from the page's baseline, and held where it was while recording is stopped.
    const uint32_t seq = pod_diag_recording() ? s->confirm_seq : s_confirm_stop_seq;
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)(seq - s_confirm_base));
    set_value(DIAG_CONFIRMATIONS, text, recorded(AURIS_COLOR_ON_SURFACE));
}

// Core 0's figures (ipc/diag_mailbox.h). While recording is stopped they are what Core 0 last
// published, so they turn caption grey: still readable, plainly not live.
static void refresh_core0(const pod_diag_event_t *d)
{
    char num[16];
    char text[32];
    const bool live = pod_diag_recording();
    const lv_color_t normal = live ? AURIS_COLOR_ON_SURFACE : AURIS_COLOR_CAPTION;
    const lv_color_t warning = live ? AURIS_STATUS_WARNING : AURIS_COLOR_CAPTION;
    const lv_color_t error = live ? AURIS_STATUS_ERROR : AURIS_COLOR_CAPTION;

    // Link: the last frame, and how long ago — the age is what shows a Service that stopped talking.
    if (d->last_rx_id == 0u)
    {
        set_value(DIAG_LAST_MESSAGE, "-", normal);
        set_value(DIAG_LAST_MESSAGE_AGE, "-", normal);
    }
    else
    {
        set_value(DIAG_LAST_MESSAGE, msg_name(d->last_rx_id), normal);
        const uint32_t age_ms = recorded_now_ms() - d->last_rx_ms;
        if (age_ms < 60000u)
        {
            lv_snprintf(text, sizeof(text), "%s s", fixed(num, sizeof(num), (int32_t)(age_ms / 100u), 1));
        }
        else
        {
            duration(text, sizeof(text), age_ms / 1000u);
        }
        set_value(DIAG_LAST_MESSAGE_AGE, text, normal);
    }
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)d->rx_count);
    set_value(DIAG_RECEIVED, text, normal);

    // Sending. The session count is the alarm; a since-boot total inherited from an earlier session
    // is history, so amber (auris_link.h says why both exist).
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)d->tx_dropped_session);
    set_value(DIAG_DROPPED_SESSION, text, d->tx_dropped_session != 0u ? error : normal);
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)d->tx_dropped);
    set_value(DIAG_DROPPED_BOOT, text, d->tx_dropped != 0u ? warning : normal);
    lv_snprintf(text, sizeof(text), "%u", (unsigned)d->tx_pending);
    set_value(DIAG_QUEUED, text, normal);
    // The raw input to SERVICE_UNAVAILABLE (docs/service/16-pod-protocol.md §16.5).
    lv_snprintf(text, sizeof(text), "%lu ms", (unsigned long)d->tx_stall_ms);
    set_value(DIAG_STALLED, text, d->tx_stall_ms != 0u ? warning : normal);
    set_value(DIAG_BRACKET, (d->bracket_open ? "Yes" : "No"), normal);
    static const char *const resync_text[] = {"Idle", "Awaiting Service", "Awaiting answer"};
    set_value(DIAG_RESYNC, d->resync_phase < 3u ? resync_text[d->resync_phase] : "?",
              d->resync_phase != 0u ? warning : normal);

    // Rings. A dropped push is an event that no longer exists, so it outranks depth: red for that,
    // amber for a peak past half of what the ring can hold.
    const uint16_t usable = d->ring_capacity > 1u ? (uint16_t)(d->ring_capacity - 1u) : 1u;
    const uint16_t used[2] = {d->intent_used, d->inject_used};
    const uint16_t peak[2] = {d->intent_peak, d->inject_peak};
    for (unsigned i = 0; i < 2u; i++)
    {
        lv_snprintf(text, sizeof(text), "%u \xC2\xB7 %s %u", (unsigned)used[i], "peak", (unsigned)peak[i]);
        const bool deep = peak[i] * 2u > usable;
        set_value(DIAG_TO_CORE0 + i, text, deep ? warning : normal);

        ring_bar_t *bar = &s_ring_bar[i];
        if (bar->fill == NULL)
        {
            continue; // not on this page
        }
        const lv_coord_t fill_w = (lv_coord_t)((uint32_t)DIAG_INNER_W * (used[i] > usable ? usable : used[i]) / usable);
        if (fill_w != bar->fill_w)
        {
            bar->fill_w = fill_w;
            lv_obj_set_width(bar->fill, fill_w);
        }
        lv_coord_t peak_x = (lv_coord_t)((uint32_t)DIAG_INNER_W * (peak[i] > usable ? usable : peak[i]) / usable);
        peak_x = peak_x > DIAG_INNER_W - 3 ? DIAG_INNER_W - 3 : peak_x;
        if (peak_x != bar->peak_x)
        {
            bar->peak_x = peak_x;
            lv_obj_set_x(bar->peak, peak_x);
        }
        if (lv_obj_get_style_bg_color(bar->peak, LV_PART_MAIN).full != (deep ? warning : normal).full)
        {
            lv_obj_set_style_bg_color(bar->peak, deep ? warning : normal, LV_PART_MAIN);
        }
    }
    lv_snprintf(text, sizeof(text), "%u", (unsigned)d->ring_dropped);
    set_value(DIAG_RING_DROPPED, text, d->ring_dropped != 0u ? error : normal);
}

// GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8): what became of each press, on
// Core 1 (ui/main_screen.h) and then on Core 0 (pod_diag_event_t). Rows in the order the page builds
// them; a refusal or discard that is not zero shows amber. One table, so the page and its refresh
// cannot drift apart, and removing it is one block.
typedef enum
{
    GSRC_PROBE = 0, // offset into gesture_probe_t
    GSRC_DIAG,      // offset into pod_diag_event_t
    GSRC_CARD,      // a card title, no value
} gesture_src_t;

typedef struct
{
    const char *caption;
    gesture_src_t src;
    uint16_t offset;
    bool warn; // non-zero is worth noticing
    bool wide; // a uint32_t (gesture_probe_t), else a uint16_t (pod_diag_event_t)
} gesture_row_t;

#define GP(field, caption, warn) {caption, GSRC_PROBE, offsetof(gesture_probe_t, field), warn, true}
#define GD(field, caption, warn) {caption, GSRC_DIAG, offsetof(pod_diag_event_t, field), warn, false}
static const gesture_row_t s_gesture_rows[] = {
    {"Arc", GSRC_CARD, 0, false, false},
    GP(arc_presses, "Presses", false),
    GP(arc_begun, "Begun", false),
    GP(arc_uncontrollable, "Not controllable", true),
    GP(arc_ring_full, "Ring full", true),
    GP(arc_dead_gap, "Dead gap", false),
    GP(arc_hold_dropped, "Lock, moved early", false),
    GP(arc_press_lost, "Press lost", true),
    GP(deltas_refused, "Values dropped", true),
    {"Mute disc", GSRC_CARD, 0, false, false},
    GP(mute_presses, "Presses", false),
    GP(mute_begun, "Toggles", false),
    GP(mute_moved, "Moved", false),
    GP(mute_pulls, "Pulls", false),
    GP(mute_hold_short, "Lock, let go early", false),
    GP(mute_press_lost, "Press lost", true),
    GP(mute_uncontrollable, "Not controllable", true),
    GP(mute_ring_full, "Ring full", true),
    {"Core 0", GSRC_CARD, 0, false, false},
    GD(changes_sent, "Changes sent", false),
    GD(discarded_link, "Dropped, link", true),
    GD(discarded_suspended, "Dropped, suspend", true),
    GD(discarded_transfer, "Dropped, transfer", true),
    GD(discarded_unanswered, "Dropped, unanswered", true),
    GD(discarded_swallowed, "Dropped, swallowed", true),
};
#undef GP
#undef GD
#define GESTURE_ROWS (sizeof(s_gesture_rows) / sizeof(s_gesture_rows[0]))
// Every row but the three card titles has a label slot.
_Static_assert(GESTURE_ROWS - 3u == DIAG_GESTURE_LAST - DIAG_GESTURE_FIRST + 1u, "one label per gesture row");

static void refresh_gestures(const pod_diag_event_t *d)
{
    const gesture_probe_t *p = main_screen_gesture_probe();
    char text[16];
    unsigned slot = DIAG_GESTURE_FIRST;
    for (unsigned i = 0; i < GESTURE_ROWS; i++)
    {
        const gesture_row_t *r = &s_gesture_rows[i];
        if (r->src == GSRC_CARD)
        {
            continue;
        }
        const uint8_t *base = r->src == GSRC_PROBE ? (const uint8_t *)p : (const uint8_t *)d;
        uint32_t v;
        if (r->wide)
        {
            memcpy(&v, base + r->offset, sizeof(v));
        }
        else
        {
            uint16_t v16;
            memcpy(&v16, base + r->offset, sizeof(v16));
            v = v16;
        }
        lv_snprintf(text, sizeof(text), "%lu", (unsigned long)v);
        set_value(slot++, text, r->warn && v != 0u ? AURIS_STATUS_WARNING : AURIS_COLOR_ON_SURFACE);
    }
}

// Touch is this core's own (touch/ft6146.h), counted here and paused by the same Stop.
static void refresh_touch(void)
{
    char text[24];
    const ft6146_stats_t t = s_sample.touch;
    set_count(DIAG_INTERRUPTS, t.irq_count);
    set_count(DIAG_READS, t.reads);
    set_count(DIAG_EMPTY_READS, t.empty_reads);
    // Non-zero answers docs/pod/05-touch-interaction.md §5.4's open question: this part does
    // populate the event flag, and taps that would have been lost were rebuilt.
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)t.recovered);
    set_value(DIAG_RECOVERED, text, recorded(t.recovered != 0u ? AURIS_STATUS_OK : AURIS_COLOR_ON_SURFACE));
    lv_snprintf(text, sizeof(text), "%lu ms", (unsigned long)t.max_latency_ms);
    set_value(DIAG_WORST_LATENCY, text, recorded(AURIS_COLOR_ON_SURFACE));
    // A failed read is the bus misbehaving, not a gesture going wrong, so any at all is red.
    lv_snprintf(text, sizeof(text), "%lu", (unsigned long)t.failed_reads);
    set_value(DIAG_FAILED_READS, text, recorded(t.failed_reads != 0u ? AURIS_STATUS_ERROR : AURIS_COLOR_ON_SURFACE));
    // Read time is what Core 1 waits on the bus per read, in ms to two decimals (10 µs units).
    char num[16];
    const uint32_t attempts = t.reads + t.failed_reads;
    const uint32_t avg_us = attempts != 0u ? t.read_us_total / attempts : 0u;
    lv_snprintf(text, sizeof(text), "%s ms", fixed(num, sizeof(num), (int32_t)(avg_us / 10u), 2));
    set_value(DIAG_READ_AVG, text, recorded(AURIS_COLOR_ON_SURFACE));
    lv_snprintf(text, sizeof(text), "%s ms", fixed(num, sizeof(num), (int32_t)(t.read_us_max / 10u), 2));
    set_value(DIAG_READ_WORST, text, recorded(AURIS_COLOR_ON_SURFACE));
}

// One block of rows per frame class, in this order: frames, average, 95th, 99th, worst, touch.
enum
{
    FRAME_ROW_COUNT = 0,
    FRAME_ROW_AVG,
    FRAME_ROW_P95,
    FRAME_ROW_P99,
    FRAME_ROW_WORST,
    FRAME_ROW_TOUCH,
    FRAME_ROWS
};

_Static_assert(DIAG_FRAMES_UP - DIAG_FRAMES_DOWN == FRAME_ROWS, "a frame block is FRAME_ROWS rows");
_Static_assert(DIAG_CPU - DIAG_FRAMES_UP == FRAME_ROWS, "a frame block is FRAME_ROWS rows");

static void set_frame_ms(unsigned which, uint32_t ms_x10)
{
    char num[16];
    char text[24];
    lv_snprintf(text, sizeof(text), "%s ms", fixed(num, sizeof(num), (int32_t)ms_x10, 1));
    set_value(which, text, recorded(frame_color(ms_x10 * 100u)));
}

static void refresh_frame_block(unsigned base, const lv_port_frame_stats_t *f)
{
    char num[16];
    char text[32];
    set_count(base + FRAME_ROW_COUNT, f->frames);
    set_frame_ms(base + FRAME_ROW_AVG, f->avg_ms_x10);
    set_frame_ms(base + FRAME_ROW_P95, f->p95_ms * 10u);
    set_frame_ms(base + FRAME_ROW_P99, f->p99_ms * 10u);
    set_frame_ms(base + FRAME_ROW_WORST, f->max_ms * 10u);
    // Touch per frame, and its share of all the refresh time: what an asynchronous read gives back.
    const uint32_t per_frame_us = f->frames != 0u ? f->touch_us / f->frames : 0u;
    const uint32_t share_x10 = f->total_ms != 0u ? (uint32_t)((uint64_t)f->touch_us / f->total_ms) : 0u;
    lv_snprintf(text, sizeof(text), "%s ms, ", fixed(num, sizeof(num), (int32_t)(per_frame_us / 10u), 2));
    const size_t len = strlen(text);
    lv_snprintf(text + len, sizeof(text) - len, "%s%%", fixed(num, sizeof(num), (int32_t)share_x10, 1));
    set_value(base + FRAME_ROW_TOUCH, text, recorded(AURIS_COLOR_ON_SURFACE));
}

// Frames are this core's too (ui/lv_port.h), counted in LVGL's monitor callback.
static void refresh_frames(void)
{
    const lv_port_frame_stats_t *f = s_sample.frames;
    refresh_frame_block(DIAG_FRAMES_DOWN, &f[LV_PORT_FRAMES_TOUCHED]);
    refresh_frame_block(DIAG_FRAMES_UP, &f[LV_PORT_FRAMES_UNTOUCHED]);
}

// The draw profile (ui/lv_port.h's lv_port_draw_stats): one card per finger class, a column per
// frame-rate range — slow, mid, fast — and a row per kind of drawing, the costliest in the slowest
// range first, so the top row is the first thing to fix. A tap on either card cycles both through
// three views: ms per frame, share of the range's frame time, and the single worst frame.
//
// Kinds that measured negligible on every page share one row, Minor — images, layers, the ring mask,
// layout and Core 1's wait for delivery (all under 1 ms a scrolling frame, docs/pod/06-execution-budget.md
// §6.6) — so a kind that starts to cost shows there first. Masked time, part of the kinds' own time
// rather than a kind of its own, was ~0 everywhere and has no row.
enum
{
    DRAW_GROUP_RECT = 0,
    DRAW_GROUP_ROUNDED,
    DRAW_GROUP_GLYPHS,
    DRAW_GROUP_LABELS,
    DRAW_GROUP_SHAPES,
    DRAW_GROUP_STYLE,
    DRAW_GROUP_OTHER,
    DRAW_GROUP_MINOR,
    DRAW_GROUPS
};

static const uint8_t s_draw_group_of[LV_PORT_DRAW_KINDS] = {
    [LV_PORT_DRAW_RECT] = DRAW_GROUP_RECT,     [LV_PORT_DRAW_ROUNDED] = DRAW_GROUP_ROUNDED,
    [LV_PORT_DRAW_TEXT] = DRAW_GROUP_GLYPHS,   [LV_PORT_DRAW_LABEL] = DRAW_GROUP_LABELS,
    [LV_PORT_DRAW_IMAGE] = DRAW_GROUP_MINOR,   [LV_PORT_DRAW_SHAPE] = DRAW_GROUP_SHAPES,
    [LV_PORT_DRAW_LAYER] = DRAW_GROUP_MINOR,   [LV_PORT_DRAW_CUSTOM] = DRAW_GROUP_MINOR,
    [LV_PORT_DRAW_LAYOUT] = DRAW_GROUP_MINOR,  [LV_PORT_DRAW_STYLE] = DRAW_GROUP_STYLE,
    [LV_PORT_DRAW_WAIT] = DRAW_GROUP_MINOR,    [LV_PORT_DRAW_OTHER] = DRAW_GROUP_OTHER,
};
_Static_assert(LV_PORT_DRAW_KINDS == 12, "every draw kind has a group");

static const char *const s_draw_group_name[DRAW_GROUPS] = {
    "Rect", "Rounded", "Glyphs", "Labels", "Shapes", "Style", "Other", "Minor",
};

enum
{
    DRAW_ROW_FRAMES = 0,
    DRAW_ROW_TIME,
    DRAW_ROW_GROUP0,
    DRAW_ROW_CORE0 = DRAW_ROW_GROUP0 + DRAW_GROUPS,
    DRAW_ROW_OBJ_DRAWS,
    DRAW_ROW_STYLE_READS,
    DRAW_ROWS
};

enum
{
    DRAW_VIEW_MS = 0,
    DRAW_VIEW_SHARE,
    DRAW_VIEW_WORST,
    DRAW_VIEWS
};

#define DRAW_CELL_W 54

// What a draw card carries in its user data: a tap on it is a tap on the card.
#define DRAW_CARD_TAP 1u

static lv_obj_t *s_draw_view_label[2];
static lv_obj_t *s_draw_caption[2][DRAW_ROWS];
static lv_obj_t *s_draw_cell[2][DRAW_ROWS][LV_PORT_RANGES];
static uint8_t s_draw_view;

// A count per frame: as is up to 9999, then in thousands with one decimal.
static const char *draw_count(char *out, size_t size, uint64_t n)
{
    if (n < 10000u)
    {
        lv_snprintf(out, size, "%lu", (unsigned long)n);
    }
    else
    {
        char num[12];
        lv_snprintf(out, size, "%sk", fixed(num, sizeof(num), (int32_t)((n + 50u) / 100u), 1));
    }
    return out;
}

// µs as ms with one decimal.
static const char *draw_ms(char *out, size_t size, uint64_t us)
{
    return fixed(out, size, (int32_t)((us + 50u) / 100u), 1);
}

// part of whole, as a percentage with no decimals.
static const char *draw_pct(char *out, size_t size, uint64_t part, uint64_t whole)
{
    lv_snprintf(out, size, "%lu%%", (unsigned long)(whole != 0u ? (part * 100u + whole / 2u) / whole : 0u));
    return out;
}

// The kinds' times summed into their groups.
static void draw_group_sum(uint64_t out[DRAW_GROUPS], const uint64_t *kinds64, const uint32_t *kinds32)
{
    memset(out, 0, DRAW_GROUPS * sizeof(out[0]));
    for (unsigned k = 0; k < LV_PORT_DRAW_KINDS; k++)
    {
        out[s_draw_group_of[k]] += kinds64 != NULL ? kinds64[k] : kinds32[k];
    }
}

static void refresh_draw_card(unsigned card, const lv_port_draw_stats_t *st)
{
    char v[16];
    const lv_color_t normal = recorded(AURIS_COLOR_ON_SURFACE);
    const bool worst = s_draw_view == DRAW_VIEW_WORST;
    // In the worst-frame view the one frame fills its own range's column; the others show a dash.
    unsigned worst_range = LV_PORT_RANGES;
    if (worst && st->worst.frame_us != 0u)
    {
        worst_range = st->worst.frame_us > LV_PORT_RANGE_SLOW_US   ? LV_PORT_RANGE_SLOW
                      : st->worst.frame_us < LV_PORT_RANGE_FAST_US ? LV_PORT_RANGE_FAST
                                                                   : LV_PORT_RANGE_MID;
    }

    static const char *const view_name[DRAW_VIEWS] = {"ms per frame", "share of frame time", "worst frame, ms"};
    set_label(s_draw_view_label[card], view_name[s_draw_view], AURIS_COLOR_CAPTION);

    uint64_t group_us[LV_PORT_RANGES][DRAW_GROUPS];
    for (unsigned r = 0; r < LV_PORT_RANGES; r++)
    {
        draw_group_sum(group_us[r], st->range[r].kind_us, NULL);
    }
    uint64_t worst_us[DRAW_GROUPS];
    draw_group_sum(worst_us, NULL, st->worst.kind_us);

    // The groups, costliest first by the slowest range that has frames (or by the worst frame).
    unsigned by = LV_PORT_RANGE_SLOW;
    while (by + 1u < LV_PORT_RANGES && st->range[by].frames == 0u)
    {
        by++;
    }
    const uint64_t *key = worst ? worst_us : group_us[by];
    unsigned order[DRAW_GROUPS];
    for (unsigned g = 0; g < DRAW_GROUPS; g++)
    {
        order[g] = g;
    }
    for (unsigned i = 1; i < DRAW_GROUPS; i++) // insertion sort, descending
    {
        const unsigned o = order[i];
        unsigned j = i;
        while (j > 0u && key[order[j - 1u]] < key[o])
        {
            order[j] = order[j - 1u];
            j--;
        }
        order[j] = o;
    }
    for (unsigned i = 0; i < DRAW_GROUPS; i++)
    {
        set_label(s_draw_caption[card][DRAW_ROW_GROUP0 + i], s_draw_group_name[order[i]], AURIS_COLOR_CAPTION);
    }

    uint32_t all_frames = 0;
    for (unsigned r = 0; r < LV_PORT_RANGES; r++)
    {
        all_frames += st->range[r].frames;
    }

    for (unsigned r = 0; r < LV_PORT_RANGES; r++)
    {
        const lv_port_draw_range_t *rg = &st->range[r];
        if (worst ? r != worst_range : rg->frames == 0u)
        {
            for (unsigned row = 0; row < DRAW_ROWS; row++)
            {
                set_label(s_draw_cell[card][row][r], "-", normal);
            }
            continue;
        }

        if (worst)
        {
            set_label(s_draw_cell[card][DRAW_ROW_FRAMES][r], "1", normal);
            set_label(s_draw_cell[card][DRAW_ROW_TIME][r], draw_ms(v, sizeof(v), st->worst.frame_us),
                      recorded(frame_color(st->worst.frame_us)));
            for (unsigned i = 0; i < DRAW_GROUPS; i++)
            {
                set_label(s_draw_cell[card][DRAW_ROW_GROUP0 + i][r], draw_ms(v, sizeof(v), worst_us[order[i]]), normal);
            }
            set_label(s_draw_cell[card][DRAW_ROW_CORE0][r], draw_ms(v, sizeof(v), st->worst.core0_us), normal);
            set_label(s_draw_cell[card][DRAW_ROW_OBJ_DRAWS][r], draw_count(v, sizeof(v), st->worst.obj_draws), normal);
            set_label(s_draw_cell[card][DRAW_ROW_STYLE_READS][r], draw_count(v, sizeof(v), st->worst.style_reads),
                      normal);
            continue;
        }

        const uint64_t avg_us = rg->frame_us / rg->frames;
        if (s_draw_view == DRAW_VIEW_SHARE)
        {
            set_label(s_draw_cell[card][DRAW_ROW_FRAMES][r], draw_pct(v, sizeof(v), rg->frames, all_frames), normal);
        }
        else
        {
            lv_snprintf(v, sizeof(v), "%lu", (unsigned long)rg->frames);
            set_label(s_draw_cell[card][DRAW_ROW_FRAMES][r], v, normal);
        }
        set_label(s_draw_cell[card][DRAW_ROW_TIME][r], draw_ms(v, sizeof(v), avg_us),
                  recorded(frame_color((uint32_t)avg_us)));
        for (unsigned i = 0; i < DRAW_GROUPS; i++)
        {
            const uint64_t us = group_us[r][order[i]];
            set_label(s_draw_cell[card][DRAW_ROW_GROUP0 + i][r],
                      s_draw_view == DRAW_VIEW_SHARE ? draw_pct(v, sizeof(v), us, rg->frame_us)
                                                     : draw_ms(v, sizeof(v), us / rg->frames),
                      normal);
        }
        // Core 0 runs alongside, so its share of this core's frame time means nothing either: ms.
        set_label(s_draw_cell[card][DRAW_ROW_CORE0][r], draw_ms(v, sizeof(v), rg->core0_us / rg->frames), normal);
        // Counts stay per frame in every view: a share of them means nothing.
        set_label(s_draw_cell[card][DRAW_ROW_OBJ_DRAWS][r], draw_count(v, sizeof(v), rg->obj_draws / rg->frames),
                  normal);
        set_label(s_draw_cell[card][DRAW_ROW_STYLE_READS][r],
                  draw_count(v, sizeof(v), rg->style_reads / rg->frames), normal);
    }
}

static void refresh_draw(void)
{
    const lv_port_draw_stats_t *st = s_sample.draw;
    refresh_draw_card(0, &st[LV_PORT_FRAMES_TOUCHED]);
    refresh_draw_card(1, &st[LV_PORT_FRAMES_UNTOUCHED]);
}

// The line under every page's title: empty while live and recording, so it says something only when
// the figures are not moving. Frozen beats stopped: a frozen page shows nothing live at all.
static void refresh_mode(void)
{
    set_label(s_dev_mode, s_frozen ? "Frozen" : (pod_diag_recording() ? "" : "Recording stopped"),
              AURIS_STATUS_WARNING);
}

static void dev_refresh(lv_timer_t *timer)
{
    (void)timer;
    refresh_mode();
    switch (s_dev_page)
    {
    case DEV_PAGE_LINK:
        if (!s_frozen)
        {
            sample_link();
            sample_core0();
        }
        refresh_status(&s_sample.state);
        refresh_link(&s_sample.state);
        refresh_core0(&s_sample.diag);
        refresh_usb_bus();
        break;
    case DEV_PAGE_INPUT:
        if (!s_frozen)
        {
            sample_input();
        }
        refresh_touch();
        refresh_frames();
        break;
    case DEV_PAGE_DRAW:
        if (!s_frozen)
        {
            sample_draw();
        }
        refresh_draw();
        break;
    case DEV_PAGE_SYSTEM:
        if (!s_frozen)
        {
            sample_core0();
            if (s_diag_ticks == 0u)
            {
                sample_chip();
            }
        }
        s_diag_ticks = (uint8_t)((s_diag_ticks + 1u) % DEV_CHIP_EVERY);
        refresh_core0(&s_sample.diag);
        chip_refresh();
        break;
    case DEV_PAGE_GESTURES:
        if (!s_frozen)
        {
            sample_core0();
        }
        refresh_gestures(&s_sample.diag);
        break;
    }
}

bool dev_tools_frozen(void)
{
    return s_frozen;
}

void dev_tools_toggle_freeze(void)
{
    s_frozen = !s_frozen;
    if (s_frozen)
    {
        // Every source at once, so a page opened while frozen shows this same moment.
        sample_link();
        sample_core0();
        sample_input();
        sample_draw();
        sample_chip();
        s_sample.now_ms = to_ms_since_boot(get_absolute_time());
    }
}
bool dev_tools_recording(void)
{
    return pod_diag_recording();
}

void dev_tools_toggle_recording(void)
{
    pod_render_state_event_t state;
    pod_state_mailbox_read(&state);
    if (pod_diag_recording())
    {
        s_stopped_at_ms = to_ms_since_boot(get_absolute_time());
        s_confirm_stop_seq = state.confirm_seq;
        pod_diag_set_recording(false);
    }
    else
    {
        // Whatever was confirmed while stopped is not counted.
        s_confirm_base += state.confirm_seq - s_confirm_stop_seq;
        pod_diag_set_recording(true);
    }
}

void dev_tools_reset(void)
{
    // Everything recorded starts again from zero. Core 0's figures clear at its next wake, which the
    // request itself causes; the touch counters, the frame times with the draw profile, and the
    // confirmations baseline are this core's and clear now. The tap on Reset is itself a touch, so the
    // touch figures start again from that one.
    pod_render_state_event_t state;
    pod_state_mailbox_read(&state);
    pod_diag_request_reset();
    ft6146_reset_stats();
    lv_port_frame_stats_reset();
    main_screen_gesture_probe_reset(); // GESTURE PROBE: Core 1's half; Core 0 clears its own
    s_confirm_base = state.confirm_seq;
    s_confirm_stop_seq = state.confirm_seq;
    s_stopped_at_ms = to_ms_since_boot(get_absolute_time());
}

void dev_tools_tap(uintptr_t data)
{
    if (s_dev_page == DEV_PAGE_DRAW && data == DRAW_CARD_TAP)
    {
        s_draw_view = (uint8_t)((s_draw_view + 1u) % DRAW_VIEWS);
        refresh_draw();
    }
}

// The page's column: what owns the timer and the label pointers below.
static lv_obj_t *s_dev_col;

// The timer and the label pointers live exactly as long as the page: deleting it, by whichever path,
// stops the one and forgets the others. A closed page is deleted asynchronously, so by then the hub
// may already have opened the next one: only the current page's deletion clears anything.
static void dev_page_deleted(lv_event_t *e)
{
    if (lv_event_get_target(e) != s_dev_col)
    {
        return;
    }
    s_dev_col = NULL;
    if (s_dev_timer != NULL)
    {
        lv_timer_del(s_dev_timer);
        s_dev_timer = NULL;
    }
    memset(s_diag_value, 0, sizeof(s_diag_value));
    memset(s_ring_bar, 0, sizeof(s_ring_bar));
    s_dev_state = NULL;
    s_dev_mode = NULL;
}

static lv_obj_t *diag_card(lv_obj_t *col, const char *title)
{
    lv_obj_t *card = bench_card(col);
    lv_obj_set_width(card, DIAG_CARD_W);
    lv_obj_t *t = bench_text(card, &auris_text_18, BENCH_SECTION_COLOR, title);
    lv_obj_set_style_pad_bottom(t, 2, LV_PART_MAIN);
    return card;
}

// One "caption ........ value" line; returns the value label.
static lv_obj_t *diag_row(lv_obj_t *card, const char *caption)
{
    lv_obj_t *row = settings_bare_obj(card);
    lv_obj_set_size(row, DIAG_INNER_W, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(row, LV_FLEX_FLOW_ROW);
    lv_obj_set_flex_align(row, LV_FLEX_ALIGN_SPACE_BETWEEN, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
    lv_obj_add_flag(row, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(row, LV_OBJ_FLAG_CLICKABLE);
    bench_text(row, &auris_text_18, AURIS_COLOR_CAPTION, caption);
    return bench_text(row, &auris_text_18, AURIS_COLOR_ON_SURFACE, "-");
}

// A ring's occupancy as a bar under its row: a track the width of the row, the live fill, and a
// thin marker at the high-water mark. Display only.
static void ring_bar(lv_obj_t *card, ring_bar_t *bar)
{
    lv_obj_t *track = settings_bare_obj(card);
    lv_obj_set_size(track, DIAG_INNER_W, RING_BAR_H);
    lv_obj_set_style_radius(track, RING_BAR_H / 2, LV_PART_MAIN);
    lv_obj_set_style_bg_color(track, AURIS_COLOR_PANEL_BUTTON, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(track, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_set_style_clip_corner(track, true, LV_PART_MAIN);
    lv_obj_add_flag(track, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(track, LV_OBJ_FLAG_CLICKABLE);

    bar->fill = settings_bare_obj(track);
    lv_obj_set_size(bar->fill, 0, RING_BAR_H);
    lv_obj_set_style_bg_color(bar->fill, AURIS_COLOR_ON_SURFACE, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(bar->fill, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_clear_flag(bar->fill, LV_OBJ_FLAG_CLICKABLE);

    bar->peak = settings_bare_obj(track);
    lv_obj_set_size(bar->peak, 3, RING_BAR_H);
    lv_obj_set_style_bg_color(bar->peak, AURIS_COLOR_ON_SURFACE, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(bar->peak, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_clear_flag(bar->peak, LV_OBJ_FLAG_CLICKABLE);

    bar->fill_w = 0;
    bar->peak_x = 0;
}

// One draw-profile line: a caption, then a right-aligned cell per range. Returns the caption.
static lv_obj_t *draw_row(lv_obj_t *card, const char *caption, lv_color_t color, lv_obj_t *cells[LV_PORT_RANGES],
                          const char *const values[LV_PORT_RANGES])
{
    lv_obj_t *row = settings_bare_obj(card);
    lv_obj_set_size(row, DIAG_INNER_W, LV_SIZE_CONTENT);
    lv_obj_set_flex_flow(row, LV_FLEX_FLOW_ROW);
    lv_obj_set_flex_align(row, LV_FLEX_ALIGN_START, LV_FLEX_ALIGN_CENTER, LV_FLEX_ALIGN_CENTER);
    lv_obj_add_flag(row, LV_OBJ_FLAG_EVENT_BUBBLE);
    lv_obj_clear_flag(row, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_t *cap = bench_text(row, &auris_text_18, AURIS_COLOR_CAPTION, caption);
    lv_obj_set_flex_grow(cap, 1);
    for (unsigned r = 0; r < LV_PORT_RANGES; r++)
    {
        lv_obj_t *cell = bench_text(row, &auris_text_18, color, values != NULL ? values[r] : "-");
        lv_obj_set_width(cell, DRAW_CELL_W);
        lv_obj_set_style_text_align(cell, LV_TEXT_ALIGN_RIGHT, LV_PART_MAIN);
        if (cells != NULL)
        {
            cells[r] = cell;
        }
    }
    return cap;
}

// The card itself is the tap target: its rows do not take touches, so a tap anywhere on it lands here.
static void draw_card_build(lv_obj_t *card, unsigned c)
{
    lv_obj_add_flag(card, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_set_user_data(card, (void *)(uintptr_t)DRAW_CARD_TAP);
    s_draw_view_label[c] = bench_text(card, &auris_text_18, AURIS_COLOR_CAPTION, "");

    static const char *const ranges[LV_PORT_RANGES] = {"Slow", "Mid", "Fast"};
    draw_row(card, "", BENCH_SECTION_COLOR, NULL, ranges);
    s_draw_caption[c][DRAW_ROW_FRAMES] = draw_row(card, "Frames", AURIS_COLOR_ON_SURFACE, s_draw_cell[c][DRAW_ROW_FRAMES], NULL);
    s_draw_caption[c][DRAW_ROW_TIME] = draw_row(card, "Frame", AURIS_COLOR_ON_SURFACE, s_draw_cell[c][DRAW_ROW_TIME], NULL);
    for (unsigned g = 0; g < DRAW_GROUPS; g++)
    {
        s_draw_caption[c][DRAW_ROW_GROUP0 + g] = draw_row(card, s_draw_group_name[g], AURIS_COLOR_ON_SURFACE,
                                                          s_draw_cell[c][DRAW_ROW_GROUP0 + g], NULL);
    }
    s_draw_caption[c][DRAW_ROW_CORE0] =
        draw_row(card, "Core 0", AURIS_COLOR_ON_SURFACE, s_draw_cell[c][DRAW_ROW_CORE0], NULL);
    s_draw_caption[c][DRAW_ROW_OBJ_DRAWS] =
        draw_row(card, "Objects", AURIS_COLOR_ON_SURFACE, s_draw_cell[c][DRAW_ROW_OBJ_DRAWS], NULL);
    s_draw_caption[c][DRAW_ROW_STYLE_READS] =
        draw_row(card, "Lookups", AURIS_COLOR_ON_SURFACE, s_draw_cell[c][DRAW_ROW_STYLE_READS], NULL);
}

static void build_link(lv_obj_t *col)
{
    // The headline: one word in its status colour.
    s_dev_state = settings_text_label(col, &auris_text_24, AURIS_STATUS_NEUTRAL);
    lv_label_set_text(s_dev_state, "");

    lv_obj_t *link = diag_card(col, "Link");
    s_diag_value[DIAG_SYNC] = diag_row(link, "Sync");
    s_diag_value[DIAG_FLAGS] = diag_row(link, "Flags");
    s_diag_value[DIAG_VOLUME] = diag_row(link, "Volume");
    s_diag_value[DIAG_MUTED] = diag_row(link, "Muted");
    s_diag_value[DIAG_CONFIRMATIONS] = diag_row(link, "Confirmations");
    s_diag_value[DIAG_LAST_MESSAGE] = diag_row(link, "Last message");
    s_diag_value[DIAG_LAST_MESSAGE_AGE] = diag_row(link, "Elapsed");
    s_diag_value[DIAG_RECEIVED] = diag_row(link, "Received");

    lv_obj_t *sending = diag_card(col, "Sending");
    s_diag_value[DIAG_DROPPED_SESSION] = diag_row(sending, "Lost, session");
    s_diag_value[DIAG_DROPPED_BOOT] = diag_row(sending, "Lost, total");
    s_diag_value[DIAG_QUEUED] = diag_row(sending, "Queued");
    s_diag_value[DIAG_STALLED] = diag_row(sending, "In flight for");
    s_diag_value[DIAG_BRACKET] = diag_row(sending, "Change open");
    s_diag_value[DIAG_RESYNC] = diag_row(sending, "Resync");

    lv_obj_t *usb = diag_card(col, "USB bus");
    s_diag_value[DIAG_USB_LAST] = diag_row(usb, "Last event");
    s_diag_value[DIAG_USB_SINCE] = diag_row(usb, "Elapsed");
    s_diag_value[DIAG_USB_MOUNTS] = diag_row(usb, "Mounted");
    s_diag_value[DIAG_USB_UNMOUNTS] = diag_row(usb, "Unmounted");
    s_diag_value[DIAG_USB_SUSPENDS] = diag_row(usb, "Suspended");
    s_diag_value[DIAG_USB_RESUMES] = diag_row(usb, "Resumed");
}

static void build_input(lv_obj_t *col)
{
    lv_obj_t *touch = diag_card(col, "Touch");
    s_diag_value[DIAG_INTERRUPTS] = diag_row(touch, "Interrupts");
    s_diag_value[DIAG_READS] = diag_row(touch, "Reads");
    s_diag_value[DIAG_EMPTY_READS] = diag_row(touch, "Empty reads");
    s_diag_value[DIAG_RECOVERED] = diag_row(touch, "Recovered taps");
    s_diag_value[DIAG_WORST_LATENCY] = diag_row(touch, "Worst latency");
    s_diag_value[DIAG_FAILED_READS] = diag_row(touch, "Failed reads");
    s_diag_value[DIAG_READ_AVG] = diag_row(touch, "Read time");
    s_diag_value[DIAG_READ_WORST] = diag_row(touch, "Slowest read");

    static const char *const frame_captions[FRAME_ROWS] = {"Frames", "Average", "95th", "99th", "Worst", "Touch reads"};
    lv_obj_t *down = diag_card(col, "Frames, finger down");
    lv_obj_t *up = diag_card(col, "Frames, finger up");
    for (unsigned i = 0; i < FRAME_ROWS; i++)
    {
        s_diag_value[DIAG_FRAMES_DOWN + i] = diag_row(down, frame_captions[i]);
    }
    for (unsigned i = 0; i < FRAME_ROWS; i++)
    {
        s_diag_value[DIAG_FRAMES_UP + i] = diag_row(up, frame_captions[i]);
    }
}

static void build_draw(lv_obj_t *col)
{
    static const char *const titles[2] = {"Finger down", "Finger up"};
    for (unsigned c = 0; c < 2u; c++)
    {
        draw_card_build(diag_card(col, titles[c]), c);
    }
}

static void build_system(lv_obj_t *col)
{
    lv_obj_t *cpu = diag_card(col, "Processor");
    s_diag_value[DIAG_CPU] = diag_row(cpu, "CPU clock");
    s_diag_value[DIAG_VOLTAGE] = diag_row(cpu, "Core voltage");
    s_diag_value[DIAG_UPTIME] = diag_row(cpu, "Uptime");
    s_diag_value[DIAG_RESET] = diag_row(cpu, "Last reset");
    s_diag_value[DIAG_HANG] = diag_row(cpu, "Watchdog caught");

    lv_obj_t *clocks = diag_card(col, "Clocks");
    s_diag_value[DIAG_USB] = diag_row(clocks, "USB");
    s_diag_value[DIAG_FLASH] = diag_row(clocks, "Flash");
    s_diag_value[DIAG_BUS] = diag_row(clocks, "Display bus");

    lv_obj_t *mem = diag_card(col, "Memory");
    s_diag_value[DIAG_HEAP] = diag_row(mem, "UI heap");
    s_diag_value[DIAG_FRAG] = diag_row(mem, "Fragmentation");
    s_diag_value[DIAG_STACK1] = diag_row(mem, "Core 1 stack");

    lv_obj_t *temp = diag_card(col, "Chip temperature");
    s_diag_value[DIAG_TEMP_NOW] = diag_row(temp, "Now");
    s_diag_value[DIAG_TEMP_BOOT] = diag_row(temp, "Overall peak");
    s_diag_value[DIAG_TEMP_AVG5] = diag_row(temp, "5 min average");
    s_diag_value[DIAG_TEMP_PEAK5] = diag_row(temp, "5 min peak");

    lv_obj_t *rings = diag_card(col, "Core rings");
    s_diag_value[DIAG_TO_CORE0] = diag_row(rings, "To core 0");
    ring_bar(rings, &s_ring_bar[0]);
    s_diag_value[DIAG_TO_CORE1] = diag_row(rings, "To core 1");
    ring_bar(rings, &s_ring_bar[1]);
    s_diag_value[DIAG_RING_DROPPED] = diag_row(rings, "Lost");
}

// GESTURE PROBE (temporary, docs/pod/08-open-product-decisions.md §8).
static void build_gestures(lv_obj_t *col)
{
    lv_obj_t *card = NULL;
    unsigned slot = DIAG_GESTURE_FIRST;
    for (unsigned i = 0; i < GESTURE_ROWS; i++)
    {
        const gesture_row_t *r = &s_gesture_rows[i];
        if (r->src == GSRC_CARD)
        {
            card = diag_card(col, r->caption);
            continue;
        }
        s_diag_value[slot++] = diag_row(card, r->caption);
    }
}

void dev_tools_build(dev_page_t page)
{
    static const char *const titles[] = {
        [DEV_PAGE_LINK] = "Link", [DEV_PAGE_INPUT] = "Input", [DEV_PAGE_DRAW] = "Draw time",
        [DEV_PAGE_SYSTEM] = "System", [DEV_PAGE_GESTURES] = "Gestures",
    };
    // A page closed moments ago may still be waiting for its deletion; its timer goes now.
    if (s_dev_timer != NULL)
    {
        lv_timer_del(s_dev_timer);
        s_dev_timer = NULL;
    }
    memset(s_diag_value, 0, sizeof(s_diag_value));
    memset(s_ring_bar, 0, sizeof(s_ring_bar));
    s_dev_state = NULL;

    s_dev_page = page;
    lv_obj_t *col = settings_page_column(10);
    s_dev_col = col;
    lv_obj_t *title = settings_text_label(col, &auris_text_24, AURIS_COLOR_ON_SURFACE);
    lv_label_set_text(title, titles[page]);
    s_dev_mode = settings_text_label(col, &auris_text_18, AURIS_STATUS_WARNING);
    lv_label_set_text(s_dev_mode, "");
    lv_obj_set_style_pad_bottom(s_dev_mode, 4, LV_PART_MAIN);

    switch (page)
    {
    case DEV_PAGE_LINK:
        build_link(col);
        break;
    case DEV_PAGE_INPUT:
        build_input(col);
        break;
    case DEV_PAGE_DRAW:
        build_draw(col);
        break;
    case DEV_PAGE_SYSTEM:
        build_system(col);
        break;
    case DEV_PAGE_GESTURES:
        build_gestures(col);
        break;
    }

    // On the page's column, not on one of its cards: a card can be added, moved or removed without
    // the timer losing its owner, which is how it once outlived the page and wrote into freed labels.
    // LVGL sends DELETE to the column before freeing its children, so no refresh can land between.
    lv_obj_add_event_cb(col, dev_page_deleted, LV_EVENT_DELETE, NULL);

    s_diag_ticks = 0;
    dev_refresh(NULL);
    s_dev_timer = lv_timer_create(dev_refresh, DEV_REFRESH_MS, NULL);

    settings_page_scroll_if_tall(col);
}

