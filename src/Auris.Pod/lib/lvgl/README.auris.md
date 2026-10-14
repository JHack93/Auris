# Vendored LVGL 8.4.0

Upstream LVGL v8.4.0, taken from WaveShare's own RP2350-Touch-AMOLED-1.43 demo
(`C/libraries/lvgl` in the vendor resources). 8.4.0 is the final v8 release.

Vendored rather than referenced because the vendor resources live outside the repo
(root `CLAUDE.md` §6: reference material is consulted, never committed), and a build
that silently depends on a folder on `E:\` is not reproducible on any other machine.

Why v8 and not v9: `src/Auris.Pod/CLAUDE.md` §4.4.

## What was removed

`demos/`, `examples/`, `tests/`, `docs/`, `scripts/`, `.github/`, `env_support/`, and
upstream's `CMakeLists.txt`. The first six are not built; the CMakeLists is dropped
because it unconditionally creates `lvgl_examples` and `lvgl_demos` targets, which
fail on the now-empty globs. `src/Auris.Pod/CMakeLists.txt` builds the same file list
upstream's `env_support/cmake/custom.cmake` would, minus those two targets.

`lv_conf_template.h` is kept, unmodified, as the diff base for our configuration.

## Our configuration

`src/Auris.Pod/lv_conf.h`, seeded from that template. Every deviation from upstream's
default carries an `AURIS:` comment explaining why, so a future template diff can tell
our decisions apart from upstream's defaults.

## Local patches

This folder carries local patches, each block marked `AURIS PATCH`
(`grep -rn "AURIS PATCH" src/Auris.Pod/lib/lvgl`), described in
`docs/pod/04-display-rendering.md` §4.10 — a patched vendor tree that looks pristine is how
an upgrade silently loses a fix. Re-apply them on an 8.x update; drop them on a port to v9.
