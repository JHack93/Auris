#include "chip_info.h"

#ifdef POD_DEV_TOOLS

#include "display/qspi_pio.h"
#include "hardware/clocks.h"
#include "hardware/structs/powman.h"
#include "hardware/structs/qmi.h"
#include "hardware/structs/watchdog.h"
#include "hardware/watchdog.h"
#include "hardware/vreg.h"
#include "pico/time.h"
#include "watchdog.h"

static chip_reset_t s_last_reset = CHIP_RESET_OTHER;
static chip_hang_t s_hang = CHIP_HANG_NONE;

// A stage other than IDLE is Core 0 stuck inside that step: Core 1's flag then only says how far it
// had got, so the stage wins. In IDLE, Core 0 was passing its pet, so a set flag is Core 1. An IRQ
// storm reads as whichever step it interrupted; the step is where to start, not a verdict.
static chip_hang_t read_hang(void)
{
    const uint32_t stage = watchdog_hw->scratch[POD_WD_SCRATCH_STAGE];
    if (stage != POD_WD_STAGE_IDLE && stage < POD_WD_STAGE_COUNT)
    {
        return (chip_hang_t)(CHIP_HANG_CORE0 + stage - POD_WD_STAGE_USB);
    }
    return watchdog_hw->scratch[POD_WD_SCRATCH_CORE1_BEHIND] != 0u ? CHIP_HANG_CORE1 : CHIP_HANG_CORE0_IDLE;
}

// The reset flags survive until the next reset, so this is the cause of the one that started the
// current run. Checked most specific first: a watchdog reboot also sets the flag of the path it took.
//
// Must run before watchdog.c starts the watchdog: watchdog_enable writes the very marker the check
// below looks for, so read afterwards it would call every run a watchdog reset (seen on hardware,
// 2026-09-28). Hence chip_info_capture_reset at the top of main().
static chip_reset_t read_last_reset(void)
{
    const uint32_t chip = powman_hw->chip_reset;
    const uint32_t wd = watchdog_hw->reason;

    const uint32_t any_watchdog = POWMAN_CHIP_RESET_HAD_WATCHDOG_RESET_PSM_BITS |
                                  POWMAN_CHIP_RESET_HAD_WATCHDOG_RESET_SWCORE_BITS |
                                  POWMAN_CHIP_RESET_HAD_WATCHDOG_RESET_POWMAN_BITS |
                                  POWMAN_CHIP_RESET_HAD_WATCHDOG_RESET_POWMAN_ASYNC_BITS;
    if ((chip & any_watchdog) != 0u || wd != 0u)
    {
        // Only OUR watchdog running out is a core that stopped beating (docs/pod/03-multicore.md §3.4). The boot ROM also
        // restarts the chip through the watchdog — after a .uf2 is copied, for one, a timeout it arms
        // on purpose (seen on hardware 2026-09-28: flashing read as a watchdog reset). watchdog.c
        // starts ours with watchdog_enable, which leaves a marker in a scratch register that the
        // ROM's restarts do not, and the SDK's check reads exactly that.
        return watchdog_enable_caused_reboot() ? CHIP_RESET_WATCHDOG : CHIP_RESET_SOFTWARE;
    }
    if ((chip & POWMAN_CHIP_RESET_HAD_GLITCH_DETECT_BITS) != 0u)
    {
        return CHIP_RESET_GLITCH;
    }
    if ((chip & (POWMAN_CHIP_RESET_HAD_RESCUE_BITS | POWMAN_CHIP_RESET_HAD_DP_RESET_REQ_BITS)) != 0u)
    {
        return CHIP_RESET_DEBUG;
    }
    if ((chip & POWMAN_CHIP_RESET_HAD_HZD_SYS_RESET_REQ_BITS) != 0u)
    {
        return CHIP_RESET_SOFTWARE;
    }
    if ((chip & POWMAN_CHIP_RESET_HAD_RUN_LOW_BITS) != 0u)
    {
        return CHIP_RESET_PIN;
    }
    if ((chip & POWMAN_CHIP_RESET_HAD_BOR_BITS) != 0u)
    {
        return CHIP_RESET_BROWN_OUT;
    }
    if ((chip & POWMAN_CHIP_RESET_HAD_POR_BITS) != 0u)
    {
        return CHIP_RESET_POWER_ON;
    }
    return CHIP_RESET_OTHER;
}

void chip_info_capture_reset(void)
{
    s_last_reset = read_last_reset();
    if (s_last_reset == CHIP_RESET_WATCHDOG)
    {
        s_hang = read_hang();
    }
    // Neither register is cleared by a reset other than power-on: start this run's breadcrumb clean.
    watchdog_hw->scratch[POD_WD_SCRATCH_STAGE] = POD_WD_STAGE_IDLE;
    watchdog_hw->scratch[POD_WD_SCRATCH_CORE1_BEHIND] = 0u;
}

// Core 1's stack bounds, as the linker placed them (the SDK's own symbols, so they follow
// PICO_CORE1_STACK_SIZE without a second copy of it). The stack grows down from the top.
extern uint32_t __StackOneBottom;
extern uint32_t __StackOneTop;

#define STACK_PAINT 0xA5A5A5A5u

void chip_info_paint_core1_stack(void)
{
    for (volatile uint32_t *p = &__StackOneBottom; p < &__StackOneTop; p++)
    {
        *p = STACK_PAINT;
    }
}

// Scans up from the bottom for the first word Core 1 has written. A frame that reserved space it
// never wrote would be missed, so this can understate by a few words, never overstate.
static uint32_t core1_stack_peak(void)
{
    const volatile uint32_t *p = &__StackOneBottom;
    while (p < &__StackOneTop && *p == STACK_PAINT)
    {
        p++;
    }
    return (uint32_t)((uintptr_t)&__StackOneTop - (uintptr_t)p);
}

void chip_info_read(chip_info_t *out)
{
    out->cpu_hz_configured = clock_get_hz(clk_sys);
    // Each count takes a fraction of a millisecond: the counter gates the clock against the crystal.
    out->cpu_khz_measured = frequency_count_khz(CLOCKS_FC0_SRC_VALUE_CLK_SYS);
    out->usb_khz_measured = frequency_count_khz(CLOCKS_FC0_SRC_VALUE_CLK_USB);

    // A divider of 0 in this field means 256.
    uint32_t flash_div = (qmi_hw->m[0].timing & QMI_M0_TIMING_CLKDIV_BITS) >> QMI_M0_TIMING_CLKDIV_LSB;
    if (flash_div == 0u)
    {
        flash_div = 256u;
    }
    out->flash_hz = out->cpu_hz_configured / flash_div;
    out->display_bus_hz = auris_qspi_bus_hz();

    // 0.55 V at step 0, 0.05 V a step up to 1.30 V; the steps above that are unlocked-only and not
    // linear, so they read as 0 (shown as unknown) rather than as a wrong figure.
    const uint32_t step = (uint32_t)vreg_get_voltage();
    out->core_mv = step <= (uint32_t)VREG_VOLTAGE_1_30 ? (uint16_t)(550u + 50u * step) : 0u;

    out->uptime_us = time_us_64();
    out->last_reset = s_last_reset;
    out->hang = s_hang;
    out->core1_stack_peak = core1_stack_peak();
    out->core1_stack_size = (uint32_t)((uintptr_t)&__StackOneTop - (uintptr_t)&__StackOneBottom);
}

#endif
