// The render benchmark: a fixed set of scripted scenarios, each rendered frame by frame and timed,
// so that a rendering change can be compared against the last one on identical work
// (docs/pod/06-execution-budget.md §6.6, which also records every result).
//
// Dev builds only (POD_DEV_TOOLS). Started from the settings panel; always runs from the main
// screen, held in a fixed state, and ends on the summary page.
//
// Core 1 only.
#pragma once

#ifdef POD_DEV_TOOLS

#include <stdbool.h>
#include <stdint.h>

// One scenario's figures. Times are microseconds; draw/bus/rotate and px are per-frame averages.
// Since the panel delivery moved to Core 0 (2026-10-11), `bus` is Core 1's wait for it (a band
// handed back late, the frame's tail going out) and `rotate` is Core 0's transposing, which runs
// alongside the drawing; `draw` is the frame less `bus` alone.
typedef struct
{
    const char *name;
    uint16_t frames;
    uint32_t min_us;
    uint32_t avg_us;
    uint32_t p95_us;
    uint32_t max_us;
    uint32_t draw_us;
    uint32_t bus_us;
    uint32_t rotate_us;
    uint32_t px;
    // The chip's own temperature (temp_monitor.h), read after every measured frame, in tenths of a
    // °C. Uncalibrated: the absolute value can be several degrees off, differences are reliable.
    int16_t temp_avg_dc;
    int16_t temp_peak_dc;
} render_bench_result_t;

void render_bench_start(void);
bool render_bench_running(void);

// One step of the run — at most one measured frame. Called from Core 1's loop every tick, so the
// run never blocks the loop for longer than a frame and the watchdog keeps being fed (docs/pod/03-multicore.md §3.4).
void render_bench_step(void);

// Whether Service was connected (link ACTIVE) during the run, sampled at its start and end. It is
// recorded because USB traffic on Core 0 shares the flash cache with Core 1's drawing, so it is a
// condition that could move the numbers.
typedef enum
{
    RENDER_BENCH_SERVICE_NO = 0,
    RENDER_BENCH_SERVICE_YES,
    RENDER_BENCH_SERVICE_CHANGED, // connected or dropped mid-run
} render_bench_service_t;

render_bench_service_t render_bench_service(void);

uint8_t render_bench_result_count(void);
const render_bench_result_t *render_bench_result(uint8_t index);

#endif
