#include "storage/xip_map.h"

#include "hardware/structs/qmi.h"
#include "hardware/xip_cache.h"

#include "storage/flash_layout.h"

// Window 2 covers XIP 0x10800000-0x10BFFFFF (the blob region), window 3 0x10C00000-0x10FFFFFF
// (the end of the blob region and the settings region). Their reset values map each onto the
// physical 4 MB it sits over. Window 1 (0x400000-0x7FFFFF) holds slot B's upper half and the
// slack; nothing outside the running image reads it, so it stays as the boot ROM left it.
_Static_assert(POD_FLASH_BLOB_OFFSET == 0x800000u && POD_FLASH_SETTINGS_OFFSET >= 0xC00000u,
               "xip_map.c assumes the blob region starts window 2 and settings sit in window 3");

void pod_xip_map_init(void)
{
    qmi_hw->atrans[2] = QMI_ATRANS2_RESET;
    qmi_hw->atrans[3] = QMI_ATRANS3_RESET;

    // The XIP cache is virtually addressed: a line filled through the old mapping would survive
    // the change. Nothing has read these windows yet, but the boot ROM has run before us.
    xip_cache_invalidate_all();
}
