#include "pod_image.h"

#include "pico/bootrom.h"

#include "storage/flash_raw.h"
#include "storage/xip_map.h"

static bool s_done;

void pod_image_confirm_if_trial(void)
{
    if (s_done)
    {
        return;
    }
    s_done = true;

    boot_info_t info;
    if (!rom_get_boot_info(&info))
    {
        return;
    }
    // Set only on a flash-update boot of a TBYB image that has not been bought: every other boot
    // (a normal one, or a manual install the ROM did not mark) has nothing to confirm.
    if ((info.tbyb_and_update_info & BOOT_TBYB_AND_UPDATE_FLAG_BUY_PENDING) == 0u)
    {
        return;
    }

    (void)pod_flash_raw_buy_image();

    // The ROM's flash routines own the QMI while they run, address translation included; the
    // windows the settings region is read through are put back regardless (storage/xip_map.h).
    pod_xip_map_init();
}
