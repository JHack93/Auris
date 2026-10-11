#include "touch/ft6146.h"

#include "hardware/gpio.h"
#include "hardware/i2c.h"
#include "pico/time.h"

#include "display/co5300.h" // CO5300_WIDTH/HEIGHT — the panel the coordinates are clamped to
#include "ui/input_tunables.h"

// Bus, pins and register map are board and part facts from the vendor BSP (bsp_i2c.h,
// bsp_ft6146.h) — the category root CLAUDE.md's reference-material rule exists for. The structure
// around them is ours.
#define TOUCH_I2C i2c1
#define TOUCH_SDA_PIN 6
#define TOUCH_SCL_PIN 7
#define TOUCH_I2C_HZ 100000 // standard mode; not a constraint, since the bus is never polled (root CLAUDE.md §4.1)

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

// One report is 11 bytes from 0x02: a point count, then six bytes per contact of which we use four.
#define REPORT_LEN 11

// The wait before a silent contact is confirmed directly lives in ui/input_tunables.h. It is a
// stuck-state guard, not polling, and the distinction is load-bearing: it can only run while a
// finger is already down, so an idle Pod still generates no bus traffic whatsoever. It exists
// because the alternative failure is bad out of proportion to its likelihood — a missed release
// edge would leave LVGL believing the finger is still down, which in this firmware means a
// ChangeStart with no ChangeEnd, stranding Service's bracket until change-timeout-ms (docs/pod/02-usb-transport.md §2.7).

// The event flag the FT6x06 register family puts in the top two bits of the X-high byte. It is
// what makes a lost tap recoverable: after a contact ends, TD_STATUS drops to zero but the touch
// registers still describe the lift-up, including where it happened.
#define EVENT_PRESS_DOWN 0x00u
#define EVENT_LIFT_UP 0x01u
#define EVENT_CONTACT 0x02u

static volatile bool s_irq;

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
static volatile uint32_t s_irq_ms; // when the pending interrupt was raised, for the latency figure
static ft6146_stats_t s_stats;
#else
#define TOUCH_STAT(expr) ((void)0)
#endif

static bool s_pressed;
static uint16_t s_x;
static uint16_t s_y;
static uint32_t s_last_read_ms;

// A contact that began and ended between two reads, rebuilt from the lift-up report so it can be
// handed to LVGL as a press followed by a release rather than being dropped.
static bool s_recovered;
// Whether the caller has been told about the contact currently being described. Without it, the
// ordinary end of every drag would look exactly like a contact that was never reported.
static bool s_reported_press;

// docs/pod/04-display-rendering.md §4.7: gpio_set_irq_enabled_with_callback installs ONE callback for every GPIO IRQ on the chip,
// not one per pin — calling it again for a second source silently replaces this registration.
// Touch is the only consumer today, which is exactly why the dispatch on `gpio` is written now:
// adding a second source later then means adding a branch here rather than discovering that one of
// them stopped working.
static void gpio_irq(uint gpio, uint32_t events)
{
    if (gpio == TOUCH_INT_PIN && (events & GPIO_IRQ_EDGE_FALL) != 0u)
    {
        // Only the FIRST unserviced edge's timestamp is kept. The figure being measured is how
        // long an interrupt waited, so overwriting it with a later edge would report the shortest
        // wait in a burst rather than the longest — flattering exactly the case worth seeing.
#ifdef POD_DEV_TOOLS
        if (!s_irq)
        {
            s_irq_ms = to_ms_since_boot(get_absolute_time());
        }
#endif
        s_irq = true;
        TOUCH_STAT(s_stats.irq_count++);
    }
}

static void read_report(void)
{
    uint8_t reg = FT6146_REG_DATA_START;
    uint8_t buf[REPORT_LEN];

    s_last_read_ms = to_ms_since_boot(get_absolute_time());

    // A NACK or a wiring fault must read as "no contact" rather than as a stale one held forever.
    if (i2c_write_blocking(TOUCH_I2C, FT6146_ADDR, &reg, 1, true) < 0 ||
        i2c_read_blocking(TOUCH_I2C, FT6146_ADDR, buf, REPORT_LEN, false) < 0)
    {
        s_pressed = false;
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

    if (buf[0] != 1u)
    {
        TOUCH_STAT(s_stats.empty_reads++);
        s_pressed = false;

        // The contact is over. If it was never reported, it began and ended inside one gap between
        // reads — a fast tap landing on a busy Core 1, which is the only way a tap goes missing
        // once the sampling rate is sane. The registers still describe where it lifted, so it can
        // be handed over as one press and then a release instead of vanishing.
        //
        // Speculative by design: if this part does not populate the event flag the way its FT6206
        // relatives do, the condition simply never holds and nothing changes. `recovered` says
        // which of those is true, rather than leaving it a belief.
        if (event == EVENT_LIFT_UP && !s_reported_press)
        {
            s_x = x;
            s_y = y;
            s_recovered = true;
            TOUCH_STAT(s_stats.recovered++);
        }
        else
        {
            // An ordinary release lifts somewhere too, and that point is the end of a flick. It
            // used to be dropped here, so the release reported wherever the last read had found
            // the finger — often a slow frame earlier — and a fast swipe read as having stopped
            // (hardware, 2026-09-25). Taken only when the flag says this report IS the lift;
            // otherwise the coordinates are not known to mean anything.
            if (event == EVENT_LIFT_UP)
            {
                s_x = x;
                s_y = y;
            }
            s_reported_press = false;
        }
        return;
    }

    s_x = x;
    s_y = y;
    s_pressed = true;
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

void ft6146_init(void (*beat)(void))
{
    i2c_init(TOUCH_I2C, TOUCH_I2C_HZ);
    gpio_set_function(TOUCH_SDA_PIN, GPIO_FUNC_I2C);
    gpio_set_function(TOUCH_SCL_PIN, GPIO_FUNC_I2C);
    gpio_pull_up(TOUCH_SDA_PIN);
    gpio_pull_up(TOUCH_SCL_PIN);

    gpio_init(TOUCH_RST_PIN);
    gpio_set_dir(TOUCH_RST_PIN, GPIO_OUT);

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

    gpio_init(TOUCH_INT_PIN);
    gpio_set_dir(TOUCH_INT_PIN, GPIO_IN);
    gpio_pull_up(TOUCH_INT_PIN);
    gpio_set_irq_enabled_with_callback(TOUCH_INT_PIN, GPIO_IRQ_EDGE_FALL, true, gpio_irq);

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

bool ft6146_get_point(uint16_t *x, uint16_t *y)
{
    if (s_irq)
    {
#ifdef POD_DEV_TOOLS
        if (pod_diag_recording())
        {
            const uint32_t waited = to_ms_since_boot(get_absolute_time()) - s_irq_ms;
            if (waited > s_stats.max_latency_ms)
            {
                s_stats.max_latency_ms = waited;
            }
        }
#endif
        s_irq = false;
        read_report();
    }
    else if (s_pressed &&
             to_ms_since_boot(get_absolute_time()) - s_last_read_ms >= input_tunables()->contact_confirm_ms)
    {
        // Only reachable with a contact already believed to be down — see the note above.
        read_report();
    }

    // The last point is reported on release too: LVGL needs the coordinates the finger lifted at,
    // not wherever it happened to have been before, to decide whether a release landed on the
    // object that was pressed.
    *x = s_x;
    *y = s_y;

    if (s_pressed)
    {
        s_reported_press = true;
        return true;
    }

    // A recovered tap is handed over as exactly one pressed reading. The next call reports the
    // release, which is what turns it into a press/release pair LVGL can resolve into a click.
    if (s_recovered)
    {
        s_recovered = false;
        s_reported_press = true;
        return true;
    }

    s_reported_press = false;
    return false;
}

#ifdef POD_DEV_TOOLS
void ft6146_get_stats(ft6146_stats_t *out)
{
    *out = s_stats;
}

void ft6146_reset_stats(void)
{
    s_stats = (ft6146_stats_t){0};
}
#endif
