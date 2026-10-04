// Whether this image is on trial, and keeping it (docs/pod/10-firmware-update.md §10.5).
//
// The image is built try-before-you-buy. After an update Service reboots it with FLASH_UPDATE, and
// the boot ROM gives it one trial boot: unless it confirms itself, the next reboot runs the
// previous slot again. Auris confirms after its first successful handshake with Service - the
// first StateSync of a session, which Service sends only once it has accepted the handshake - so
// an image that boots but never talks to Service falls back as well.
//
// Core 0 only.
#pragma once

#include <stdbool.h>

// Confirms the image if this boot is a trial with the buy still pending; otherwise does nothing.
// Cheap to call on every StateSync: after the first call it returns at once. A failed confirm
// leaves the image on trial and is not retried within this boot - the reboot that follows falls
// back to the previous firmware, which is the safe outcome for an image that cannot confirm.
void pod_image_confirm_if_trial(void);
