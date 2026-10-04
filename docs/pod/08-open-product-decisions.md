# 8. Open Items and Product Decisions

Genuinely undecided items needing the user's call (protocol and design decisions are proposed with pros and cons, never picked unilaterally), plus open technical points. Each links to its section. Closed items are removed once written into their section; notable closures for orientation: pending-state visualisation ([§2.8](02-usb-transport.md), [§4.5](04-display-rendering.md)), delta coalescing by quantisation ([§5.3](05-touch-interaction.md)), the IRQ-gated touch read accepted as compliant ([§5.1](05-touch-interaction.md)), LVGL v8 ([§4.4](04-display-rendering.md)), icon fonts ([§4.6](04-display-rendering.md)), the first-tap-after-idle fix ([§5.4](05-touch-interaction.md)), long-press deliberately unassigned (user, 2026-10-03 — no use for it).

## Product decisions

- **Suspend-current USB compliance** ([§2.6](02-usb-transport.md)) — a real low-power suspend state (blank the display, idle Core 1) vs. declaring the device self-powered.
- **Whether the Pod advertises its own settings catalogue** ([§9](09-runtime-tunables.md)) — the alternative is Nexus compiling in a list of languages/themes, which drifts the moment a firmware release adds one without touching `protocol_version`. Stable IDs already prevent an ID meaning something *else*; a catalogue would also mean Nexus never needs to know a Pod's firmware version. Would follow [root §5.2](../root/05-interoperability.md)'s `SettingInfo` pattern. Open within it: control channel (fixed 64-byte frames) or Bulk, since this is the first Pod→host payload whose size depends on content.
- **Whether the input calibration becomes persisted, user-settable values** ([§9](09-runtime-tunables.md)) — today a RAM-only tunables group. Moving it into `pod_settings` costs a `POD_SETTINGS_LAYOUT_VERSION` bump and a migration ([§9.5](09-runtime-tunables.md)), which is why it has not been done speculatively.
- **Blob store shape** ([§9.3](09-runtime-tunables.md)) — whole-set A/B banks (what [§9.2](09-runtime-tunables.md)'s never-deltas rule implies, no filesystem) vs. individually replaceable items (where LittleFS starts earning its ~15 KB). Not urgent: no confirmed blob, only the address space is committed.

## Open technical points

- **The dev-tools panel** ([§4.9](04-display-rendering.md)) — the LVGL replacement for the debug screen, behind `POD_DEV_TOOLS`; unbuilt. Needed to read `ft6146_stats_t` (next point) and the ring/TX counters on hardware.
- **Whether the FT6146 populates the FT6206 event flag** ([§5.4](05-touch-interaction.md)) — the lost-tap recovery depends on it and is harmless if not; `ft6146_stats_t.recovered` answers it, unread so far.
- **Ring overflow policy** ([§3.5](03-multicore.md)) for the intent and injection rings under load heavier than anything tested; measured margin 16× ([§2.9](02-usb-transport.md)), so close to theoretical.
- **Core-0-hang backstop** beyond the dual-liveness watchdog ([§3.5](03-multicore.md)).
- **Whether the shape-must-match-the-device rule ([§2.2](02-usb-transport.md)) generalises** beyond the one Windows build it was tested on.
- **`Auris.PodTestBench`'s volume-continuity invariant is stale** — `InvariantChecker.VolumeStepBp = 800`, the delta size of the interaction simulator deleted in `cd96cc5`; injections carry an absolute target, so every injected change reports a false violation. Bench-side fix.
- **Panel judgement still owed**: icon weight and grade, `volume_off`'s optical centring, the two-line name layout, the 15–90% brightness range ([§4.8](04-display-rendering.md), [§4.12](04-display-rendering.md)); the settings-panel slide calibration values ([§4.11](04-display-rendering.md)).
- **Heavy inbound traffic during a flash write** — only lightly exercised ([§9.4](09-runtime-tunables.md)).
- **Long-term stability at the 220 MHz dev clock** ([§7.2](07-toolchain-build.md)).
