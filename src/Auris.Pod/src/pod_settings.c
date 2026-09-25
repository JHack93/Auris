#include "pod_settings.h"

#include "hardware/sync.h"

#include "storage/settings_store.h"

// Defaults, used until a stored record says otherwise. Chosen to make a brand-new Pod - or one
// whose record failed its CRC - usable rather than merely correct: a visible screen, dimming that
// is on but not aggressive, and the first entry of each catalogue.
#define DEFAULT_BRIGHTNESS 80
#define DEFAULT_DIM_PERCENT 50
#define DEFAULT_IDLE_DIM_TIMEOUT_S 30

// No floor on either brightness: 0% is a valid choice on the user scale, because it is ui/lv_port.c's
// accepted panel range, not this file, that keeps the panel lit (pod_settings.h).

static pod_settings_values_t s_values;
static bool s_dirty;

// Written by Core 1, cleared by Core 0. A flag rather than a ring message: requests carry no data
// and any number of them mean the same thing.
static volatile bool s_commit_requested;

static uint8_t clamp_u8(uint8_t value, uint8_t lo, uint8_t hi)
{
    if (value < lo)
    {
        return lo;
    }
    return value > hi ? hi : value;
}

void pod_settings_init(void)
{
    s_values = (pod_settings_values_t){
        .brightness = DEFAULT_BRIGHTNESS,
        .dim_brightness = DEFAULT_DIM_PERCENT,
        .idle_dim_timeout_s = DEFAULT_IDLE_DIM_TIMEOUT_S,
        .orientation = 0,
        .language_id = 0,
        .theme_id = 0,
        .reserved = 0,
    };

    // Overwrites the defaults only if a valid record exists; leaves them alone otherwise.
    (void)pod_settings_store_load(&s_values);

    // A stored record predates today's ranges (or came from a build with other ones), so it is
    // passed through the same clamps a live change would be. Anything this moves is simply
    // written back at the next commit that has a real change to make.
    s_values.brightness = clamp_u8(s_values.brightness, 0, POD_PERCENT_MAX);
    s_values.dim_brightness = clamp_u8(s_values.dim_brightness, 0, POD_PERCENT_MAX);
    if (s_values.idle_dim_timeout_s > POD_IDLE_TIMEOUT_MAX_S)
    {
        s_values.idle_dim_timeout_s = POD_IDLE_TIMEOUT_MAX_S;
    }
    s_values.orientation %= 4u;
    s_dirty = false;
}

const pod_settings_values_t *pod_settings(void)
{
    return &s_values;
}

uint8_t pod_settings_set_brightness(uint8_t value)
{
    const uint8_t adopted = clamp_u8(value, 0, POD_PERCENT_MAX);
    s_dirty |= (adopted != s_values.brightness);
    s_values.brightness = adopted;
    return adopted;
}

uint8_t pod_settings_set_dim_brightness(uint8_t value)
{
    const uint8_t adopted = clamp_u8(value, 0, POD_PERCENT_MAX);
    s_dirty |= (adopted != s_values.dim_brightness);
    s_values.dim_brightness = adopted;
    return adopted;
}

uint16_t pod_settings_set_idle_dim_timeout_s(uint16_t value)
{
    const uint16_t adopted = value > POD_IDLE_TIMEOUT_MAX_S ? POD_IDLE_TIMEOUT_MAX_S : value;
    s_dirty |= (adopted != s_values.idle_dim_timeout_s);
    s_values.idle_dim_timeout_s = adopted;
    return adopted;
}

uint8_t pod_settings_set_orientation(uint8_t value)
{
    const uint8_t adopted = value % 4u; // wraps rather than clamps: 4 quarter-turns is 0, not 3
    s_dirty |= (adopted != s_values.orientation);
    s_values.orientation = adopted;
    return adopted;
}

// language_id and theme_id are taken as given. There is no catalogue to validate against yet, and
// inventing a range here would be a second place that has to be updated every time one is added.
// Validation belongs with the catalogue when it exists - at which point an unknown id should fall
// back to the default rather than be clamped into a neighbouring entry, which would silently mean
// something else.
uint8_t pod_settings_set_language_id(uint8_t value)
{
    s_dirty |= (value != s_values.language_id);
    s_values.language_id = value;
    return value;
}

uint8_t pod_settings_set_theme_id(uint8_t value)
{
    s_dirty |= (value != s_values.theme_id);
    s_values.theme_id = value;
    return value;
}

bool pod_settings_dirty(void)
{
    return s_dirty;
}

bool pod_settings_commit(void)
{
    if (!s_dirty)
    {
        return true;
    }
    if (!pod_settings_store_save(&s_values))
    {
        // Left dirty on purpose: the in-RAM values are still in force and still authoritative, so
        // the next commit attempt simply tries again rather than losing the change.
        return false;
    }
    s_dirty = false;
    return true;
}

void pod_settings_request_commit(void)
{
    s_commit_requested = true;
    // Core 0 sleeps in __wfe(); without this the commit would wait for the watchdog nudge, up to
    // 250 ms later. Harmless either way, but there is no reason to wait.
    __sev();
}

void pod_settings_service_commit_request(void)
{
    if (!s_commit_requested)
    {
        return;
    }
    s_commit_requested = false;
    // A failed commit leaves the values dirty (above), so the next panel close retries it.
    (void)pod_settings_commit();
}
