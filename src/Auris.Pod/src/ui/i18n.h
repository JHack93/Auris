// The Pod's own strings, in every language baked into this firmware (docs/pod/09-runtime-tunables.md §9.3: a new language
// is a firmware release, accepted).
//
// Languages are addressed by STABLE ID, never by position — pod_settings' language_id is written to
// flash and may one day be set from Nexus, so an id assigned once is never reused or renumbered
// (pod_settings.h). The table below lists them in display order, which is free to change.
//
// Core 1 only, like everything that feeds LVGL.
#pragma once

#include <stdint.h>

typedef enum
{
    STR_NO_SERVICE = 0,
    STR_UPDATE_FIRMWARE, // two lines: the verb where one-line captions sit, the object below
    STR_UPDATE_NEXUS,    // the same, when the PC software is the side out of date
    STR_NOT_RESPONDING,
    STR_NOT_PAIRED,
    STR_NO_AUDIO_DEVICE,
    STR_UPDATING, // the updating screen (ui/updating_screen.h), two lines
    STR_CONFIGURING, // a Bulk transfer in progress (ui/main_screen.c)
    STR_CONNECTING,  // handshake accepted, first StateSync not yet in (ui/main_screen.c)

    STR_DISPLAY,
    STR_BRIGHTNESS,
    STR_IDLE_BRIGHTNESS,
    STR_DIM_AFTER,
    STR_NEVER,
    STR_LANGUAGE,
    STR_INFO,
    STR_FIRMWARE,
    STR_PROTOCOL,
    STR_SERIAL,
    STR_HARDWARE,

    STR_TOUCH_LOCK, // the touch lock's page title (docs/pod/05-touch-interaction.md §5.5)
    STR_LOCK_VOLUME, // its caption for the volume arc's hold time
    STR_LOCK_MUTE,   // and for the mute's
    STR_OFF,         // a hold time of zero: that control is not locked

    STR_COUNT
} str_id_t;

typedef struct
{
    uint8_t id;        // stable, persisted
    const char *name;  // in its own language, so a user who cannot read the current one finds theirs
} i18n_language_t;

#define I18N_LANGUAGE_ENGLISH 0
#define I18N_LANGUAGE_ITALIAN 1

uint8_t i18n_language_count(void);
const i18n_language_t *i18n_language_at(uint8_t index);

// An unknown id falls back to English rather than to a neighbouring entry, which would silently
// mean something else (pod_settings.c's note on language_id).
void i18n_set_language(uint8_t id);
uint8_t i18n_language(void);

const char *tr(str_id_t id);
