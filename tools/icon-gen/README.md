# icon-gen

Generates Auris Pod's icon fonts and the header that names them. Reasoning and the
decision behind using fonts at all: [pod §4.6](../../docs/pod/04-display-rendering.md).

`icons.json` is the source of truth. `gen_icons.py` reads it and emits
`src/Auris.Pod/src/ui/auris_icons.h` plus the exact commands for the two external
tools. Generated output is committed; the generator is run by hand when something
changes — the same convention `tools/protocol-gen/` follows ([root §5.4](../../docs/root/05-interoperability.md)).

## Why the codepoints are ours

Firmware references `AURIS_ICON_MIC_OFF`, never Material's `0xE02B`. The remap happens
during extraction, so swapping icon sets means editing `icons.json` and nothing else.
The UTF-8 escapes in the header are computed rather than typed: a wrong escape is
invisible until it reaches a panel.

## Prerequisites

    pip install fonttools
    npm install -g lv_font_conv        # needs Node.js

## Running it

Download the upstream variable font and its codepoints file (both from
`google/material-design-icons`, `variablefont/`), then:

    python gen_icons.py <path to>/MaterialSymbolsRounded[...].codepoints

That writes the header and prints the `fonttools` and `lv_font_conv` invocations to
run next. Run them from this folder, with the font files copied into it, exactly as printed:
`lv_font_conv` records its arguments in the generated file's `Opts:` line, so an absolute
`--font` or `-o` path would publish the developer's own folders. The codepoints file is read rather than hardcoded because Material Symbols
reassigned values from the legacy Material Icons set (`mic` is `e31d`, not `e029`).

## Reshaped glyphs

An icon may carry `reshape_lock` in `icons.json` (today the lock, in both fonts that carry it): the generator then
prints a step 1b, which runs `reshape_lock.py` on a copy of the instanced font, and converts that
font from the copy. The script moves the lock body's sides and top by whole pixels at the font's
size, so strokes keep their thickness and the shackle renders exactly as Material's does. It needs
only `fonttools`.

## Text fonts

`icons.json`'s `text_fonts` block also describes `auris_text_24` and `auris_text_18`. They are
Montserrat Medium with ASCII and Latin-1 Supplement added, for Italian and for non-English device
names. The generator prints their `lv_font_conv` lines too. The source is
`scripts/built_in_font/Montserrat-Medium.ttf` from the LVGL v8.4.0 repository (SIL OFL 1.1).

Two PowerShell traps: quote every `--range A=>B` argument — unquoted, PowerShell reads the `>` as
a redirection, and `lv_font_conv` fails with "invalid range value". And call it as
`node <npm prefix>\node_modules\lv_font_conv\lv_font_conv.js`, not through the `lv_font_conv.cmd`
shim npm installs: the shim runs under `cmd`, which treats the `>` as a redirection again, quotes or
not, and leaves a stray file named after the next codepoint.

## Tuning weight and grade

`GRAD=-25` compensates stroke bloom in light-on-dark rendering and `wght=400` is a
neutral baseline; both are starting points to judge on the panel. Change them in
`icons.json`, re-run, re-flash. This is the main reason the pipeline is scripted
rather than done once through the web converter.

## The app icon

`gen_app_icon.py` renders `assets/brand/auris-logo.svg` — the Auris logo, and the only source
of it — into `assets/brand/auris.ico`, one frame per size Windows asks for (16 to 256). Every
frame comes from the SVG itself, so Windows never scales one down on its own. The `.ico` is
committed and built into `Auris.Nexus.exe` and Auris Setup's installer; inside Nexus the logo is
the SVG. Run it after any change to the SVG:

    pip install resvg-py pillow
    python gen_app_icon.py

It checks what it wrote: every size present, and each frame identical to its render.

## Licence

Material Symbols is Apache-2.0 — see `LICENSE.material-symbols`, which ships with the
repository as that licence requires. The generated `.c` files are derived from it.
