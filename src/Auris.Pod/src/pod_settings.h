// Pod-OWNED settings: properties of this piece of hardware with no counterpart on the PC.
//
// Deliberately a separate file from tunables.h, which is explicit that it holds only the
// SERVICE-owned half - protocol timing that is one side of a relationship with a value living on
// the PC, received each session and never stored (CLAUDE.md §9, §9.1). These are the opposite in
// every respect: they belong to the device, they survive with no PC attached at all, and they are
// the only thing the Pod persists. Blurring the two files would blur the distinction that decides
// what gets written to flash.
//
// RAM is truth; flash is the durable backup. A changed setting takes effect immediately from the
// value here, and reaching flash is a separate, later, deferrable act - which is what makes the
// commit policy below possible at all.
//
// COMMIT POLICY: lazily, when the settings panel closes and the user is back on the main screen.
// A write freezes the device for the duration of a sector erase (storage/flash_raw.c), so it
// wants a moment when nothing is in flight - no audio bracket, nothing pending, the TX queue
// drained. Panel-close is a better such moment than any idle heuristic: the user has demonstrably
// finished, the settings panel is not the audio control, and a screen transition masks the
// stutter. It also collapses a whole dragged slider into exactly one write, which is what
// §9.1's "write on settle, never per-change" endurance rule asks for.
//
// The accepted consequence: a power cut between changing a setting and closing the panel loses
// that change. The alternative is writing during interaction, which is worse in every way.
//
// NOTE: nothing calls pod_settings_commit() yet, because the settings panel does not exist. That
// is deliberate rather than an omission - the fields below are the agreed set from the design
// discussion, and the record they live in is versioned precisely so the UI can arrive after the
// storage does.
#pragma once

#include <stdbool.h>
#include <stdint.h>

// Wire-and-flash stable. Fields are explicitly sized and ordered with no padding; adding one is a
// layout_version bump (storage/settings_store.h), not a free edit.
//
// language_id and theme_id are STABLE IDS, never ordinals. A position in a list means something
// different the moment the list is reordered, and these values are eventually going to be set
// from off-device by a Nexus that may know a different firmware's catalogue. An id assigned once
// and never reused survives that; an index does not.
typedef struct
{
    uint8_t brightness;         // 0..100
    uint8_t dim_brightness;     // 0..100, applied after idle_dim_timeout_s
    uint16_t idle_dim_timeout_s; // 0 disables dimming
    uint8_t orientation;        // quarter-turns clockwise, 0..3
    uint8_t language_id;
    uint8_t theme_id;
    uint8_t reserved;           // keeps the struct 8 bytes and the padding explicit rather than implied
} pod_settings_values_t;

_Static_assert(sizeof(pod_settings_values_t) == 8, "settings payload size is part of the stored record");

// Reads the persisted record if there is a valid one, otherwise adopts defaults. Reading flash is
// a plain XIP dereference with none of a write's hazards, so this is safe to call as early as
// needed - and it must be early, because brightness has to be known before the display comes up.
void pod_settings_init(void);

const pod_settings_values_t *pod_settings(void);

// Setters clamp rather than reject, for the same reason tunables.c does: these will be fed from
// off-device, and an out-of-range value should degrade to something workable rather than leave
// the device unreadable in the dark. Each returns the value actually adopted, and marks the set
// dirty only if it genuinely changed - so re-selecting the current theme costs no flash write.
uint8_t pod_settings_set_brightness(uint8_t value);
uint8_t pod_settings_set_dim_brightness(uint8_t value);
uint16_t pod_settings_set_idle_dim_timeout_s(uint16_t value);
uint8_t pod_settings_set_orientation(uint8_t value);
uint8_t pod_settings_set_language_id(uint8_t value);
uint8_t pod_settings_set_theme_id(uint8_t value);

bool pod_settings_dirty(void);

// Persist if anything changed; a no-op returning true if nothing did. MUST be called from Core 0:
// the commit parks Core 1, and a core cannot park itself. A change originating in the UI
// therefore has to cross to Core 0 as a request rather than write flash where it happened.
//
// NEVER CALL THIS DURING USB ENUMERATION. Writing flash while the host is still asking for
// descriptors makes the device fail to enumerate outright - confirmed on hardware 2026-09-20
// (storage/flash_raw.c has the mechanism). There is deliberately no runtime guard, because the
// only caller is a human closing a settings panel minutes into a session, and a gate that never
// fires is untested code in the path of the one operation that most wants to stay simple.
//
// The case that WILL need care is a layout migration (§9.1's version tag): read the old record at
// boot, translate, write the new one - a write at boot, in exactly the window that fails. Today a
// version mismatch falls back to defaults and writes nothing, so the hazard is latent. Whoever
// implements a real migration must defer the write until tud_mounted(), or until enough time has
// passed to conclude there is no host at all (a Pod on a charger never mounts, and must still be
// able to persist).
bool pod_settings_commit(void);
