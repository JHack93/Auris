#include "pod_settings.h"

#include "storage/settings_store.h"

// Defaults, used until a stored record says otherwise. Chosen to make a brand-new Pod - or one
// whose record failed its CRC - usable rather than merely correct: a visible screen, dimming that
// is on but not aggressive, and the first entry of each catalogue.
#define DEFAULT_BRIGHTNESS 80
#define DEFAULT_DIM_BRIGHTNESS 20
#define DEFAULT_IDLE_DIM_TIMEOUT_S 30

// A brightness of zero is a black panel, which is indistinguishable from a dead device. The
// clamp floor exists so a value arriving from off-device cannot leave the Pod looking broken with
// no way to interact with it and fix that. Dimmed brightness has no such floor on purpose - going
// fully dark after an idle timeout is a legitimate thing to want, and the screen comes back the
// moment it is touched.
#define MIN_BRIGHTNESS 5
#define MAX_BRIGHTNESS 100
#define MAX_IDLE_DIM_TIMEOUT_S 3600

static pod_settings_values_t s_values;
static bool s_dirty;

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
        .dim_brightness = DEFAULT_DIM_BRIGHTNESS,
        .idle_dim_timeout_s = DEFAULT_IDLE_DIM_TIMEOUT_S,
        .orientation = 0,
        .language_id = 0,
        .theme_id = 0,
        .reserved = 0,
    };

    // Overwrites the defaults only if a valid record exists; leaves them alone otherwise.
    (void)pod_settings_store_load(&s_values);
    s_dirty = false;
}

const pod_settings_values_t *pod_settings(void)
{
    return &s_values;
}

uint8_t pod_settings_set_brightness(uint8_t value)
{
    const uint8_t adopted = clamp_u8(value, MIN_BRIGHTNESS, MAX_BRIGHTNESS);
    s_dirty |= (adopted != s_values.brightness);
    s_values.brightness = adopted;
    return adopted;
}

uint8_t pod_settings_set_dim_brightness(uint8_t value)
{
    const uint8_t adopted = clamp_u8(value, 0, MAX_BRIGHTNESS);
    s_dirty |= (adopted != s_values.dim_brightness);
    s_values.dim_brightness = adopted;
    return adopted;
}

uint16_t pod_settings_set_idle_dim_timeout_s(uint16_t value)
{
    const uint16_t adopted = value > MAX_IDLE_DIM_TIMEOUT_S ? MAX_IDLE_DIM_TIMEOUT_S : value;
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
