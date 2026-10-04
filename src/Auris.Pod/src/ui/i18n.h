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
    STR_UPDATE_FIRMWARE,
    STR_NOT_RESPONDING,
    STR_NOT_PAIRED,
    STR_NO_AUDIO_DEVICE,
    STR_UPDATING, // the updating screen (ui/updating_screen.h), two lines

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

    // Info page diagnostics (dev builds only, but translated like everything else).
    STR_DECIMAL_SEPARATOR, // "." or ",": numbers on the diagnostics follow the language
    STR_DAY_SUFFIX,        // uptime's day unit, "1d 03:14:05"
    STR_DIAG_PROCESSOR,
    STR_CPU_CLOCK,
    STR_CORE_VOLTAGE,
    STR_UPTIME,
    STR_LAST_RESET,
    STR_RESET_POWER_ON,
    STR_RESET_BROWN_OUT,
    STR_RESET_WATCHDOG,
    STR_RESET_SOFTWARE,
    STR_RESET_PIN,
    STR_RESET_DEBUG,
    STR_RESET_GLITCH,
    STR_RESET_OTHER,
    STR_DIAG_CLOCKS,
    STR_USB_CLOCK,
    STR_FLASH_CLOCK,
    STR_DISPLAY_BUS,
    STR_DIAG_MEMORY,
    STR_UI_HEAP,
    STR_FRAGMENTATION,
    STR_CORE1_STACK,
    STR_DIAG_TEMPERATURE,
    STR_TEMP_NOW,
    STR_TEMP_AVG5,
    STR_TEMP_PEAK5,
    STR_TEMP_BOOT_PEAK,
    STR_DIAG_USB_BUS,
    STR_USB_MOUNTED,
    STR_USB_UNMOUNTED,
    STR_USB_SUSPENDED,
    STR_USB_RESUMED,
    STR_USB_LAST_EVENT,
    STR_USB_SINCE,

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
