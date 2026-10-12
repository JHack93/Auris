#include "pod_power.h"

#include "hardware/clocks.h"
#include "hardware/sync.h"
#include "hardware/vreg.h"
#include "pico/time.h"

// 48 MHz from the USB PLL, which has to keep running for the USB block anyway, so the system PLL can
// stop altogether. Going lower (clk_sys from the 12 MHz crystal) is untried: the USB controller's
// register side runs on clk_sys, and nothing here could measure what it would save
// (docs/pod/02-usb-transport.md §2.10).
//
// The voltage follows the clock: down after it, up before it. 1.10 V is the chip's own default,
// rated for 150 MHz, so it is safe at 48; a lower one would save more but is untested on this board.
static volatile bool s_core1_dark;
static bool s_low;

void pod_power_set_core1_dark(bool dark)
{
    s_core1_dark = dark;
    __sev(); // Core 0 acts on it from its loop
}

void pod_power_service(const pod_state_t *state)
{
    if (s_low || !s_core1_dark || !state->bus_suspended)
    {
        return;
    }
    // clk_sys and clk_peri onto the USB PLL, system PLL off. clk_ref (the crystal) keeps the timer
    // and the watchdog ticking at their usual rate, and clk_usb is untouched.
    set_sys_clock_48mhz();
    vreg_set_voltage(VREG_VOLTAGE_DEFAULT);
    s_low = true;
}

void pod_power_full_speed(void)
{
    if (!s_low)
    {
        return;
    }
#ifdef SYS_CLK_VREG_VOLTAGE_MIN
    // The order runtime_init_clocks uses at boot: the voltage first, settled, then the clock.
    vreg_set_voltage(SYS_CLK_VREG_VOLTAGE_MIN);
    busy_wait_us(SYS_CLK_VREG_VOLTAGE_AUTO_ADJUST_DELAY_US);
#endif
    set_sys_clock_pll(PLL_SYS_VCO_FREQ_HZ, PLL_SYS_POSTDIV1, PLL_SYS_POSTDIV2);
    // set_sys_clock_pll leaves clk_peri on the USB PLL; boot puts it on clk_sys, and the I2C baud
    // rate set at boot was derived from that.
    clock_configure_undivided(clk_peri, 0, CLOCKS_CLK_PERI_CTRL_AUXSRC_VALUE_CLK_SYS, SYS_CLK_HZ);
    s_low = false;
}
