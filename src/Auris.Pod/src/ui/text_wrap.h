// Fits a short UTF-8 string into at most two centred lines of a given pixel width (Pod CLAUDE.md
// §4.5, "The Pod's name under the arc"). Built for names that come from off-device and so can be in
// any language: a separator break is preferred, then a syllable break by a language-neutral rule,
// then a hard break — and the second line is ellipsized only if even that cannot fit.
//
// Measures with the real font through LVGL, never by character count: one wide name and one
// narrow name of the same length need different breaks, which is the whole reason this exists.
#pragma once

#include <stddef.h>
#include <stdint.h>

#include "lvgl.h"

// Enough for a 24-byte name plus the inserted hyphen, the newline and a "..." ellipsis.
#define TEXT_WRAP_MAX_OUT 32

// Writes `text` to `out`, either unchanged (returns 1) or with exactly one '\n' inserted, possibly
// preceded by a '-' for an in-word break (returns 2). `out` must hold TEXT_WRAP_MAX_OUT bytes, and
// `text` must be at most TEXT_WRAP_MAX_OUT - 6 bytes.
uint8_t text_wrap_two_lines(const char *text, const lv_font_t *font, lv_coord_t max_width, char *out);
