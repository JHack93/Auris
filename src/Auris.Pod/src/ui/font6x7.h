// A 6x7 bitmap font packed into 8x8 cells, covering ASCII 32..95 (space through '_').
//
// Deliberately not a font engine and deliberately not LVGL's: the debug screen is fixed-pitch
// uppercase text and nothing else, so a 512-byte table and a shift is the whole requirement. The
// glyphs are written as binary literals rather than hex so the shape of each character is
// readable in the source — a typo in a font table is otherwise invisible until it reaches a panel.
//
// Bit 7 is the leftmost column; bits 1..0 are always clear and form the inter-character gap.
// Row 7 is always clear and forms the line leading, so a cell scales cleanly by any integer
// factor without needing separate spacing arithmetic.
#pragma once

#include <stdint.h>

#define FONT_CELL_W 8
#define FONT_CELL_H 8

// Rows of the glyph for `c`, always 8 bytes. Lowercase folds to uppercase; anything outside the
// covered range returns a hollow box, so an unexpected character is visible on the panel rather
// than silently blank.
const uint8_t *font6x7_glyph(char c);
