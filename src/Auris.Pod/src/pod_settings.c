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

const uint16_t POD_TOUCH_HOLD_STEPS_MS[POD_TOUCH_HOLD_STEP_COUNT] = {0, 200, 400, 600, 1000, 1500};

static uint8_t clamp_u8(uint8_t value, uint8_t lo, uint8_t hi)
{
    if (value < lo)
    {
        return lo;
    }
    return value > hi ? hi : value;
}

// The nearest step, the lower one on a tie.
static uint16_t snap_hold_ms(uint16_t value)
{
    uint16_t best = POD_TOUCH_HOLD_STEPS_MS[0];
    for (uint32_t i = 1; i < POD_TOUCH_HOLD_STEP_COUNT; i++)
    {
        const uint16_t step = POD_TOUCH_HOLD_STEPS_MS[i];
        const uint32_t d_step = step > value ? (uint32_t)(step - value) : (uint32_t)(value - step);
        const uint32_t d_best = best > value ? (uint32_t)(best - value) : (uint32_t)(value - best);
        if (d_step < d_best)
        {
            best = step;
        }
    }
    return best;
}

// With neither control locked there is nothing left to lock, so the lock goes off by itself.
static void settle_touch_lock(void)
{
    if (s_values.touch_lock_on && s_values.slider_hold_ms == 0 && s_values.mute_hold_ms == 0)
    {
        s_values.touch_lock_on = 0;
        s_dirty = true;
    }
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
        // Off, with neither control locked: turning it on then offers the middle step on both.
        .slider_hold_ms = 0,
        .mute_hold_ms = 0,
        .touch_lock_on = 0,
        .reserved2 = {0, 0, 0},
    };

    // Overwrites the defaults with whatever a valid record holds; leaves them alone otherwise.
    const pod_settings_load_t loaded = pod_settings_store_load(&s_values);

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
    s_values.slider_hold_ms = snap_hold_ms(s_values.slider_hold_ms);
    s_values.mute_hold_ms = snap_hold_ms(s_values.mute_hold_ms);
    s_values.touch_lock_on = (s_values.touch_lock_on != 0 &&
                              (s_values.slider_hold_ms != 0 || s_values.mute_hold_ms != 0)) ? 1u : 0u;
    // An older layout carried forward is saved in today's at the next commit - never here, at boot,
    // where a flash write would break USB enumeration (pod_settings.h).
    s_dirty = (loaded == POD_SETTINGS_LOAD_MIGRATED);
}

uint16_t pod_settings_set_slider_hold_ms(uint16_t value)
{
    const uint16_t adopted = snap_hold_ms(value);
    s_dirty |= (adopted != s_values.slider_hold_ms);
    s_values.slider_hold_ms = adopted;
    settle_touch_lock();
    return adopted;
}

uint16_t pod_settings_set_mute_hold_ms(uint16_t value)
{
    const uint16_t adopted = snap_hold_ms(value);
    s_dirty |= (adopted != s_values.mute_hold_ms);
    s_values.mute_hold_ms = adopted;
    settle_touch_lock();
    return adopted;
}

bool pod_settings_set_touch_lock_on(bool on)
{
    if (on && s_values.slider_hold_ms == 0 && s_values.mute_hold_ms == 0)
    {
        s_values.slider_hold_ms = POD_TOUCH_HOLD_DEFAULT_MS;
        s_values.mute_hold_ms = POD_TOUCH_HOLD_DEFAULT_MS;
        s_dirty = true;
    }
    const uint8_t adopted = on ? 1u : 0u;
    s_dirty |= (adopted != s_values.touch_lock_on);
    s_values.touch_lock_on = adopted;
    return on;
}

uint16_t pod_settings_slider_hold_ms(void)
{
    return s_values.touch_lock_on ? s_values.slider_hold_ms : 0u;
}

uint16_t pod_settings_mute_hold_ms(void)
{
    return s_values.touch_lock_on ? s_values.mute_hold_ms : 0u;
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
