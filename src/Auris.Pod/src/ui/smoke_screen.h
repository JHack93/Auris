// The first thing LVGL draws on this board, and nothing more than that.
//
// It exists to prove the integration end to end in one glance: the flush path and its 2-pixel
// window alignment, the byte order (a red arc that comes out blue means LV_COLOR_16_SWAP is
// wrong — the exact failure docs/pod/04-display-rendering.md §4.9 already caught once by hand), anti-aliased arc
// rendering, a built-in font, and one of the icon glyphs from tools/icon-gen.
//
// It did that job on 2026-09-20 and is OUT OF THE BUILD since main_screen.c took over. Kept
// rather than deleted because it is the cheapest way to answer "is the display stack itself
// healthy?" without a widget tree in the way — add it back to CMakeLists.txt and call it instead
// of main_screen_show() to find out. Core 1 only, like everything that touches LVGL (docs/pod/03-multicore.md §3.2).
#pragma once

void smoke_screen_show(void);
