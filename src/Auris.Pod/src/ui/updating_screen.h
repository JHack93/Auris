// The updating screen: what the Pod shows on its way into the boot ROM's loader for a firmware
// update (docs/pod/10-firmware-update.md §10.2).
//
// An opaque disc on LVGL's system layer, above the main screen and the settings panel alike, so it
// replaces whatever was showing without either of them having to know. It takes every touch, and
// nothing is drawn after it: once it is on the panel Core 1 stops servicing LVGL, so this is the
// last frame the panel holds through the loader and until the new image starts its display.
//
// Core 1 only.
#pragma once

// Builds the screen, wakes the backlight from idle dimming, and renders it now. Returns with the
// frame completely on the panel — rasterized, and the last band's transfer finished — which is
// the condition for acking EnterLoader. Call once.
void updating_screen_show(void);
