// Pod-OWNED settings: properties of this piece of hardware with no counterpart on the PC.
//
// Deliberately a separate file from tunables.h, which is explicit that it holds only the
// SERVICE-owned half - protocol timing that is one side of a relationship with a value living on
// the PC, received each session and never stored (docs/pod/09-runtime-tunables.md §9, §9.1). These are the opposite in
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
// docs/pod/09-runtime-tunables.md §9.1's "write on settle, never per-change" endurance rule asks for.
//
// The accepted consequence: a power cut between changing a setting and closing the panel loses
// that change. The alternative is writing during interaction, which is worse in every way.
//
// The settings panel (ui/settings_panel.c) asks for the commit when it closes, through
// pod_settings_request_commit(); Core 0 performs it (main.c).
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
// Both brightness settings are plain 0..100 percentages of a USER scale, not of the panel (user's
// spec, 2026-09-25). What the panel actually emits at 0% and at 100% is decided in one place,
// ui/lv_port.c's accepted panel range: 0% there is still visibly lit, so no setting can produce a
// black panel that hides the control to undo it, and 100% may sit below the panel's peak to spare
// the OLED. The user scale maps linearly onto that range.
#define POD_PERCENT_MAX 100

// 0 disables dimming. The steps a UI offers are its own business; this is only the outer bound.
#define POD_IDLE_TIMEOUT_MAX_S 3600

typedef struct
{
    uint8_t brightness;         // 0..100 on the user scale
    // 0..100, a percentage OF `brightness`, applied after idle_dim_timeout_s. 100 means dimming
    // changes nothing, i.e. the feature is off. Example: brightness 70, idle 50 -> the idle level
    // is 35 on the user scale. Its meaning changed on 2026-09-25 (it was an absolute level); the
    // byte is reinterpreted rather than migrated, since every value it could hold is still valid.
    uint8_t dim_brightness;
    uint16_t idle_dim_timeout_s; // 0 disables dimming
    uint8_t orientation;        // quarter-turns clockwise, 0..3
    uint8_t language_id;
    uint8_t theme_id;
    uint8_t reserved;           // layout 1 ended here; kept so its 8 bytes stay today's prefix

    // Touch lock (layout 2): a press must be held still before it may change the volume or the
    // mute (docs/pod/05-touch-interaction.md §5.5). The two hold times are kept while the lock is
    // off, so turning it back on restores them. 0 means that control is not locked.
    uint16_t slider_hold_ms;
    uint16_t mute_hold_ms;
    uint8_t touch_lock_on;      // 0 or 1
    uint8_t reserved2[3];       // keeps the struct 16 bytes and the padding explicit
} pod_settings_values_t;

_Static_assert(sizeof(pod_settings_values_t) == 16, "settings payload size is part of the stored record");

// The hold times the UI offers, in ms, 0 first meaning "not locked" (user, 2026-12-05). A stored
// value outside this list is moved to the nearest entry, so the page always shows a real step.
#define POD_TOUCH_HOLD_STEP_COUNT 6
extern const uint16_t POD_TOUCH_HOLD_STEPS_MS[POD_TOUCH_HOLD_STEP_COUNT];
// What both times become when the lock is turned on with neither control locked (user, 2026-12-05).
#define POD_TOUCH_HOLD_DEFAULT_MS 600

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

// Touch lock. The rules tie the three values together (user, 2026-12-05):
// - setting both times to 0 turns the lock off;
// - turning it on while both are 0 sets both to POD_TOUCH_HOLD_DEFAULT_MS;
// - turning it off keeps the times.
// Times snap to the nearest POD_TOUCH_HOLD_STEPS_MS entry.
uint16_t pod_settings_set_slider_hold_ms(uint16_t value);
uint16_t pod_settings_set_mute_hold_ms(uint16_t value);
bool pod_settings_set_touch_lock_on(bool on);

// What the controls obey: the hold time in force for each, 0 when the lock is off or that control
// is not locked.
uint16_t pod_settings_slider_hold_ms(void);
uint16_t pod_settings_mute_hold_ms(void);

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
// A layout migration (docs/pod/09-runtime-tunables.md §9.5) would be the one boot-time writer, so
// it writes nothing: pod_settings_init() reads the old record, leaves the set dirty, and this
// saves it in today's layout at the next panel close, minutes into a session like any other.
bool pod_settings_commit(void);

// Core 1's side of the above: asks Core 0 to commit at its next wake, and wakes it. Safe to call
// from anywhere, any number of times — requests coalesce into one commit.
//
// The accepted race: Core 0 copies the values while Core 1 could in principle be writing one. The
// only caller is the panel closing, after which nothing on Core 1 changes a setting until the user
// opens it again — seconds away from a commit that takes 54 ms.
void pod_settings_request_commit(void);

// Core 0: performs a pending request, if there is one. Cheap when there is not.
void pod_settings_service_commit_request(void);
