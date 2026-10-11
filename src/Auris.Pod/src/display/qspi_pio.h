// PIO+DMA transmit path for the CO5300 panel's QSPI bus (docs/pod/04-display-rendering.md §4.1).
//
// Moves bytes and nothing else — it knows no panel registers, no geometry, no colours. co5300.c
// sits on top and owns all of that.
//
// One owner at a time (docs/pod/03-multicore.md §3.2): Core 1 during panel bring-up, then Core 0's
// panel delivery (display/panel_delivery.h) for good. The claim calls in auris_qspi_init are
// multicore-safe, but the state machine, the DMA channel and the busy flag have exactly one user by
// design, and a second caller would corrupt a transfer in flight rather than merely race for it.
#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

// Claims one PIO state machine and one DMA channel, and drives the clock and the four data pins.
// `baudrate` is the target nibble rate; the divider is derived from clk_sys.
void auris_qspi_init(uint32_t sclk_pin, uint32_t d0_pin, uint32_t baudrate);

// The nibble rate actually in use: clk_sys over the whole divider auris_qspi_init chose. 0 before it.
uint32_t auris_qspi_bus_hz(void);

// Single-lane (D0 only, D1-D3 held low) write, used for every command and parameter byte. Each
// source byte expands to four FIFO bytes, so this is deliberately reserved for the short control
// writes and never used for pixels. Returns once every byte has been accepted by the FIFO; the
// caller still owes auris_qspi_wait() before dropping CS.
void auris_qspi_write_cmd_blocking(const uint8_t *buf, size_t len);

// Four-lane DMA write of `len` bytes, kicked and returned from immediately: the transfer runs
// against the PIO's DREQ with the CPU free. This is the pixel path, and the reason the render
// loop can rasterize the next band while the previous one is still on the wire.
//
// `buf` must stay valid and untouched until auris_qspi_wait() returns. The vendor's own
// equivalent hands the DMA a stack-local buffer and returns — a use-after-scope this API is
// shaped to make impossible rather than to reproduce.
void auris_qspi_fill_begin(const uint8_t *buf, size_t len);

// Four-lane DMA write of `len` zero bytes, with no source buffer at all: the DMA reads one fixed
// byte with its read pointer parked. Black is 0x0000 in RGB565, so every byte of a black region
// is 0x00 regardless of the panel's byte order — which makes a full-screen clear cost 434 KB of
// bus time and zero bytes of SRAM, instead of needing a buffer as large as the region.
void auris_qspi_zero_begin(size_t len);

// True while a DMA transfer started above is still running or still draining out of the PIO.
bool auris_qspi_busy(void);

// True while the DMA itself is still running; the PIO may still be draining its last bytes after.
bool auris_qspi_dma_busy(void);

// Raises an interrupt on the CALLING core when a DMA transfer completes, which wakes that core's
// __wfe(). For the panel delivery on Core 0; NVIC enables are per core.
void auris_qspi_irq_arm(void);

// Blocks until the last transfer has left the pins for real: DMA complete, TX FIFO drained, and
// the state machine's final nibbles shifted out. CS must not be raised before this returns —
// the vendor raises it from the DMA-done IRQ, which fires while the FIFO still holds bytes.
void auris_qspi_wait(void);
