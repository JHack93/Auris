#include "touch/ft6146.h"

#include "hardware/gpio.h"
#include "hardware/i2c.h"
#include "hardware/irq.h"
#include "hardware/sync.h"
#include "pico/time.h"

#include "display/co5300.h" // CO5300_WIDTH/HEIGHT — the panel the coordinates are clamped to
#include "ui/input_tunables.h"

// Bus, pins and register map are board and part facts from the vendor BSP (bsp_i2c.h,
// bsp_ft6146.h) — the category root CLAUDE.md's reference-material rule exists for. The structure
// around them is ours.
#define TOUCH_I2C i2c1
#define TOUCH_I2C_IRQ I2C1_IRQ
#define TOUCH_SDA_PIN 6
#define TOUCH_SCL_PIN 7
// Standard mode, as the vendor runs it. Every part on the bus is rated for 400 kHz, but the board's
// single 10 kΩ pull-up pair is too weak for fast mode's 300 ns rise time on this much bus
// (docs/pod/05-touch-interaction.md §5.1). Since no core waits on a transfer, speed would only
// shorten a touch's latency by ~1 ms, not buy back any frame time.
#define TOUCH_I2C_HZ 100000

#define TOUCH_RST_PIN 17
#define TOUCH_INT_PIN 20

#define FT6146_ADDR 0x38
#define FT6146_REG_DATA_START 0x02
#define FT6146_REG_CHIP_ID 0xA0
// G_CTRL, from the FT6x36 register family. Its default lets the controller drop into a slow-scan
// "monitor" mode after a few idle seconds, where the first touch mostly just wakes it and a quick
// tap is lost. The Pod is always bus-powered, so there is no battery to save: keep it active.
#define FT6146_REG_CTRL 0x86
#define FT6146_CTRL_KEEP_ACTIVE 0x00
// G_CTRL = 0 alone is not enough on this part: after a longer idle it still ends up scanning slowly,
// and a quick tap then raises no interrupt at all (hardware, 2026-09-29/30: reproduced after ~3 min,
// ISR-level edge record empty for the lost tap). So monitor mode itself is made harmless — entered as
// late as the register allows, and scanning at the active period (the part's default 0x88 value)
// instead of its default 0x32. FT6x36 names; the effect, not the datasheet, is what was verified.
#define FT6146_REG_TIME_ENTER_MONITOR 0x87
#define FT6146_TIME_ENTER_MONITOR_MAX 0xFF
#define FT6146_REG_PERIOD_MONITOR 0x89
#define FT6146_PERIOD_MONITOR_AS_ACTIVE 0x08
// G_PMODE, FT6x36 name: 0x03 is hibernate, left only through a reset. Used for the bus suspend
// (docs/pod/02-usb-transport.md §2.10); what it draws on this part is not measured.
#define FT6146_REG_POWER_MODE 0xA5
#define FT6146_POWER_MODE_HIBERNATE 0x03

// One report is 11 bytes from 0x02: a point count, then six bytes per contact of which we use four.
// The whole read — the register byte and 11 read commands — is 12 FIFO entries, inside the I2C
// controller's 16-deep TX FIFO, so it is queued in one go and runs with no CPU involvement until
// the 11th byte lands in the RX FIFO (also 16 deep).
#define REPORT_LEN 11
#define I2C_FIFO_DEPTH 16
_Static_assert(1 + REPORT_LEN <= I2C_FIFO_DEPTH, "a report read must fit the TX FIFO in one go");

// A transfer still in flight after this long is aborted and counted as failed. The read is ~130
// bit-times — 1.3 ms at 100 kHz, measured 1.37 ms on hardware 2026-10-11 — so ten times that clears
// any clock stretching the controller may do, while a bus held by a confused part is let go well
// before a finger notices. Before the asynchronous read, a stuck bus would have hung Core 1 inside
// i2c_read_blocking until the watchdog rebooted the Pod; now nothing waits on it, so this is what
// takes that job.
#define TRANSFER_BITS 130u
#define TRANSFER_STUCK_MS (10u * TRANSFER_BITS * 1000u / TOUCH_I2C_HZ + 1u)

// The wait before a silent contact is confirmed directly lives in ui/input_tunables.h. It is a
// stuck-state guard, not polling, and the distinction is load-bearing: it can only run while a
// finger is already down, so an idle Pod still generates no bus traffic whatsoever. It exists
// because the alternative failure is bad out of proportion to its likelihood — a missed release
// edge would leave LVGL believing the finger is still down, which in this firmware means a
// ChangeStart with no ChangeEnd, stranding Service's bracket until change-timeout-ms (docs/pod/02-usb-transport.md §2.7).

// The event flag the FT6x06 register family puts in the top two bits of the X-high byte. It is
// what makes a lost tap recoverable: after a contact ends, TD_STATUS drops to zero but the touch
// registers still describe the lift-up, including where it happened.
#define EVENT_LIFT_UP 0x01u

// The sample queue between the interrupts (producer) and LVGL's input read (consumer). 32 samples
// is ~450 ms of continuous contact at the controller's ~70 reports a second (measured 2026-10-11),
// against a slowest frame of ~75 ms. Full, it drops the oldest, since the newest says the most;
// that is safe here because the consumer takes a sample with interrupts masked, so the producer can
// never overwrite one being copied out — unlike the cross-core rings (docs/pod/03-multicore.md §3.3).
#define QUEUE_LEN 32

static ft6146_sample_t s_queue[QUEUE_LEN];
static uint8_t s_head;
static uint8_t s_count;

// The newest sample produced: the current state when the queue is empty, and the reference the
// next one is compared with so a still finger does not fill the queue with copies.
static ft6146_sample_t s_last;

// The transfer in flight, if any. `s_pending` notes an interrupt that arrived during one, so its
// report is read as soon as the bus is free rather than lost.
static volatile bool s_busy;
static volatile bool s_pending;
static uint32_t s_transfer_ms; // when the transfer in flight was started
static uint32_t s_report_ms;   // when the report it reads was raised: the sample's time
static uint32_t s_pending_ms;
static uint32_t s_last_read_ms; // when the last transfer finished, for the contact guard

#ifdef POD_DEV_TOOLS
#include "ipc/diag_mailbox.h"

// The dev-tools page's touch counters (ft6146.h). Dev builds only: a normal release counts nothing,
// and a dev build counts nothing while the page has recording stopped.
#define TOUCH_STAT(expr)                                                                                               \
    do                                                                                                                 \
    {                                                                                                                  \
        if (pod_diag_recording())                                                                                      \
        {                                                                                                              \
            expr;                                                                                                      \
        }                                                                                                              \
    } while (0)
static ft6146_stats_t s_stats;
static uint32_t s_transfer_us; // when the transfer in flight was started, for its bus time
static bool s_pressed_seen;
#define CPU_T0() const uint32_t cpu_t0 = time_us_32()
#define CPU_ADD() TOUCH_STAT(s_stats.cpu_us_total += time_us_32() - cpu_t0)
#else
#define TOUCH_STAT(expr) ((void)0)
#define CPU_T0() ((void)0)
#define CPU_ADD() ((void)0)
#endif

static inline uint32_t now_ms(void)
{
    return to_ms_since_boot(get_absolute_time());
}

// Queues a reading, unless it says exactly what the last one did. Interrupt context, or the thread
// with interrupts masked.
static void __not_in_flash_func(emit)(bool pressed, uint16_t x, uint16_t y, uint32_t t_ms)
{
    if (pressed == s_last.pressed && x == s_last.x && y == s_last.y)
    {
        return;
    }
    const ft6146_sample_t s = {.x = x, .y = y, .pressed = pressed, .t_ms = t_ms};
    s_last = s;
#ifdef POD_DEV_TOOLS
    s_pressed_seen |= pressed;
#endif
    if (s_count == QUEUE_LEN)
    {
        s_head = (uint8_t)((s_head + 1u) % QUEUE_LEN);
        s_count--;
    }
    s_queue[(s_head + s_count) % QUEUE_LEN] = s;
    s_count++;
}

// Queues the report read: the register address, then a restart and 11 reads, the last with a stop.
// The controller raises RX_FULL when all 11 bytes are in (rx_tl) and TX_ABRT if it fails. Interrupt
// context, or the thread with interrupts masked.
static void __not_in_flash_func(start_transfer)(uint32_t report_ms)
{
    i2c_hw_t *hw = i2c_get_hw(TOUCH_I2C);
    s_busy = true;
    s_report_ms = report_ms;
    s_transfer_ms = now_ms();
#ifdef POD_DEV_TOOLS
    s_transfer_us = time_us_32();
#endif
    hw->data_cmd = FT6146_REG_DATA_START;
    for (unsigned i = 0; i < REPORT_LEN; i++)
    {
        hw->data_cmd = I2C_IC_DATA_CMD_CMD_BITS | (i == 0u ? I2C_IC_DATA_CMD_RESTART_BITS : 0u) |
                       (i == REPORT_LEN - 1u ? I2C_IC_DATA_CMD_STOP_BITS : 0u);
    }
}

// Turns a fetched report into samples. `buf` is NULL when the transfer failed: a NACK or a wiring
// fault must read as "no contact" rather than as a stale one held forever.
static void __not_in_flash_func(take_report)(const uint8_t *buf, uint32_t t_ms)
{
    if (buf == NULL)
    {
        emit(false, s_last.x, s_last.y, t_ms);
        return;
    }

    TOUCH_STAT(s_stats.reads++);

    uint16_t x = (uint16_t)(((uint16_t)(buf[1] & 0x0fu) << 8) | buf[2]);
    uint16_t y = (uint16_t)(((uint16_t)(buf[3] & 0x0fu) << 8) | buf[4]);
    const uint8_t event = (uint8_t)(buf[1] >> 6);

    // Clamped rather than trusted, and clamped before the branch: a coordinate past the last row
    // would reach LVGL as a point outside every object and silently cancel a gesture in progress,
    // and a recovered tap needs the same protection as a live one.
    if (x >= CO5300_WIDTH)
    {
        x = CO5300_WIDTH - 1;
    }
    if (y >= CO5300_HEIGHT)
    {
        y = CO5300_HEIGHT - 1;
    }

    if (buf[0] == 1u)
    {
        emit(true, x, y, t_ms);
        return;
    }

    TOUCH_STAT(s_stats.empty_reads++);

    // The contact is over. If it was never reported, it began and ended before its report could be
    // read — the controller's interrupt for the press was never seen. The registers still describe
    // where it lifted, so it is handed over as one press and then a release instead of vanishing.
    //
    // Speculative by design: if this part does not populate the event flag the way its FT6206
    // relatives do, the condition simply never holds and nothing changes. `recovered` says which
    // of those is true, rather than leaving it a belief.
    //
    // A lift-up exactly where the last release was is that same lift read a second time — the
    // registers keep describing it, and a read can follow another with no new contact in between
    // (an interrupt arriving during a transfer). Rebuilding it would fire a tap nobody made, which
    // on this screen toggles mute, so it is never rebuilt; a real tap lifting on that very pixel
    // is the one case given up for it.
    if (event == EVENT_LIFT_UP && !s_last.pressed && (x != s_last.x || y != s_last.y))
    {
        emit(true, x, y, t_ms);
        emit(false, x, y, t_ms);
        TOUCH_STAT(s_stats.recovered++);
        return;
    }

    // An ordinary release lifts somewhere too, and that point is the end of a flick: reported at the
    // last position read instead, a fast swipe would read as having stopped (hardware, 2026-09-25).
    // Taken only when the flag says this report IS the lift; otherwise the coordinates are not
    // known to mean anything.
    if (event == EVENT_LIFT_UP)
    {
        emit(false, x, y, t_ms);
    }
    else
    {
        emit(false, s_last.x, s_last.y, t_ms);
    }
}

// The transfer has ended, either way. Starts the next one if an interrupt came in meanwhile.
static void __not_in_flash_func(finish_transfer)(const uint8_t *buf)
{
#ifdef POD_DEV_TOOLS
    const uint32_t took = time_us_32() - s_transfer_us;
    TOUCH_STAT(s_stats.read_us_total += took);
    TOUCH_STAT(s_stats.read_us_max = took > s_stats.read_us_max ? took : s_stats.read_us_max);
#endif
    s_busy = false;
    s_last_read_ms = now_ms();
    take_report(buf, s_report_ms);
    if (s_pending)
    {
        s_pending = false;
        start_transfer(s_pending_ms);
    }
}

static void __not_in_flash_func(i2c_irq)(void)
{
    CPU_T0();
    i2c_hw_t *hw = i2c_get_hw(TOUCH_I2C);
    if ((hw->raw_intr_stat & I2C_IC_RAW_INTR_STAT_TX_ABRT_BITS) != 0u)
    {
        // Reading the clear register clears the abort and its reason, and the hardware has already
        // flushed both FIFOs and sent a stop.
        (void)hw->clr_tx_abrt;
        TOUCH_STAT(s_stats.failed_reads++);
        finish_transfer(NULL);
    }
    else if (hw->rxflr >= REPORT_LEN)
    {
        uint8_t buf[REPORT_LEN];
        for (unsigned i = 0; i < REPORT_LEN; i++)
        {
            buf[i] = (uint8_t)hw->data_cmd;
        }
        finish_transfer(buf);
    }
    CPU_ADD();
}

// docs/pod/04-display-rendering.md §4.7: gpio_set_irq_enabled_with_callback installs ONE callback for every GPIO IRQ on the chip,
// not one per pin — calling it again for a second source silently replaces this registration.
// Touch is the only consumer today, which is exactly why the dispatch on `gpio` is written now:
// adding a second source later then means adding a branch here rather than discovering that one of
// them stopped working.
static void __not_in_flash_func(gpio_irq)(uint gpio, uint32_t events)
{
    if (gpio != TOUCH_INT_PIN || (events & GPIO_IRQ_EDGE_FALL) == 0u)
    {
        return;
    }
    CPU_T0();
    TOUCH_STAT(s_stats.irq_count++);
    const uint32_t t = now_ms();
    if (s_busy)
    {
        // Only the latest is kept: one more read after this transfer fetches the newest report,
        // which is all a second interrupt could have asked for.
        s_pending = true;
        s_pending_ms = t;
    }
    else
    {
        start_transfer(t);
    }
    CPU_ADD();
}

// Monitor mode entered as late as possible and scanning as fast as active mode — see the register
// definitions above. Both writes are attempted even if the first is NACKed.
static bool write_fast_monitor(void)
{
    const uint8_t period[2] = {FT6146_REG_PERIOD_MONITOR, FT6146_PERIOD_MONITOR_AS_ACTIVE};
    const uint8_t enter[2] = {FT6146_REG_TIME_ENTER_MONITOR, FT6146_TIME_ENTER_MONITOR_MAX};
    const bool a = i2c_write_blocking(TOUCH_I2C, FT6146_ADDR, period, 2, false) >= 0;
    const bool b = i2c_write_blocking(TOUCH_I2C, FT6146_ADDR, enter, 2, false) >= 0;
    return a && b;
}

// Resets the controller and configures it, with blocking transfers: only while neither interrupt is
// enabled, so nothing else is on the bus. Also what wakes it from hibernate.
static void chip_start(void (*beat)(void))
{
    // ~110 ms of reset, beaten through in slices. Short compared with the panel's own 440 ms, but
    // the rule in docs/pod/03-multicore.md §3.4 is about the shape of the code, not about which durations happen to be safe
    // against today's watchdog window.
    gpio_put(TOUCH_RST_PIN, 0);
    for (int i = 0; i < 10; i++)
    {
        sleep_ms(1);
        if (beat != NULL)
        {
            beat();
        }
    }
    gpio_put(TOUCH_RST_PIN, 1);
    for (int i = 0; i < 100; i++)
    {
        sleep_ms(1);
        if (beat != NULL)
        {
            beat();
        }
    }

    // The setup writes are the only blocking transfers this driver makes, and they happen before
    // either interrupt is armed, so nothing else is on the bus.
    //
    // Read once so the first contact after boot is not the first thing the bus has ever carried.
    uint8_t reg = FT6146_REG_CHIP_ID;
    uint8_t id = 0;
    if (i2c_write_blocking(TOUCH_I2C, FT6146_ADDR, &reg, 1, true) >= 0)
    {
        (void)i2c_read_blocking(TOUCH_I2C, FT6146_ADDR, &id, 1, false);
    }

    // Best effort: a NACK leaves the chip on its default, which still works, only worse after idle.
    const uint8_t ctrl[2] = {FT6146_REG_CTRL, FT6146_CTRL_KEEP_ACTIVE};
    (void)i2c_write_blocking(TOUCH_I2C, FT6146_ADDR, ctrl, 2, false);
    (void)write_fast_monitor();
}

// From here the bus is the interrupts'. The target is fixed (the SDK sets it per call, and the
// calls above left it on this part); the RX threshold makes the 11th byte the one that raises
// RX_FULL; only RX_FULL and TX_ABRT are unmasked — the controller's reset mask enables several
// more, which would fire on every transfer.
static void bus_to_interrupts(void)
{
    i2c_hw_t *hw = i2c_get_hw(TOUCH_I2C);
    hw->enable = 0;
    hw->tar = FT6146_ADDR;
    hw->rx_tl = REPORT_LEN - 1u;
    hw->intr_mask = I2C_IC_INTR_MASK_M_RX_FULL_BITS | I2C_IC_INTR_MASK_M_TX_ABRT_BITS;
    hw->enable = 1;
    irq_set_enabled(TOUCH_I2C_IRQ, true);
}

void ft6146_init(void (*beat)(void))
{
    i2c_init(TOUCH_I2C, TOUCH_I2C_HZ);
    gpio_set_function(TOUCH_SDA_PIN, GPIO_FUNC_I2C);
    gpio_set_function(TOUCH_SCL_PIN, GPIO_FUNC_I2C);
    gpio_pull_up(TOUCH_SDA_PIN);
    gpio_pull_up(TOUCH_SCL_PIN);

    gpio_init(TOUCH_RST_PIN);
    gpio_set_dir(TOUCH_RST_PIN, GPIO_OUT);

    chip_start(beat);

    irq_set_exclusive_handler(TOUCH_I2C_IRQ, i2c_irq);
    bus_to_interrupts();

    gpio_init(TOUCH_INT_PIN);
    gpio_set_dir(TOUCH_INT_PIN, GPIO_IN);
    gpio_pull_up(TOUCH_INT_PIN);
    // Registers on the calling core, which is why ft6146_init must run on Core 1: the queue's
    // producer then shares the core of its consumer.
    gpio_set_irq_enabled_with_callback(TOUCH_INT_PIN, GPIO_IRQ_EDGE_FALL, true, gpio_irq);
}

void ft6146_power_off(void)
{
    gpio_set_irq_enabled(TOUCH_INT_PIN, GPIO_IRQ_EDGE_FALL, false);

    // A report read in flight ends on its own in ~1.3 ms, its interrupt still running on this core;
    // one stuck past the guard's limit is aborted, as ft6146_take would.
    const uint32_t t0 = now_ms();
    while (s_busy)
    {
        if (now_ms() - t0 >= TRANSFER_STUCK_MS)
        {
            i2c_get_hw(TOUCH_I2C)->enable |= I2C_IC_ENABLE_ABORT_BITS;
        }
        tight_loop_contents();
    }
    irq_set_enabled(TOUCH_I2C_IRQ, false);

    // A finger down at the suspend is released, so LVGL ends its gesture on the first read after the
    // wake instead of believing it still held (Core 0 has already closed the protocol's side).
    const uint32_t irq = save_and_disable_interrupts();
    s_pending = false;
    emit(false, s_last.x, s_last.y, now_ms());
    restore_interrupts(irq);

    // Best effort: a NACK leaves it scanning, which costs current but nothing else.
    const uint8_t hibernate[2] = {FT6146_REG_POWER_MODE, FT6146_POWER_MODE_HIBERNATE};
    (void)i2c_write_blocking(TOUCH_I2C, FT6146_ADDR, hibernate, 2, false);
}

void ft6146_power_on(void (*beat)(void))
{
    chip_start(beat);
    bus_to_interrupts();
    // The SDK clears a stale edge before enabling, so a level left from the reset does not fire.
    gpio_set_irq_enabled(TOUCH_INT_PIN, GPIO_IRQ_EDGE_FALL, true);
}

bool ft6146_take(ft6146_sample_t *out, bool *more)
{
    const uint32_t now = now_ms();
    const uint32_t irq = save_and_disable_interrupts();

    if (s_busy)
    {
        // The stuck-transfer guard. An abort makes the controller send a stop and raise TX_ABRT,
        // which the interrupt handles as any failed transfer once interrupts are restored.
        if (now - s_transfer_ms >= TRANSFER_STUCK_MS)
        {
            i2c_get_hw(TOUCH_I2C)->enable |= I2C_IC_ENABLE_ABORT_BITS;
        }
    }
    else if (s_last.pressed && now - s_last_read_ms >= input_tunables()->contact_confirm_ms)
    {
        // The stuck-contact guard: only reachable with a contact already believed to be down.
        s_last_read_ms = now;
        start_transfer(now);
    }

    bool queued = false;
    if (s_count > 0u)
    {
        *out = s_queue[s_head];
        s_head = (uint8_t)((s_head + 1u) % QUEUE_LEN);
        s_count--;
        queued = true;
    }
    else
    {
        *out = s_last;
        out->t_ms = now; // nothing new: the current state, as of now
    }
    *more = s_count > 0u;

    restore_interrupts(irq);

#ifdef POD_DEV_TOOLS
    if (queued && pod_diag_recording())
    {
        const uint32_t waited = now - out->t_ms;
        if (waited > s_stats.max_latency_ms)
        {
            s_stats.max_latency_ms = waited;
        }
    }
#endif
    return queued;
}

#ifdef POD_DEV_TOOLS
void ft6146_get_stats(ft6146_stats_t *out)
{
    const uint32_t irq = save_and_disable_interrupts();
    *out = s_stats;
    restore_interrupts(irq);
}

void ft6146_reset_stats(void)
{
    const uint32_t irq = save_and_disable_interrupts();
    s_stats = (ft6146_stats_t){0};
    restore_interrupts(irq);
}

bool ft6146_take_pressed_seen(void)
{
    const uint32_t irq = save_and_disable_interrupts();
    const bool seen = s_pressed_seen || s_last.pressed;
    s_pressed_seen = false;
    restore_interrupts(irq);
    return seen;
}
#endif
