#!/usr/bin/env python3
"""Render the Auris logo SVG into a multi-size Windows .ico.

Every frame is rendered from the master SVG at its own size, so Windows only
ever picks a frame and never downscales one itself - its own scaling from 256
to 16 is visibly worse than a real renderer's.

Usage:
    python gen_app_icon.py [--svg <path>] [--out <path>]
"""

import argparse
import io
import pathlib
import sys

import resvg_py
from PIL import Image

HERE = pathlib.Path(__file__).parent
BRAND_DIR = HERE.parent.parent / "assets" / "brand"
DEFAULT_SVG = BRAND_DIR / "auris-logo.svg"
DEFAULT_OUT = BRAND_DIR / "auris.ico"

# The sizes Windows asks for across Explorer's views, the taskbar and the Start menu, at every
# display scale up to 250%. 256 is the largest an .ico frame can be.
SIZES = [16, 20, 24, 32, 40, 48, 64, 256]


def render(svg_path, size):
    png = resvg_py.svg_to_bytes(svg_path=str(svg_path), width=size, height=size)
    image = Image.open(io.BytesIO(bytes(png))).convert("RGBA")
    if image.size != (size, size):
        sys.exit(f"{svg_path} rendered at {image.size}, expected {size}x{size}: the SVG must be square")
    return image


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--svg", type=pathlib.Path, default=DEFAULT_SVG)
    parser.add_argument("--out", type=pathlib.Path, default=DEFAULT_OUT)
    args = parser.parse_args()

    frames = [render(args.svg, size) for size in SIZES]
    largest = frames[-1]
    # Pillow uses an appended image for a size it matches exactly, and only resamples the first
    # image for a size nothing matches - which the check below guarantees never happens.
    largest.save(args.out, format="ICO", sizes=[(s, s) for s in SIZES], append_images=frames[:-1])

    with Image.open(args.out) as ico:
        written = sorted(ico.info["sizes"])
        if written != [(s, s) for s in SIZES]:
            sys.exit(f"{args.out} holds {written}, expected {SIZES}")
        for frame in frames:
            ico.size = frame.size
            if ico.convert("RGBA").tobytes() != frame.tobytes():
                sys.exit(f"{args.out}: the {frame.size[0]}px frame is not the one rendered")

    print(f"wrote {args.out} ({', '.join(str(s) for s in SIZES)})")


if __name__ == "__main__":
    main()
