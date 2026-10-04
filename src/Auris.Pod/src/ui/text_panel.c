#include "ui/text_panel.h"

#include <string.h>

#include "display/co5300.h"
#include "ui/font6x7.h"

#define TEXT_SCALE 3
#define CELL_W (FONT_CELL_W * TEXT_SCALE) // 24
#define CELL_H (FONT_CELL_H * TEXT_SCALE) // 24

#define BAND_W (TEXT_PANEL_COLS * CELL_W) // 384
#define BAND_H CELL_H                     // 24
#define BAND_PIXELS (BAND_W * BAND_H)

// The grid is centred, and its width is bounded by the CHORD at its outermost row, not by the
// panel's 466 px diameter (docs/pod/04-display-rendering.md §4.5). The top row's upper edge sits 121 px above centre, where the
// visible chord is ~398 px — so 384 px of text fits with room to spare, and a wider grid would
// start losing its first and last characters into the bezel.
// Centred, then rounded DOWN to an even origin for the 2-pixel addressing rule below.
#define BAND_X0 (((CO5300_WIDTH - BAND_W) / 2) & ~1)                    // 40
#define GRID_Y0 (((CO5300_HEIGHT - TEXT_PANEL_ROWS * CELL_H) / 2) & ~1) // 112

// The panel addresses in 2-pixel units (docs/pod/04-display-rendering.md §4.3). These hold for every row by construction, but they
// are exactly the kind of constraint that survives until someone retunes a constant, so the
// compiler checks them rather than a comment asking nicely.
_Static_assert((BAND_X0 & 1) == 0, "window x1 must be even");
_Static_assert(((BAND_X0 + BAND_W - 1) & 1) == 1, "window x2 must be odd");
_Static_assert((GRID_Y0 & 1) == 0, "window y1 must be even");
_Static_assert((CELL_H & 1) == 0, "row pitch must keep y1 even and y2 odd on every row");

static uint16_t s_band[2][BAND_PIXELS];
static uint8_t s_band_index;

// What the panel is currently showing, per row. The comparison against this is the entire
// dirty-tracking scheme: no invalidation list, no timers, no repaint of anything that did not
// change.
static char s_shown[TEXT_PANEL_ROWS][TEXT_PANEL_COLS];
static uint16_t s_shown_color[TEXT_PANEL_ROWS];

static char s_staged[TEXT_PANEL_ROWS][TEXT_PANEL_COLS];
static uint16_t s_staged_color[TEXT_PANEL_ROWS];
static uint8_t s_dirty[TEXT_PANEL_ROWS];

static void render_row(uint16_t *dst, const char *text, uint16_t color)
{
    // Each font row is rasterized once and then replicated TEXT_SCALE times by a straight copy.
    // Expanding every output row from the glyph bits instead would do the same bit-testing work
    // three times over for an identical result.
    for (uint32_t fy = 0; fy < FONT_CELL_H; fy++)
    {
        uint16_t *line = dst + (size_t)(fy * TEXT_SCALE) * BAND_W;
        uint32_t x = 0;

        for (uint32_t col = 0; col < TEXT_PANEL_COLS; col++)
        {
            const uint8_t bits = font6x7_glyph(text[col])[fy];
            for (int bit = 7; bit >= 0; bit--)
            {
                const uint16_t px = ((bits >> bit) & 1u) ? color : 0u;
                line[x++] = px;
                line[x++] = px;
                line[x++] = px;
            }
        }

        for (uint32_t s = 1; s < TEXT_SCALE; s++)
        {
            memcpy(dst + (size_t)(fy * TEXT_SCALE + s) * BAND_W, line, (size_t)BAND_W * 2u);
        }
    }
}

static co5300_area_t row_area(uint8_t row)
{
    const uint16_t y1 = (uint16_t)(GRID_Y0 + row * CELL_H);
    co5300_area_t area = {
        .x1 = BAND_X0,
        .y1 = y1,
        .x2 = BAND_X0 + BAND_W - 1,
        .y2 = (uint16_t)(y1 + CELL_H - 1),
    };
    return area;
}

void text_panel_init(void (*beat)(void))
{
    co5300_init(beat);

    const co5300_area_t full = {.x1 = 0, .y1 = 0, .x2 = CO5300_WIDTH - 1, .y2 = CO5300_HEIGHT - 1};
    co5300_clear_begin(&full);
    co5300_wait();

    co5300_set_brightness_raw(0xBA); // 70% under the vendor mapping this used to go through

    for (uint8_t row = 0; row < TEXT_PANEL_ROWS; row++)
    {
        memset(s_staged[row], ' ', TEXT_PANEL_COLS);
        // Deliberately NOT blanked to match: a freshly cleared panel shows black, and seeding the
        // shadow with something no row can equal is what makes the first flush paint everything
        // without needing a "first time" flag.
        memset(s_shown[row], '\0', TEXT_PANEL_COLS);
        s_staged_color[row] = TEXT_WHITE;
        s_shown_color[row] = 0;
        s_dirty[row] = 1;
    }
    s_band_index = 0;
}

void text_panel_set_row(uint8_t row, const char *text, uint16_t color)
{
    if (row >= TEXT_PANEL_ROWS)
    {
        return;
    }

    char padded[TEXT_PANEL_COLS];
    uint8_t i = 0;
    while (i < TEXT_PANEL_COLS && text[i] != '\0')
    {
        padded[i] = text[i];
        i++;
    }
    while (i < TEXT_PANEL_COLS)
    {
        padded[i++] = ' ';
    }

    // Staged unconditionally, with the comparison deciding only whether it needs painting. The
    // shorter version — stage only when it differs — leaves a row that was staged and then
    // re-staged with the currently-shown text holding the older staged content behind a dirty
    // flag nobody clears.
    memcpy(s_staged[row], padded, TEXT_PANEL_COLS);
    s_staged_color[row] = color;
    s_dirty[row] =
        (memcmp(padded, s_shown[row], TEXT_PANEL_COLS) != 0 || color != s_shown_color[row]) ? 1u : 0u;
}

void text_panel_flush(void)
{
    uint8_t in_flight = 0;

    for (uint8_t row = 0; row < TEXT_PANEL_ROWS; row++)
    {
        if (!s_dirty[row])
        {
            continue;
        }

        uint16_t *buf = s_band[s_band_index];
        render_row(buf, s_staged[row], s_staged_color[row]);

        // The wait happens here rather than before rendering: that gap is the overlap. The
        // previous row is on the wire for the whole time this one is being rasterized.
        if (in_flight)
        {
            co5300_wait();
        }

        const co5300_area_t area = row_area(row);
        co5300_flush_begin(&area, buf);
        in_flight = 1;
        s_band_index ^= 1u;

        memcpy(s_shown[row], s_staged[row], TEXT_PANEL_COLS);
        s_shown_color[row] = s_staged_color[row];
        s_dirty[row] = 0;
    }

    if (in_flight)
    {
        co5300_wait();
    }
}

uint8_t text_append_str(char *dst, uint8_t pos, uint8_t cap, const char *src)
{
    while (*src != '\0' && pos < cap)
    {
        dst[pos++] = *src++;
    }
    if (pos < cap)
    {
        dst[pos] = '\0';
    }
    return pos;
}

uint8_t text_append_char(char *dst, uint8_t pos, uint8_t cap, char c)
{
    if (pos < cap)
    {
        dst[pos++] = c;
    }
    if (pos < cap)
    {
        dst[pos] = '\0';
    }
    return pos;
}

uint8_t text_append_u32(char *dst, uint8_t pos, uint8_t cap, uint32_t value)
{
    char digits[10];
    uint8_t n = 0;

    do
    {
        digits[n++] = (char)('0' + (value % 10u));
        value /= 10u;
    } while (value != 0u && n < sizeof(digits));

    while (n > 0 && pos < cap)
    {
        dst[pos++] = digits[--n];
    }
    if (pos < cap)
    {
        dst[pos] = '\0';
    }
    return pos;
}
