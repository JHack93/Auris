# Pod: first tap after a long idle is lost — investigation handoff

Open bug, listed under Known issues in `src/Auris.Pod/CHANGELOG.md` `[Unreleased]` and in
`src/Auris.Pod/CLAUDE.md` §8. First seen 2026-09-22; picked up 2026-09-29 and handed to a fresh session.

## Symptom

After a long time untouched, the first tap on the mute does nothing; the next tap works and
everything is normal from then on. Reproduced by the user 2026-09-29 after ~50 minutes idle, on
firmware 0.4.0 (Dev-Release) with the installed Auris Service 0.3.0-beta.1.

## What is already established

- **It is lost inside the Pod's touch path.** The mute button did not even play its press
  animation, so LVGL never saw a press: nothing downstream (intent ring, USB, Service) is
  involved. Service's own log shows no disconnect or reconnect around the tap.
- **Not the display's idle dimming.** `lv_port.c` only changes the brightness when idle; it never
  consumes a touch (a touch wakes the panel *and* acts normally, `src/Auris.Pod/CLAUDE.md` §4.12).
- **The short-idle version of this bug is already fixed** (commit `db916bb`): `ft6146_init` writes
  G_CTRL (0x86) = 0 once at boot so the controller does not drop into its slow-scan "monitor" mode
  after a few idle seconds. Short idles work now; ~50 minutes does not.
- **No register documentation for this part.** The vendor material (`auris-demo-materials`,
  `bsp_ft6146.c/.h`) defines only the chip-ID register (0xA0) and there is no FT6146 datasheet
  there. Everything known about 0x86 and its neighbours comes from the FT6x36 sister parts and is
  unverified for the FT6146.

## Read path, for orientation (`src/touch/ft6146.c`)

The GPIO interrupt on INT (pin 20, falling edge) only sets `s_irq`. `ft6146_get_point`, called by
LVGL's read timer on Core 1, reads the 11-byte report over I2C only when `s_irq` is set (or, while
a contact is believed down, after `contact_confirm_ms`). An idle Pod does no I2C traffic at all.
`ft6146_stats_t` already counts `irq_count`, `reads`, `empty_reads`, `recovered` and
`max_latency_ms`, but nothing displays them (the dev-tools panel, §4.9, is unbuilt).

## Hypotheses

1. **The controller resets itself during long idle and loses G_CTRL**, so it is back in monitor mode
   and the first touch only wakes it (no interrupt, or no contact in the report). Our write happens
   once, at boot.
2. **Another low-power mechanism**, independent of G_CTRL (0x87 time-to-monitor, 0x88/0x89 scan
   periods, or a deeper hibernate), with the same effect.
3. **It does signal, but the read finds no contact** — an interrupt whose report is already empty,
   so the fix belongs in our read path rather than in the controller's settings.

## Built 2026-09-29 — the Touch page (branch `debug/pod-first-tap-lost`)

Temporary, dev builds only, on its own branch so it can be dropped once the bug is fixed. A
**TOUCH** button in the settings panel, next to BENCH, opens a page with:

- **Counters**: interrupts, reads, empty reads, recovered, max latency.
- **After the last long idle**: the wake record. The first interrupt after ≥ 30 s of silence
  (`FT6146_WAKE_IDLE_MS`) opens it, and the next six interrupt-driven reads fill it. Each row is
  `+ms tdN evN xN`: time since the record's first interrupt, TD_STATUS (contacts in the report),
  the event flag (0 press, 1 lift, 2 contact) and the number of interrupt edges folded into that
  read. The rows are amber when the report showed no contact. Registers 0x86/87/88/89/A4/A5/A0
  are read right after the first report and kept with the record. The record stays as it is until
  the next long silence, so the taps it takes to reach the page don't overwrite it.
- **Registers now**: a live read-back of the same registers, once a second. G_CTRL is amber
  when it isn't 0.
- **Controls**: *Keep active* writes G_CTRL = 0. *Reset chip* pulses RST **without** rewriting
  G_CTRL, putting the controller on its own defaults, which is what hypothesis 1 says happens on
  its own. *Clear* zeroes the counters and the wake record.

Reading it after a swallowed tap:
- the record's idle is about the real idle, and its first row is the swallowed tap with `td0`:
  **hypothesis 3** (it signalled, the report was empty);
- the first row is plainly the *second* tap (the record starts late, no row for the first):
  the controller never signalled. G_CTRL at wake ≠ 0 → **hypothesis 1**; 0 → **hypothesis 2**.

A fast way to test hypothesis 1 without a 50-minute wait: *Reset chip*, leave the Pod ~10 s,
tap. If the short-idle loss comes back, a controller reset alone reproduces the bug.

## Findings so far (2026-09-29/30)

- **Registers at boot and at wake**: 86 = 0x00, 87 = 0x0A, 88 = 0x08, 89 = 0x32, A4 = 0x01,
  A5 = 0x00, A0 = 0x03. G_CTRL is still 0 after a 57-minute idle: **not hypothesis 1**.
- **Periodic NACK**: while untouched, the controller stops answering on I2C for ≤ 5 ms every
  13.80–13.82 s (NACK probe, 6 episodes), and apparently not while touched. That window covers about
  0.04% of the time, so it **doesn't explain** the lost tap. It's still a small hole, because a NACKed
  read drops the event without retrying.
- **The lost tap raises no interrupt at all.** The first 50-minute record was misread: its rows were
  the *second* tap. With x,y added, the 3-minute repros show only the downward drag that opens the
  panel. The ISR-level edge record (the first edge after 30 s of silence) was the same age as the
  read record in 3 of 3 runs, so the controller never signalled for it. That rules out hypothesis 3
  and our read path. What's left is the controller's own power saving, despite G_CTRL = 0.
- **Fast repro**: about 3 minutes of idle with "Dim after" = 10 s. Whether dimming matters is still
  untested (a run with "never" is pending).
- **Candidate fix under test**: the *Fast monitor* control, `89 = 0x08` (slow-mode scan as fast as
  active) and `87 = 0xFF` (maximum delay before slow mode). If it holds, the real fix is those two
  writes in `ft6146_init`, then one 50-minute confirmation. If it doesn't, the fallback is a rare
  idle-only keep-alive (user, 2026-09-29: one register access every ~10 s, paused during use), which
  would need a written exception to root `CLAUDE.md` §4.1.

## Fix applied on this branch (2026-09-30, firmware 0.4.1, not published)

A day of tests with *Fast monitor* pressed by hand (a tap every 30+ minutes): every first tap
registered but one, which was a very quick, light tap and is treated as an outlier. So the cause is
the controller ending up in its slow scan during a longer idle despite G_CTRL = 0, where a quick tap
raises no interrupt.

`ft6146_init` now writes `89 = 0x08` and `87 = 0xFF` at boot, next to G_CTRL. No button press is
needed, no polling is involved, and an idle Pod stays silent on the bus. The Touch page stays on
this branch. *Reset chip* still puts the controller on its own defaults (press *Fast monitor* and
*Keep active* to restore the boot state).

Plan (user, 2026-09-30): soak this build. Once the fix proves consistent, apply **only the fix** to
`main` (the two register writes, the version, `src/Auris.Pod/CLAUDE.md` §5/§8 and the changelog).
This branch keeps the diagnostic page and isn't merged, at least for now.

## Proposed next step (agreed in principle; superseded by the Touch page above)

Touch diagnostics on the Pod's Info page, dev builds only (`POD_DEV_TOOLS`), read once a second and
only while the page is open, like the existing chip-diagnostics cards (§6.6):

- the `ft6146_stats_t` counters: interrupts, reads, empty reads, recovered taps;
- a live read-back of the controller registers 0x86, 0x87, 0x88, 0x89 and 0xA4 (interrupt
  polling/trigger mode).

Procedure for the user: open Info and note the numbers → leave the Pod untouched long enough →
make the tap that gets swallowed → open Info again. Reading the difference:

- **no new interrupt** → the controller never signalled; 0x86 back to non-zero confirms
  hypothesis 1 (fix: re-apply the setting when lost, e.g. on every wake), 0x86 still 0 points at
  hypothesis 2 and the other registers;
- **a new interrupt with an empty read** → hypothesis 3, fix in `read_report`.

Open question for the user before building: ship it as firmware 0.5.0 (Dev-Release), or as a local
Dev-Release build flashed only for this investigation. Test on the Dev-Release build (`build-devrel`),
not Debug (`src/Auris.Pod/CLAUDE.md` §7.2).
