// Custom TinyUSB class driver: ONE vendor-class interface owning FOUR endpoints.
//
// This is firmware running on the RP2350. It is NOT a Windows driver: no INF, no signing, no
// install step. Windows still binds its own in-box winusb.sys. "Class driver" is TinyUSB's term
// for an endpoint handler inside the device stack (docs/pod/02-usb-transport.md §2.4).
//
// Why a custom one is needed: TinyUSB's stock vendor class keeps exactly ONE tx stream and ONE rx
// stream per instance. Given four endpoints on a single interface, vendord_open() opens all four
// at hardware level, but each additional IN endpoint overwrites the previous one's stream, so
// only the last IN/OUT pair stays reachable through the tud_vendor_n_* API — the other pair is
// open and unusable. Hence CFG_TUD_VENDOR = 0 and this file.
//
// Reference implementation this is adapted from: single-interface-dual-channel/src/auris_link.c
// in JHack93/rp2350-winusb-composite (hardware-confirmed 2026-09-18). That one loops packets
// back; this one carries Auris' Control and Data channels.

#include <string.h>

#include "pico/time.h"
#include "tusb.h"
#include "device/usbd_pvt.h"
#ifdef POD_DEV_TOOLS
#include "ipc/diag_mailbox.h"
#endif

#include "auris_link.h"
#include "usb_descriptors.h"

//--------------------------------------------------------------------+
// State
//--------------------------------------------------------------------+

// Control channel. TX is queued rather than sent straight to the endpoint: only one transfer can
// be in flight at a time, but the protocol legitimately produces bursts (a ChangeStart, several
// volume deltas and a ChangeEnd can all be drained from the intent ring in one pass).
#define TX_QUEUE_DEPTH 16

typedef struct
{
    uint8_t data[EP_SIZE];
    uint16_t len;
} tx_slot_t;

CFG_TUSB_MEM_SECTION CFG_TUSB_MEM_ALIGN static tx_slot_t s_tx_queue[TX_QUEUE_DEPTH];
static uint8_t s_tx_head; // slot currently in flight, or the next to send
static uint8_t s_tx_count;
static bool s_tx_busy;
#ifdef POD_DEV_TOOLS
static uint32_t s_tx_dropped;         // since boot
static uint32_t s_tx_dropped_session; // since the current session's Handshake
#endif
static uint32_t s_tx_inflight_since_ms;

CFG_TUSB_MEM_SECTION CFG_TUSB_MEM_ALIGN static uint8_t s_control_rx[EP_SIZE];

// Data channel (Bulk, docs/pod/02-usb-transport.md §2.3). Moved one packet at a time each way:
// bulk_transfer.c above owns the transfers and their timeouts, and a per-packet handoff is what lets
// its idle clocks restart on every packet. The OUT endpoint is always armed, so a host write never
// stalls against it.
CFG_TUSB_MEM_SECTION CFG_TUSB_MEM_ALIGN static uint8_t s_data_rx[EP_SIZE];
CFG_TUSB_MEM_SECTION CFG_TUSB_MEM_ALIGN static uint8_t s_data_tx[EP_SIZE];
static bool s_data_tx_busy;

static uint8_t s_rhport;

static auris_link_rx_fn s_rx_handler;
static void *s_rx_ctx;
static auris_link_rx_fn s_data_rx_handler;
static auris_link_tx_done_fn s_data_tx_done;
static void *s_data_ctx;

//--------------------------------------------------------------------+
// TX queue
//--------------------------------------------------------------------+

static void tx_kick(void)
{
    if (s_tx_busy || s_tx_count == 0 || !tud_ready())
    {
        return;
    }

    tx_slot_t *slot = &s_tx_queue[s_tx_head];
    if (usbd_edpt_xfer(s_rhport, EPNUM_CONTROL_IN, slot->data, slot->len))
    {
        s_tx_busy = true;
        s_tx_inflight_since_ms = to_ms_since_boot(get_absolute_time());
    }
}

void auris_link_set_rx_handler(auris_link_rx_fn handler, void *ctx)
{
    s_rx_handler = handler;
    s_rx_ctx = ctx;
}

void auris_link_set_data_handlers(auris_link_rx_fn rx, auris_link_tx_done_fn tx_done, void *ctx)
{
    s_data_rx_handler = rx;
    s_data_tx_done = tx_done;
    s_data_ctx = ctx;
}

bool auris_link_data_send(const void *packet, uint16_t len)
{
    if (len == 0 || len > EP_SIZE || s_data_tx_busy || !tud_ready())
    {
        return false;
    }
    memcpy(s_data_tx, packet, len);
    if (!usbd_edpt_xfer(s_rhport, EPNUM_DATA_IN, s_data_tx, len))
    {
        return false;
    }
    s_data_tx_busy = true;
    return true;
}

bool auris_link_data_tx_busy(void)
{
    return s_data_tx_busy;
}

bool auris_link_send(const void *frame, uint16_t len)
{
    if (len == 0 || len > EP_SIZE || !tud_ready())
    {
        return false;
    }

    // Drop the NEWEST frame when the queue is full, not the oldest: everything already queued has
    // been accepted and may be a bracket boundary other frames depend on. A dropped ChangeEnd is
    // recovered by Service's change-timeout (docs/service/16-pod-protocol.md §16.3); a dropped
    // ChangeStart would leave later deltas unbracketed, which is worse. Intents do not reach this:
    // control_link_poll takes one from its ring only while a slot is free (docs/pod/03-multicore.md §3.5).
    if (s_tx_count >= TX_QUEUE_DEPTH)
    {
#ifdef POD_DEV_TOOLS
        if (pod_diag_recording())
        {
            s_tx_dropped++;
            s_tx_dropped_session++;
        }
#endif
        return false;
    }

    uint8_t tail = (uint8_t)((s_tx_head + s_tx_count) % TX_QUEUE_DEPTH);
    memcpy(s_tx_queue[tail].data, frame, len);
    s_tx_queue[tail].len = len;
    s_tx_count++;

    tx_kick();
    return true;
}

void auris_link_flush_tx(void)
{
    // Keep only the slot currently in flight: its buffer is still referenced by the hardware.
    s_tx_count = s_tx_busy ? 1 : 0;

    // Restart the stall clock. A flush means a new session, and the transfer kept above belongs
    // to the previous one — it may have been stalled for however long the old host was gone.
    // Charging that age to the new session makes the very first check declare the new host dead
    // and flush the Handshake reply that was just queued behind it, which is precisely the
    // failure the flush-on-HandshakeRequest rule exists to prevent (docs/pod/02-usb-transport.md §2.4). Observed on hardware
    // 2026-09-19: the second bench run received a stale ChangeStart and never a Handshake.
    s_tx_inflight_since_ms = to_ms_since_boot(get_absolute_time());
}

void auris_link_restart_stall_clock(void)
{
    s_tx_inflight_since_ms = to_ms_since_boot(get_absolute_time());
}

uint32_t auris_link_tx_stall_ms(void)
{
    if (!s_tx_busy)
    {
        return 0;
    }
    return to_ms_since_boot(get_absolute_time()) - s_tx_inflight_since_ms;
}

uint8_t auris_link_tx_pending(void)
{
    return s_tx_count;
}

uint8_t auris_link_tx_free(void)
{
    return (uint8_t)(TX_QUEUE_DEPTH - s_tx_count);
}

#ifdef POD_DEV_TOOLS
uint32_t auris_link_tx_dropped(void)
{
    return s_tx_dropped;
}

uint32_t auris_link_tx_dropped_session(void)
{
    return s_tx_dropped_session;
}

void auris_link_tx_dropped_begin_session(void)
{
    s_tx_dropped_session = 0;
}

void auris_link_tx_dropped_reset(void)
{
    s_tx_dropped = 0;
    s_tx_dropped_session = 0;
}
#endif

//--------------------------------------------------------------------+
// Class driver callbacks
//--------------------------------------------------------------------+

static void link_reset_transport(void)
{
    s_tx_head = 0;
    s_tx_count = 0;
    s_tx_busy = false;
    s_tx_inflight_since_ms = 0;
    s_data_tx_busy = false;
}

static void auris_init(void)
{
    link_reset_transport();
#ifdef POD_DEV_TOOLS
    s_tx_dropped = 0;
    s_tx_dropped_session = 0;
#endif
}

static bool auris_deinit(void)
{
    return true;
}

static void auris_reset(uint8_t rhport)
{
    (void)rhport;
    // Queued frames describe a link that no longer exists. Service re-initiates with
    // HandshakeRequest on the next enumeration (docs/service/16-pod-protocol.md §16.2), so anything
    // still pending here would only arrive as stale traffic against a fresh session.
    link_reset_transport();
}

// Opens every endpoint the interface declares rather than a fixed pair — that generality is the
// whole reason this driver exists. Returns the number of descriptor bytes consumed.
static uint16_t auris_open(uint8_t rhport, tusb_desc_interface_t const *desc_itf, uint16_t max_len)
{
    TU_VERIFY(TUSB_CLASS_VENDOR_SPECIFIC == desc_itf->bInterfaceClass, 0);

    uint8_t const *p_desc = tu_desc_next(desc_itf);
    uint8_t const *desc_end = (uint8_t const *)desc_itf + max_len;

    s_rhport = rhport;

    uint8_t opened = 0;
    while (opened < desc_itf->bNumEndpoints && p_desc < desc_end)
    {
        if (TUSB_DESC_ENDPOINT == tu_desc_type(p_desc))
        {
            tusb_desc_endpoint_t const *desc_ep = (tusb_desc_endpoint_t const *)p_desc;
            TU_ASSERT(usbd_edpt_open(rhport, desc_ep), 0);
            opened++;
        }
        p_desc = tu_desc_next(p_desc);
    }

    TU_ASSERT(opened == 4, 0);

    // Arm both OUT endpoints so the host can send on either channel immediately — Service sends
    // HandshakeRequest the instant it obtains a transport, with no prompting from Pod.
    TU_ASSERT(usbd_edpt_xfer(rhport, EPNUM_CONTROL_OUT, s_control_rx, EP_SIZE), 0);
    TU_ASSERT(usbd_edpt_xfer(rhport, EPNUM_DATA_OUT, s_data_rx, EP_SIZE), 0);

    return (uint16_t)((uintptr_t)p_desc - (uintptr_t)desc_itf);
}

// Vendor control requests (including Windows' MS OS 2.0 fetch) never reach here: usbd.c routes
// every TUSB_REQ_TYPE_VENDOR request to the weak tud_vendor_control_xfer_cb at device level,
// before any class driver is consulted, and usb_descriptors.c overrides that. Anything arriving
// here is an interface-targeted class request, which this device does not define.
static bool auris_control_xfer_cb(uint8_t rhport, uint8_t stage, tusb_control_request_t const *request)
{
    (void)rhport;
    (void)stage;
    (void)request;
    return false; // stall
}

static bool auris_xfer_cb(uint8_t rhport, uint8_t ep_addr, xfer_result_t result, uint32_t xferred_bytes)
{
    switch (ep_addr)
    {
    case EPNUM_CONTROL_OUT:
        if (result == XFER_RESULT_SUCCESS && xferred_bytes > 0 && s_rx_handler != NULL)
        {
            s_rx_handler(s_control_rx, xferred_bytes, s_rx_ctx);
        }
        // Re-armed only after the handler has returned, so the buffer is never reused while its
        // contents are still being read.
        TU_ASSERT(usbd_edpt_xfer(rhport, EPNUM_CONTROL_OUT, s_control_rx, EP_SIZE));
        break;

    case EPNUM_CONTROL_IN:
        // The head slot is only released here, so its buffer stayed valid for the whole transfer.
        if (s_tx_count > 0)
        {
            s_tx_head = (uint8_t)((s_tx_head + 1) % TX_QUEUE_DEPTH);
            s_tx_count--;
        }
        s_tx_busy = false;
        s_tx_inflight_since_ms = 0;
        tx_kick();
        break;

    case EPNUM_DATA_OUT:
        if (result == XFER_RESULT_SUCCESS && xferred_bytes > 0 && s_data_rx_handler != NULL)
        {
            s_data_rx_handler(s_data_rx, xferred_bytes, s_data_ctx);
        }
        // Re-armed after the handler, as on the Control channel.
        TU_ASSERT(usbd_edpt_xfer(rhport, EPNUM_DATA_OUT, s_data_rx, EP_SIZE));
        break;

    case EPNUM_DATA_IN:
        s_data_tx_busy = false;
        if (s_data_tx_done != NULL)
        {
            s_data_tx_done(s_data_ctx);
        }
        break;

    default:
        return false;
    }

    return true;
}

//--------------------------------------------------------------------+
// Registration
//--------------------------------------------------------------------+

// TinyUSB requires this array to stay valid for the lifetime of the stack — hence static const.
static usbd_class_driver_t const s_auris_driver[] = {
    {
#if CFG_TUSB_DEBUG >= 2
        .name = "AURIS",
#endif
        .init = auris_init,
        .deinit = auris_deinit,
        .reset = auris_reset,
        .open = auris_open,
        .control_xfer_cb = auris_control_xfer_cb,
        .xfer_cb = auris_xfer_cb,
        .sof = NULL,
    },
};

// Weak hook TinyUSB calls while initialising the device stack, to pick up application class
// drivers.
usbd_class_driver_t const *usbd_app_driver_get_cb(uint8_t *driver_count)
{
    *driver_count = TU_ARRAY_SIZE(s_auris_driver);
    return s_auris_driver;
}
