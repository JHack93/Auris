// The Pod's colours as semantic tokens (docs/pod/04-display-rendering.md §4.5), shared by every screen so a colour means
// the same thing wherever it appears.
//
// Two palettes that never share a screen: themed colours (AURIS_COLOR_*) for the operational view
// and the settings panel, and the fixed status palette (AURIS_STATUS_*) for anything saying why the
// controls are gone. The status colours are deliberately not themeable, which is what lets the
// accent be red without a fault also meaning "the user muted something".
//
// Provisional values: the themed half becomes per-theme when themes exist (pod_settings' theme_id).
#pragma once

#include "lvgl.h"

// The screen's own background, and anything that must blend into it (the settings discs' ring mask).
// Black today: true black leaves the AMOLED's pixels off.
#define AURIS_COLOR_BACKGROUND lv_color_hex(0x000000)
#define AURIS_COLOR_ACCENT lv_color_hex(0xB03030)
#define AURIS_COLOR_ON_SURFACE lv_color_hex(0xC8C8C8)
#define AURIS_COLOR_SURFACE lv_color_hex(0x2A2A2A)
#define AURIS_COLOR_ARC_TRACK lv_color_hex(0x202020)

// The settings panel's disc, and what sits on it. The disc is lifted just off black so its round
// edge is visible while it slides over a black main screen.
#define AURIS_COLOR_PANEL lv_color_hex(0x161616)
#define AURIS_COLOR_PANEL_BUTTON lv_color_hex(0x2E2E2E)
#define AURIS_COLOR_PANEL_BUTTON_PRESSED lv_color_hex(0x484848)
#define AURIS_COLOR_CAPTION lv_color_hex(0x8C8C8C)
// A panel button that is on (the touch lock) is the accent; pressed, a step lighter, as the neutral
// buttons are.
#define AURIS_COLOR_ACCENT_PRESSED lv_color_hex(0xC84A4A)

#define AURIS_STATUS_NEUTRAL lv_color_hex(0xC8C8C8)
#define AURIS_STATUS_WARNING lv_color_hex(0xE0A030)
#define AURIS_STATUS_ERROR lv_color_hex(0xD03030)
#define AURIS_STATUS_OK lv_color_hex(0x30B050)
