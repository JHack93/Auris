// Spike: what the boot ROM does with a try-before-you-buy image in an A/B slot. See README.md.
//
// Every second it prints which image it is, which partition the boot ROM started it from, and the TBYB
// flags of this boot. Keys on the USB serial console:
//   b  buy this image (rom_explicit_buy) - only meaningful on a TBYB boot
//   u  reboot into the USB loader, mass-storage drive disabled (as spike 1)
//   r  plain reboot
//   s  read the first 16 bytes of the settings region (0xFF0000) with a raw flash command - always the truth
//   x  read the same bytes through an XIP pointer - what Auris does today; under a slot's address
//      translation this may read something else, or fault
//   a  print the four flash address-translation windows (QMI ATRANS0-3)
//   m  map the last window one to one again, so 'x' can reach 0xFF0000 from a slot
#include <stdio.h>
#include <string.h>

#include "hardware/flash.h"
#include "hardware/structs/qmi.h"
#include "hardware/xip_cache.h"
#include "hardware/watchdog.h"
#include "pico/bootrom.h"
#include "pico/stdlib.h"

#define BEHAVIOUR_NORMAL  0
#define BEHAVIOUR_HANG    1
#define BEHAVIOUR_WD_HANG 2

#define SETTINGS_OFFSET 0xFF0000u
#define DISABLE_MSD     0x01u

static void print_status(void)
{
    boot_info_t info;
    if (!rom_get_boot_info(&info))
    {
        printf("[%s] boot info unavailable\n", BRICK_TAG);
        return;
    }
    printf("[%s] partition=%d boot_type=%u tbyb_flags=0x%02x (buy_pending=%d) diag=0x%08lx reboot_p0=0x%08lx\n",
           BRICK_TAG, info.partition, info.boot_type, info.tbyb_and_update_info,
           (info.tbyb_and_update_info & BOOT_TBYB_AND_UPDATE_FLAG_BUY_PENDING) != 0,
           (unsigned long)info.boot_diagnostic, (unsigned long)info.reboot_params[0]);
}

static void print_bytes(const char *how, const uint8_t *bytes)
{
    printf("[%s] settings via %s:", BRICK_TAG, how);
    for (int i = 0; i < 16; i++)
        printf(" %02x", bytes[i]);
    printf("\n");
}

static void read_settings_raw(void)
{
    // 0x03 READ, 24-bit address, then 16 data bytes. flash_do_cmd leaves XIP and its address translation
    // out of it entirely, so this is the physical content at 0xFF0000.
    uint8_t tx[4 + 16] = {0x03, (uint8_t)(SETTINGS_OFFSET >> 16), (uint8_t)(SETTINGS_OFFSET >> 8),
                          (uint8_t)SETTINGS_OFFSET};
    uint8_t rx[sizeof tx];
    flash_do_cmd(tx, rx, sizeof tx);
    print_bytes("raw command", rx + 4);
}

static void read_settings_xip(void)
{
    uint8_t bytes[16];
    memcpy(bytes, (const void *)(XIP_BASE + SETTINGS_OFFSET), sizeof bytes);
    print_bytes("XIP pointer", bytes);
}

// The QMI's four 4 MB address-translation windows for flash (chip select 0): what the boot ROM left in them.
static void print_atrans(void)
{
    for (int i = 0; i < 4; i++)
    {
        uint32_t v = qmi_hw->atrans[i];
        printf("[%s] ATRANS%d = 0x%08lx (base 0x%06lx, size 0x%06lx)\n", BRICK_TAG, i, (unsigned long)v,
               (unsigned long)((v & QMI_ATRANS0_BASE_BITS) << 12),
               (unsigned long)(((v & QMI_ATRANS0_SIZE_BITS) >> QMI_ATRANS0_SIZE_LSB) << 12));
    }
}

// Option 2 for reading settings from a slot: map the last window (XIP 0x10C00000..0x10FFFFFF) one to one onto
// physical 0xC00000..0xFFFFFF again - its reset value - so an XIP pointer to 0xFF0000 reaches the settings region.
static void map_last_window(void)
{
    qmi_hw->atrans[3] = (0x400u << QMI_ATRANS0_SIZE_LSB) | 0xC00u;
    xip_cache_invalidate_all(); // the cache is virtually addressed (qmi.h)
    printf("[%s] ATRANS3 mapped one to one\n", BRICK_TAG);
}

static void buy(void)
{
    static uint8_t workarea[4096];
    int rc = rom_explicit_buy(workarea, sizeof workarea);
    printf("[%s] explicit_buy -> %d\n", BRICK_TAG, rc);
}

int main(void)
{
#if BRICK_BEHAVIOUR == BEHAVIOUR_WD_HANG
    // As Auris does early in boot: its own watchdog, which replaces whatever the boot ROM armed.
    watchdog_enable(2000, true);
#endif
#if BRICK_BEHAVIOUR != BEHAVIOUR_NORMAL
    for (;;)
        tight_loop_contents();
#endif

    stdio_init_all();
    for (;;)
    {
        print_status();
        absolute_time_t until = make_timeout_time_ms(1000);
        while (!time_reached(until))
        {
            int c = getchar_timeout_us(10000);
            switch (c)
            {
            case 'b': buy(); break;
            case 'u': printf("[%s] -> loader\n", BRICK_TAG); sleep_ms(100); rom_reset_usb_boot(0, DISABLE_MSD); break;
            case 'r': printf("[%s] -> reboot\n", BRICK_TAG); sleep_ms(100); watchdog_reboot(0, 0, 0); break;
            case 's': read_settings_raw(); break;
            case 'x': read_settings_xip(); break;
            case 'a': print_atrans(); break;
            case 'm': map_last_window(); break;
            default: break;
            }
        }
    }
}
