#include "ui/i18n.h"

#include <stddef.h>

// Every string is UTF-8, and every character used must exist in auris_text_24/auris_text_18 —
// ASCII plus Latin-1 Supplement (tools/icon-gen/icons.json). A character outside that renders as
// nothing, with no error anywhere.
//
// Short on purpose: these sit on a round panel, where the usable width shrinks fast away from the
// centre (docs/pod/04-display-rendering.md §4.5).
static const char *const s_english[STR_COUNT] = {
    [STR_NO_SERVICE] = "No service",
    [STR_UPDATE_FIRMWARE] = "Update firmware",
    [STR_NOT_RESPONDING] = "Not responding",
    [STR_NOT_PAIRED] = "Not paired",
    [STR_NO_AUDIO_DEVICE] = "Card unavailable",
    [STR_UPDATING] = "Updating Firmware\xE2\x80\xA6\nDon't Unplug",

    [STR_DISPLAY] = "Display",
    [STR_BRIGHTNESS] = "Brightness",
    [STR_IDLE_BRIGHTNESS] = "When idle",
    [STR_DIM_AFTER] = "Dim after",
    [STR_NEVER] = "Never",
    [STR_LANGUAGE] = "Language",
    [STR_INFO] = "Info",
    [STR_FIRMWARE] = "Firmware",
    [STR_PROTOCOL] = "Protocol",
    [STR_SERIAL] = "Serial",
    [STR_HARDWARE] = "Hardware",

    [STR_DECIMAL_SEPARATOR] = ".",
    [STR_DAY_SUFFIX] = "d",
    [STR_DIAG_PROCESSOR] = "Processor",
    [STR_CPU_CLOCK] = "CPU clock",
    [STR_CORE_VOLTAGE] = "Core voltage",
    [STR_UPTIME] = "Uptime",
    [STR_LAST_RESET] = "Last reset",
    [STR_RESET_POWER_ON] = "Power-on",
    [STR_RESET_BROWN_OUT] = "Brown-out",
    [STR_RESET_WATCHDOG] = "Watchdog",
    [STR_RESET_SOFTWARE] = "Software",
    [STR_RESET_PIN] = "Reset pin",
    [STR_RESET_DEBUG] = "Debugger",
    [STR_RESET_GLITCH] = "Glitch",
    [STR_RESET_OTHER] = "Other",
    [STR_DIAG_CLOCKS] = "Clocks",
    [STR_USB_CLOCK] = "USB",
    [STR_FLASH_CLOCK] = "Flash",
    [STR_DISPLAY_BUS] = "Display bus",
    [STR_DIAG_MEMORY] = "Memory",
    [STR_UI_HEAP] = "UI heap",
    [STR_FRAGMENTATION] = "Fragmentation",
    [STR_CORE1_STACK] = "Core 1 stack",
    [STR_DIAG_TEMPERATURE] = "Chip temperature",
    [STR_TEMP_NOW] = "Now",
    [STR_TEMP_AVG5] = "5 min average",
    [STR_TEMP_PEAK5] = "5 min peak",
    [STR_TEMP_BOOT_PEAK] = "Peak since boot",
    [STR_DIAG_USB_BUS] = "USB bus",
    [STR_USB_MOUNTED] = "Mounted",
    [STR_USB_UNMOUNTED] = "Unmounted",
    [STR_USB_SUSPENDED] = "Suspended",
    [STR_USB_RESUMED] = "Resumed",
    [STR_USB_LAST_EVENT] = "Last event",
    [STR_USB_SINCE] = "Elapsed",
};

static const char *const s_italian[STR_COUNT] = {
    [STR_NO_SERVICE] = "Nessun servizio",
    [STR_UPDATE_FIRMWARE] = "Aggiorna firmware",
    [STR_NOT_RESPONDING] = "Nessuna risposta",
    [STR_NOT_PAIRED] = "Non associato",
    [STR_NO_AUDIO_DEVICE] = "Scheda non disponibile",
    [STR_UPDATING] = "Aggiornamento firmware\xE2\x80\xA6\nNon scollegare",

    [STR_DISPLAY] = "Schermo",
    [STR_BRIGHTNESS] = "Luminosit\xC3\xA0",
    [STR_IDLE_BRIGHTNESS] = "A riposo",
    [STR_DIM_AFTER] = "Attenua dopo",
    [STR_NEVER] = "Mai",
    [STR_LANGUAGE] = "Lingua",
    [STR_INFO] = "Info",
    [STR_FIRMWARE] = "Firmware",
    [STR_PROTOCOL] = "Protocollo",
    [STR_SERIAL] = "Seriale",
    [STR_HARDWARE] = "Hardware",

    [STR_DECIMAL_SEPARATOR] = ",",
    [STR_DAY_SUFFIX] = "g",
    [STR_DIAG_PROCESSOR] = "Processore",
    [STR_CPU_CLOCK] = "Clock CPU",
    [STR_CORE_VOLTAGE] = "Tensione core",
    [STR_UPTIME] = "Acceso da",
    [STR_LAST_RESET] = "Riavvio",
    [STR_RESET_POWER_ON] = "Accensione",
    [STR_RESET_BROWN_OUT] = "Sottotensione",
    [STR_RESET_WATCHDOG] = "Watchdog",
    [STR_RESET_SOFTWARE] = "Software",
    [STR_RESET_PIN] = "Pin reset",
    [STR_RESET_DEBUG] = "Debugger",
    [STR_RESET_GLITCH] = "Glitch",
    [STR_RESET_OTHER] = "Altro",
    [STR_DIAG_CLOCKS] = "Clock",
    [STR_USB_CLOCK] = "USB",
    [STR_FLASH_CLOCK] = "Flash",
    [STR_DISPLAY_BUS] = "Bus schermo",
    [STR_DIAG_MEMORY] = "Memoria",
    [STR_UI_HEAP] = "Heap UI",
    [STR_FRAGMENTATION] = "Frammentazione",
    [STR_CORE1_STACK] = "Stack core 1",
    [STR_DIAG_TEMPERATURE] = "Temperatura chip",
    [STR_TEMP_NOW] = "Adesso", // not "Ora", which also reads as "time"
    [STR_TEMP_AVG5] = "Media 5 min",
    [STR_TEMP_PEAK5] = "Picco 5 min",
    [STR_TEMP_BOOT_PEAK] = "Picco dall'avvio",
    [STR_DIAG_USB_BUS] = "Bus USB",
    [STR_USB_MOUNTED] = "Connesso",
    [STR_USB_UNMOUNTED] = "Disconnesso",
    [STR_USB_SUSPENDED] = "Sospeso",
    [STR_USB_RESUMED] = "Ripreso",
    [STR_USB_LAST_EVENT] = "Ultimo evento",
    [STR_USB_SINCE] = "Trascorso",
};

typedef struct
{
    i18n_language_t language;
    const char *const *strings;
} language_entry_t;

static const language_entry_t s_languages[] = {
    {{I18N_LANGUAGE_ENGLISH, "English"}, s_english},
    {{I18N_LANGUAGE_ITALIAN, "Italiano"}, s_italian},
};

#define LANGUAGE_COUNT (sizeof(s_languages) / sizeof(s_languages[0]))

static const language_entry_t *s_current = &s_languages[0];

uint8_t i18n_language_count(void)
{
    return (uint8_t)LANGUAGE_COUNT;
}

const i18n_language_t *i18n_language_at(uint8_t index)
{
    return index < LANGUAGE_COUNT ? &s_languages[index].language : NULL;
}

void i18n_set_language(uint8_t id)
{
    s_current = &s_languages[0];
    for (size_t i = 0; i < LANGUAGE_COUNT; i++)
    {
        if (s_languages[i].language.id == id)
        {
            s_current = &s_languages[i];
            return;
        }
    }
}

uint8_t i18n_language(void)
{
    return s_current->language.id;
}

const char *tr(str_id_t id)
{
    // A string missing from one table shows the English one rather than nothing.
    const char *s = (id < STR_COUNT) ? s_current->strings[id] : NULL;
    if (s == NULL && id < STR_COUNT)
    {
        s = s_english[id];
    }
    return s != NULL ? s : "";
}
