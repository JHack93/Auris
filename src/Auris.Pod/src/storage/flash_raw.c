#include "storage/flash_raw.h"

#include <string.h>

#include "hardware/flash.h"
#include "pico/bootrom.h"
#include "pico/flash.h"

#include "storage/flash_layout.h"

// A flash write freezes the whole device for its duration, and that is not a defect to engineer
// away - it is the shape of the hardware. The other core is parked by the lockout, so it renders
// nothing and advances no liveness counter; the writing core cannot service interrupt handlers
// that live in flash, which includes TinyUSB's. Three consequences, each already accounted for:
//
//   An ESTABLISHED link pauses but does not break - confirmed on hardware 2026-09-20 across a
//   2048-sector sweep, during which the link stayed up and even re-handshaked mid-sweep. An
//   endpoint nobody services is NAKed by the controller in hardware, so the host retries on the
//   next frame and nothing is lost.
//
//   ENUMERATION IS THE EXCEPTION, and it is fatal - also confirmed on hardware, the hard way.
//   Writing while Windows is still asking for descriptors makes the device fail to enumerate
//   outright ("Device Descriptor Request Failed"); it never appears at all. EP0 bring-up is a
//   tight multi-stage sequence with hub-driver deadlines and a limited retry budget, where an
//   interrupt endpoint only ever gets slower. NEVER write flash during enumeration. This costs
//   nothing today - a commit happens when a human closes a settings panel, minutes after
//   enumeration ended - but see pod_settings_commit() for the one future case that would.
//
//   The watchdog tolerates it, because of the granularity below: 54 ms measured per commit
//   against a 1500 ms window (watchdog.c), and zero reboots over the whole sweep. That only
//   holds while ONE sector is committed per lock acquisition. A multi-sector write must be a
//   sequence of these calls, letting both cores run in between, and must never be hoisted into a
//   single long critical section for the sake of speed.
//
//   The display freezes too. Invisible at ~45 ms. If a future blob write commits many sectors,
//   anything it wants to show has to be drawn BETWEEN calls, not during one.
//
// The lockout travels over the SIO FIFO, which docs/pod/03-multicore.md §3.3 reserves for exactly this kind of rare
// control-plane use. It does not collide with the cross-core rings: those ring doorbells
// (SIO_IRQ_BELL), a different NVIC line from the FIFO's (ipc/event_ring.c).
typedef struct
{
    uint32_t offset;
    const uint8_t *data;
    size_t len;
} flash_op_req_t;

// Staged in RAM because the source may not be readable while the erase runs, and because
// flash_range_program wants whole pages. Padding with 0xFF leaves the tail erased rather than
// writing zeros into it, so a later format that grows the record does not find programmed bits
// where it expects blank ones.
static uint8_t s_page_buffer[FLASH_SECTOR_SIZE] __attribute__((aligned(4)));

// These and everything they call must be RAM-resident: they run with flash unreadable. The SDK's
// flash_range_* are already placed in RAM; these wrappers are what would otherwise have been left
// in XIP and faulted on their first instruction.
static void __not_in_flash_func(erase_locked)(void *param)
{
    const flash_op_req_t *req = (const flash_op_req_t *)param;
    flash_range_erase(req->offset, FLASH_SECTOR_SIZE);
}

static void __not_in_flash_func(program_locked)(void *param)
{
    const flash_op_req_t *req = (const flash_op_req_t *)param;
    flash_range_program(req->offset, req->data, req->len);
}

// One SDK default worth knowing about: PICO_FLASH_ASSERT_ON_UNSAFE is 1, so in a DEBUG build
// flash_safe_execute asserts rather than returning an error when it cannot guarantee safety -
// deliberately, to catch the bug early. This project builds Release (-DNDEBUG), where asserts
// compile out and the error return documented in flash_raw.h is what actually happens. The
// header's contract is therefore true for how we build, and a Debug build would stop hard
// instead. That is the better behaviour of the two; it is only worth knowing that it differs.
//
// How long to wait for the other core to reach a safe state. Core 1's loop turns over every 10 ms
// and takes the lockout IRQ regardless of where in that loop it is, so this is patience against
// scheduling rather than a real expectation - generous on purpose, since the failure mode is a
// refused write rather than a hung one.
#define FLASH_LOCKOUT_TIMEOUT_MS 250


bool pod_flash_raw_core1_init(void)
{
    return flash_safe_execute_core_init();
}

// True when [offset, offset+len) lies entirely inside the writable regions.
static bool range_is_writable(uint32_t flash_offset, size_t len)
{
    return flash_offset >= POD_FLASH_WRITABLE_FIRST &&
           flash_offset + len <= POD_FLASH_WRITABLE_END &&
           flash_offset + len > flash_offset; // no wrap
}

bool pod_flash_raw_erase_sector(uint32_t flash_offset)
{
    if (flash_offset % FLASH_SECTOR_SIZE != 0)
    {
        return false;
    }
    if (!range_is_writable(flash_offset, FLASH_SECTOR_SIZE))
    {
        return false;
    }

    flash_op_req_t req = {.offset = flash_offset};
    return flash_safe_execute(erase_locked, &req, FLASH_LOCKOUT_TIMEOUT_MS) == PICO_OK;
}

bool pod_flash_raw_program(uint32_t flash_offset, const void *data, size_t len)
{
    if (len == 0 || len > FLASH_SECTOR_SIZE)
    {
        return false;
    }
    if (flash_offset % FLASH_PAGE_SIZE != 0)
    {
        return false;
    }

    // Round up to a whole page: flash_range_program rejects anything else. Padding with 0xFF
    // leaves the tail of the page ERASED rather than programmed to zeros - which matters, because
    // a journal decides a slot is free by finding it still 0xFF.
    const size_t padded = ((len + FLASH_PAGE_SIZE - 1) / FLASH_PAGE_SIZE) * FLASH_PAGE_SIZE;

    // A write that crossed a sector boundary could not be reclaimed without destroying half of
    // itself, since erase granularity is the sector. Refused here rather than trusted to callers.
    if ((flash_offset % FLASH_SECTOR_SIZE) + padded > FLASH_SECTOR_SIZE)
    {
        return false;
    }
    if (!range_is_writable(flash_offset, padded))
    {
        return false;
    }

    memset(s_page_buffer, 0xFF, padded);
    memcpy(s_page_buffer, data, len);

    flash_op_req_t req = {
        .offset = flash_offset,
        .data = s_page_buffer,
        .len = padded,
    };

    return flash_safe_execute(program_locked, &req, FLASH_LOCKOUT_TIMEOUT_MS) == PICO_OK;
}

// The SDK's rom_explicit_buy takes the cross-core lockout itself (flash_safe_execute) and the ROM
// hands XIP back on its own, so it is called plainly - and must NEVER be called from inside
// another flash_safe_execute: the nested lockout waits, with no timeout, for a Core 1 that is
// already parked with its interrupts off. That nesting wedged the Pod on most confirms during
// bring-up (2026-10-03). The sector buffer is the ROM's 4 KB work area: word-aligned, the size it
// asks for, and never in use at the same time.
bool pod_flash_raw_buy_image(void)
{
    return rom_explicit_buy(s_page_buffer, sizeof(s_page_buffer)) == BOOTROM_OK;
}
