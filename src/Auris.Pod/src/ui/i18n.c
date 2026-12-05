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
    [STR_UPDATE_FIRMWARE] = "Update\nfirmware",
    [STR_UPDATE_NEXUS] = "Update\nAuris Nexus",
    [STR_NOT_RESPONDING] = "Not responding",
    [STR_NOT_PAIRED] = "Not paired",
    [STR_NO_AUDIO_DEVICE] = "Card unavailable",
    [STR_UPDATING] = "Updating Firmware\xE2\x80\xA6\nDon't Unplug",
    [STR_CONFIGURING] = "Configuring\xE2\x80\xA6",
    [STR_CONNECTING] = "Connecting\xE2\x80\xA6",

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
    [STR_TOUCH_LOCK] = "Touch lock",
    [STR_LOCK_VOLUME] = "Volume",
    [STR_LOCK_MUTE] = "Mute",
    [STR_OFF] = "Off",
};

static const char *const s_italian[STR_COUNT] = {
    [STR_NO_SERVICE] = "Nessun servizio",
    [STR_UPDATE_FIRMWARE] = "Aggiorna\nfirmware",
    [STR_UPDATE_NEXUS] = "Aggiorna\nAuris Nexus",
    [STR_NOT_RESPONDING] = "Nessuna risposta",
    [STR_NOT_PAIRED] = "Non associato",
    [STR_NO_AUDIO_DEVICE] = "Scheda\nnon disponibile",
    [STR_UPDATING] = "Aggiornamento firmware\xE2\x80\xA6\nNon scollegare",
    [STR_CONFIGURING] = "Configurazione\xE2\x80\xA6",
    [STR_CONNECTING] = "Connessione\xE2\x80\xA6",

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
    [STR_TOUCH_LOCK] = "Blocco tocco",
    [STR_LOCK_VOLUME] = "Volume",
    [STR_LOCK_MUTE] = "Muto",
    [STR_OFF] = "Off",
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
