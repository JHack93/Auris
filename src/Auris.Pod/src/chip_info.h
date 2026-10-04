// Live readings from the chip itself, for the Info page's diagnostics. Dev builds only (POD_DEV_TOOLS).
//
// Read on demand, and only while the Info page is open (a once-a-second refresh there): nothing here
// runs otherwise. Every value comes from a register or a hardware counter at the moment of the call —
// no history and no averaging; the chip's temperature, which does keep history, is temp_monitor.h.
//
// chip_info_read is Core 1. The frequency counter is used by nothing else, and the other registers
// are only read.
#pragma once

#ifdef POD_DEV_TOOLS

#include <stdint.h>

typedef enum
{
    CHIP_RESET_POWER_ON = 0,
    CHIP_RESET_BROWN_OUT,
    CHIP_RESET_WATCHDOG, // our watchdog timed out: a core stopped beating (docs/pod/03-multicore.md §3.4)
    CHIP_RESET_SOFTWARE, // a requested restart: the boot ROM after flashing, a forced watchdog, a system reset request
    CHIP_RESET_PIN,      // the RUN pin
    CHIP_RESET_DEBUG,    // debugger or rescue
    CHIP_RESET_GLITCH,   // the glitch detector
    CHIP_RESET_OTHER,
} chip_reset_t;

typedef struct
{
    uint32_t cpu_khz_measured;   // clk_sys, counted against the crystal
    uint32_t cpu_hz_configured;  // what the SDK set it to
    uint32_t usb_khz_measured;   // clk_usb, counted (48 MHz expected)
    uint32_t flash_hz;           // clk_sys / the divider the boot ROM left in the flash controller
    uint32_t display_bus_hz;     // the panel's QSPI nibble rate, from the PIO divider in use
    uint16_t core_mv;            // the regulator's setting; the chip cannot measure its own voltage
    uint64_t uptime_us;
    chip_reset_t last_reset;
    uint32_t core1_stack_peak;   // deepest Core 1 has ever reached into its stack, bytes
    uint32_t core1_stack_size;   // the stack's size, bytes (PICO_CORE1_STACK_SIZE, from the linker)
} chip_info_t;

// Core 0, first thing in main(), before the watchdog is started: records why this run began.
// Written once, before Core 1 is launched, and only read afterwards.
void chip_info_capture_reset(void);

// Core 0, before Core 1 is launched: fills Core 1's whole stack with a known word, so the peak can
// later be read as the lowest address that no longer holds it. Must run while nothing uses that
// stack — the launch itself is the first thing to write to it.
void chip_info_paint_core1_stack(void);

void chip_info_read(chip_info_t *out);

#endif
