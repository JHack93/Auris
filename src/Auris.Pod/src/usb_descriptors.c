// Auris Pod USB descriptor set — ONE non-composite vendor-class interface with FOUR endpoints
// (docs/pod/02-usb-transport.md §2.1/§2.3): an Interrupt pair (Control channel) and a Bulk pair (Data channel).
// Presents as a single device node in Device Manager — no composite parent, no MI_xx children,
// no usbccgp, no IAD.
//
// The MS OS 2.0 set uses the DEVICE shape: the WINUSB compatible ID and the DeviceInterfaceGUIDs
// registry property sit DIRECTLY under the Set Header, with no Configuration Subset Header and no
// Function Subset Header. Those are the composite constructs and are rejected on a non-composite
// device (Code 28) — hardware-confirmed 2026-09-18, with the failing shapes preserved as runnable
// counter-examples in JHack93/rp2350-winusb-composite.
//
// Every nested length below is computed from named constants. The 2026-09-17 composite firmware
// was destroyed by hand-written lengths that omitted their own header bytes while the outermost
// total stayed correct, so the total-size assert passed and the build looked clean
// (docs/pod/02-usb-transport.md §2.2).

#include <string.h>

#include "tusb.h"

#include "pico/binary_info.h"
#include "pico/unique_id.h"

#include "usb_descriptors.h"

// The pair as binary info, read from flash by Auris Service (docs/pod/10-firmware-update.md §10.8).
bi_decl(bi_int(AURIS_BI_TAG, AURIS_BI_ID_USB_ID, (AURIS_USB_VID << 16) | AURIS_USB_PID));
bi_decl(bi_int(AURIS_BI_TAG, AURIS_BI_ID_BUILD_TYPE, POD_BUILD_TYPE_ID));

//--------------------------------------------------------------------+
// Device descriptor
//--------------------------------------------------------------------+

tusb_desc_device_t const desc_device = {
    .bLength = sizeof(tusb_desc_device_t),
    .bDescriptorType = TUSB_DESC_DEVICE,

    // >= 0x0210 or Windows never requests the BOS descriptor at all, so the MS OS 2.0 path is
    // never even attempted. A hard gate, not a nicety (docs/pod/02-usb-transport.md §2.1).
    .bcdUSB = 0x0210,

    // A single vendor-defined function. 0x00 here is what routes a device to usbccgp; Pod is
    // deliberately not composite (docs/pod/02-usb-transport.md §2.1).
    .bDeviceClass = 0xFF,
    .bDeviceSubClass = 0x00,
    .bDeviceProtocol = 0x00,

    .bMaxPacketSize0 = CFG_TUD_ENDPOINT0_SIZE,

    .idVendor = AURIS_USB_VID,
    .idProduct = AURIS_USB_PID,
    // DO NOT CHANGE THIS VALUE, and never tie it to the firmware version again — only on the user's
    // explicit request for a real hardware revision.
    // The device release number: a hardware revision, NOT the firmware version, which the Handshake
    // carries. Fixed on purpose. Windows keys its per-model usbflags cache and the REV_ hardware ID on
    // it, so moving it with every firmware only re-runs device setup and leaves registry entries
    // behind; a driverless device has no driver for it to select. 0x0001 is the value the first
    // firmware shipped with, before it wrongly started following the version. docs/pod/02-usb-transport.md §2.4.
    .bcdDevice = 0x0001,

    .iManufacturer = 0x01,
    .iProduct = 0x02,
    .iSerialNumber = 0x03,

    .bNumConfigurations = 0x01,
};

uint8_t const *tud_descriptor_device_cb(void)
{
    return (uint8_t const *)&desc_device;
}

//--------------------------------------------------------------------+
// Configuration descriptor — one interface, four endpoints
//--------------------------------------------------------------------+

// TUD_VENDOR_DESCRIPTOR() hardcodes a two-endpoint Bulk pair, so the interface and endpoint bytes
// are hand-written: four endpoints, and the Control pair must be Interrupt (docs/pod/02-usb-transport.md §2.4).
#define LINK_ITF_DESC_LEN (9 + 7 + 7 + 7 + 7)

#define LINK_ITF_DESCRIPTOR(_itfnum, _stridx)                                                      \
    /* Interface: vendor-specific class, four endpoints */                                         \
    9, TUSB_DESC_INTERFACE, _itfnum, 0, 4, TUSB_CLASS_VENDOR_SPECIFIC, 0x00, 0x00, _stridx,        \
    /* Control channel — Interrupt OUT / IN */                                                     \
    7, TUSB_DESC_ENDPOINT, EPNUM_CONTROL_OUT, TUSB_XFER_INTERRUPT, U16_TO_U8S_LE(EP_SIZE),         \
    CONTROL_EP_INTERVAL_MS,                                                                        \
    7, TUSB_DESC_ENDPOINT, EPNUM_CONTROL_IN, TUSB_XFER_INTERRUPT, U16_TO_U8S_LE(EP_SIZE),          \
    CONTROL_EP_INTERVAL_MS,                                                                        \
    /* Data channel — Bulk OUT / IN */                                                             \
    7, TUSB_DESC_ENDPOINT, EPNUM_DATA_OUT, TUSB_XFER_BULK, U16_TO_U8S_LE(EP_SIZE),                 \
    DATA_EP_INTERVAL,                                                                              \
    7, TUSB_DESC_ENDPOINT, EPNUM_DATA_IN, TUSB_XFER_BULK, U16_TO_U8S_LE(EP_SIZE), DATA_EP_INTERVAL

#define CONFIG_TOTAL_LEN (TUD_CONFIG_DESC_LEN + LINK_ITF_DESC_LEN)

uint8_t const desc_configuration[] = {
    // Config number, interface count, string index, total length, attribute, power in mA
    TUD_CONFIG_DESCRIPTOR(1, ITF_NUM_TOTAL, 0, CONFIG_TOTAL_LEN, 0x00, 100),
    LINK_ITF_DESCRIPTOR(ITF_NUM_LINK, 4),
};

TU_VERIFY_STATIC(sizeof(desc_configuration) == CONFIG_TOTAL_LEN, "configuration length mismatch");

uint8_t const *tud_descriptor_configuration_cb(uint8_t index)
{
    (void)index;
    return desc_configuration;
}

//--------------------------------------------------------------------+
// BOS + MS OS 2.0 descriptor set — DEVICE shape, every length computed
//--------------------------------------------------------------------+

// The interface GUID, UTF-16LE, braces included. Must match PodIdentityPolicy.DeviceInterfaceGuid
// (src/Auris.Contracts/Protocol/PodIdentity.cs) — that is how Auris Service finds a Pod at all
// (docs/service/09-debug-bridge.md §9).
#define INTERFACE_GUID_UTF16                                                                       \
    '{', 0x00, 'C', 0x00, '8', 0x00, 'D', 0x00, 'D', 0x00, 'A', 0x00, 'A', 0x00, 'A', 0x00,        \
    '3', 0x00, '-', 0x00, 'A', 0x00, '0', 0x00, 'C', 0x00, '3', 0x00, '-', 0x00, '4', 0x00,        \
    '2', 0x00, '1', 0x00, '8', 0x00, '-', 0x00, 'B', 0x00, 'A', 0x00, '7', 0x00, '7', 0x00,        \
    '-', 0x00, '5', 0x00, '6', 0x00, '9', 0x00, '0', 0x00, '4', 0x00, 'F', 0x00, '1', 0x00,        \
    'D', 0x00, 'A', 0x00, 'A', 0x00, 'F', 0x00, '7', 0x00, '}', 0x00

// 38 characters ({ + 36 + }) x 2 bytes.
#define INTERFACE_GUID_UTF16_BYTES 76

#define MS_OS_20_SET_HEADER_LEN 10
#define MS_OS_20_COMPATIBLE_ID_LEN 20

// "DeviceInterfaceGUIDs\0" is 21 UTF-16 code units x 2 bytes — the trailing NUL counts.
#define MS_OS_20_PROP_NAME_LEN 42

// REG_MULTI_SZ needs TWO terminators: one ending the GUID string, one ending the list.
#define MS_OS_20_PROP_DATA_LEN (INTERFACE_GUID_UTF16_BYTES + 2 + 2)

// 8 fixed bytes (wLength, wDescriptorType, wPropertyDataType, wPropertyNameLength) + the name
// + wPropertyDataLength (2) + the data.
#define MS_OS_20_REG_PROPERTY_LEN (8 + MS_OS_20_PROP_NAME_LEN + 2 + MS_OS_20_PROP_DATA_LEN)

// No Configuration Subset Header and no Function Subset Header: the features nest directly under
// the Set Header, which is the only shape a non-composite device accepts (docs/pod/02-usb-transport.md §2.2).
#define MS_OS_20_DESC_LEN                                                                          \
    (MS_OS_20_SET_HEADER_LEN + MS_OS_20_COMPATIBLE_ID_LEN + MS_OS_20_REG_PROPERTY_LEN)

#define BOS_TOTAL_LEN (TUD_BOS_DESC_LEN + TUD_BOS_MICROSOFT_OS_DESC_LEN)

// Exactly one platform capability. No WebUSB: Auris needs native Windows WinUSB access, not a
// browser (docs/pod/02-usb-transport.md §2.4).
uint8_t const desc_bos[] = {
    TUD_BOS_DESCRIPTOR(BOS_TOTAL_LEN, 1),
    TUD_BOS_MS_OS_20_DESCRIPTOR(MS_OS_20_DESC_LEN, VENDOR_REQUEST_MICROSOFT),
};

TU_VERIFY_STATIC(sizeof(desc_bos) == BOS_TOTAL_LEN, "BOS length mismatch");

uint8_t const *tud_descriptor_bos_cb(void)
{
    return desc_bos;
}

uint8_t const desc_ms_os_20[] = {
    // Set header: wLength, wDescriptorType, dwWindowsVersion, wTotalLength.
    // 0x06030000 is Windows 8.1 — the MINIMUM version this set applies to, not a target.
    U16_TO_U8S_LE(MS_OS_20_SET_HEADER_LEN),
    U16_TO_U8S_LE(MS_OS_20_SET_HEADER_DESCRIPTOR),
    U32_TO_U8S_LE(0x06030000),
    U16_TO_U8S_LE(MS_OS_20_DESC_LEN),

    // Compatible ID — what makes Windows inject USB\MS_COMP_WINUSB and bind winusb.sys.
    U16_TO_U8S_LE(MS_OS_20_COMPATIBLE_ID_LEN),
    U16_TO_U8S_LE(MS_OS_20_FEATURE_COMPATBLE_ID),
    'W', 'I', 'N', 'U', 'S', 'B', 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,

    // Registry property — publishes the device-interface GUID Service discovers Pods by.
    U16_TO_U8S_LE(MS_OS_20_REG_PROPERTY_LEN),
    U16_TO_U8S_LE(MS_OS_20_FEATURE_REG_PROPERTY),
    U16_TO_U8S_LE(0x0007), // REG_MULTI_SZ
    U16_TO_U8S_LE(MS_OS_20_PROP_NAME_LEN),
    'D', 0x00, 'e', 0x00, 'v', 0x00, 'i', 0x00, 'c', 0x00, 'e', 0x00, 'I', 0x00, 'n', 0x00,
    't', 0x00, 'e', 0x00, 'r', 0x00, 'f', 0x00, 'a', 0x00, 'c', 0x00, 'e', 0x00, 'G', 0x00,
    'U', 0x00, 'I', 0x00, 'D', 0x00, 's', 0x00, 0x00, 0x00,
    U16_TO_U8S_LE(MS_OS_20_PROP_DATA_LEN),
    INTERFACE_GUID_UTF16,
    0x00, 0x00, // NUL ending the GUID string
    0x00, 0x00, // NUL ending the REG_MULTI_SZ list
};

// Necessary but NOT sufficient: a total-size assert structurally cannot catch inner lengths that
// are wrong in compensating ways, which is exactly how the 2026-09-17 defect hid. The real
// defence is that every length above is computed, never written as a literal.
TU_VERIFY_STATIC(sizeof(desc_ms_os_20) == MS_OS_20_DESC_LEN, "MS OS 2.0 total length mismatch");

// Serves the MS OS 2.0 set. usbd.c routes EVERY vendor-type control request to this weak hook at
// device level, before any class driver is consulted — so it works even though CFG_TUD_VENDOR is
// 0 and the stock vendor class is not compiled in. Implementing it is mandatory: TinyUSB's
// default weak version stalls every vendor request, including this one, which would make all the
// descriptor bytes above dead data (docs/pod/02-usb-transport.md §2.4).
bool tud_vendor_control_xfer_cb(uint8_t rhport, uint8_t stage, tusb_control_request_t const *request)
{
    if (stage != CONTROL_STAGE_SETUP)
    {
        return true;
    }

    if (request->bmRequestType_bit.type == TUSB_REQ_TYPE_VENDOR &&
        request->bRequest == VENDOR_REQUEST_MICROSOFT &&
        request->wIndex == 7) // MS_OS_20_DESCRIPTOR_INDEX
    {
        return tud_control_xfer(rhport, request, (void *)(uintptr_t)desc_ms_os_20,
                                sizeof(desc_ms_os_20));
    }

    return false; // stall anything else
}

//--------------------------------------------------------------------+
// String descriptors
//--------------------------------------------------------------------+

enum
{
    STRID_LANGID = 0,
    STRID_MANUFACTURER,
    STRID_PRODUCT,
    STRID_SERIAL,
    STRID_LINK_ITF,
};

char const *string_desc_arr[] = {
    (const char[]){0x09, 0x04}, // 0: English (0x0409)
    "Auris",                    // 1: Manufacturer
    "Auris Pod",                // 2: Product
    NULL,                       // 3: Serial — pico_get_unique_board_id_string(), not a literal
    "Auris Link",               // 4: the one interface, carrying both channels
};

static uint16_t _desc_str[32 + 1];

uint16_t const *tud_descriptor_string_cb(uint8_t index, uint16_t langid)
{
    (void)langid;
    size_t chr_count;

    switch (index)
    {
    case STRID_LANGID:
        memcpy(&_desc_str[1], string_desc_arr[0], 2);
        chr_count = 1;
        break;

    case STRID_SERIAL:
    {
        // Per-Pod serial from the boot flash chip's unique ID (docs/pod/02-usb-transport.md §2.4) — cached at
        // boot, no EEPROM or manual per-unit provisioning. Must resolve to a real string, or
        // Windows falls back to a hub/port-derived instance ID (docs/pod/02-usb-transport.md §2.1/§2.2).
        char id[PICO_UNIQUE_BOARD_ID_SIZE_BYTES * 2 + 1];
        pico_get_unique_board_id_string(id, sizeof(id));
        chr_count = strlen(id);
        for (size_t i = 0; i < chr_count; i++)
        {
            _desc_str[1 + i] = (uint16_t)id[i];
        }
        break;
    }

    default:
        if (index >= TU_ARRAY_SIZE(string_desc_arr))
        {
            return NULL;
        }

        {
            const char *str = string_desc_arr[index];
            chr_count = strlen(str);
            size_t const max_count = TU_ARRAY_SIZE(_desc_str) - 1;
            if (chr_count > max_count)
            {
                chr_count = max_count;
            }
            for (size_t i = 0; i < chr_count; i++)
            {
                _desc_str[1 + i] = (uint16_t)str[i];
            }
        }
        break;
    }

    _desc_str[0] = (uint16_t)((TUSB_DESC_STRING << 8) | (2 * chr_count + 2));
    return _desc_str;
}
