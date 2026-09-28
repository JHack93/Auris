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

static chip_reset_t s_last_reset = CHIP_RESET_OTHER;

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
        // Only OUR watchdog running out is a core that stopped beating (§3.4). The boot ROM also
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
}

#endif
