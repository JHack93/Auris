// A fixed-grid text surface on the round panel: 10 rows of 16 uppercase characters, drawn
// straight to the CO5300 with no widget toolkit under it.
//
// Why not LVGL, which is already the plan for the real UI (docs/pod/04-display-rendering.md §4.4): this surface exists to be
// readable when other things are broken. A diagnostic that runs on the largest subsystem in the
// build reports "healthy" exactly when the build is healthy, which is the same objection that
// ruled out a USB debug channel for this job. It is also a fraction of the cost — no heap, no
// timer, no draw pipeline, ~37 KB of band buffers and a 512-byte font — and it throws nothing
// away, because LVGL will sit on the same display/ driver layer when the real widgets arrive.
//
// Core 1 only.
#pragma once

#include <stdint.h>

#define TEXT_PANEL_COLS 16
#define TEXT_PANEL_ROWS 10

// The panel takes RGB565 MSB-first, and the buffer is a little-endian uint16_t array written to
// the bus as raw bytes — so every colour is stored byte-swapped. This macro is the one place that
// happens, leaving the constants below readable as ordinary RGB565.
//
// Confirmed on hardware 2026-09-19 from four colours at once: green rendered as red, amber as
// blue, mid-grey as near-black, white unchanged — all exactly a byte swap, and agreeing with the
// vendor LVGL port's own LV_COLOR_16_SWAP=1. The earlier reading of the P0 bring-up (which
// appeared to show a plain ordering) was a misreading of a test that only ever checked that three
// colours differed, not which was which.
#define TEXT_RGB565(v) ((uint16_t)((((v) & 0x00ffu) << 8) | (((v) >> 8) & 0x00ffu)))

#define TEXT_WHITE TEXT_RGB565(0xffffu)
#define TEXT_GREEN TEXT_RGB565(0x07e0u)
#define TEXT_RED TEXT_RGB565(0xf800u)
#define TEXT_AMBER TEXT_RGB565(0xfd20u)
// Light rather than mid grey: this marks a row as secondary, and at 50% it was genuinely hard to
// read on the panel. A de-emphasis that costs legibility is the wrong trade on a diagnostic.
#define TEXT_GREY TEXT_RGB565(0xc618u)

// Brings the panel up, blanks it, and clears the shadow so the first flush paints every row.
// `beat` is forwarded to co5300_init — see the docs/pod/03-multicore.md §3.4 note there.
void text_panel_init(void (*beat)(void));

// Stages `text` (NUL-terminated, padded or truncated to TEXT_PANEL_COLS) into a row. Nothing
// reaches the panel until text_panel_flush.
void text_panel_set_row(uint8_t row, const char *text, uint16_t color);

// Repaints only the rows whose text or colour actually changed, so a steady screen costs one
// comparison per row and no bus traffic at all.
//
// Rows are pipelined across two band buffers: row N+1 is rasterized while row N is still being
// DMA'd out, which is the same overlap the real LVGL port will want (docs/pod/04-display-rendering.md §4.2) and the reason the
// driver underneath exposes begin/wait rather than a blocking flush.
//
// Each row is its own write window of 384x24, well inside one partial-flush band — so this
// surface satisfies docs/pod/04-display-rendering.md §4.3's "keep the changing region small" constraint by construction rather
// than by care.
void text_panel_flush(void);

// Small formatting helpers. snprintf is deliberately avoided: it pulls a large chunk of libc in
// for two integer conversions, on a device where the debug screen should be the cheapest thing in
// the build. Each returns the new write position; all of them stop at `cap` and NUL-terminate.
uint8_t text_append_str(char *dst, uint8_t pos, uint8_t cap, const char *src);
uint8_t text_append_u32(char *dst, uint8_t pos, uint8_t cap, uint32_t value);
uint8_t text_append_char(char *dst, uint8_t pos, uint8_t cap, char c);
