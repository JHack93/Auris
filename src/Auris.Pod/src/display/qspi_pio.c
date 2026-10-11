#include "display/qspi_pio.h"

#include "hardware/clocks.h"
#include "hardware/dma.h"
#include "hardware/irq.h"
#include "hardware/pio.h"
#include "hardware/sync.h"
#include "pico/time.h"

#include "qspi_pio.pio.h"

#define AURIS_QSPI_PIO pio0

static PIO s_pio = AURIS_QSPI_PIO;
static uint s_sm;
static int s_dma_chan;
static dma_channel_config s_cfg_incrementing; // pixel source walks forward
static dma_channel_config s_cfg_parked;       // one fixed byte, repeated

// The source for auris_qspi_zero_begin. In .bss rather than a flash constant so the DMA reads
// SRAM at full rate and never contends with XIP for the instruction the other core is running.
static uint8_t s_zero_byte;

static uint32_t s_bus_hz;

uint32_t auris_qspi_bus_hz(void)
{
    return s_bus_hz;
}

void auris_qspi_init(uint32_t sclk_pin, uint32_t d0_pin, uint32_t baudrate)
{
    // Two PIO cycles per nibble (out + nop), so the state machine runs at twice the nibble rate.
    //
    // A whole divider, rounded UP, so the bus never runs faster than `baudrate` and its clock
    // stays even: a fractional divider makes the PIO stretch some cycles and not others, which is
    // jitter on SCLK. At 150 MHz and 75 MHz this is exactly 1, as it always was; at 200 MHz the
    // exact value 1.33 becomes 2, a 50 MHz bus — still hidden behind drawing (docs/pod/04-display-rendering.md §4.1).
    const uint32_t per_nibble = baudrate * 2u;
    uint32_t div = (clock_get_hz(clk_sys) + per_nibble - 1u) / per_nibble;
    if (div < 1u)
    {
        div = 1u;
    }

    s_sm = (uint)pio_claim_unused_sm(s_pio, true);
    uint offset = pio_add_program(s_pio, &auris_qspi_program);

    pio_sm_config c = auris_qspi_program_get_default_config(offset);

    // All eight FIFO entries on the TX side: this bus only ever transmits, and a deeper FIFO is
    // what keeps the state machine fed across DMA arbitration gaps.
    sm_config_set_fifo_join(&c, PIO_FIFO_JOIN_TX);
    sm_config_set_sideset_pins(&c, sclk_pin);
    sm_config_set_clkdiv_int_frac(&c, (uint16_t)div, 0);
    s_bus_hz = clock_get_hz(clk_sys) / (div * 2u);
    sm_config_set_out_pins(&c, d0_pin, 4);

    // shift_right = false (shift LEFT, high nibble out first), autopull on, threshold 8 — the
    // ordering both write paths below are built around, and what qspi_pio.pio documents.
    sm_config_set_out_shift(&c, false, true, 8);

    pio_gpio_init(s_pio, sclk_pin);
    for (uint32_t i = 0; i < 4; i++)
    {
        pio_gpio_init(s_pio, d0_pin + i);
    }

    // Pull-ups on pins that are about to be driven outputs look redundant, and are kept anyway
    // because the vendor's bring-up sets them and this is a bus that either works or leaves a
    // black panel with nothing to measure. Dropping a step from a known-good display init is not
    // an optimisation, it is a variable to debug later.
    gpio_pull_up(sclk_pin);
    for (uint32_t i = 0; i < 4; i++)
    {
        gpio_pull_up(d0_pin + i);
    }

    pio_sm_set_consecutive_pindirs(s_pio, s_sm, sclk_pin, 1, true);
    pio_sm_set_consecutive_pindirs(s_pio, s_sm, d0_pin, 4, true);

    pio_sm_init(s_pio, s_sm, offset, &c);
    pio_sm_set_enabled(s_pio, s_sm, true);

    s_dma_chan = dma_claim_unused_channel(true);

    // Byte-sized transfers: the FIFO is written a byte at a time in both paths, and the panel's
    // pixel stream is a byte stream as far as this layer is concerned.
    s_cfg_incrementing = dma_channel_get_default_config((uint)s_dma_chan);
    channel_config_set_transfer_data_size(&s_cfg_incrementing, DMA_SIZE_8);
    channel_config_set_read_increment(&s_cfg_incrementing, true);
    channel_config_set_write_increment(&s_cfg_incrementing, false);
    channel_config_set_dreq(&s_cfg_incrementing, pio_get_dreq(s_pio, s_sm, true));

    s_cfg_parked = s_cfg_incrementing;
    channel_config_set_read_increment(&s_cfg_parked, false);

    s_zero_byte = 0;
}

void auris_qspi_write_cmd_blocking(const uint8_t *buf, size_t len)
{
    // One source bit per `out pins, 4`, carried on D0 with D1-D3 low — single-lane SPI emulated
    // on the four-lane bus, which is what the panel expects for commands and parameters.
    //
    // Each FIFO byte supplies two of those nibbles (high first, per the shift config), so one
    // source byte becomes four FIFO bytes carrying bits 7,6 | 5,4 | 3,2 | 1,0 — MSB first
    // overall. Pushed straight to the FIFO a byte at a time rather than expanded into a staging
    // buffer first: the vendor's version allocates a variable-length array of 4*len on the stack,
    // which is a caller-controlled stack allocation in a routine with no reason to allocate at
    // all.
    for (size_t j = 0; j < len; j++)
    {
        const uint8_t b = buf[j];
        for (int i = 3; i >= 0; i--)
        {
            const uint8_t hi = (uint8_t)((b >> (2 * i + 1)) & 1u);
            const uint8_t lo = (uint8_t)((b >> (2 * i)) & 1u);
            const uint8_t fifo_byte = (uint8_t)((hi << 4) | lo);

            while (pio_sm_is_tx_fifo_full(s_pio, s_sm))
            {
                tight_loop_contents();
            }
            // Byte-wide write to the FIFO: a 32-bit write would push three padding bytes.
            *(volatile uint8_t *)&s_pio->txf[s_sm] = fifo_byte;
        }
    }
}

void auris_qspi_fill_begin(const uint8_t *buf, size_t len)
{
    dma_channel_configure((uint)s_dma_chan, &s_cfg_incrementing, &s_pio->txf[s_sm], buf, len, true);
}

void auris_qspi_zero_begin(size_t len)
{
    dma_channel_configure((uint)s_dma_chan, &s_cfg_parked, &s_pio->txf[s_sm], &s_zero_byte, len, true);
}

// Acknowledges the channel's completion and returns: its whole job is the wake. The interrupt ends
// Core 0's __wfe(); the __sev() also latches the event, so a completion that lands between the
// delivery's last check and its sleep still wakes it (display/panel_delivery.h).
static void dma_done_isr(void)
{
    dma_channel_acknowledge_irq1((uint)s_dma_chan);
    __sev();
}

void auris_qspi_irq_arm(void)
{
    irq_set_exclusive_handler(DMA_IRQ_1, dma_done_isr);
    // Below USB: the wake can wait the few µs a USB interrupt takes, a "does mute respond" cannot.
    irq_set_priority(DMA_IRQ_1, PICO_LOWEST_IRQ_PRIORITY);
    dma_channel_set_irq1_enabled((uint)s_dma_chan, true);
    irq_set_enabled(DMA_IRQ_1, true);
}

bool auris_qspi_dma_busy(void)
{
    return dma_channel_is_busy((uint)s_dma_chan);
}

bool auris_qspi_busy(void)
{
    return dma_channel_is_busy((uint)s_dma_chan) || !pio_sm_is_tx_fifo_empty(s_pio, s_sm);
}

void auris_qspi_wait(void)
{
    dma_channel_wait_for_finish_blocking((uint)s_dma_chan);
    while (!pio_sm_is_tx_fifo_empty(s_pio, s_sm))
    {
        tight_loop_contents();
    }

    // An empty FIFO still leaves up to one byte mid-shift in the OSR. At two PIO cycles per
    // nibble that is a handful of cycles, but "a handful" is exactly the margin the vendor's
    // DMA-done IRQ skips when it drops CS — so wait it out explicitly instead of racing it.
    busy_wait_us(2);
}
