# 9. Runtime Tunables

Added 2026-09-19. Every value in the firmware that is a *choice* rather than a fact is runtime state behind an accessor, never a constant baked into a comparison. **Since 2026-10-12 the tunables' catalog — key, wire type, default, range — is the protocol contract's** (`tools/protocol-gen/schema/control_protocol.yaml`, `tunables:`; [root §5.4](../root/05-interoperability.md)), generated into `auris_protocol.h`, with the reasoning behind each number beside it there; a Dev-Release PC can set them over the Bulk channel (§9.2).

**Three ownerships, which must not be blurred.**

- **Link timing** (`tunables.h`, contract group `link`) — protocol timing that only means anything relative to a value on the PC: the resync wait ([§2.7](02-usb-transport.md)), the service-stall timeout, the short `resync_grace_ms` ([§2.8](02-usb-transport.md)), and the Bulk transfer's two idle timeouts ([§2.3](02-usb-transport.md)). **The contract's defaults are this device's own working configuration** and a Pod normally runs on them for life; the PC may hold an optional per-Pod override, saved only from a Dev-Release and sent only where one exists ([service §18.2](../service/18-release-variants.md), [§19](../service/19-per-pod-overrides.md)). Not meaningful for a *user* to set: they are calibration, found by measurement. The resync wait's relation to Service's `change-timeout-ms` matters only when the Pod's own `ChangeEnd` never reached the host ([§2.8](02-usb-transport.md)).
- **Pod-owned** — properties of this piece of hardware with no counterpart on the PC at all: display brightness, dimmed brightness after inactivity, the inactivity timeout, screen orientation, active language and theme. These belong on the Pod and persist there. **They exist as of 2026-09-20** in `src/pod_settings.h` — deliberately a separate file from `tunables.h`, which holds only the PC-overridable group; merging them would blur the distinction that decides what reaches flash at all. The settings panel ([§4.11](04-display-rendering.md)) sets them; the record is versioned so the storage could precede its callers.

  **Ownership is not the same as which UI sets it.** A Pod-owned setting can perfectly well be *changed* from Nexus, over the pipe and the wire — ownership is about where truth lives and what survives with no PC attached, not about who has a form for it. Nexus does not edit them today; if it ever does, it learns them the way it learns the tunables — a catalog in the protocol contract (§9.2), not one the Pod advertises (user, 2026-10-13). The opposite of the PC-overridable group, where the Pod never persists what the PC sends.

  **Stable IDs, never ordinals**, for `language_id` and `theme_id`. A position in a list means something different the moment the list is reordered, and these are eventually set by a Nexus that may know a different firmware's catalogue. The catalogue is part of the protocol contract (above), so **adding or changing a language or theme bumps `protocol_version`** (user, 2026-10-19): [root §5.6](../root/05-interoperability.md)'s exact match then rules out a Nexus and a firmware that disagree on it. The price is that a new theme or language needs Service and Pod to update together. Rejected: the Pod advertising its own catalogue (decided against 2026-10-13, above), and tolerating unknown IDs with no bump, which lets the catalogue drift while the version check reports everything fine.

- **Calibration** — `src/ui/input_tunables.h` (contract group `input`), added 2026-09-20. Owned by Core 1; a pushed set reaches it through a latest-wins mailbox taken between ticks, and the values LVGL holds itself (the arc's rate, the read period) are pushed again then. Properties of *this panel and this hardware* rather than of a relationship or of a preference: the Core 1 loop period, the LVGL input read period, the tap-versus-drag threshold, the arc's dead-gap tolerance and slew rate, and the silent-contact confirmation wait. Nobody chooses these; they are measured once and then left alone. [§5.4](05-touch-interaction.md) is where the two that moved furthest got their values.

  **Not persisted, and that is a decision rather than an omission.** `pod_settings`' record shape *is* the on-flash layout — its size selects the journal's slot size and therefore where every record lives (§9.5) — so growing it costs a `POD_SETTINGS_LAYOUT_VERSION` bump and a carry-over of the old layout that must write nothing at boot, the one window §9.4 says a write must not happen in (§9.5 shows the shape). That is a great deal to spend on values that change when a developer measures something rather than when a user prefers something.

  **Decided 2026-10-12 (user): they stay calibration, never user settings** — Dev-Release tunables, reachable per Pod through the override path (§9.2, [service §19](../service/19-per-pod-overrides.md)). The one user setting considered, touch sensitivity (Low / Normal / High), was built and dropped the same day: the controller has no working sensitivity control ([§5.1](05-touch-interaction.md)), and a software filter could only make touch *less* sensitive, which on its own the user judged not worth a setting. Should one ever be added, `pod_settings_values_t`'s `reserved` byte (always written 0) holds it with no layout bump, provided 0 means the default.

  It shares the other groups' discipline: runtime state behind accessors rather than `#define`s, and values that are clamped rather than rejected. Two of the ranges carry real reasoning rather than round numbers — a tick of 0 would turn Core 1's loop into a busy spin, and a movement threshold near zero would cancel every tap, since a contact patch's reported centre always drifts a little, leaving a mute button that can never be pressed and no visible reason why.

**The Pod holds no copy of any Service setting.** It receives a number and uses it. In particular it does not know `change-timeout-ms` and computes no margin against it — nothing on either side does; keeping the two sensible is manual calibration ([service §18.2](../service/18-release-variants.md)). A copy of a value owned elsewhere, which nothing on the wire currently carries, is a number guaranteed to be a guess and silently wrong the moment the real one is tuned; holding one would have reintroduced, somewhere less visible, exactly the drift that pairing the settings is meant to prevent.

**Values are clamped rather than rejected.** They are fed from off-device, and an out-of-range value should degrade to something workable rather than leave the Pod unable to notice a dead host, or asking for a resync every few milliseconds. The echo reports what was actually adopted (§9.2). One file adopts for both groups: `src/tunable_set.c` keeps the whole table, clamps to the generated ranges, and hands each group to its owner (`pod_tunables_adopt`, `input_tunables_publish`).

**Deliberately not tunable, and deliberately absent from that file: the watchdog window and its nudge period** (`watchdog.c`, [§3.4](03-multicore.md)). Those are a safety mechanism rather than a preference — a bad value does not degrade behaviour, it stops the Pod recovering from a wedged core. Nothing off-device should be able to reach them.

## 9.1 Persistence: each ownership implies its own location

Decided 2026-09-19. The split above answers this, and answers it differently for each half.

**PC-overridable calibrations are never persisted on the Pod.** The Pod's defaults are its real values, held in RAM, and an override is adopted (clamped) for the session only. Burning an override to flash would put a copy of someone else's fact on the device and be wrong the moment the Pod meets a different PC: it would start, silently, on the previous machine's tuning. There is also no window where the Pod needs one first, since it emits nothing until told it is controllable. (Until 2026-09-21 this read "Service re-sends them each session" — wrong: most sessions carry no calibration traffic at all, and that is the steady state.) The PC keeps the overrides per serial ([service §19](../service/19-per-pod-overrides.md)) and sends them over the Bulk channel (§9.2); the Pod clamps and adopts whatever arrives, and cannot tell an override from its own default once adopted. A Pod that reboots is back on its defaults until the next transfer.

**And nothing correlates the two sides.** An override is an arbitrary figure a developer chose for this unit, sent regardless of what that Service is running; no code on either side derives one from the other, checks them against each other, or refuses an inconsistent pair ([service §18.2](../service/18-release-variants.md)). `DEFAULT_RESYNC_TIMEOUT_MS`'s comment names Service's 1500 ms because that is where the number came from when it was picked by hand — which is the right way to record a hand-tuned default and **not** a runtime relationship. Choosing a working combination is manual calibration, and it belongs to whoever is holding the dev tools.

**Pod-owned settings are persisted in flash.** Brightness and idle dimming must survive a reboot with no PC present at all — a Pod on a phone charger is still a Pod. Persistence has to be local or it is not persistence.

**Built 2026-09-20 — see §9.3 for the map and the two stores.** The hazards this section anticipated all turned out to be real, and each is answered there rather than restated here:

- RP2350 has no EEPROM. Persisting means writing the same QSPI flash the firmware executes from, which requires suspending XIP — and **the other core must not be executing from flash during the write**. Getting it wrong is a hard fault, not a bad value. *(Answered: the SDK's `flash_safe_execute` owns the lockout; `flash_raw` is the only caller.)*
- Erase granularity 4 KB, program 256 bytes, so it wants a reserved region past the end of the image. A UF2 flash only erases the sectors the image covers, so such a region survives firmware updates — useful, but it means the layout must be version-tagged so an update can migrate or reject a stale one. *(Answered: `POD_SETTINGS_LAYOUT_VERSION`; a record of a layout the firmware cannot read reads as absent, and layout 1 is carried into layout 2 (§9.5). The UF2-preserves-the-region assumption itself was confirmed on hardware 2026-09-20, §9.5.)*
- Endurance is ample for settings but not for a slider: write on settle, never per-change. *(Answered: commit on settings-panel close, so a whole dragged slider costs one write.)*
- A two-slot alternating write with a CRC is the minimum, so a power cut mid-write cannot leave settings unreadable. *(Answered, and generalised: the journal in §9.5 is the same guarantee across 256 slots rather than two, which additionally removes the erase from 15 saves in 16. It also makes a watchdog reboot mid-write harmless.)*

## 9.2 Transport: the whole set, over Bulk

Decided 2026-09-19. Calibrations travel as **one complete set over the Bulk data channel** ([§2.3](02-usb-transport.md)), not as messages on the control channel.

This is not a new decision so much as honouring one already made: [root §5.3](../root/05-interoperability.md) already earmarks the Data channel for "firmware update, theme/config payloads". Routing settings through the control channel would have been the deviation. It also means the pause/resume orchestration [§2.3](02-usb-transport.md) requires exists for this anyway — the marginal cost of reusing it is close to nothing, and it removes any size ceiling, so the calibration set can grow without ever forcing a migration from one channel to the other later. That last point is the same argument that settled the descriptor shape in [§2.1](02-usb-transport.md): pay nothing now to avoid a forced change on every deployed Pod later.

**Whole set, never deltas** — the same choice `StateSync` already makes for audio state (and the reason Service never sends `SetVolume`/`SetMute` *as state*: those exist only as developer injection, [service §16.1](../service/16-pod-protocol.md)). A snapshot is idempotent, has no partial state to reason about, and makes re-sending after a reconnect trivially correct rather than a sequence to orchestrate.

**As built (2026-10-12/13, protocol 5).** The set names only the overrides, as `key · type · value` entries; every tunable it leaves out returns to its default, so an empty set means "all defaults" and no "unset" value is needed (a sentinel such as 0 was rejected: `arc_gap_tolerance_deg` legitimately takes 0). The Pod answers with its whole adopted table. The wire format, timing and exclusivity rules are [root §5.3.1](../root/05-interoperability.md); the firmware side [§2.3](02-usb-transport.md). Two corrections to the conditions this section first set (2026-09-19), both decided with the user 2026-10-12:
- **The transfer goes before the first `StateSync`, not after it**, so the Pod shows "Configuring…" before its main screen and runs on its tunables from the start. "Not in the handshake path" still holds: the handshake has completed, and a failed transfer ends in a `StateSync` all the same — the Pod runs on defaults, never "no session".
- **The pause protocol is the transfer itself**: the header puts the Pod in its waiting state, the reply (or an idle timeout) ends it; there is no separate pause or resume message.

## 9.3 The flash map and the two stores

Designed and built 2026-09-20. Source of truth for the numbers is `src/storage/flash_layout.h`; this section is the reasoning behind them.

**Hardware ground truth, and a correction.** The QSPI part is a **`W25Q128JVSI`** — 128 Mbit, **16 MB** — confirmed three ways: the schematic in `WaveShare RP2350 Touch AMOLED datasheet.pdf`, the device's own silkscreen, and the vendor's published specification. 4 KB sector erase, 256-byte page program. Until this date the build declared `PICO_BOARD pico2`, whose SDK header hardcodes 4 MB; we had copied that line from WaveShare's own demo, where it is harmless because nothing there comes within two orders of magnitude of the bound. It is not harmless here. A region derived from `PICO_FLASH_SIZE_BYTES` would sit at the 4 MB mark — real, addressable flash, so nothing would look broken — and would **move** if the constant were later corrected, so every deployed Pod's settings would read as absent and fall back to defaults. A silent factory reset delivered by a firmware update, with no crash to point at it. Hence `boards/waveshare_rp2350_touch_amoled_143.h`, and hence absolute addresses below rather than arithmetic on an SDK constant.

**The map.** Reserving address space is free; choosing it late is a migration. These numbers are a contract with every Pod already in the field.

```
0x000000  firmware image, grows up   (bounded at 4 MB)
0x400000  ... slack, unassigned ...
0x800000  blob region, ~8 MB          RESERVED, NOT BUILT
0xFF0000  settings, 64 KB             journalled, 16 sectors x 16 slots (§9.5)
0xFFFFFF  end of flash
```

**The blob region's store shape is deferred until a first blob exists** (user, 2026-10-13): whole-set A/B banks (what §9.2's never-deltas rule implies, no filesystem) or individually replaceable items (where LittleFS starts earning its ~15 KB). Only the address space is committed.

**The image budget is two slots** since the firmware-update work ([§10](10-firmware-update.md)), built 2026-10-03 in firmware 0.6.0 and in `flash_layout.h`. A Pod still on the single-image layout above moves to this one at its first update ([§10.4](10-firmware-update.md)). Nothing that is a contract moves:

```
0x000000  partition table (8 KB)
0x002000  slot A, 2040 KB
0x200000  slot B, 2040 KB
0x3FE000  ... end of the 4 MB image budget ...
0x800000  blob region                 unchanged, unpartitioned
0xFF0000  settings                    unchanged, unpartitioned
```

The image ceiling halves to ~2 MB per slot (~390 KB today), and the post-build bound check is the slot size. **XIP reads of the settings and blob regions need one addition**, built in `storage/xip_map.c`: from a slot, the boot ROM maps only that slot ([§10.3](10-firmware-update.md)).

Two guards keep this honest, because "reserved" is otherwise only a word. `_Static_assert`s in the header catch a region that overruns its neighbour or the end of flash — one of them (`POD_FLASH_WRITABLE_END <= PICO_FLASH_SIZE_BYTES`) fails the compile outright if the board header ever stops being picked up, which makes the 16 MB a *proof on every build* rather than something to re-verify. And a post-build check (`cmake/check_image_bounds.cmake`) fails the build if the image grows past the blob region, since the linker knows nothing about any of this and reserved-by-convention is exactly how such regions get quietly stomped.

**Three layers**, with everything hazardous concentrated in the bottom one:

- `storage/flash_raw.c` — the only caller of `hardware_flash`. Built on the SDK's `flash_safe_execute` (`pico_flash`), which owns the cross-core lockout; hand-rolling that was the piece most likely to be got subtly wrong. Its surface is deliberately **one sector per call**, never "write this blob" — see [§3.4](03-multicore.md) for why that granularity is the safety property. It refuses any offset outside the writable regions, so the executing image is unreachable from here by construction, and it stages into a RAM buffer because a source in flash is unreadable while the erase runs (a `const` array is exactly such a source).
- `storage/settings_store.c` — an append-only **journal** of fixed-size slots across the whole region (§9.5), each holding a complete record with a sequence number and a CRC32. The highest valid sequence is live. There is deliberately **no separate "active slot" marker**: a third location is a third thing to keep consistent, and the failure it would introduce (marker updated, record not) is the one this scheme exists to avoid. A torn write leaves a record whose CRC fails and which the scan skips, so the previous one stays live and correct.
- `pod_settings.c` — live values, clamping setters, dirty flag. Clamps rather than rejects, for `tunables.c`'s stated reason: these will be fed from off-device and an out-of-range value should degrade to something workable. Brightness has a floor of 5 specifically because 0 is a black panel, indistinguishable from a dead device, with no way left to interact and fix it.

**A flash write freezes the whole device, and that is the shape of the hardware rather than a defect to engineer away.** The other core is parked by the lockout, so it renders nothing and beats nothing; the writing core cannot service interrupt handlers living in flash, which includes TinyUSB's. Three consequences:

- **An established link pauses but does not break** — confirmed on hardware, see §9.4. An unserviced endpoint is NAKed by the controller with no CPU involvement, so the host retries next frame and nothing is lost.
- **Enumeration is the exception, and it is fatal** — also confirmed, the hard way (§9.4). EP0 bring-up has deadlines that an interrupt endpoint does not.
- **The watchdog tolerates it** at one sector per lock, with measured margin ([§3.4](03-multicore.md)).
- **The display freezes too.** Invisible at 54 ms. A future multi-sector blob write must draw anything it wants to show *between* calls, not during one.

**Commit policy: lazily, on settings-panel close.** RAM is truth and flash is the durable backup — a changed setting takes effect immediately from the in-RAM value, and reaching flash is a separate, deferrable act. Panel-close beats any idle heuristic: the user has demonstrably finished, the settings panel is not the audio control so no bracket is in flight, and the screen transition masks the stutter. It also collapses a whole dragged slider into one write, which is what §9.1's endurance rule asks for. Accepted consequence: a power cut between changing a setting and closing the panel loses that change — strictly better than writing during interaction. The commit **must run on Core 0**, since it parks Core 1 and a core cannot park itself; a change originating in the UI therefore crosses to Core 0 as a request rather than writing flash where it happened.

**The blob region is reserved and deliberately not built.** There is no confirmed blob: fonts, string tables, themes and icons are all compiled into the image (a new language means a firmware update, accepted — adding one is a translation-and-review release event anyway, and the alternative costs a bank pair, a Service-side packaging step and a Nexus screen to deliver ~600 bytes), and PC-side calibration overrides are never persisted on the Pod (§9.1). The firmware-update staging area once expected to dominate its sizing will not live here: updates are written into the image budget's second slot by the boot ROM's loader ([§10](10-firmware-update.md)), not staged by the firmware. When it is built, the shape is two banks written whole — §9.2's never-deltas rule means the region can be written the same way, with no filesystem allocator to do anything — plus a validity tag the Service vouches for, so a cached set is **inert until re-authorized** rather than being a copy of someone else's truth, and plugging into a different PC is safe by construction. LittleFS is the alternative worth revisiting only if blobs ever become individually replaceable rather than one pushed set.

## 9.4 What the hardware said

Validated 2026-09-20 with a temporary compile-gated harness (`-DPOD_FLASH_STRESS=ON`) that swept the **entire 8 MB writable region** — 2048 sectors written with a pattern keyed to the sector index, 2048 verified, then 600 journal saves — plus a read-only build (`-DPOD_SETTINGS_READOUT=ON`) that showed the loaded settings on row 8. It existed because the whole hazardous half of §9.3 was code that merely compiled.

**Both are deleted**, per [§7](07-toolchain-build.md)'s brick convention, now that everything below is answered. The default build was byte-identical with and without them throughout, and is byte-identical again after their removal — 29,160 bytes — which is the evidence they were genuinely zero-footprint rather than merely intended to be. `pod_flash_raw_commit_sector` went with them: the journal uses the erase and program primitives separately, so it had no caller left.

**Confirmed:**

- 2048 commits, **zero errors** — `flash_raw`, the layout constants, the bounds check and the addressing are all correct against real silicon. The pattern depends on the sector index, so a sector written to the wrong place would have failed rather than passed.
- The **A/B settings record round-trips**: written to blank flash, reloaded from the medium, values matched.
- **Zero watchdog reboots** across ~4000 consecutive lock acquisitions ([§3.4](03-multicore.md)).
- **One commit costs 54 ms** — erase, 16 page programs and the lockout negotiation together. The figure §9.3 was designed against was remembered, not measured; this replaces it.
- **An established link survives continuous writing.** The session stayed up throughout, and re-handshaked to `ACTIVE` *mid-sweep* after a deliberate `ServiceStopping`.

**The finding that was not in the design, and it cost a debugging session:**

> **A flash write during USB enumeration prevents enumeration.** The device fails to appear at all — Windows reports "Device Descriptor Request Failed" — and no amount of later recovery helps, because the host has already given up.

The asymmetry with the result above is the useful part, and it is not about how long the freeze is. EP0 bring-up is a tight multi-stage sequence with hub-driver deadlines and a limited retry budget; an interrupt endpoint has no deadline at all, only latency, because a NAK costs nothing and the host polls again in 1 ms. So the rule is not "writes disturb USB" but:

> **Never write flash during enumeration or bring-up. Once the link is established, writes degrade latency rather than breaking anything.**

Fortunately that matches the feature's shape — a commit happens when a human closes a settings panel, minutes after enumeration ended — so **no runtime gate is shipped**. A gate that never fires would be untested code in the path of the operation that most wants to stay simple.

**The one case that will need it, noted here so it is not rediscovered the hard way:** a layout migration (§9.1's version tag) reads the old record *at boot*, translates and writes the new one — a write in exactly the window that fails. Today a version mismatch falls back to defaults and writes nothing, so the hazard is latent. Whoever implements a real migration must defer the write until `tud_mounted()`, or until enough time has passed to conclude no host exists at all — a Pod on a charger never mounts and must still be able to persist. Recorded in `pod_settings.h` beside `pod_settings_commit()`.

**Also learned, about testing rather than the firmware:** the harness originally started the sweep at power-up, which made every boot starve its own enumeration — so replugging could never recover the device, and only BOOTSEL could. A test whose failure mode is "the thing under test can no longer be reached" is a bad test. It now waits for the link, and it records its own phase timings rather than requiring someone to read a panel at the right instant.

**Note on scope:** the sweep and verify results above were first produced against the *pre-journal* store, which erased a 4 KB sector on every save. The journal (§9.5) has since been through the same harness and passed — see §9.5's closing paragraph.

**Outbound traffic during writes — measured 2026-09-20, and it produced the one result that changes a design rule.** Twelve injections fired by hand across a running sweep came back as **twelve complete brackets**. Nothing dropped: a TX-queue drop would have punched a hole in one, and row 6's `DRP` stayed at zero. `ResyncRequests out 0`, no pre-handshake orphans, no in-flight filter races.

But the **latency** is the finding. `ChangeStart` → `VolumeChanged` took **203–610 ms**, against the ~1 ms [§2.8](02-usb-transport.md) measured as healthy. The cause is structural rather than incidental: Core 0 commits a sector every loop iteration and `flash_safe_execute` parks Core 1 for each one, so Core 1 executes only in the microsecond slivers between commits — and an injection needs several of its loop iterations to cross over, be replayed, and cross back.

Nothing was lost, only delayed, which is the rings and the hardware NAK behaving exactly as designed under a load far past anything real. The consequence to keep:

> **Continuous writing starves Core 1.** Irrelevant to a settings commit, which is one 54 ms park at panel close. **Decisive for a future multi-sector blob write**, whose UI must not be interactive — it can show progress between sectors (§9.3), but a control it offered would respond half a second later.

Heavy *inbound* pressure during the writes the firmware actually does — **measured 2026-10-15** (firmware 0.14.0 Dev-Release, the bench's `gen external 5 100`, a person closing the settings panel with a changed setting 14 times across three runs): the bench sent about 6,500 `StateSync`s, one per ~15.5 ms (Windows' timer granularity turns 5 ms into that). No host write waited longer than 23.7 ms, and the invariant checker found nothing. Settings commits do not hold the Control OUT pipe long enough to show at this rate. Drags under the same feed, with and without a panel close before them, produced whole brackets with every external change held for the resync. One thing is not explained: in the two multi-close runs, the drag that followed sent no bracket at all, while the identical single-close run and every other drag worked. Whether the arc moved on screen during those two drags was not observed. It is an open point in [§8](08-open-product-decisions.md).

The other caveat on the 2026-09-20 run: the bench reported 12 continuity "violations" which are **not** a Pod fault: its rule expects 800-unit volume steps, the delta size of the interaction simulator deleted in `4c30aeb`, whereas an injection carries an absolute target. The bench's invariant has since been replaced by rules that hold for real input ([§2.9](02-usb-transport.md)).

## 9.5 The settings journal

Built 2026-09-20, replacing the two-fixed-record store §9.3 originally described. Geometry and the invariant live in `storage/settings_store.c`; this is the reasoning.

**Why a journal.** NOR flash is asymmetric: programming can only clear bits, and setting them back requires an erase whose granularity is the **4 KB sector** — there is no page erase, and the part's smallest erase command confirms it. Writing a record to a *fixed* address therefore costs a 4 KB erase for 24 bytes of payload, every single time. Appending into a slot that is still erased costs no erase at all. Only the save that lands on the first slot of a sector pays for one, because reaching that slot means the previous save filled the sector before it.

**The invariant everything rests on:**

> **A slot boundary must always coincide with an erase boundary.**

If a record straddled a sector boundary, erasing one of those sectors to reclaim its old records would destroy part of a record living in the other, unrecoverably. That is a correctness failure, not an inefficiency — it breaks the guarantee the whole scheme exists to provide.

**Power-of-two slots are what make that impossible rather than merely forbidden.** They tile 4096 exactly, so slot *n* always begins and ends inside one sector and the last slot of a sector ends precisely on its boundary. A three-page slot would fit five times and leave a ragged page that a sixth record would spill out of — safe only while someone remembers to check. Same move as [§2.3](02-usb-transport.md)'s one-transfer-one-frame rule: prefer a shape that cannot express the bad state over a guard that has to notice it.

**One record per page**, for two reasons beyond tiling. Page programming is internally buffered, so an interrupted program can leave a whole page indeterminate — with two records sharing a page, a power cut could take the previous *good* record down with the new one, whereas separate pages cannot damage each other. And some NOR parts limit how many times a page may be programmed between erases; one program per page, ever, is safe on any part without needing to know what this one specifies. Packing several records per page would multiply an endurance figure already around 25 million saves, so there is nothing to buy.

**Current geometry** (asserted at compile time, since the record size *selects* the slot size and so the entire on-flash layout — a field added or padding introduced would silently move every slot and read as "settings reverted to defaults"):

| | |
|---|---|
| Record | 32 bytes (16 of payload), layout 2 |
| Slot | 256 B — one page |
| Slots per sector | 16 |
| Sectors | 16 |
| Total slots | 256 |
| Erases per 256 saves | 16 |

**The cost is bimodal, not averaged.** 15 saves in 16 are a page program; the 16th is an erase plus a program. There is no such thing as a cheap-on-average save — "1/16 of an erase" describes amortised wear, never an individual write. Two consequences worth stating: the occasional save still costs a full erase, so **journalling does not remove the never-write-during-enumeration rule** (§9.4) — it makes the expensive case rarer and less predictable, which is arguably harder to reason about than a uniform cost. And if the spike ever matters, the fix is to erase the *next* sector during idle rather than at the moment of the next save, so no user action ever pays for it. Not built; the trigger for building it is a real complaint, not a hypothetical one.

**Safety measures, each closing a specific hole:**

- The erase that reclaims a sector can never touch the sector holding the live record, guaranteed by advancing exactly one slot at a time and by the region having ≥2 sectors (asserted). This holds across the wrap from the last slot back to the first.
- A **read-back verify** after programming: re-read through XIP and re-validate before believing it. Programming only clears bits, so a slot that was not genuinely erased would store something other than what was asked for and report success. Failing this is safe rather than destructive — the new record never becomes live, the old one is untouched, and the caller is told so the values stay dirty in RAM.
- `flash_raw`'s program primitive refuses a write that would cross a sector boundary, rather than trusting callers to respect the invariant.
- A record written by a layout this firmware cannot read is treated as absent, not reinterpreted. It sits in flash, ignored, until its sector comes round in the rotation.

**Layout 2 and the carry-over from layout 1 (2026-12-05).** The touch lock ([§5.5](05-touch-interaction.md)) added three fields after the old eight bytes, which stay byte for byte where they were (asserted), so the payload grew to 16 bytes and the record to 32 — the same 256-byte slot, so both layouts share the geometry above. Every Pod in the field holds a layout-1 record, and treating it as absent would have reset their brightness, language and orientation at the update. So the boot scan also accepts a valid layout-1 record: sequences continue across layouts, so it competes on the same terms and is never live again once a layout-2 record follows it. Its eight bytes are copied over the defaults, which stand for the new fields (the lock off, both times Off). **Nothing is written at boot** — the window §9.4 forbids — the set is only marked dirty, and the first panel close saves it as layout 2. Until then every boot reads the layout-1 record again, which is harmless.

**That first layout-2 save starts the next sector** instead of taking the slot after the live record. Firmware that knows only layout 1 — after an A/B rollback ([§10](10-firmware-update.md)) or a downgrade — keeps the layout-1 record live and writes the slot after it next. Had the layout-2 record been there, that program would land on unerased flash, fail its read-back, and every save the older firmware made would fail the same way. In a fresh sector the slot stays erased, and when the older firmware's writes reach that sector, its own erase removes the record it cannot read. One leftover case, accepted: upgraded again after exactly one save on the older firmware, the two records share a sequence number and the scan keeps the one in the lower slot.

**Deliberately not implemented: records larger than a sector.** Slots would then have to become whole *sectors*, sector-aligned and rounded up; journalling stops helping entirely because there is nowhere left to append, and every save erases. A `_Static_assert` fires if the record ever grows that far. It is untested code for a case a factor of ~250 away at 16 bytes of payload — and a settings record approaching sector size is the signal that this is no longer settings but a blob, which §9.3's blob region already exists to hold.

**Validated on hardware 2026-09-20.** The harness performs **600 consecutive saves** — more than two full wraps of the 256-slot region — each writing values unique to its iteration, then fully reloading from flash and comparing. Zero errors, and the whole phase took a couple of seconds.

The uniqueness is what gives it teeth: a journal that returned a *stale* record — wrong slot, mis-read sequence, newest write missed — would still hand back something self-consistent with a valid CRC. Only a value that could not have come from another iteration catches that. It also runs *after* the sweep, so the region starts full of the sweep's pattern rather than erased, meaning every sector's first save genuinely had to erase before it could program instead of finding blank flash and skipping the path under test.

So all three previously-unexercised paths ran, repeatedly: **the erase at a sector boundary** (~37 times), **the wrap from the last slot back to the first** (twice), and **the read-back verify** (600 times). Each reload also re-ran the full boot scan against a progressively filling region.

One incidental result: `C` stayed at **54 ms** after `flash_raw` was split into separate erase and program locks. The extra lockout negotiation that split introduced is not measurable at this resolution, so the safer granularity cost nothing.

**Persistence across power loss and across a firmware update: confirmed 2026-09-20.** The harness left its last record behind deliberately; a build that only *reads* settings (`-DPOD_SETTINGS_READOUT=ON`, row 8) was then flashed over it, which is simultaneously a power cycle and an image replacement. It read back `T599 B28 O3 L97` — exactly the values the 600th save wrote.

The idle timeout is the load-bearing field here, because the harness makes it unique per save. `T599` says the **latest** record was selected, not merely that *a* valid record survived — a journal that returned a stale-but-valid record would have shown a different number with everything else still looking plausible. So the live-record scan is correct after a cold boot against a nearly-full region, which is the one condition the in-session reloads could not reproduce.

It also confirms §9.1's assumption that a UF2 flash erases only the sectors the image covers, leaving the reserved region intact. That had been reasoning since the layout was designed.

The conditions the Bulk design was first given here (2026-09-19) — a transfer must never put the handshake at risk, and a host that dies mid-transfer must not hold the Pod — are met as built; how, and the one correction to them, is in §9.2.
