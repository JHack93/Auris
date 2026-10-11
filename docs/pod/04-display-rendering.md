# 4. Display Rendering

Brainstormed 2026-09-15; tearing investigated and resolved on hardware 2026-09-16; LVGL, the main screen and the settings panel built 2026-09-20 → 09-28.

## 4.1 Hardware ground truth

- Panel: CO5300 round AMOLED, 466×466, RGB565.
- Bus: not a hardware QSPI peripheral — a PIO state machine bit-bangs 4-bit-wide QSPI, DMA-fed, with a DMA-IRQ1 completion callback. The vendor's own flush call is already fire-and-forget (kicks DMA, returns immediately) — matches LVGL's expected async-flush model already, nothing to redesign there.
- Bus rate ≈75 MB/s at the vendor's own PIO clock target → a full 466×466×16bpp frame (434,312 bytes) takes ≈5.8 ms, comfortably inside a 16.6 ms (60 fps) budget. **This means the bus is not the bottleneck** — SRAM budget and CPU-side rasterization time are, which should drive buffer-size decisions, not bus throughput.
- I2C (touch) at 100 kHz standard mode — not a constraint on rendering, since the read is interrupt-driven and asynchronous ([§5.1](05-touch-interaction.md), which also says why the bus stays at that rate).
- **Pixel byte order, settled on hardware 2026-09-19**: the panel takes RGB565 **MSB-first**, so a little-endian `uint16_t` must be stored pre-swapped — LVGL's `LV_COLOR_16_SWAP=1` (§4.10), which the vendor's LVGL port agrees with. Confirmed from four colours at once: green rendered as red, amber as blue, mid-grey as near-black, white unchanged. An earlier reading of the bring-up suggested a plain ordering; that test only ever checked that three colours *differed*, not which was which.

## 4.2 Buffer strategy: partial, double-buffered — not full-framebuffer

WaveShare's raw demo allocates one static full-screen buffer (434 KB of 520 KB total SRAM) — a "does the panel light up" test, not a pattern to copy for a product also running TinyUSB and a second core. The vendor's own LVGL port already demonstrates, and Pod should start from, **partial-render, double-buffered**: two buffers of ~54 KB each (≈108.6 KB total, the vendor's 1/8-screen-height default), LVGL rasterizing into one while DMA flushes the other. Per the bus math above, this makes DMA transfer time fully hideable behind the next band's render — the effective frame time becomes "however long the CPU takes to rasterize the dirty region," not bus-bound at all. Band height (1/8 vendor default, LVGL v9 docs recommend ≥1/10) is a real tuning knob to measure on hardware once real UI/animation load exists, not something to fix on paper — target keeping total buffer budget under ~60–80 KB combined, leaving headroom in the ~86 KB "everything else" pool a full-frame approach would consume entirely.

"Only send a frame when something changed" is already true, not a gap to close: `lv_timer_handler()` only rasterizes/flushes when its invalidated-area list is non-empty; the only unconditionally-periodic thing is the 1 ms tick counter (`lv_tick_inc`), which is genuinely cheap.

## 4.3 Tearing — resolved as a UI-design constraint, not fixable in the rendering pipeline

**Root cause, confirmed from vendor source before any hardware existed to test it**: the panel's own init sequence explicitly enables MIPI DCS Tearing-Effect output (register `0x35`/TEON, mode 3 — one ~35 µs pulse per frame in V-blank, per `AMOLED Display datasheet.pdf`), but the reference firmware never wires up a GPIO to read it — a real synchronization gap, not theoretical.

**Confirmed on real hardware, 2026-09-15/16**: dragging a demo slider horizontally produced clearly visible tearing. GPIO 18 (the one unexplained pin in the BSP's pin table) was probed directly as a candidate TE line — **zero edges, ever**, over many seconds of confirmed-live rendering — a clean negative, not physically connected to TE on this board. The vendor init deliberately configures TE Mode 3 (`0x44` STESL, N=471: one ~35 µs pulse per frame just past the 454-line active area), so "not wired to this pin" is the likely reading; anyone chasing a real TE line should look at pins not yet considered, not at pull/edge settings on GPIO 18. Without it there is no shared reference: the panel free-runs on its own ~22 MHz oscillator.

**Mitigations tried and found NOT to meaningfully help a full-height animated test element**: TE-gated flush (moot given GPIO 18's result — every wait timed out); smaller partial-flush buffers (1/8 → 1/16, no visible change); delta-coalescing/cadence-matching to the panel's datasheet-confirmed 60 Hz native refresh rate (changed the tear's *appearance* — smear → a slowly-drifting single row — but not whether it occurs). **Conclusion: no parameter tuning fixes tearing without a real TE signal, and this board doesn't expose a usable one on the pin investigated.**

**The actionable outcome is a real UI/content-design constraint, hardware-confirmed, not a preference**: keep every widget's animated/changing region small enough to plausibly fit inside a single partial-flush band. A full-height/full-width sweeping animated element invalidates most bands every frame regardless of buffer size or update-rate tuning — there's no quiet moment for such content. A central mute icon toggling and an arc slider's changed segment are both naturally small/localized already (§4.5), which is the main reason this specific UI is expected to avoid the problem largely by construction — any future widget that sweeps, scrolls, or animates across most of the panel should be treated as a real tearing risk until proven otherwise on hardware, not just a performance question.

One concrete, load-bearing hardware constraint from the vendor port: flush rectangles must snap to even x1/y1, odd x2/y2 (2-pixel alignment) — a real CO5300 write-window addressing requirement, not arbitrary LVGL boilerplate; any custom rounder/partial-refresh logic must preserve it.

## 4.4 LVGL version: v8 for v1

**Decided 2026-09-20**, having stood as a leaning since 2026-09-15. LVGL **8.4.0** — the final v8 release — vendored at `lib/lvgl/` (provenance and what was trimmed: `lib/lvgl/README.auris.md`). Integration is §4.10.

Both of v9's headline advantages are ruled out by decisions already made here: **parallel software draw units** need a second core to rasterize, which [§3.2](03-multicore.md)'s I/O-core-stays-USB-only split forbids, and **vector graphics** (`lv_vector`/ThorVG) would remove the can't-scale-a-glyph constraint §4.6 accepts — the one v9 feature that touches this UI — at a flash and RAM cost out of proportion to a constraint that took ten minutes to design around.

**One correction to the reasoning this section used to carry.** It said v8 was "proven with this exact BSP". That was about the *vendor's* LVGL port, which Auris Pod does not use: `src/display/` is ours, with three deliberate departures from the vendor BSP (§4.9). So the port risk of v9 was always lower than that sentence implied. The honest reasons to stay are narrower — far more community material to check an unfamiliar API against, and it is what was already vendored.

**And the real argument for v9 is one neither side raised at the time: v8 is end-of-life upstream.** This is deferred cost, not avoided cost. The port is cheaper once the widget tree exists and the display layer has proven its abstraction than now, while the board's UI behaviour is still being learned. What keeps that option cheap is a discipline rather than a plan: **every `lv_*` call that concerns the display or the input device lives in `src/ui/lv_port.c` and nowhere else**, so a v9 port touches that file and the widgets, never `display/` or `touch/` beneath them.

## 4.5 Round-display layout and widget design

- ~21.5% of the bounding square is outside the physical circle — pure waste if content is drawn there. For this UI specifically (central mute icon + surrounding arc), there's no content in the corners by construction if the background is solid, so this is expected to be a non-issue rather than something the rendering pipeline needs to solve — and on AMOLED, "wasted" background at true black (`0x0000`) costs near-zero power, since AMOLED sub-pixels are literally off at black.
- Text/labels placed away from vertical center get cut off fast on this round panel — usable chord width shrinks from the full 466 px at center to only ~130–150 px near the top/bottom edge. Any off-center label needs to budget for chord width, not panel diameter.
- Mute toggle: central icon/button, worth a custom draw callback rather than a generic themed button (most frequently-interacted element).
- Volume: `lv_arc` around the mute toggle — the natural LVGL match for a round display, and its built-in knob-dragging maps directly onto `ChangeStart` (press) → delta (value changed) → `ChangeEnd` (release), which is also exactly where the Core 1→Core 0 semantic event ring ([§3.3](03-multicore.md)) should hook in.
- **Pending-state visualization — decided 2026-09-19, specified in [§2.8](02-usb-transport.md).** The shape: while a change is pending, the control simply stays where the user left it and shows no indicator at all (the healthy window is ~1 ms on hardware — an indicator keyed on "pending" would flash on every gesture and mean nothing). The arc's value during that window is the *provisional* value, and it is also where the next gesture starts. Only once a `ResyncRequest` has gone unanswered does the display change, and then it changes completely: controls hidden, spinner, `Unanswered`. Two hardware findings drove this rather than taste — a late resync silently discarding a completed drag, and an unanswered request leaving every gesture reverted while the Pod looked healthy from the host.
- **Widget consequence of the spinner's size.** At ~¼ of the 466 px diameter it is ~116 px, so it straddles two of the eight partial-flush bands rather than sitting inside one (§4.3). That is close to the best case available for an animated element and nothing else is drawn in this state, but expect an occasional tear at the one band boundary it crosses — known in advance, cosmetically harmless in an error state, and not a bug to re-investigate. A full-diameter ring around the arc would not have been viable at all.
- **No controllable state, no controls — decided 2026-09-19.** Whenever there is nothing to control, the audio controls are not shown disabled, greyed or stale: they are **replaced** by something that states the situation — the spinner for `Unanswered` ([§2.8](02-usb-transport.md)), and an icon for each of the others (no pairing, audio endpoint absent, no Service, incompatible firmware). This generalises what [§2.8](02-usb-transport.md) already decided for one state into the rule for all of them.

  The reasoning is not cosmetic. Removing the control **opts the user out of producing intent that has no counterpart**, at the only place where a person can be stopped — before the gesture starts. Everything downstream is then a backstop rather than the mechanism: Core 1 stops producing, and Core 0's swallow rule ([§2.7](02-usb-transport.md)) only has to cover what was already in flight when the state changed. A disabled-looking control invites the tap that all of that machinery then has to absorb.

  This settles the scope question that stood here (whether Pod needs its own reduced connection-state visual machine, mirroring some subset of Nexus's saved-but-disconnected/unassociated/incompatible-firmware states, [root §5.6](../root/05-interoperability.md)): it does. Each non-controllable state owes the user a distinct, readable answer for *why* the controls are gone — the same distinction the duplex campaign's debug screen (§4.9) proved is real, hardware-confirmed across all five look-alike states on 2026-09-19. **Which icon represents which state was settled 2026-09-20** — see §4.6's table; the spinner needs no asset, being `lv_spinner`'s runtime-drawn arc.

- **Two colour palettes that never co-occur — decided 2026-09-20.** Themed colours apply to the operational panel; the fault screens use a fixed severity palette and **opt out of theming entirely**, so that fixed colours stay legible if a future theme payload ([root §5.3](../root/05-interoperability.md)) ever sets a background hue. That separation is what lets red serve as both the user's accent and a hard-fault colour without the two ever meaning each other.

  | | Circle | Icon |
  |---|---|---|
  | Unmuted | transparent | light grey |
  | Muted | dark grey (~`#2A2A2A`–`#333`) | accent |
  | Arc slider | — | accent |

  Red-on-`mic_off` reads as muted only *because* the glyph carries the slash — a red plain `mic` means **live/recording** in every audio UI, the opposite meaning, so the accent must never be applied to the unmuted glyph. The circle is deliberately dark rather than mid grey: red on mid grey loses contrast, and a mid-grey disc is a large lit area on an AMOLED.

  Fixed status palette, unaffected by theme: `Unanswered` and no-pairing **light grey** (transient or waiting, nothing is wrong), no-endpoint **amber** (something expected is gone and the user can likely restore it), no-Service and bad-firmware **red**. Fault icons are never rendered in the accent, since a third meaning for one colour would make "I muted my mic" and "the Service is gone" look alike.

  Colours are semantic tokens — `AURIS_COLOR_*` for themed, `AURIS_STATUS_*` for fixed — not literals sprinkled across widgets. That costs nothing now and is the difference between a themeable Pod and a red one.

- **The view mapping — built 2026-09-20** (`main_screen.c`, `decide_view`). Priority order is not arbitrary: a link fault makes every other distinction moot, because nothing downstream of it has been heard from; only then does it matter whether the Pod was told anything, and only then what it was told.

  | State | Icon | Colour | Caption |
  |---|---|---|---|
  | bus suspended ([§2.7](02-usb-transport.md)), `WAITING_HANDSHAKE` / `SERVICE_UNAVAILABLE` | `extension_off` | red | No service |
  | `REJECTED` | `release_alert` | red | Update firmware |
  | sync `UNANSWERED` | `lv_spinner`, no asset | neutral | Not responding |
  | not told yet, or not paired | `link_off` | neutral | Not paired |
  | paired, endpoint absent | `media_output_off` | amber | Card unavailable (it: Scheda non disponibile) |
  | controllable | arc, mute toggle, `LINK_OK`, the Pod name label | themed | — |

  **`WAITING_HANDSHAKE` and `SERVICE_UNAVAILABLE` deliberately share one view.** They are genuinely different inside the firmware — never introduced versus introduced and then gone quiet — and §4.9's screen exists to tell them apart. To the person holding the Pod they are one situation with one remedy: go and look at the PC.

  **It boots into the fault view, not the controls.** A Pod on a phone charger must not show a working-looking slider. `UNANSWERED` is checked before the flags for [§2.8](02-usb-transport.md)'s reason — that state looks perfectly healthy from every other angle.

  [§2.8](02-usb-transport.md)'s resync tap is implemented: while `Not responding`, a touch anywhere fires one `ResyncRequest` and never a bracket, since there is nothing to edit from. The target is the whole screen rather than the 116 px spinner.

  Captions are English placeholders compiled into the image, which [§9.3](09-runtime-tunables.md) accepts — a new language is a firmware release either way — but `pod_settings`' `language_id` has nothing to select between yet.

- **The endpoint's identity finally reaches the screen — built 2026-09-20.** `AudioName` ([service §16.4](../service/16-pod-protocol.md)) had been parsed for its size and dropped since the display existed, with a comment saying there was no UI for it; the UI arrived a day later and the comment did not. The consequence was not cosmetic: **the mute glyph was hardcoded to the microphone pair**, so a Pod paired to a render endpoint drew a microphone and there was no way for Service to correct it.

  It is carried in the state mirror (`ipc/events.h`) rather than in a mailbox of its own — it is protocol truth that changes only when Service speaks, which is what that mailbox is for, and the diagnostics' reason for being separate (counters that move constantly) does not apply. Deliberately **not** guarded by `confirm_seq`: that number means "a new confirmation of volume and mute", and a rename says nothing about either, so bumping it would let a rename overwrite the provisional value a user is still holding ([§2.8](02-usb-transport.md)). Consumers compare the fields.

  **Reset on every session boundary**, alongside `flags`/`flags_known` and for the identical reason ([§2.7](02-usb-transport.md)): the endpoint the previous Service named is not this session's endpoint. Service re-sends on `Paired` rising, which covers exactly this.

  **An unknown identity falls back to the microphone rather than withholding the controls**, which is the one place this departs from §4.5's own "no controllable state, no controls" instinct. The window is unreachable in normal operation — Service sends identity *before* the `StateSync` that sets `Paired`, precisely so the controls are right when they appear — so the question is only what happens when that ordering fails. Gating the controls on `audio_identity_known` would turn a lost `AudioName` (`TrySend`, so it can fail) into a Pod permanently showing "Not paired" with no recovery; the fallback turns it into a wrong glyph until the next trigger. Same trade [§9.5](09-runtime-tunables.md) makes for the calibration push: degrade to a default, never to an unusable device.

- **The link indicator moved to the rim, and the alias took its place — 2026-09-20.** Both live in the arc's 90° dead gap, stacked. The alias gets the readable width (264 px, bounded by the panel chord at the label's *bottom* edge and by the painted track at its *top* — §4.5's chord-width warning applied to a real label for the first time) and ellipsizes rather than wrapping, since a second line would run into the indicator. `LINK_OK` goes to 18 px off the physical edge — judged on the panel, not derived: 10 px cleared the rim geometrically and still sat too close to it to read as deliberate. Every pixel there is real, because its glyph is 26×14 with a line height of 14, so the label box *is* the ink and nothing absorbs an overshoot. Consistent with §4.5's existing reasoning that something glanced at rather than read should be subordinate.

  Both sit inside the dead gap on purpose, where a press is refused outright rather than snapped to an arc end — the hazard `arc_jump_to_point` already names, now with two widgets in it.

- **The label shows the Pod's own name, not the endpoint's — 2026-09-25.** It shows `PodName` ([service §16.7](../service/16-pod-protocol.md)), or **"Auris Pod"** when Service sends an empty name or has not sent one yet. The endpoint's alias is still received and kept in the mirror, but it is no longer drawn here; it belongs to the future settings panel. The glyph still follows the endpoint's flow.

  **Two lines when needed, measured rather than counted.** At 264 px, Montserrat 24 fits about 17 characters, or 16 if most are wide, against the 24 bytes the wire allows. The user chose to keep the limit and wrap instead of shortening it. `src/ui/text_wrap.c` measures with the real font (`lv_txt_get_width`) and picks the first tier that fits:
  1. one line;
  2. a break at a separator (a space, which is dropped, or one of `- _ . / ,`, which stays on the first line);
  3. a syllable break with a hyphen;
  4. any break with a hyphen;
  5. ellipsis on the second line, reached only if 24 of the widest glyphs cannot fit in two lines.

  Within a tier, it picks the break whose two lines are closest in width, and it never breaks inside a UTF-8 character.

  **The syllable rule is language-neutral, and that was a decision.** Real hyphenation needs a dictionary per language, and a name can be in any language. So the rule is: break before a single consonant between vowels (`mi-cro` style), before an inseparable cluster that follows a vowel (`bl br … tr`, anything plus `h`), or between two separable consonants (`uf-fi`). At least two letters must stay on each side, and a digit run is never split. Non-ASCII characters count as vowels, which is right for the accented letters that actually occur in Latin-script names. The results were checked on the host against Montserrat 24's real advance widths (for example `Scrivaniami-|crofonotest`, `Microfono|della scrivania`) before flashing. Nothing checks them on the device.

  **Wrapping grows upward.** A single line sits where the label always has (`NAME_Y`). With two lines, the second keeps that position and the first moves one line height up, to roughly y 130–157. There the track's inner edge is at |x| ≈ 155 and the mute disc (radius ≤ 120) is below it, so the same 264 px width is safe. A third line would reach the disc, which is why the wrap stops at two.

- **`LINK_OK` is confirmation, not information — decided 2026-09-20.** The green bottom indicator means paired *and* endpoint up *and* Service on, so it is visible exactly when the controls are, and any degradation is a fault state that replaces the whole screen. It therefore has no amber or red variant, ever: `auris_icons_32` is one glyph in one colour permanently. Its 32 px (≈2.5 mm) is deliberately subordinate — something always on screen should not compete with the control above it — and is glanced at rather than read.

## 4.6 Icons and assets

**Decided 2026-09-20: icon fonts, not images.** This reverses what this section previously leaned toward (image assets plus a procedurally-drawn animated slash), and both halves changed for reasons worth keeping.

RGB565 throughout for the panel (matches its packing, no conversion pass) — but the icons themselves are not RGB565 at all. **A glyph in an LVGL font is an alpha map**, 4 bpp here, with no colour of its own: the colour comes from `lv_obj_set_style_text_color()` at draw time, and the alpha does the antialiasing. That is the deciding property. Every icon on this device changes colour with state (§4.5's per-state palette below), and recolouring an alpha map is a style property, while recolouring a true-colour image with alpha is a blend that fringes at the edges. The earlier "image assets cover it simply" reasoning was about authoring effort and overlooked that dynamic recolour is the actual requirement.

The second argument is consistency. Nine icons drawn from **one font family** are guaranteed to share stroke weight and optical size; nine separately exported images have to be kept in sync by hand.

**The set is Material Symbols Rounded (Apache-2.0)**, instanced from the upstream variable font at `FILL=0 wght=400 GRAD=-25`. `GRAD=-25` is not arbitrary: the grade axis exists to compensate the stroke bloom of light-on-dark rendering, which is pronounced on a true-black AMOLED. Weight and grade were judged on the panel and accepted (user, 2026-10-11); the generator below exists so they can still be retuned without a manual export.

**Codepoints are Auris-owned, not the icon set's.** Every glyph is remapped on extraction (`lv_font_conv --range 0xE050=>0xE900`) into a private block of ours: `0xE90x` control, `0xE91x` fault, `0xE92x` ambient status. Firmware references `AURIS_ICON_*`, never a Material value, so swapping icon sets later changes one manifest and no UI code. The 0xE900 block also avoids FontAwesome's 0xF000+ region, so nothing collides if LVGL's built-in `LV_SYMBOL_*` is ever mixed in.

Two fonts, because the two render sizes are disjoint glyph sets — a status that hides the controls is always large, one that coexists with them is always small, so no glyph is ever baked twice:

| Font | Size | Glyphs | Cost |
|---|---|---|---|
| `auris_icons_128` | 128 px, opsz 48, 4 bpp | `SPEAKER` (`volume_up`), `SPEAKER_OFF` (`volume_off`), `MIC` (`mic`), `MIC_OFF` (`mic_off`), `NO_PAIRING` (`link_off`), `NO_ENDPOINT` (`media_output_off`), `NO_SERVICE` (`extension_off`), `BAD_FIRMWARE` (`release_alert`) | ~43 KB flash |
| `auris_icons_32` | 32 px, opsz 24, 4 bpp | `LINK_OK` (`link`) | ~0.2 KB |

128 px ≈ 10 mm at this panel's 326 ppi, which is the minimum comfortable finger target — the size is set by the touch target, not by taste. **A font glyph cannot be scaled at runtime in v8**, so both sizes are baked and any change means regenerating.

**Tooling**: `tools/icon-gen/` — `icons.json` is the manifest (glyph names, our codepoints, axis values), `gen_icons.py` emits `src/ui/auris_icons.h` and the exact `fonttools` + `lv_font_conv` command lines. Generated output is committed and the generator run by hand, the same convention `tools/protocol-gen/` already follows ([root §5.4](../root/05-interoperability.md)). The UTF-8 escapes in the header are **computed, never typed** — the same reasoning `src/ui/font6x7.c` already applies to its glyph table, since a mistyped escape is invisible until it reaches a panel. Requires Node (`lv_font_conv` is npm-only) and `fonttools`; both installed on `D:\` per [root §7](../../CLAUDE.md).

The generated font `.c` files are listed in `CMakeLists.txt`; regenerate them with `tools/icon-gen/` rather than editing them.

**The mute transition is a container animation, not a drawn slash** (decided 2026-09-20, replacing this section's earlier leaning). The glyph swaps instantly to the real `_off` form; the *circle containing it* fades from transparent to a dark-grey fill and shrinks ~8–10% of its diameter before rebounding with `lv_anim_path_overshoot` (~120 ms in, ~200 ms out). Three reasons it won: it lets the genuine Material `_off` glyphs do the work instead of faking their knockout gap with a background-coloured underline; shrink-and-rebound is a press affordance that maps onto the finger that caused it, where a self-drawing slash is decoration; and a persistent fill keeps the state legible *after* the animation, which a transition effect cannot. It also keeps the animated region a small central disc, which is what §4.3's tearing constraint asks for.

One constraint that falls out and is not adjustable later: **the icon cannot shrink with the circle**, since the glyph is a fixed bitmap. The circle breathes around a stationary icon — arguably better, but it is a property of the technique, not a choice.

## 4.6.1 Panel icons and text fonts (added 2026-09-25)

- **`auris_icons_48`** (48 px, opsz 48, 4 bpp) holds two groups:
  - the settings panel's buttons: `DISPLAY` (`brightness_medium`), `ROTATE` (`rotate_right`), `LANGUAGE` (`language`), `INFO` (`info`), at `0xE930`–`0xE933`, and the dev builds' `DEV_TOOLS` (`data_object`, a pair of curly braces, as other devices mark developer tools) at `0xE934` — in every build, since the fonts are not split by variant, for 640 bytes;
  - `SMALL_*` versions of the fault glyphs plus `SMALL_UNANSWERED` (`sync_problem`), at `0xE938`–`0xE93C`, for the panel's bottom status.

  The fault glyphs are baked a second time on purpose, which departs from "no glyph is ever baked twice" above. A glyph cannot be scaled at runtime, and the panel shows a fault at a size that coexists with other content.
- **Text fonts.** `auris_text_24` and `auris_text_18` are Montserrat Medium with ASCII, Latin-1 Supplement and `…`, generated by the same tool (`icons.json` → `text_fonts`). They replace the built-in `lv_font_montserrat_24`, now disabled in `lv_conf.h`. This closes §4.8's Latin-1 item: Italian and non-ASCII device names now render.

## 4.7 Two LVGL v8 gotchas worth keeping for whoever writes the real widget code

- `lv_anim`'s `ready_cb`/`start_cb` do **not** fire per-repetition with `LV_ANIM_REPEAT_INFINITE` + playback (confirmed by reading `lv_anim.c` directly) — any per-leg logic (counter, haptic tick) must hook `exec_cb` instead, which does run on every value change unconditionally.
- `gpio_set_irq_enabled_with_callback()` installs **one shared callback for all GPIO IRQs on the chip**, not one per pin — calling it again for a second IRQ source silently replaces the first registration. Any future second GPIO-IRQ source (a real TE line, another sensor) alongside touch ([§5](05-touch-interaction.md)) must dispatch through one shared handler that checks the `gpio` parameter, not a second call to this function.

## 4.8 Open items

- Buffer band height — **28 lines as of 2026-09-20** (§4.10), chosen against the SRAM budget rather than the vendor's 1/8 precedent. The remaining tuning knob; the render benchmark ([§6.6](06-execution-budget.md)) has not varied it yet.
- `LV_MEM_SIZE`: 72 KB provisionally, measured at 14–29% use (§4.11, [§6.4](06-execution-budget.md)); could drop by ~40 KB if RAM ever gets short.

## 4.9 The developer tools

Built and hardware-confirmed 2026-10-11 (every status word driven from the test bench, Stop, Reset and Freeze), in Debug and Dev-Release builds only (`POD_DEV_TOOLS`, [§7.2](07-toolchain-build.md)); split into a hub and four pages 2026-10-11 (`src/ui/dev_tools.c`, the hub in `settings_panel.c`). The settings panel's **DEV** button (§4.11) opens the **Dev Tools hub**, a page laid out exactly as the panel is — the same grid of round buttons, 2 + 3 + 3 (it scrolls a few pixels, as the panel would with eight), and "Dev Tools" where the panel shows its status (user, 2026-10-11). Its buttons, in the monospace font: **BENCH** (the render benchmark, [§6.6](06-execution-budget.md)), **LINK**, **INPUT**, **DRAW**, **SYSTEM**, and the controls **START/STOP**, **FREEZE/LIVE** and **RESET** on the bottom row. Each page opens over the hub, which it hides as a page hides the panel, and a side swipe returns to the hub; the hub's own swipe returns to the panel. One long page was split because every object on screen is drawn once per band it crosses: the single page's list drag ran ~30 ms a frame, and with the draw profile on it the page ran LVGL's heap out. The tools replaced the on-Pod debug screen of the duplex campaign — ten rows of fixed-pitch text drawn without LVGL — which left the build on 2026-09-20 for its 37 KB of band buffers and was deleted with this page; git history keeps it.

**Why it exists.** Five firmware states present identically from the host — the Pod simply stops emitting: `ServiceStopping`, `HandshakeRejected`, orphaned, audio-unavailable, and service-died-silently. The campaign's Phases 5 and 6 ([§2.9](02-usb-transport.md)) could not tell them apart without an on-device reading, and the production UI now gives each its own icon (§4.5). What the page adds is the raw state behind those icons and the counters that are only meaningful when the firmware otherwise works. **It is a screen, not a USB debug channel — and not the Bulk pair**: a channel over USB goes dark in the one case that most needs watching, the host being gone, and the Bulk pair would break [§2.3](02-usb-transport.md)'s channel exclusivity.

**Layout.** Each page is one column under its title and a line that reads *Frozen* or *Recording stopped* (the page's own scroll, curved rim scrollbar and momentum, §4.11):
- **LINK** opens with the status word, in its status colour — *Active*, *Waiting*, *Rejected*, *No service*, *Updating*, *Not responding* (a resync gone unanswered), *No state yet*, *Not paired*, *Card unavailable*. On a healthy link an unanswered resync outranks the flags, because it is the case that looks healthy from the host while every gesture is reverted ([§2.8](02-usb-transport.md)). *No state yet* keys on `flags_known`, not on `flags == 0`: told nothing and told it is orphaned both carry zero flags.
- **Controls**, on the hub for every page (user, 2026-10-11): *Stop/Start* pauses everything recorded over time, on both cores — frames received and lost, the rings' peaks and lost pushes, the temperature history, the USB bus events, the touch counters — and greys it on the pages; *Reset* clears all of it, the frame times and draw profile and the temperature's 5-minute window and overall peak included. *Freeze/Live* holds what every page shows at one moment while recording carries on underneath: pressing it takes one snapshot of every source (about 1.2 KB, dev builds only), every page then draws from it, a page opened while frozen included, and elapsed times are measured to that moment; live, each page re-reads only its own sources. What a page reads live when it looks — the link state, clocks, voltage, heap, Core 1's stack, uptime, last reset — is not recorded, so neither touches it. *Confirmations* is the mirror's `confirm_seq`, protocol state that other code compares, so the page counts it from a baseline that Reset moves, and moves past whatever was confirmed while stopped. The tap on Reset is itself a touch, so the touch card restarts from that one.
- **Cards**, caption left and value right. **LINK**: *Link* (sync state, P/A/C flags as digits, the confirmed volume and mute — never the provisional ones, which would re-merge what §2.8 keeps apart — confirmations, last message by its catalog name and how long ago, frames received); *Sending* (frames lost this session and since boot, queued, how long the frame in flight has waited, bracket open, resync phase); *USB bus*. **INPUT**: *Touch* (`ft6146_stats_t`: interrupts, reads, empty reads, recovered taps, worst latency from the controller's interrupt to LVGL taking the sample, failed reads in red, average and slowest transfer time on the bus); *Frames, finger down* and *Frames, finger up* (`lv_port_frame_stats`: every refresh LVGL completes in normal use — count, average, 95th and 99th percentile, worst, coloured against 60 and 30 fps like the benchmark — and the touch interrupts' CPU time per frame and as a share of all refresh time; a refresh counts as finger down if any touch sample since the previous one was pressed, so the refresh a release causes does too; the benchmark's own frames are left out). **SYSTEM**: *Processor*, *Clocks*, *Memory*, *Chip temperature* ([§6.6](06-execution-budget.md)) and *Core rings* (each ring's live occupancy as a bar with a marker at its peak, and lost pushes).
- **DRAW**, the draw profile (`lv_port_draw_stats`, Dev builds only through ld `--wrap`, `CMakeLists.txt`): a card per finger class with a column per frame range — slow (>40 ms), mid, fast (<22.2 ms) — and rows sorted costliest first: *Rect*, *Rounded*, *Glyphs*, *Labels*, *Shapes*, *Style* (lookups timed with the DWT cycle counter), *Other* (what is left of the frame: the tree walk and the draw events), and *Minor*, the kinds that measured under 1 ms a scrolling frame on every page — images, layers, the ring mask, layout and Core 1's wait for delivery — kept together so one that starts to cost still shows. Then Core 0's delivery time (in parallel, not part of the frame), object draws and style lookups per frame. A tap on a card cycles ms per frame, share of frame time, and the single worst frame. The wrappers cost ~3 ms a frame in Dev-Release, so Release frames are lower than the cards show.
- **Reading the frame cards.** Times are LVGL's refresh time (layout, drawing, flushing) in its 1 ms ticks, from a 1 ms histogram per card (1 KB of RAM); the overlay's `R`/`A` (`POD_PERF_MONITOR`) are the same figure over half-second windows. *Finger up* mixes idle repaints — the page's own refresh, the overlay — with momentum scrolling and settling, which draw as much as a drag: its average is pulled down by the first, its 99th percentile and worst set by the second, so it is not a like-for-like control for *Finger down*. The touch share on *Finger down* is the comparison that matters.
- **English only**, whatever the Pod's language, like the benchmark pages (user, 2026-10-11): a developer tool whose readings go into notes. Protocol message names are the catalog's.
- Colours: the status palette (§4.5). Lost frames this session and lost pushes are red; a since-boot loss inherited from an earlier session amber, as history rather than an alarm; a ring peak past half amber; a recovered tap green.

**What it costs, and who pays.**
- **A normal release carries none of it**: the hub, the pages, the button, the strings, the mailbox, every counter and the touch statistics are compiled out. Measured 2026-10-11: the Release image lost 1.7 KB of code and 112 B of RAM against the previous build, and its symbol table has no diagnostics left. The Dev-Release image grew 7.6 KB.
- **Core 1 does nothing for it while no page is open**: no objects, no timer, no reads. An open page refreshes what it shows every 250 ms and rewrites a label only when its text or colour changed, so a steady page redraws nothing; the chip reads (SYSTEM) (`chip_info_read` times two clocks) run once a second. The touch counters and the frame statistics are the exceptions, and stay on Core 1 because touch and rendering are Core 1's: a few increments per touch read and per refresh, nothing while recording is stopped.
- **Core 0 records from boot, page open or not** (`ipc/diag_mailbox.h`), so peaks reached in normal use are there when the page opens: it counts inbound frames, takes both rings' high-water marks — the inject ring's after its own push, the intent ring's as it starts draining it, so Core 1's push carries no telemetry — and publishes the snapshot at the end of each poll it was already awake for, only when something moved. The temperature sampling and the USB bus probe are Core 0's too, and check the same flag. The setting is RAM only: a reboot records again. The two requests back (recording on/off, reset) have one writer each — the reset is a counter Core 1 increments and Core 0 compares — and both `__sev()` Core 0 awake. **Each core clears its own figures**: Core 0 on taking the reset request (publishing once even while stopped, so the page shows them cleared), Core 1 its touch counters and frame statistics. Lost ring pushes are counted inside each ring by its producer, Core 1 for the intent ring, so Core 0 moves a baseline rather than become a second writer.
- Lost frames and lost pushes are counted on the failure path only, so a working link pays nothing for them.

**Readings worth knowing before trusting one.**
- **A host killed without `ServiceStopping` reads *Active* until the Pod next emits.** The stall clock runs against a frame *in flight*, and an idle Pod emits nothing unprompted, so a silent kill is caught at the next touch or injection — [service §16.5](../service/16-pod-protocol.md)'s lazy detection taken to its limit. In production the window is narrow: a forced kill without `ServiceStopping` is mostly an OS shutdown, where a bus-powered Pod loses power anyway.
- **Lost frames are two numbers because each destroys what the other preserves** (`auris_link.h`): this session's, and a total since boot or the last Reset. During Phase 5 a fresh session opened reading 135 drops inherited from a host that had just died; a total alone cannot say whether *this* session is healthy, and a session-only count would have zeroed those 135 at the moment someone finally looked.
- **Ring peaks, not occupancy, answer [§3.5](03-multicore.md)**: a ring that fills and drains between two refreshes reads 0 on both, which is exactly what Phase 5 saw at load. Either peak can understate a true one by a push racing it, never overstate it. A lost push is counted saturating, so a catastrophic ring never wraps back to a clean-looking number.
- **Uptime comes off the 64-bit µs clock** (`chip_info.c`): `to_ms_since_boot()` wraps at ~49.7 days, which on the reboot detector would read as a reboot that never happened.
## 4.10 LVGL integration

Built and hardware-confirmed 2026-09-20. `src/ui/lv_port.c` is the whole of it, for §4.4's stated reason.

**Draw buffers: two bands of 28 lines, 51 KB together.** Not the vendor LVGL port's 1/8 screen (58 lines, 106 KB). §4.2 already gives the reason — the bus is not the bottleneck, so buffer size should be chosen against the SRAM budget, and it asks the pair to stay inside ~60-80 KB. Even on purpose: `round_cb` snaps every area outward to the panel's even/odd 2-pixel addressing (§4.3), and an odd band height would make LVGL shrink its own chunking to compensate. It does handle that correctly — `get_max_row` in `lv_refr.c` decrements until the rounded height fits — but there is no reason to make it work.

**The flush waits at entry, not at exit.** `flush_cb` drains the previous transfer, starts this one, and reports ready immediately. That ordering is what produces the overlap §4.2 wants: band N's DMA runs while LVGL rasterizes band N+1 into the other buffer. It is safe *because* there are two buffers — LVGL draws into the other one next, and this one's transfer has been waited on by the time it comes back. **With a single buffer this would be a use-after-free of the pixels being transmitted**, so a drop to one buffer must move the wait to the exit. `lv_port_tick` waits once more after `lv_timer_handler` returns, which releases chip select before the core sleeps.

**`flush_cb` beats the watchdog, per band.** One `lv_timer_handler` call rasterizes and flushes every invalidated band, and a full-screen repaint is 17 of them, so this core can be inside that one call far longer than a loop iteration — exactly [§3.4](03-multicore.md)'s trap, arriving through the UI that replaced the 4.9 s simulated drag. Beating per band bounds the blind window to a band rather than a frame.

**`lv_conf.h` deviations from the v8.4.0 template**, each carrying an `AURIS:` comment in the file so a future template diff can tell our decisions from upstream's defaults:

| Setting | Value | Why |
|---|---|---|
| `LV_COLOR_16_SWAP` | 1 | The CO5300 takes RGB565 MSB-first (§4.1). Getting it wrong renders green as red rather than failing. |
| `LV_TICK_CUSTOM` | 1, `to_ms_since_boot` | Removes a 1 ms timer whose only job would be `lv_tick_inc`. The 32-bit wrap at ~49.7 days is harmless because LVGL only takes unsigned differences of it. |
| `LV_DPI_DEF` | 326 | Measured, not defaulted: 466 px across 1.43". LVGL sizes default paddings through `LV_DPX`, which at the stock 130 come out physically tiny on a screen this dense. |
| `LV_INDEV_DEF_READ_PERIOD` | 5 | [§5.4](05-touch-interaction.md)'s first finding. Only the timer's starting value — `lv_port.c` then sets it from the tunable. |
| `LV_FONT_UNSCII_16` | 1 | Monospace, for the developer tools' button labels, which have no glyphs. |
| `LV_FONT_MONTSERRAT_24` | 1 | The caption under a fault icon. 14 would be ~1.1 mm tall here. |
| `LV_FONT_CUSTOM_DECLARE` | the two icon fonts | §4.6. |

**Cost:** 51 KB of draw buffers plus LVGL's 48 KB heap (`LV_MEM_SIZE`, the vendor's figure, still to be re-measured against the real widget tree per [§6.4](06-execution-budget.md)) — 106 KB of SRAM against 520 KB total, which is also 37 KB *less* than before, because `text_panel`'s band buffers left the build with it. Flash went from 29 KB to 326 KB, 7% of the 4 MB image budget; roughly 43 KB of that is the icon fonts (§4.6).

## 4.11 The settings panel (built 2026-09-25, tried on hardware by 2026-09-28)

`src/ui/settings_panel.c`. It is specified by the user, and every point below is theirs unless marked otherwise.

**Shape and motion**
- **It is a disc, not a rectangle.** The panel and each page are full-size circles in `AURIS_COLOR_PANEL` (just off black, so the round edge is visible while it slides). They live on LVGL's top layer.
- **It follows the finger in real time**, with no stepping.
- **Tearing is accepted.** This is a full-screen sweep of the kind §4.3 warns about. The user's call is that it cannot be fixed and is not worth designing around.
- **Solid disc, over black — changed on hardware 2026-09-25.** The first version faded in over the live main screen, and ran at 70–200 ms per frame (measured with the `POD_PERF_MONITOR` readout). The dominant cost was the screen underneath: LVGL never skips drawing the screen under a top-layer object, however opaque, so the full-circle arc was rasterised in every band of every frame. Several variants were measured on the panel (fade on or off, round or square edge, main screen drawn or not). The user chose no fade, round disc, and main screen not drawn while the panel is anywhere on screen (`main_screen_set_covered`, via opacity, since `show_view` owns the hidden flags).
- **Pages appear instantly** (user); only the swipe that closes one animates.
- **Touch is read during rendering too.** LVGL reads input only between frames, which at slide frame times left a swipe with one or two samples. The touch driver's own interrupts read every report the controller raises while a frame draws, into a queue with each sample's capture time; LVGL takes them in order after the frame (`touch_read_cb`, the only input path, so this covers every touch interaction), and the slide's speed is computed from those times (`lv_port_input_time`). The driver also records the lift point on every release; before, it kept the last read position, so a flick read as a finger that had stopped. From 2026-09-25 to 2026-10-11 the reading was done by `flush_cb`, once per band with a blocking read; [§5.1](05-touch-interaction.md) says what that cost and why it changed.
- `LV_MEM_SIZE` is 72 KB provisionally. It was raised on a wrong premise: plain `opa` needs no layer in 8.4. Measured use with the panel built is 14% (about 10 KB); with the Info page open, then the heaviest page with its diagnostics, 29% (about 21 KB) and 2% fragmentation (2026-09-28, [§6.6](06-execution-budget.md)). The developer pages (§4.9) are the heaviest now; their figure is on SYSTEM's Memory card. It could come down by roughly 40 KB while keeping twice the peak; left at 72 KB while RAM is not short.

**Release rule** (`slide_release`), shared by the panel and the pages:
- A flick faster than `slide_fling_px_s` decides by its direction alone.
- Otherwise, any clear movement decides by its direction: reversing before release means "put it back". "Clear" means faster than an eighth of the fling speed.
- A finger held still decides by position against `slide_commit_pct`.

The panel then travels the rest of the way at `slide_settle_px_s`, a constant speed rather than a constant duration. All three values are calibration in `input_tunables.h`; judged on the panel and accepted (user, 2026-10-11).

**Opening.** A downward-dominant drag opens the panel. It can start from the mute area, or from anywhere in a fault view, because the panel works whatever the pairing state. The arc's annulus is excluded, because a drag there adjusts the volume. The choice is made once, when the press crosses `move_cancel_px`. The panel starts under the finger, with no jump by that threshold.

**Inside the open panel**
- The buttons are 104 px round icon-only buttons, in as few rows as three to a row allows, spread as evenly as they go: 4 is 2 + 2, 5 is 2 + 3, 7 is 1 + 3 + 3. The shorter row, if any, is the top one, centred, since the circle is narrowest there (user, 2026-09-28).
- **The rows and the bottom status scroll together, and nothing but the round glass clips them** — there is no rectangular window. Everything is anchored at the bottom (`panel_layout`): with the scroll at its bottom end the status sits exactly where the main screen's name does, a second line pushing the first up as there. A layout that fits never moves, and is centred on its full rows (all but a shorter top one), so the widest part of the layout lies across the widest part of the circle — 2 + 3 puts the three on the centre line, 2 + 2 straddles it (user, 2026-09-28) — but never closer than 24 px to the status. A layout that scrolls rests stacked up from the status with that gap.
- **It scrolls only when the top row, at rest, would sit further from centre than that row's reach** — how far a row of that width may go with every button whole inside the circle less a 30 px margin — the rim gap of a bottom triplet above a one-line status, so the list ends as far from the edge at its top as at its bottom (`row_reach`: ~80 px for three, ~136 for two, ~151 for one). Scrolling to the other end brings the top row to exactly that reach. With today's four or five buttons nothing scrolls. When the status changes while the panel is open (alias rewrapped, fault shown or cleared), the layout is recomputed and the scroll clamped; at the bottom end it stays there.
- **A curved scrollbar** runs along the right-hand rim of every scrolling surface — the panel's list, tall pages, the benchmark summary (60° centred on 3 o'clock, 3 px in from the edge so it stays clear of the buttons, an `lv_arc` on the disc, display only), shown only when the content scrolls: a dim track, and a thumb whose length is the share of the list on screen and whose position follows the scroll.
- **Momentum scrolling** on every scrolling surface (the panel's list, tall pages, the benchmark summary): released faster than `scroll_fling_min_px_s`, a list carries on, slowing at a constant `scroll_decel_px_s2` until it stops or reaches an end (`kinetic_t`); a touch stops it where it is. On the panel it never carries on into closing the panel. Both values are starting guesses in `input_tunables.h`.
- **The list opens scrolled to its end.** A drag up first scrolls toward that end, and once there it moves the panel away. A drag down first brings a lifted panel back, then scrolls toward the first buttons. `apply_panel_step` does both from one gesture; LVGL scrolling is not used, because it cannot hand a drag over to something else.
- Buttons bubble their events to the panel, and a tap is recognised by distance, as on the main screen ([§5.2](05-touch-interaction.md)).
- **The bottom** (the last item of the scrolling content, above) shows the endpoint's alias (wrapped by `text_wrap`, in the main screen's name position) while the view is `CONTROLS`. Otherwise it shows the current fault's small icon in its status colour. `main_screen.c` feeds it through `settings_panel_set_status`.

**The buttons**
- **Display** opens a page with three sliders: brightness, brightness when idle, and "dim after". The brightness sliders show no numbers (user); the timeout's value is in its caption. The timeout steps are 10 s, 15 s, 30 s, 1 min, 2 min, 5 min, 10 min, and never, which sits at the far right.
  - A brightness change applies live.
  - While the idle slider is held, the panel previews the idle level (`lv_port_backlight_preview`).
- **Rotate** adds 90° clockwise to the orientation on each tap (§4.12).
- **Language** opens a list of the languages in `ui/i18n.c`. Each name is shown in its own language, and a tap applies it immediately.
- **Info** shows the firmware version, protocol version, USB serial (the same string the descriptor reports) and hardware.

**Pages**
- A page appears in place. A sideways swipe in either direction closes it, with the same follow-then-release behaviour as the panel. Closing returns to the panel, or for a page opened from the Dev Tools hub, to the hub (§4.9).
- **The panel is hidden while a page is open (user, 2026-09-28)**, the page-level version of the main screen being dropped under the panel. A page appears at once, so the panel's disappearing is never seen; a swiped page slides off over black, and the panel returns when the page is gone. The overlapping design was given up for frame rate: LVGL v8 skips nothing hidden behind another object on the top layer, so the panel and its buttons were drawn under every frame of a page's slide — the slowest case the render benchmark measured ([§6.6](06-execution-budget.md)). A full-disc snapshot, the other way out, needs 434–650 KB against ~117 KB of free RAM. The benchmark's "Page over panel" scenario still draws the overlap, so its figures stay comparable; no scenario measures a page over black.
- **A page opened with no panel under it** — the benchmark summary — covers the main screen instead, because its ring mask would otherwise show as a background-coloured band over it (`main_screen_set_covered`), and uncovers it once fully closed (user, 2026-09-28). The benchmark's own page scenarios open through a separate path and still draw what they always measured.
- Sliders don't bubble their events, so dragging one only adjusts it.
- A page is deleted when it closes and rebuilt when it opens, so it always uses the current language and costs nothing while closed.

**Persistence.** Settings apply from RAM immediately. When the panel settles hidden it calls `pod_settings_request_commit()`: a flag plus `__sev()`, serviced by Core 0's loop ([§9.3](09-runtime-tunables.md)'s commit policy, now implemented).

**Developer tools** (Debug and Dev-Release builds only, [§7.2](07-toolchain-build.md)): after the user buttons, **DEV**, a pair of curly braces (§4.6.1), opens the Dev Tools hub (§4.9), which holds every other developer tool; five buttons lay out 2 + 3. The hub is built from this panel's grid and layout (`grid_create`, `grid_layout`).

**Not built yet**
- Themes.

## 4.12 Orientation, brightness and idle dimming (built 2026-09-25, tried on hardware by 2026-09-28)

- **Rotation is done in software, in `flush_cb`.** The panel has no usable hardware rotation: the vendor BSP's `set_rotation` prints "not supported", and its MADCTL is 0x00. LVGL v8's `sw_rotate` can't be used here, for two reasons read from `lv_refr.c`:
  - its 90° path flushes chunk after chunk out of one temporary buffer, which our ready-immediately async flush would overwrite while the DMA is still reading it;
  - its chunk heights are odd for most widths, which breaks §4.3's 2-pixel addressing.

  So LVGL renders the logical frame. 180° reverses the band in place. 90° and 270° transpose the whole band into one of two band-sized buffers of our own (2 × 26 KB), used alternately across flushes, and send it as **one** transfer — a rotated band is still one rectangle on the panel — which runs while LVGL draws the next band, as at 0°. The transpose works 2 × 2 pixels at a time with 32-bit accesses, relying on the rounder's even sizes and word-aligned buffers, with a per-pixel fallback otherwise. Touch gets the inverse mapping. The index arithmetic was checked on the host for all four orientations against a simulated panel, including alignment, and the block transpose against the per-pixel loop for every even band size and both quarter turns.

  **Changed 2026-09-28 (render benchmark item 3)**: the first version transposed into two 4 KB buffers in chunks, and each chunk waited on the previous transfer, so the bus hid only behind the next chunk's transpose; once the clock rose ([§7.2](07-toolchain-build.md)) that cost ~4 ms of every 90° frame. Rotation now costs about 2 ms a frame (panel slide 17.1 ms at 90° against 15.2 at 0°, 220 MHz), from about 9. Measurements: [§6.6](06-execution-budget.md).
- **Brightness is written only between frames**, at the end of `lv_port_tick` after the bus is idle, because the command shares the bus with the pixels. There are three sources, highest priority first: the slider preview, the idle level after `idle_dim_timeout_s` of LVGL inactivity, and normal brightness. A touch wakes the panel and also acts as it normally would.
- **Two scales (user's spec, 2026-09-25).**
  - **User scale:** both settings are plain 0–100%. Brightness is the level; idle is a percentage *of* brightness, and 100% means dimming changes nothing, so the feature is off.
  - **Accepted panel range:** `PANEL_BRIGHTNESS_FLOOR_PCT`/`CEILING_PCT` in `lv_port.c`, the one place that decides what user 0% and 100% mean on the panel register. The floor keeps 0% visibly lit, so no setting can black out the control that would undo it. The ceiling can sit below the peak to spare the OLED.
  - The user scale maps linearly onto that range, computed in basis points so nothing is rounded away. With a 15–90% range, brightness 70% and idle 50% give 67.5% and 41.25% of the panel.
  - **15–90%** was judged on the panel and accepted (user, 2026-10-11).
  - `co5300_set_brightness_raw` now takes the bare register. The vendor's 0x25-floor mapping is gone; the floor is the accepted range's job now.
  - The stored `dim_brightness` byte was reinterpreted without a layout bump. Every old value is still valid 0–100, and `pod_settings_init` re-clamps whatever it loads.
