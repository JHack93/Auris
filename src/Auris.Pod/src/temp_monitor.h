// The chip's own temperature, for diagnostics. Dev builds only (POD_DEV_TOOLS).
//
// Core 0 owns the ADC: it configures it once, free-running on the temperature channel, and keeps
// the statistics from a once-a-second sample, published to Core 1 through a single-slot seqlock
// mailbox (the same shape as ipc/diag_mailbox.h). Core 1 reads those only while something shows
// them. For a reading at a finer grain — the benchmark takes one per frame — either core may read
// conversions directly (temp_monitor_read_dc): register reads, with no side effect.
//
// Read through the ADC's temperature channel; nothing else in the firmware uses the ADC. The sensor
// is uncalibrated: an absolute value can be several degrees off, while differences on one chip are
// reliable — which is what comparing clock speeds or load needs.
//
// Checked from Core 0's loop, which already wakes at least every watchdog nudge (docs/pod/03-multicore.md §3.4), so no timer
// of its own. A diagnostic that re-reads no external state and drives no decision, so not the polling
// root CLAUDE.md §4.1 rules out — and absent from a normal release.
//
// All values are tenths of a °C.
#pragma once

#ifdef POD_DEV_TOOLS

#include <stdbool.h>
#include <stdint.h>

// Core 0 only.
void temp_monitor_init(void);
void temp_monitor_service(void); // from Core 0's loop; samples when a second has passed, while recording
void temp_monitor_reset(void);   // the dev-tools page's Reset: empties the window and the peaks, then samples

typedef struct
{
    bool valid;           // false until the first sample exists
    int16_t now_dc;       // the latest sample
    int16_t avg5_dc;      // average of the last 5 minutes (of what exists, just after boot)
    int16_t peak5_dc;     // highest of the last 5 minutes
    int16_t boot_peak_dc; // highest since boot, or since the dev-tools page's last Reset
} temp_monitor_stats_t;

// Core 1. Always a consistent snapshot, never a mix of two publishes.
void temp_monitor_read(temp_monitor_stats_t *out);

// Either core, after temp_monitor_init: the average of `readings` consecutive conversions (1..255),
// about 2 µs each, taken now. More readings, less noise.
int16_t temp_monitor_read_dc(uint8_t readings);

#endif
