// The render benchmark: a fixed set of scenarios, each a scripted sequence of what a user does —
// taps, drags, swipes, scrolls — played through the real touch path, every frame rendered and
// timed, so that a rendering change can be compared against the last one on identical work
// (docs/pod/06-execution-budget.md §6.6, which also records every result).
//
// The scenarios come in two bundles: what a normal release does, and what only a dev build has
// (the Dev Tools). Each bundle is summarised as a whole; each scenario keeps a few figures, for
// setting the scenes side by side.
//
// Dev builds only (POD_DEV_TOOLS). Started from the Dev Tools hub; always runs from the bare main
// screen, held in a fixed state, and ends on the summary.
//
// Core 1 only.
#pragma once

#ifdef POD_DEV_TOOLS

#include <stdbool.h>
#include <stdint.h>

typedef enum
{
    RENDER_BENCH_NORMAL = 0, // what a normal release does too
    RENDER_BENCH_DEV,        // the Dev Tools, in dev builds only
    RENDER_BENCH_BUNDLES
} render_bench_bundle_id_t;

// One scenario's figures, over the frames that drew something. Times are microseconds.
typedef struct
{
    const char *name;
    render_bench_bundle_id_t bundle;
    bool completed; // the script ran to its end and left the panel closed
    uint16_t frames;
    uint32_t avg_us;
    uint32_t p95_us;
    uint32_t max_us;
    uint32_t px; // per frame, average
} render_bench_scene_t;

// A bundle's figures, over every drawn frame of its scenarios together. Percentiles come from a
// 0.25 ms histogram, so they are exact to that step (100 ms and over share its last bin).
//
// Since the panel delivery moved to Core 0 (2026-10-11), `bus` is Core 1's wait for it (a band
// handed back late, or the previous frame's tail still going out) and `rotate` is Core 0's transposing, which runs
// alongside the drawing; `draw` is the frame less `bus` alone. All three are per-frame averages.
typedef struct
{
    uint8_t scenes;
    uint8_t completed;
    uint32_t frames;
    uint64_t total_us; // the drawn frames' time, summed
    uint32_t min_us;
    uint32_t avg_us;
    uint32_t p95_us;
    uint32_t p99_us;
    uint32_t max_us;
    uint32_t draw_us;
    uint32_t bus_us;
    uint32_t rotate_us;
    uint32_t px;
    uint32_t frames_60fps; // at most 16.7 ms
    uint32_t frames_30fps; // over 16.7, at most 33.3 ms
    // The chip's own temperature (temp_monitor.h), read after every measured frame, in tenths of a
    // °C. Uncalibrated: the absolute value can be several degrees off, differences are reliable.
    int16_t temp_avg_dc;
    int16_t temp_peak_dc;
} render_bench_bundle_t;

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

uint8_t render_bench_scene_count(void);
const render_bench_scene_t *render_bench_scene(uint8_t index);
const render_bench_bundle_t *render_bench_bundle(render_bench_bundle_id_t bundle);

#endif
