# Auris Pod — Index

Firmware for the Waveshare RP2350 Touch AMOLED 1.43" (466×466 round CO5300 panel, FT6146 single-touch, 16 MB flash, 520 KB SRAM): a realtime view/controller of one Service-owned audio state. C, Pico SDK 2.3.1, TinyUSB, LVGL 8.4.0 (vendored in `lib/lvgl`). Core 0 = USB + protocol + panel delivery, Core 1 = LVGL + touch (a whole core for rendering). The IMU (QMI8658) and RTC (PCF85063) are out of scope. Chapters live in `docs/pod/`, one per section number (numbers are stable citation IDs; §1 Scope is this paragraph). Firmware changelog: `src/Auris.Pod/CHANGELOG.md`. Hardware reference (datasheets, schematic, vendor demo): the [board's Waveshare wiki page](https://www.waveshare.com/wiki/RP2350-Touch-AMOLED-1.43) ([root §6](../../docs/root/06-repository-structure.md)).

Bound by the root rules and contracts in [`/CLAUDE.md`](../../CLAUDE.md). The wire protocol is shared with Service: [service §16](../../docs/service/16-pod-protocol.md).

## Rules that always apply here

- **Performance and footprint first**; abstraction is earned. Measure (render benchmark, DWT) before optimising, one variable at a time ([§6](../../docs/pod/06-execution-budget.md)).
- **No `lv_*` call outside Core 1, and every display/input-facing `lv_*` call stays in `src/ui/lv_port.c`** (keeps a future LVGL 9 port to one file) ([§3.2](../../docs/pod/03-multicore.md), [§4.4](../../docs/pod/04-display-rendering.md)).
- **Nothing blocks without beating the watchdog** — a core asleep in a long routine looks wedged. Flash writes are **one sector per lock acquisition**, never hoisted ([§3.4](../../docs/pod/03-multicore.md)). **Never write flash during USB enumeration** ([§9.4](../../docs/pod/09-runtime-tunables.md)).
- **The Pod never echoes**: it emits volume/mute only from real touch, never in response to a `StateSync`, and never shows a value as true before Service confirms it ([§2.7](../../docs/pod/02-usb-transport.md)).
- **No polling** beyond what [§5.1](../../docs/pod/05-touch-interaction.md) accepts (IRQ-gated touch read, LVGL's render clock).
- **Keep animated regions small** — there is no usable tearing-effect signal on this board ([§4.3](../../docs/pod/04-display-rendering.md)).
- **USB descriptors**: compute every MS OS 2.0 length from named constants; `bcdDevice` stays `0x0001` forever (never tied to the firmware version); never request idle suspend ([§2.2, §2.4](../../docs/pod/02-usb-transport.md)).
- **The flash map is a contract** with every Pod in the field (settings at `0xFF0000`, blob region at `0x800000`, A/B slots) ([§9.3](../../docs/pod/09-runtime-tunables.md)).
- **A change to the firmware's logic updates Virtual Pod in the same change**: `tools/debug/Auris.VirtualPod.Firmware` ports `control_link.c`, `auris_link.c`, `bulk_transfer.c`, `tunable_set.c`, `pod_state.c`, `core1_main.c`, `main_screen.c`'s and `settings_panel.c`'s logic, the tunables and the settings, file for file ([service §9.2](../../docs/service/09-debug-bridge.md)). Rendering, drivers and storage internals are not ported.
- **`lib/lvgl` carries local patches**, marked `AURIS PATCH` and listed in [§4.10](../../docs/pod/04-display-rendering.md): never replace it with an upstream copy without re-applying them.
- **Generated files are never hand-edited**: `generated/auris_protocol.h` (`tools/protocol-gen`), icon/text fonts (`tools/icon-gen`), `pt.bin`.
- **Test on the Dev-Release build** (`build-devrel/`) until an SWD probe exists; Debug is `-O0` ([§7.2](../../docs/pod/07-toolchain-build.md)). Build through a multi-line `vcvarsall.bat` script, with tools found through `PICO_SDK_PATH`, `PATH` and `vswhere`, never a machine's folders ([§7](../../docs/pod/07-toolchain-build.md)). Drive hardware tests yourself; ask the user only for physical actions.

## Chapters

| § | File | Read when | Skip when |
|---|---|---|---|
| 2 | [USB transport & link](../../docs/pod/02-usb-transport.md) | Descriptors, MS OS 2.0 traps, endpoints, the class driver, TX queue; **link state, bus suspend/resume, availability gating, echo filtering, `ResyncRequest`, `Unanswered`**; the Data channel as built ([§2.3](../../docs/pod/02-usb-transport.md)); the duplex test campaign and its lessons ([§2.9](../../docs/pod/02-usb-transport.md)); **the low-power suspend** (panel, touch, clock and voltage, [§2.10](../../docs/pod/02-usb-transport.md)) | Pure UI/rendering |
| 3 | [Multicore](../../docs/pod/03-multicore.md) | Core split, cross-core rings/mailboxes, boot, stacks, watchdog, ring capacity results | Single-core logic |
| 4 | [Display & UI](../../docs/pod/04-display-rendering.md) | Panel/bus facts, buffers, tearing, LVGL integration, main screen layout and views, colours, icons/fonts, settings panel, rotation, brightness, developer tools | USB/protocol work |
| 5 | [Touch](../../docs/pod/05-touch-interaction.md) | FT6146, hit areas, tap vs drag, arc behaviour, delta quantisation, touch defects and fixes, **the touch lock** ([§5.5](../../docs/pod/05-touch-interaction.md)) | — |
| 6 | [Execution budget](../../docs/pod/06-execution-budget.md) | Performance work: code in SRAM, clocks, memory, **render benchmark results**, temperature, chip diagnostics | Feature work with no perf angle |
| 7 | [Toolchain & build](../../docs/pod/07-toolchain-build.md) | Building, toolchain versions and how each tool is found, flashing, **releases** (final, optional betas), Debug/Dev-Release/Release variants, clock per variant | Code changes only |
| 8 | [Open items](../../docs/pod/08-open-product-decisions.md) | Starting Pod work; product decisions awaiting the user | — |
| 9 | [Tunables & storage](../../docs/pod/09-runtime-tunables.md) | Tunables ownership and their contract catalog, how a pushed set is adopted, persisted settings, the flash map, the settings journal, what flash writes do to USB | — |
| 10 | [Firmware update](../../docs/pod/10-firmware-update.md) | Loader entry, A/B slots, address translation, TBYB confirm, Pods in the field, the image's Auris identity | — |
| 11 | [Test bench](../../docs/pod/11-test-bench.md) | Testing or debugging the real Pod without Service: the bench SDK, running it on hardware, the scenario suite, Windows and picotool facts it established, what it does not cover | Work verified only on Virtual Pod |

## Related elsewhere

- Protocol, handshake and service-down detection from Service's side: [service §16](../../docs/service/16-pod-protocol.md); update driver: [service §23](../../docs/service/23-pod-firmware-update.md).
- WinUSB host-side traps and expected timings on a real Pod: [service §22](../../docs/service/22-first-real-pod-run.md).
- The interoperability contract (USB shape, channels, versioning, firmware update): [root §5.3–§5.7](../../docs/root/05-interoperability.md).
