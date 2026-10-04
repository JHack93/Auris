// Restores the one-to-one XIP mapping of the blob and settings regions when Auris runs from an
// A/B slot (docs/pod/10-firmware-update.md §10.3).
//
// The boot ROM starts a slot through the QMI's address translation: window 0 (0x10000000) is
// mapped onto the slot so the image runs unchanged from either one, and windows 1-3 are set to
// size 0, which turns every XIP read outside the running slot into a bus error. The settings
// store reads its journal through XIP_BASE + 0xFF0000 and would fault on the first read.
#pragma once

// Call first thing in main(), before anything reads flash through XIP outside the image -
// pod_settings_init() is the first. A no-op in effect in the single-image layout, where those
// windows already hold their one-to-one reset values.
void pod_xip_map_init(void);
