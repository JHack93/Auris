#!/usr/bin/env python3
"""Reshape the lock glyph's body by whole pixels, for one rendering size.

Usage:
    python reshape_lock.py <in.ttf> <out.ttf> <codepoint> <px> <widen_px> <shorten_px>

The lock is a shackle on a rectangular body (docs/pod/04-display-rendering.md §4.5). Only the
body changes: each side moves out by <widen_px> and its top edge comes down by <shorten_px>, so
the strokes keep their thickness. The shackle moves down rigidly by the same amount and the keyhole
by half, staying centred. Moves are whole pixels at <px>, so at that size every edge keeps its
sub-pixel phase and the shackle renders exactly as the unmodified glyph's does.
"""

import sys

from fontTools.ttLib import TTFont


def main():
    src, out, cp, px, widen, shorten = sys.argv[1:7]
    font = TTFont(src)
    unit = font["head"].unitsPerEm / float(px)  # font units per pixel at this size
    dx = round(float(widen) * unit)
    dy = round(float(shorten) * unit)

    glyf = font["glyf"]
    g = glyf[font.getBestCmap()[int(cp, 16)]]
    coords = list(g.coordinates)
    xs = [x for x, _ in coords]
    left, right, bottom = min(xs), max(xs), min(y for _, y in coords)
    width = right - left
    cx = (left + right) / 2
    # The body is the full-width part: its top is the highest point on either outer side.
    body_top = max(y for x, y in coords if x - left < width * 0.05 or right - x < width * 0.05)
    body_mid = (bottom + body_top) / 2

    starts = [0] + [e + 1 for e in g.endPtsOfContours[:-1]]
    new = list(coords)
    for start, end in zip(starts, g.endPtsOfContours):
        idx = range(start, end + 1)
        cxs = [coords[i][0] for i in idx]
        cys = [coords[i][1] for i in idx]
        # Wholly inside the body, clear of its sides: the keyhole. It keeps its shape and its place
        # in the middle of the shortened body.
        keyhole = (min(cxs) > left + width * 0.2 and max(cxs) < right - width * 0.2
                   and bottom < min(cys) and max(cys) < body_top)
        for i in idx:
            x, y = coords[i]
            if keyhole:
                new[i] = (x, y - dy // 2)
            elif y > body_top:
                new[i] = (x, y - dy)  # the shackle
            else:
                nx = x - dx if x < cx else x + dx
                if abs(x - cx) < width * 0.3:
                    nx = x  # the shackle's legs where they meet the body: not part of its sides
                ny = y - dy if y > body_mid else y
                new[i] = (nx, ny)

    g.coordinates = type(g.coordinates)(new)
    g.recalcBounds(glyf)
    # lv_font_conv places a glyph by its left side bearing, not by its outline, so the bearing has to
    # follow the left edge or the widened lock is drawn off-centre by the widening.
    name = font.getBestCmap()[int(cp, 16)]
    advance, _ = font["hmtx"][name]
    font["hmtx"][name] = (advance, g.xMin)
    font.save(out)
    print(f"reshaped U+{cp[2:].upper()} at {px} px: sides +{widen} px each, top -{shorten} px")


if __name__ == "__main__":
    main()
