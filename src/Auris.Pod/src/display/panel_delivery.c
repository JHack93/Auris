#include "display/panel_delivery.h"

#include <stddef.h>

#include "hardware/sync.h"
#include "pico/time.h"

#include "display/qspi_pio.h"

#define N ((int32_t)CO5300_WIDTH)

// --- The queue, Core 1 -> Core 0 ------------------------------------------------------------
//
// Single producer, single consumer, the same publish-then-advance shape as ipc/event_ring.c. Four
// slots: LVGL keeps at most one band outstanding, and brightness changes are rare, so it never
// fills; if it ever did, the producer waits rather than drop a band the panel would then miss.

typedef enum
{
    JOB_BAND = 0,
    JOB_BRIGHTNESS,
} job_kind_t;

typedef struct
{
    uint8_t kind;
    uint8_t quarter_turns;
    uint8_t level;
    co5300_area_t area; // logical
    uint16_t *pixels;
    uint32_t seq; // bands only: what the release reports
} job_t;

#define QUEUE_SLOTS 4u

static job_t s_queue[QUEUE_SLOTS];
static volatile uint32_t s_head; // Core 1 writes
static volatile uint32_t s_tail; // Core 0 writes

// Core 0 -> Core 1: the last band whose buffer is free again, and whether Core 0 holds any work.
static volatile uint32_t s_released_seq;
static volatile bool s_core0_busy;

// Core 1's own.
static uint32_t s_submitted_seq;

static void push(const job_t *job)
{
    while (s_head - s_tail >= QUEUE_SLOTS)
    {
        __wfe(); // Core 0 raises an event whenever it releases or finishes something
    }
    s_queue[s_head % QUEUE_SLOTS] = *job;
    __dmb(); // the slot before the index that publishes it
    s_head = s_head + 1u;
    __sev(); // wakes Core 0's __wfe(); latched, so a submit between its check and its sleep is kept
}

void panel_delivery_submit_band(const co5300_area_t *area, uint16_t *pixels, uint8_t quarter_turns)
{
    s_submitted_seq++;
    const job_t job = {
        .kind = JOB_BAND,
        .quarter_turns = (uint8_t)(quarter_turns % 4u),
        .area = *area,
        .pixels = pixels,
        .seq = s_submitted_seq,
    };
    push(&job);
}

void panel_delivery_submit_brightness(uint8_t level)
{
    const job_t job = {.kind = JOB_BRIGHTNESS, .level = level};
    push(&job);
}

bool panel_delivery_band_released(void)
{
    return s_released_seq == s_submitted_seq;
}

bool panel_delivery_idle(void)
{
    // The queue first: Core 0 marks itself busy before it advances the tail (take()), so a job
    // between the two reads is seen on one side or the other.
    const bool queued = s_head != s_tail;
    __dmb();
    return !queued && !s_core0_busy;
}

// --- Core 0 ---------------------------------------------------------------------------------

#ifdef POD_DEV_TOOLS
static volatile uint32_t s_work_us;
static volatile uint32_t s_rotate_us;

uint32_t panel_delivery_work_us(void)
{
    return s_work_us;
}

uint32_t panel_delivery_rotate_us(void)
{
    return s_rotate_us;
}
#endif

// Two rotation buffers used alternately: one is transposed into while the other is on the bus.
// Word-aligned: the transpose writes them 32 bits at a time.
#define ROT_PIXELS ((uint32_t)CO5300_WIDTH * PANEL_ROT_LINES)
static uint16_t s_rot_buf[2][ROT_PIXELS] __attribute__((aligned(4)));
static unsigned s_rot_which;

// A transfer: where it goes, what it sends, and the band it releases when it ends (0: none — a
// rotation buffer's transfer releases nothing, its band was released when transposed).
typedef struct
{
    bool valid;
    co5300_area_t window;
    const uint16_t *src;
    uint32_t release_seq;
} transfer_t;

static transfer_t s_flight;   // on the bus
static transfer_t s_prepared; // ready, waiting for the bus

static job_t s_job;
static bool s_job_active;
static int32_t s_job_row; // rotated bands: logical rows already transposed

static void release(uint32_t seq)
{
    s_released_seq = seq;
    __sev(); // Core 1 may be asleep in LVGL's wait for this buffer
}

static bool take(job_t *out)
{
    if (s_tail == s_head)
    {
        return false;
    }
    s_core0_busy = true;
    __dmb(); // pairs with the producer's publish barrier; and busy before the tail moves
    *out = s_queue[s_tail % QUEUE_SLOTS];
    s_tail = s_tail + 1u;
    __sev(); // a producer waiting on a full queue
    return true;
}

// The transpose, 2 x 2 pixels at a time: two 32-bit reads (a pixel pair from each of two source
// rows) become two 32-bit writes (a pixel pair in each of two destination rows), four pixels for
// four memory accesses where the per-pixel loop needed eight (render benchmark item 3, step B).
//
// It needs w and h even and both buffers word-aligned. Every band is snapped to the panel's even/odd
// addressing (lv_port.c's round_cb), and every chunk is an even number of rows of it; anything else
// takes the per-pixel path, which is kept for exactly that.
//
// Checked on the host against the per-pixel loop, 2026-09-28: every even w 2..466 and h 2..28, both
// quarter turns, random pixels, identical output and nothing written past the band.
//
// dst row r (a physical row) is source column r read bottom to top when clockwise, and source
// column w-1-r read top to bottom when not. Little-endian: the low half of a word is the pixel at
// the lower address.
static void transpose(uint16_t *dst, const uint16_t *src, int32_t w, int32_t h, bool clockwise)
{
    if (((w | h) & 1) != 0 || (((uintptr_t)dst | (uintptr_t)src) & 3u) != 0u)
    {
        for (int32_t r = 0; r < w; r++)
        {
            const int32_t col = clockwise ? r : w - 1 - r;
            uint16_t *out = &dst[r * h];
            for (int32_t j = 0; j < h; j++)
            {
                const int32_t row = clockwise ? h - 1 - j : j;
                out[j] = src[row * w + col];
            }
        }
        return;
    }

    const uint32_t *s = (const uint32_t *)src;
    uint32_t *d = (uint32_t *)dst;
    const int32_t w2 = w / 2; // source row stride, in words
    const int32_t h2 = h / 2; // destination row stride, in words

    for (int32_t r = 0; r < w; r += 2)
    {
        uint32_t *out0 = &d[(r * h) / 2];
        uint32_t *out1 = out0 + h2;
        if (clockwise)
        {
            // Source rows h-1-j and h-2-j, columns r and r+1.
            const uint32_t *a = &s[((h - 1) * w + r) / 2];
            for (int32_t j = 0; j < h; j += 2)
            {
                const uint32_t lo = *a;        // row h-1-j: column r low, r+1 high
                const uint32_t hi = *(a - w2); // row h-2-j
                *out0++ = (lo & 0xFFFFu) | (hi << 16);
                *out1++ = (lo >> 16) | (hi & 0xFFFF0000u);
                a -= 2 * w2;
            }
        }
        else
        {
            // Source rows j and j+1, columns w-2-r and w-1-r.
            const uint32_t *a = &s[(w - 2 - r) / 2];
            for (int32_t j = 0; j < h; j += 2)
            {
                const uint32_t c = *a;        // row j: column w-2-r low, w-1-r high
                const uint32_t e = *(a + w2); // row j+1
                *out0++ = (c >> 16) | (e & 0xFFFF0000u);
                *out1++ = (c & 0xFFFFu) | (e << 16);
                a += 2 * w2;
            }
        }
    }
}

static co5300_area_t window(int32_t x1, int32_t y1, int32_t x2, int32_t y2)
{
    return (co5300_area_t){.x1 = (uint16_t)x1, .y1 = (uint16_t)y1, .x2 = (uint16_t)x2, .y2 = (uint16_t)y2};
}

// One step of the band in hand: prepares its next transfer, transposing a chunk if it is rotated.
// Returns false when it has to wait for the bus first.
static bool advance_band(void)
{
    const co5300_area_t *a = &s_job.area;
    const int32_t w = a->x2 - a->x1 + 1;
    const int32_t h = a->y2 - a->y1 + 1;

    switch (s_job.quarter_turns)
    {
    case 0:
        s_prepared = (transfer_t){true, *a, s_job.pixels, s_job.seq};
        s_job_active = false;
        return true;

    case 2:
    {
        // (x, y) -> (N-1-x, N-1-y): the band upside down is the same pixels in reverse order,
        // reversed in place — the buffer is Core 0's until released.
        uint16_t *p = s_job.pixels;
        for (uint32_t i = 0, j = (uint32_t)(w * h) - 1u; i < j; i++, j--)
        {
            const uint16_t t = p[i];
            p[i] = p[j];
            p[j] = t;
        }
        s_prepared = (transfer_t){true, window(N - 1 - a->x2, N - 1 - a->y2, N - 1 - a->x1, N - 1 - a->y1),
                                  s_job.pixels, s_job.seq};
        s_job_active = false;
        return true;
    }

    default:
    {
        // A quarter turn: the next chunk of up to PANEL_ROT_LINES logical rows, transposed whole
        // into the rotation buffer not on the bus. Physically it is one rectangle, chunk rows wide
        // and the band's width tall: each physical row is a logical column.
        uint16_t *dst = s_rot_buf[s_rot_which];
        if (s_flight.valid && s_flight.src == dst)
        {
            return false; // that buffer is still going out
        }
        const bool clockwise = s_job.quarter_turns == 1u;
        const int32_t rows = h - s_job_row < PANEL_ROT_LINES ? h - s_job_row : PANEL_ROT_LINES;
        const int32_t ly1 = a->y1 + s_job_row;
        const int32_t ly2 = ly1 + rows - 1;

#ifdef POD_DEV_TOOLS
        const uint32_t t0 = time_us_32();
#endif
        transpose(dst, s_job.pixels + s_job_row * w, w, rows, clockwise);
#ifdef POD_DEV_TOOLS
        s_rotate_us += time_us_32() - t0;
#endif
        // clockwise (x, y) -> (N-1-y, x); counter-clockwise (x, y) -> (y, N-1-x)
        const co5300_area_t win = clockwise ? window(N - 1 - ly2, a->x1, N - 1 - ly1, a->x2)
                                            : window(ly1, N - 1 - a->x2, ly2, N - 1 - a->x1);
        s_prepared = (transfer_t){true, win, dst, 0u};
        s_rot_which ^= 1u;
        s_job_row += rows;
        if (s_job_row >= h)
        {
            // Every row has been read out of LVGL's buffer: it is LVGL's again, while the bus is
            // still sending from ours.
            release(s_job.seq);
            s_job_active = false;
        }
        return true;
    }
    }
}

// One pass over the pipeline, in the order that keeps the bus busiest: retire the transfer that
// ended, start the one that is ready, then prepare the next.
static bool step(void)
{
    if (s_flight.valid && !auris_qspi_dma_busy())
    {
        co5300_wait(); // the FIFO's last bytes leaving the pins, a few µs at most; then CS up
        s_flight.valid = false;
        if (s_flight.release_seq != 0u)
        {
            release(s_flight.release_seq);
        }
        return true;
    }
    if (!s_flight.valid && s_prepared.valid)
    {
        co5300_flush_begin(&s_prepared.window, s_prepared.src);
        s_flight = s_prepared;
        s_prepared.valid = false;
        return true;
    }
    if (s_prepared.valid)
    {
        return false; // one ready and one in flight: nothing more to do until the bus frees
    }
    if (!s_job_active)
    {
        if (!take(&s_job))
        {
            return false;
        }
        s_job_active = true;
        s_job_row = 0;
    }
    if (s_job.kind == JOB_BRIGHTNESS)
    {
        // A command on the same bus: only between transfers, and after every band before it.
        if (s_flight.valid)
        {
            return false;
        }
        co5300_set_brightness_raw(s_job.level);
        s_job_active = false;
        return true;
    }
    return advance_band();
}

// The interrupt is armed on the first job rather than at boot: the DMA channel is claimed during
// Core 1's panel bring-up, which may still be running when Core 0 enters its loop, and a job can
// only exist once that bring-up is done.
static bool s_armed;

void panel_delivery_service(void)
{
    if (!s_armed)
    {
        if (s_head == s_tail)
        {
            return;
        }
        auris_qspi_irq_arm();
        s_armed = true;
    }
#ifdef POD_DEV_TOOLS
    const uint32_t t0 = time_us_32();
    bool worked = false;
#endif
    while (step())
    {
#ifdef POD_DEV_TOOLS
        worked = true;
#endif
    }
    __dmb();
    const bool busy = s_job_active || s_prepared.valid || s_flight.valid;
    if (s_core0_busy && !busy)
    {
        s_core0_busy = false;
        __sev(); // Core 1 may be waiting for the panel to be idle
    }
    s_core0_busy = busy;
#ifdef POD_DEV_TOOLS
    if (worked)
    {
        s_work_us += time_us_32() - t0;
    }
#endif
}
