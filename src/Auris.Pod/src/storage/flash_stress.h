// TEMPORARY. A deliberate, maximum-stress exercise of the storage layer (§9.3), built because
// that layer's entire hazardous half - erase, program, the cross-core lockout, slot alternation,
// the CRC round trip - was code that merely compiled. Nothing had ever executed it.
//
// Compile-gated behind POD_FLASH_STRESS (-DPOD_FLASH_STRESS=1). A normal build contains none of
// it. Follow the precedent of POD_LOAD_TEST, which stood in core1_main.c for exactly this kind of
// job and was deleted once it had answered its question - this should go the same way, and this
// header is where to look first when deciding it has.
//
// WHAT IT IS TRYING TO BREAK, which is the point of running it at all:
//
//   1. That a flash write does not stall the rest of the firmware. It sweeps the ENTIRE writable
//      region - 2048 sectors, 8 MB - one sector per main-loop iteration, so Core 0 alternates
//      between servicing USB and parking Core 1 for an erase, thousands of times in a row. If the
//      §9.3 claim that USB merely pauses and recovers is wrong, this is where it shows.
//   2. That the watchdog survives it (§3.4). One sector per lock acquisition is the property that
//      makes this safe; a sweep is the honest test of whether that holds under repetition rather
//      than once.
//   3. That what was written is what comes back, at the right address. The pattern is a function
//      of the SECTOR INDEX as well as the offset within it, so a sector written to the wrong place
//      fails verification instead of quietly passing.
//   4. That the settings JOURNAL works (§9.5). The final phase performs 600 saves - more than two
//      full wraps of its 256-slot region - each writing values unique to its iteration and then
//      reloading from flash to check they come back. One save would prove nothing here: the two
//      paths most likely to be wrong are the erase when a save lands on the first slot of a
//      sector, and the wrap from the last slot back to the first, and neither is reachable
//      without crossing them repeatedly. The uniqueness matters too - a journal that returned a
//      STALE record would still return something self-consistent and valid.
//
//      It runs after the sweep, so the settings region starts full of the sweep's pattern rather
//      than erased. That is the better starting state: every sector's first save genuinely has to
//      erase before it can program.
//
//      The last record is left on the device deliberately. A power cycle after that is the only
//      proof of persistence across a loss of power rather than merely across a re-read, and it is
//      the one step a human has to perform.
//
// Endurance is NOT a concern here: one full sweep costs one cycle of a 100k-cycle budget per
// sector. Hundreds of runs would still be noise.
//
// HOW TO RUN IT:
//   - Build with -DPOD_FLASH_STRESS=1 and flash.
//   - The sweep starts on its own once USB is up, and drives its own loop iterations, so it does
//     not wait on host traffic and cannot be masked by an idle link.
//   - Watch row 8 on the debug screen (it replaces BRK/RSY for this build only). The total is
//     always 2048 and so is not shown; C is the running mean wall-clock cost of one commit, in
//     milliseconds, which is the measurement the run exists to produce:
//       "W 347 E0 C54"    write phase, sector index, errors, ms per commit
//       "V 1900 E0 C54"   verify phase
//       "S 418 E0 C54"    settings journal, save index (of 600)
//       "DONE E0 C54"     finished, zero errors. Any other E count is a real failure.
//     C is a running mean updated every sector, so it is readable within seconds of the start and
//     survives a run being abandoned half way - nobody has to catch a phase transition by eye.
//     Watch row 4's UP alongside it: a reset to a low number is a reboot, which is the failure
//     mode this test exists to provoke.
//   - Meanwhile drive the bench (tests/Auris.PodTestBench): handshake-request, a state-sync that
//     makes the Pod controllable, then repeated set-volume. Each one should come back as a full
//     bracket. That round trip crosses BOTH rings and the TX queue while Core 1 is being parked
//     thousands of times, which is the actual measurement - stronger evidence than any flag on the
//     panel, and the reason row 8's bracket indicator is the one worth giving up.
//   - Expect roughly 1.5 minutes for the write phase at typical erase times; several times that if
//     the part's worst-case timing is closer to the truth. Verification is fast, being plain reads.
#pragma once

#if POD_FLASH_STRESS

#include <stdbool.h>
#include <stdint.h>

#include "ipc/events.h"

typedef enum
{
    POD_FLASH_STRESS_WRITE = 0,
    POD_FLASH_STRESS_VERIFY = 1,
    POD_FLASH_STRESS_SETTINGS = 2,
    POD_FLASH_STRESS_DONE = 3,
} pod_flash_stress_phase_t;

void pod_flash_stress_init(void);

// ONE sector per call, from Core 0's main loop. Never a loop over the region: that would be
// precisely the long-critical-section mistake §3.4 warns about, and would test the opposite of
// what this is for.
void pod_flash_stress_step(void);

// Core 0. Fills the stress fields of a diagnostics snapshot on its way to the screen.
void pod_flash_stress_fill_diag(pod_diag_event_t *diag);

#endif // POD_FLASH_STRESS
