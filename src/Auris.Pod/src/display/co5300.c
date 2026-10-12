#include "display/co5300.h"

#include "hardware/gpio.h"
#include "pico/time.h"

#include "display/qspi_pio.h"

// Board pin map — vendor BSP (bsp_co5300.h), a hardware fact.
#define CO5300_PIN_SCLK 10
#define CO5300_PIN_D0 11 // D1..D3 follow consecutively, which the PIO out-pin group relies on
#define CO5300_PIN_CS 15
#define CO5300_PIN_RST 16
#define CO5300_PIN_PWR 19

// The panel's active area starts six columns in. Vendor examples set this identically in three
// independent places, so it is the board's wiring rather than one demo's fudge.
#define CO5300_X_OFFSET 6
#define CO5300_Y_OFFSET 0

// docs/pod/04-display-rendering.md §4.1's figure. The divider derived from this is what sets the pixel-path transfer time.
#define CO5300_BUS_HZ (75u * 1000u * 1000u)

// Panel registers used below (MIPI DCS plus CO5300 specifics).
#define CO5300_REG_SLEEP_IN 0x10
#define CO5300_REG_SLEEP_OUT 0x11
#define CO5300_REG_INV_OFF 0x20
#define CO5300_REG_DISPLAY_OFF 0x28
#define CO5300_REG_DISPLAY_ON 0x29
#define CO5300_REG_CASET 0x2a
#define CO5300_REG_RASET 0x2b
#define CO5300_REG_RAMWR 0x2c
#define CO5300_REG_TEON 0x35
#define CO5300_REG_MADCTL 0x36
#define CO5300_REG_PIXEL_FORMAT 0x3a
#define CO5300_REG_STESL 0x44
#define CO5300_REG_DEEP_STANDBY 0x4f
#define CO5300_REG_BRIGHTNESS 0x51
#define CO5300_REG_CTRL_DISPLAY 0x53
#define CO5300_REG_UNKNOWN_C4 0xc4 // vendor's, undocumented in the datasheet's register list

// The panel takes commands as a 4-byte single-lane preamble (0x02, 0x00, <reg>, 0x00) followed by
// the parameter bytes, and pixels as a 4-byte preamble (0x32, 0x00, 0x2c, 0x00) followed by a
// four-lane burst. 0x02 vs 0x32 is what selects one-lane vs four-lane for the data that follows.
#define CO5300_CMD_PREFIX 0x02
#define CO5300_PIXEL_PREFIX 0x32

static void cs_select(void)
{
    gpio_put(CO5300_PIN_CS, 0);
}

static void cs_release(void)
{
    gpio_put(CO5300_PIN_CS, 1);
}

// One complete command: preamble plus up to a few parameter bytes, framed by CS. `len` is capped
// by the largest caller below (CASET/RASET, four bytes), so the staging buffer is fixed-size and
// there is no allocation on this path at all.
static void write_cmd(uint8_t reg, const uint8_t *params, uint8_t len)
{
    uint8_t buf[4 + 4];
    buf[0] = CO5300_CMD_PREFIX;
    buf[1] = 0x00;
    buf[2] = reg;
    buf[3] = 0x00;
    for (uint8_t i = 0; i < len; i++)
    {
        buf[4 + i] = params[i];
    }

    cs_select();
    auris_qspi_write_cmd_blocking(buf, (size_t)(4u + len));
    auris_qspi_wait();
    cs_release();
}

// Sleeps in slices, beating between them. See the note on `beat` in co5300.h — this is the docs/pod/03-multicore.md §3.4
// rule, not caution for its own sake.
static void beating_sleep_ms(uint32_t ms, void (*beat)(void))
{
    const uint32_t slice_ms = 25;
    while (ms > 0)
    {
        uint32_t chunk = ms < slice_ms ? ms : slice_ms;
        sleep_ms(chunk);
        if (beat != NULL)
        {
            beat();
        }
        ms -= chunk;
    }
}

static void set_window(const co5300_area_t *area)
{
    const uint16_t x1 = (uint16_t)(area->x1 + CO5300_X_OFFSET);
    const uint16_t x2 = (uint16_t)(area->x2 + CO5300_X_OFFSET);
    const uint16_t y1 = (uint16_t)(area->y1 + CO5300_Y_OFFSET);
    const uint16_t y2 = (uint16_t)(area->y2 + CO5300_Y_OFFSET);

    const uint8_t caset[4] = {(uint8_t)(x1 >> 8), (uint8_t)x1, (uint8_t)(x2 >> 8), (uint8_t)x2};
    const uint8_t raset[4] = {(uint8_t)(y1 >> 8), (uint8_t)y1, (uint8_t)(y2 >> 8), (uint8_t)y2};

    write_cmd(CO5300_REG_CASET, caset, 4);
    write_cmd(CO5300_REG_RASET, raset, 4);
}

// Sets the window and puts the panel into pixel-accept mode, leaving CS LOW and the bus armed for
// whichever DMA kick the caller does next. co5300_wait() is what closes the frame.
static void begin_pixels(const co5300_area_t *area)
{
    set_window(area);

    const uint8_t preamble[4] = {CO5300_PIXEL_PREFIX, 0x00, CO5300_REG_RAMWR, 0x00};
    cs_select();
    auris_qspi_write_cmd_blocking(preamble, sizeof(preamble));
}

void co5300_init(void (*beat)(void))
{
    gpio_init(CO5300_PIN_CS);
    gpio_init(CO5300_PIN_RST);
    gpio_init(CO5300_PIN_PWR);
    gpio_set_dir(CO5300_PIN_CS, GPIO_OUT);
    gpio_set_dir(CO5300_PIN_RST, GPIO_OUT);
    gpio_set_dir(CO5300_PIN_PWR, GPIO_OUT);

    cs_release();
    gpio_put(CO5300_PIN_PWR, 1);

    auris_qspi_init(CO5300_PIN_SCLK, CO5300_PIN_D0, CO5300_BUS_HZ);

    co5300_power_on(beat);
}

void co5300_power_on(void (*beat)(void))
{
    // The reset pulse is also what ends deep standby (its exit needs RESX low for over 3 ms).
    gpio_put(CO5300_PIN_RST, 0);
    beating_sleep_ms(100, beat);
    gpio_put(CO5300_PIN_RST, 1);
    beating_sleep_ms(200, beat);

    write_cmd(CO5300_REG_SLEEP_OUT, NULL, 0);
    beating_sleep_ms(120, beat);

    write_cmd(CO5300_REG_UNKNOWN_C4, (const uint8_t[]){0x80}, 1);

    // STESL with N=471, sent BEFORE TEON: per the datasheet's TE mode table this selects mode 3,
    // one ~35 us pulse per frame in the vertical blanking interval. Deliberate vendor
    // configuration, not an oversight — and moot on this board, where the TE line is not routed
    // to any readable pin (docs/pod/04-display-rendering.md §4.3, GPIO 18 probed and dead). Kept because changing a panel init
    // sequence that is known to work buys nothing.
    write_cmd(CO5300_REG_STESL, (const uint8_t[]){0x01, 0xd7}, 2);
    write_cmd(CO5300_REG_TEON, (const uint8_t[]){0x00}, 1);

    write_cmd(CO5300_REG_CTRL_DISPLAY, (const uint8_t[]){0x20}, 1);
    beating_sleep_ms(10, beat);

    write_cmd(CO5300_REG_DISPLAY_ON, NULL, 0);
    beating_sleep_ms(10, beat);

    write_cmd(CO5300_REG_BRIGHTNESS, (const uint8_t[]){0xa0}, 1);
    write_cmd(CO5300_REG_INV_OFF, NULL, 0);
    write_cmd(CO5300_REG_MADCTL, (const uint8_t[]){0x00}, 1);
    write_cmd(CO5300_REG_PIXEL_FORMAT, (const uint8_t[]){0x05}, 1); // 16 bits per pixel
}

// Display off, sleep in (the panel's DC/DC and oscillator stop; the datasheet gives ~120 ms to reach
// the booster-off state), then deep standby: ~3 µA typical against ~135 µA asleep, and the reset in
// co5300_power_on is its exit anyway. OLED_PWR stays on: the schematic does not say what it switches,
// and the vendor never turns it off, so cutting it could back-power the panel through the bus pins.
void co5300_power_off(void (*beat)(void))
{
    write_cmd(CO5300_REG_DISPLAY_OFF, NULL, 0);
    write_cmd(CO5300_REG_SLEEP_IN, NULL, 0);
    beating_sleep_ms(120, beat);
    write_cmd(CO5300_REG_DEEP_STANDBY, (const uint8_t[]){0x01}, 1);
}

void co5300_set_brightness_raw(uint8_t level)
{
    write_cmd(CO5300_REG_BRIGHTNESS, &level, 1);
}

void co5300_flush_begin(const co5300_area_t *area, const uint16_t *pixels)
{
    begin_pixels(area);
    auris_qspi_fill_begin((const uint8_t *)pixels, (size_t)co5300_area_pixels(area) * 2u);
}

void co5300_clear_begin(const co5300_area_t *area)
{
    begin_pixels(area);
    auris_qspi_zero_begin((size_t)co5300_area_pixels(area) * 2u);
}

void co5300_wait(void)
{
    auris_qspi_wait();
    cs_release();
}
