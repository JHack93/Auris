// Where a status view puts its icon and the label under it: the main screen's fault views
// (ui/main_screen.c) and the updating screen (ui/updating_screen.c) share these, so every status
// reads as one family.
//
// The label is placed by its TOP edge, not its centre, so a two-line label keeps the same gap to
// the icon as a one-line one and grows downwards. Both values are from the panel's centre, judged
// on the panel (2026-10-03).
#pragma once

#define AURIS_STATUS_ICON_Y   (-30) // icon (and the Unanswered spinner) centre
#define AURIS_STATUS_TEXT_TOP 57    // top of the label's first line
