// Board header for the WaveShare RP2350 Touch AMOLED 1.43".
//
// This board is NOT a Pico 2. It shares the MCU and little else, and the one difference that
// matters here is the QSPI flash part: the schematic in "WaveShare RP2350 Touch AMOLED
// datasheet.pdf" shows a W25Q128JVSI - 128 Mbit, 16 MB - where a Pico 2 carries 4 MB. The
// device's own silkscreen and the vendor's published specification agree.
//
// Until 2026-09-20 both this project and WaveShare's own demo declared PICO_BOARD=pico2, whose
// SDK header hardcodes 4 MB. Nothing in the vendor demos comes within two orders of magnitude of
// that bound, so the wrong constant never surfaced, and we inherited the line verbatim.
//
// It surfaces the moment anything persists. A reserved region derived from PICO_FLASH_SIZE_BYTES
// would sit at the 4 MB mark - real, addressable flash, so nothing would appear broken - and
// would MOVE if the constant were later corrected. Every deployed Pod's settings would then read
// as absent and silently fall back to defaults: a factory reset delivered by a firmware update,
// with no crash to point at it. Hence this header, and hence storage/flash_layout.h pinning the
// regions to absolute addresses rather than deriving them from anything the SDK may revise.
//
// PICO_FLASH_SIZE_BYTES is #ifndef-guarded in pico2.h, so defining it first and then including
// the stock header is the whole mechanism - no SDK fork, no patch.
#ifndef _BOARDS_WAVESHARE_RP2350_TOUCH_AMOLED_143_H
#define _BOARDS_WAVESHARE_RP2350_TOUCH_AMOLED_143_H

// pico_cmake_set_default PICO_FLASH_SIZE_BYTES = (16 * 1024 * 1024)
#define PICO_FLASH_SIZE_BYTES (16 * 1024 * 1024)

// System clock, chosen by the build (POD_SYS_CLK_MHZ, CMakeLists.txt): 150 MHz, the RP2350's rated
// speed and the SDK default, or 220 MHz in Debug and Dev-Release builds only (user, 2026-09-28 —
// render benchmark item 2; 200 was measured first and stays defined; a normal release always runs
// at 150). 1.15 V for both: the regulator steps in 0.05 V, and nothing observed asks for 1.20. Everything the SDK derives from the
// clock at boot is set here, before its own #ifndef-guarded defaults, the same mechanism as the
// flash size above.
//
// 200 MHz:
//   PLL      12 MHz x 100 = 1200 MHz VCO / 6 / 1 — the SDK's own RP2040 setting for 200 MHz,
//            inside the PLL's 750-1600 MHz range and a lower VCO than the 150 MHz default's 1500.
//   voltage  1.15 V, up from the 1.10 V default: the SDK's own choice for 200 MHz on the RP2040,
//            applied by runtime_init_clocks before the PLL is switched over. Cheap margin, far
//            below the 1.30 V the part allows without unlocking.
//   flash    unchanged: the RP2350's boot ROM sets the flash interface and the SDK embeds no
//            stage-2 setup to override it, so the flash runs at clk_sys / the ROM's divider.
//            Read on hardware (Info page): the divider is 3, so 73.3 MHz at 220 and 50 MHz at 150,
//            well inside the W25Q128JV's 133 MHz.
//   display  the PIO bus divider rounds up to a whole number (display/qspi_pio.c): 50 MHz.
#if defined(POD_SYS_CLK_MHZ) && POD_SYS_CLK_MHZ == 200
#define SYS_CLK_HZ (200u * 1000u * 1000u)
#define PLL_SYS_VCO_FREQ_HZ (1200u * 1000u * 1000u)
#define PLL_SYS_POSTDIV1 6
#define PLL_SYS_POSTDIV2 1
#define SYS_CLK_VREG_VOLTAGE_AUTO_ADJUST 1
#define SYS_CLK_VREG_VOLTAGE_MIN VREG_VOLTAGE_1_15
// 220 MHz — the dev default: 12 MHz x 110 = 1320 MHz VCO / 6 / 1, the same 1.15 V as 200, display
// bus 55 MHz (divider 2).
#elif defined(POD_SYS_CLK_MHZ) && POD_SYS_CLK_MHZ == 220
#define SYS_CLK_HZ (220u * 1000u * 1000u)
#define PLL_SYS_VCO_FREQ_HZ (1320u * 1000u * 1000u)
#define PLL_SYS_POSTDIV1 6
#define PLL_SYS_POSTDIV2 1
#define SYS_CLK_VREG_VOLTAGE_AUTO_ADJUST 1
#define SYS_CLK_VREG_VOLTAGE_MIN VREG_VOLTAGE_1_15
#elif defined(POD_SYS_CLK_MHZ) && POD_SYS_CLK_MHZ != 150
#error "POD_SYS_CLK_MHZ: only 150, 200 and 220 have settings here"
#endif

#include "boards/pico2.h"

#endif
