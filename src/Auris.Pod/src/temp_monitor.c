#include "temp_monitor.h"

#ifdef POD_DEV_TOOLS

#include "hardware/adc.h"
#include "hardware/sync.h"
#include "pico/time.h"

#include "ipc/diag_mailbox.h"

#define SAMPLE_PERIOD_US 1000000u
#define WINDOW_SAMPLES 300u // 5 minutes at one a second

// Core 0's working state. Everything below is updated in constant time per sample (amortised for
// the peak), rather than by walking the 5-minute window each second.
//
// The window: the last WINDOW_SAMPLES samples, needed to know which one leaves it.
static int16_t s_window[WINDOW_SAMPLES];
static uint32_t s_taken; // samples taken since boot; sample n lives at s_window[n % WINDOW_SAMPLES]

// Average: a running total, plus the new sample, minus the one leaving the window.
static int32_t s_sum;

// Peak: a monotonic queue of sample numbers whose values decrease from front to back — only the
// samples that could still become the window's maximum. A new sample drops every queued one it is
// greater than or equal to (those can never be the maximum again) and joins at the back; a sample
// leaving the window is dropped from the front if it is there. The front is always the peak, and
// each sample enters and leaves the queue once.
static uint32_t s_peak_queue[WINDOW_SAMPLES];
static uint16_t s_peak_head;
static uint16_t s_peak_len;

static int16_t s_boot_peak;
static uint64_t s_last_us;

// The mailbox: identical seqlock to ipc/state_mailbox.c — the writer never blocks, the reader
// retries until it sees one whole publish.
static volatile uint32_t s_seq;
static temp_monitor_stats_t s_published;

// Readings averaged into each once-a-second sample. A single conversion is noisy, and averaging n
// of them divides the noise by sqrt(n): 32 keeps it well under the 1 °C this readout needs to hold
// (user, 2026-09-28), for ~64 µs of Core 0's time per second.
#define MONITOR_READINGS 32u

// A conversion takes 96 ADC clocks at 48 MHz.
#define CONVERSION_US 2u

int16_t temp_monitor_read_dc(uint8_t readings)
{
    // The ADC is free-running (temp_monitor_init), so the result register always holds a
    // conversion at most a couple of microseconds old: reading it has no side effect and never
    // touches the ADC's configuration, which is what makes it safe from either core. Waiting one
    // conversion between reads makes each one a new conversion, not the same one read twice.
    uint32_t sum = 0;
    for (uint8_t i = 0; i < readings; i++)
    {
        if (i != 0u)
        {
            busy_wait_us(CONVERSION_US);
        }
        sum += adc_hw->result & 0xFFFu;
    }

    // The datasheet's conversion: 27 °C at 0.706 V, -1.721 mV per °C, 3.3 V reference over 12 bits.
    // Applied once, to the average, rather than to every reading.
    const float volts = (float)sum / (float)readings * 3.3f / 4096.0f;
    return (int16_t)((27.0f - (volts - 0.706f) / 0.001721f) * 10.0f);
}

static void publish(const temp_monitor_stats_t *value)
{
    s_seq++;
    __dmb();
    s_published = *value;
    __dmb();
    s_seq++;
}

static void sample(void)
{
    const int16_t now = temp_monitor_read_dc(MONITOR_READINGS);
    const uint32_t n = s_taken++;
    if (n == 0u || now > s_boot_peak)
    {
        s_boot_peak = now;
    }

    // The sample leaving the window, once it is full, is the one this slot still holds.
    int16_t *slot = &s_window[n % WINDOW_SAMPLES];
    if (n >= WINDOW_SAMPLES)
    {
        s_sum -= *slot;
        const uint32_t leaving = n - WINDOW_SAMPLES;
        if (s_peak_len > 0u && s_peak_queue[s_peak_head] == leaving)
        {
            s_peak_head = (uint16_t)((s_peak_head + 1u) % WINDOW_SAMPLES);
            s_peak_len--;
        }
    }
    *slot = now;
    s_sum += now;

    while (s_peak_len > 0u &&
           s_window[s_peak_queue[(s_peak_head + s_peak_len - 1u) % WINDOW_SAMPLES] % WINDOW_SAMPLES] <= now)
    {
        s_peak_len--;
    }
    s_peak_queue[(s_peak_head + s_peak_len) % WINDOW_SAMPLES] = n;
    s_peak_len++;

    const uint32_t count = s_taken < WINDOW_SAMPLES ? s_taken : WINDOW_SAMPLES;
    const temp_monitor_stats_t stats = {
        .valid = true,
        .now_dc = now,
        .avg5_dc = (int16_t)(s_sum / (int32_t)count),
        .peak5_dc = s_window[s_peak_queue[s_peak_head] % WINDOW_SAMPLES],
        .boot_peak_dc = s_boot_peak,
    };
    publish(&stats);
}

void temp_monitor_init(void)
{
    adc_init();
    adc_set_temp_sensor_enabled(true);
    adc_select_input(ADC_TEMPERATURE_CHANNEL_NUM);
    (void)adc_read(); // the first conversion after switching the sensor on is discarded
    // Converting continuously from here on, with no CPU involvement: a fresh result every 2 µs.
    adc_run(true);
    busy_wait_us(10);

    s_last_us = time_us_64();
    sample();
}

void temp_monitor_service(void)
{
    // Stopped from the dev-tools page: no samples, so the window, average and peaks hold still.
    if (!pod_diag_recording())
    {
        return;
    }
    const uint64_t now = time_us_64();
    if (now - s_last_us >= SAMPLE_PERIOD_US)
    {
        s_last_us = now;
        sample();
    }
}

void temp_monitor_reset(void)
{
    s_taken = 0;
    s_sum = 0;
    s_peak_head = 0;
    s_peak_len = 0;
    s_last_us = time_us_64();
    sample(); // so the figures start again from a real reading rather than from nothing
}

void temp_monitor_read(temp_monitor_stats_t *out)
{
    for (;;)
    {
        const uint32_t before = s_seq;
        if (before & 1u)
        {
            continue;
        }
        __dmb();
        *out = s_published;
        __dmb();
        if (s_seq == before)
        {
            return;
        }
    }
}

#endif
